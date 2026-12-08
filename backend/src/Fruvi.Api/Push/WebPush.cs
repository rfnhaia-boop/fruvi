using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Push;

public sealed record PushMessage(string Title, string Body, string Url, string Tag);

public enum PushResult { Sent, Gone, Failed }

public interface IPushSender
{
    Task<PushResult> SendAsync(PushDevice device, PushMessage message, CancellationToken ct);
}

/// <summary>
/// Web Push sem biblioteca de fora: cifra a mensagem (RFC 8291) e assina o pedido (VAPID, RFC 8292).
/// </summary>
public static class WebPushCrypto
{
    public static byte[] Decode(string text)
    {
        var s = text.Trim().Replace('+', '-').Replace('/', '_').TrimEnd('=');
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='));
    }

    public static string Encode(ReadOnlySpan<byte> data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] PublicPoint(ECParameters p) => [4, .. p.Q.X!, .. p.Q.Y!];

    private static ECParameters Point(byte[] raw)
    {
        if (raw.Length != 65 || raw[0] != 4) throw new CryptographicException("Chave pública inválida.");
        return new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = raw[1..33], Y = raw[33..] } };
    }

    /// <summary>A chave é um ponto de verdade da curva e o segredo tem 16 bytes.</summary>
    public static bool IsValidSubscription(string p256dh, string auth)
    {
        try
        {
            using var key = ECDiffieHellman.Create(Point(Decode(p256dh)));
            return Decode(auth).Length == 16;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    private static byte[] Hmac(byte[] key, byte[] data) => HMACSHA256.HashData(key, data);

    public static byte[] Encrypt(byte[] plain, string p256dh, string auth, ECParameters? senderKey = null, byte[]? salt = null)
    {
        var uaPublic = Decode(p256dh);
        salt ??= RandomNumberGenerator.GetBytes(16);
        using var sender = senderKey is { } k ? ECDiffieHellman.Create(k) : ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var asPublic = PublicPoint(sender.ExportParameters(false));
        using var receiver = ECDiffieHellman.Create(Point(uaPublic));

        var prkKey = sender.DeriveKeyFromHmac(receiver.PublicKey, HashAlgorithmName.SHA256, Decode(auth));
        var ikm = Hmac(prkKey, [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic, 1]);
        var prk = Hmac(salt, ikm);
        var cek = Hmac(prk, [.. "Content-Encoding: aes128gcm\0"u8, 1])[..16];
        var nonce = Hmac(prk, [.. "Content-Encoding: nonce\0"u8, 1])[..12];

        byte[] record = [.. plain, 2];
        var cipher = new byte[record.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16)) gcm.Encrypt(nonce, record, cipher, tag);

        var size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, 4096);
        return [.. salt, .. size, (byte)asPublic.Length, .. asPublic, .. cipher, .. tag];
    }

    public static string VapidHeader(ECDsa key, string audience, string subject, DateTimeOffset now)
    {
        var head = Encode("""{"typ":"JWT","alg":"ES256"}"""u8);
        var body = Encode(JsonSerializer.SerializeToUtf8Bytes(new { aud = audience, exp = now.AddHours(12).ToUnixTimeSeconds(), sub = subject }));
        var signature = key.SignData(Encoding.ASCII.GetBytes($"{head}.{body}"), HashAlgorithmName.SHA256);
        return $"vapid t={head}.{body}.{Encode(signature)}, k={Encode(PublicPoint(key.ExportParameters(false)))}";
    }

    /// <summary>
    /// O endereço vem do aparelho de quem pediu: só aceitamos os serviços de notificação conhecidos,
    /// senão o servidor poderia ser usado para chamar qualquer endereço.
    /// </summary>
    public static bool IsPushEndpoint(string endpoint)
    {
        if (endpoint.Length > 1000 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var url)) return false;
        if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length > 0) return false;
        var host = url.Host.ToLowerInvariant();
        return host is "fcm.googleapis.com" or "android.googleapis.com"
            || host.EndsWith(".push.apple.com") || host.EndsWith(".push.services.mozilla.com") || host.EndsWith(".notify.windows.com");
    }
}

/// <summary>A identidade do servidor para os serviços de notificação. Nasce sozinha e fica no banco.</summary>
public static class PushKeys
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ECDsa> LoadAsync(FruviDbContext db, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var row = await db.PushKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == 1, ct);
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            if (row is not null) { key.ImportPkcs8PrivateKey(Convert.FromBase64String(row.PrivateKey), out _); return key; }
            db.PushKeys.Add(new PushKey { Id = 1, PrivateKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey()) });
            await db.SaveChangesAsync(ct);
            return key;
        }
        finally { Gate.Release(); }
    }
}

public sealed class WebPushSender(IServiceScopeFactory scopes, IConfiguration config, ILogger<WebPushSender> log) : IPushSender
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<PushResult> SendAsync(PushDevice device, PushMessage message, CancellationToken ct)
    {
        if (!WebPushCrypto.IsPushEndpoint(device.Endpoint)) return PushResult.Gone;
        try
        {
            using var scope = scopes.CreateScope();
            using var key = await PushKeys.LoadAsync(scope.ServiceProvider.GetRequiredService<FruviDbContext>(), ct);
            var url = new Uri(device.Endpoint);
            var subject = config["App:PublicBaseUrl"] is { } b && b.StartsWith("https://") ? b : "https://fruvi.newflowsys.cloud";
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { title = message.Title, body = message.Body, url = message.Url, tag = message.Tag });

            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(WebPushCrypto.Encrypt(payload, device.P256dh, device.Auth)) };
            request.Content.Headers.Add("Content-Encoding", "aes128gcm");
            request.Headers.TryAddWithoutValidation("Authorization", WebPushCrypto.VapidHeader(key, $"https://{url.Host}", subject, DateTimeOffset.UtcNow));
            request.Headers.Add("TTL", "43200");
            request.Headers.Add("Urgency", "high");
            using var response = await Http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return PushResult.Sent;
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return PushResult.Gone;
            log.LogWarning("Notificação recusada por {Host}: {Status}", url.Host, (int)response.StatusCode);
            return PushResult.Failed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CryptographicException or FormatException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Falha ao notificar: {Reason}", ex.Message);
            return PushResult.Failed;
        }
    }
}
