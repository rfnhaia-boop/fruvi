using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Fruvi.Api.Auth;

public interface IJwtTokenService
{
    string GenerateToken(UserProfile user, out DateTime expiresAtUtc);
    ClaimsPrincipal? ValidateToken(string token);
    string GenerateRealtimeTicket(ClaimsPrincipal user);
    ClaimsPrincipal? ValidateRealtimeTicket(string ticket);
}

/// <summary>
/// Strict RFC 7519 HS256 JWT service using native .NET 8 cryptography.
/// Enforces alg=HS256, fixed-time HMAC verification, issuer, audience, and expiration checks.
/// </summary>
public sealed class JwtTokenService(IConfiguration config, IHostEnvironment env) : IJwtTokenService
{
    public const int MinSecretLength = 32;
    private const string DevOnlySecret = "Fruvi_OS_DevOnly_HS256_Key_Not_For_Production_2026!";

    // Em produção o segredo é obrigatório (Program.cs também valida no boot).
    private readonly byte[] _secretBytes = Encoding.UTF8.GetBytes(
        config["Auth:JwtSecret"] is { Length: >= MinSecretLength } s
            ? s
            : env.IsDevelopment()
                ? DevOnlySecret
                : throw new InvalidOperationException($"Auth:JwtSecret (JWT_SECRET) precisa ter no mínimo {MinSecretLength} caracteres em produção."));

    private readonly string _issuer = config["Auth:Issuer"] ?? "fruvi-api";
    private readonly string _audience = config["Auth:Audience"] ?? "fruvi-clients";
    private readonly int _lifetimeDays = int.TryParse(config["Auth:TokenLifetimeDays"], out var d) ? Math.Clamp(d, 1, 30) : 7;
    // Cliente fica 30 dias e o app renova enquanto ele usa; a equipe continua em 7.
    private readonly int _customerDays = int.TryParse(config["Auth:CustomerLifetimeDays"], out var c) ? Math.Clamp(c, 1, 90) : 30;

    public string GenerateToken(UserProfile user, out DateTime expiresAtUtc)
    {
        var now = DateTimeOffset.UtcNow;
        var admin = string.Equals(user.Role, "admin", StringComparison.OrdinalIgnoreCase);
        var exp = now.AddDays(admin ? _lifetimeDays : _customerDays);
        expiresAtUtc = exp.UtcDateTime;

        var header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payloadObj = new Dictionary<string, object>
        {
            ["sub"] = user.Id,
            ["email"] = user.Email,
            ["name"] = user.Name,
            ["role"] = string.IsNullOrWhiteSpace(user.Role) ? "customer" : user.Role,
            ["iss"] = _issuer,
            ["aud"] = _audience,
            ["tv"] = user.TokenVersion,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = exp.ToUnixTimeSeconds()
        };
        var payload = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payloadObj));
        var signingInput = $"{header}.{payload}";
        var sig = ComputeHmac(signingInput);
        return $"{signingInput}.{sig}";
    }

    private string RealtimeAudience => _audience + ":rt";

    public string GenerateRealtimeTicket(ClaimsPrincipal user)
    {
        var now = DateTimeOffset.UtcNow;
        var header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payload = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["sub"] = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
            ["role"] = user.FindFirstValue(ClaimTypes.Role) ?? "customer",
            ["tv"] = int.TryParse(user.FindFirstValue("tv"), out var tv) ? tv : 0,
            ["iss"] = _issuer,
            ["aud"] = RealtimeAudience,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddSeconds(60).ToUnixTimeSeconds()
        }));
        return $"{header}.{payload}.{ComputeHmac($"{header}.{payload}")}";
    }

    public ClaimsPrincipal? ValidateRealtimeTicket(string ticket) => Validate(ticket, RealtimeAudience);

    public ClaimsPrincipal? ValidateToken(string token) => Validate(token, _audience);

    private ClaimsPrincipal? Validate(string token, string audience)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096) return null;
        var parts = token.Split('.');
        if (parts.Length != 3) return null;

        try
        {
            // Strict header check: prevent alg=none / algorithm substitution attacks
            using var headerDoc = JsonDocument.Parse(Base64UrlDecode(parts[0]));
            if (!headerDoc.RootElement.TryGetProperty("alg", out var algEl) ||
                !string.Equals(algEl.GetString(), "HS256", StringComparison.Ordinal))
                return null;

            var expectedSig = ComputeHmac($"{parts[0]}.{parts[1]}");
            var expectedBytes = Encoding.UTF8.GetBytes(expectedSig);
            var actualBytes = Encoding.UTF8.GetBytes(parts[2]);
            if (expectedBytes.Length != actualBytes.Length ||
                !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
                return null;

            var payloadJson = Base64UrlDecode(parts[1]);
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;

            // Strict issuer & audience checks
            if (!root.TryGetProperty("iss", out var issEl) || !string.Equals(issEl.GetString(), _issuer, StringComparison.Ordinal))
                return null;
            if (!root.TryGetProperty("aud", out var audEl) || !string.Equals(audEl.GetString(), audience, StringComparison.Ordinal))
                return null;

            // Expiration check is mandatory
            if (!root.TryGetProperty("exp", out var expEl) || !expEl.TryGetInt64(out var expUnix))
                return null;
            if (DateTimeOffset.FromUnixTimeSeconds(expUnix) < DateTimeOffset.UtcNow)
                return null;
            if (!root.TryGetProperty("sub", out var subEl) || string.IsNullOrWhiteSpace(subEl.GetString()))
                return null;

            var claims = new List<Claim>();
            if (root.TryGetProperty("sub", out var sub)) claims.Add(new Claim(ClaimTypes.NameIdentifier, sub.GetString() ?? ""));
            if (root.TryGetProperty("email", out var em)) claims.Add(new Claim(ClaimTypes.Email, em.GetString() ?? ""));
            if (root.TryGetProperty("name", out var nm)) claims.Add(new Claim(ClaimTypes.Name, nm.GetString() ?? ""));
            if (root.TryGetProperty("role", out var rl)) claims.Add(new Claim(ClaimTypes.Role, rl.GetString() ?? "customer"));

            claims.Add(new Claim("tv", root.TryGetProperty("tv", out var tvEl) && tvEl.TryGetInt32(out var tv) ? tv.ToString() : "0"));
            var identity = new ClaimsIdentity(claims, JwtAuthHandler.SchemeName);
            return new ClaimsPrincipal(identity);
        }
        catch
        {
            return null;
        }
    }

    private string ComputeHmac(string data)
    {
        using var hmac = new HMACSHA256(_secretBytes);
        return Base64UrlEncode(hmac.ComputeHash(Encoding.UTF8.GetBytes(data)));
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}

public sealed class JwtAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IJwtTokenService jwtService,
    IConfiguration config,
    IHostEnvironment env,
    ISessionVersionStore sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "FruviBearer";
    public const string DevAgentKey = "Fruvi_Agent_Bridge_DevKey_2026_ChangeInProd!";

    // Sem chave configurada fora do Development => gateway de agentes desligado (nenhuma chave é aceita).
    private readonly byte[]? _agentKeyHash =
        config["Security:AgentApiKey"] is { Length: >= 24 } k
            ? SHA256.HashData(Encoding.UTF8.GetBytes(k))
            : env.IsDevelopment()
                ? SHA256.HashData(Encoding.UTF8.GetBytes(DevAgentKey))
                : null;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // 1. External AI Agent authentication via constant-time X-Fruvi-Agent-Key header
        if (Request.Headers.TryGetValue("X-Fruvi-Agent-Key", out var agentKeyVals))
        {
            var supplied = agentKeyVals.FirstOrDefault()?.Trim() ?? string.Empty;
            if (_agentKeyHash is not null && supplied.Length is >= 16 and <= 256)
            {
                var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
                if (CryptographicOperations.FixedTimeEquals(suppliedHash, _agentKeyHash))
                {
                    var agentClaims = new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "agent-external"),
                        new Claim(ClaimTypes.Name, "Fruvi External AI Agent"),
                        new Claim(ClaimTypes.Role, "agent")
                    };
                    var agentPrincipal = new ClaimsPrincipal(new ClaimsIdentity(agentClaims, SchemeName));
                    return AuthenticateResult.Success(new AuthenticationTicket(agentPrincipal, SchemeName));
                }
            }
            return AuthenticateResult.Fail("X-Fruvi-Agent-Key inválida.");
        }

        // No tempo real só vale o ticket curto (cabeçalho na negociação, query no WebSocket).
        if (Request.Path.StartsWithSegments("/hubs"))
        {
            var header = Request.Headers.Authorization.ToString();
            var ticket = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? header["Bearer ".Length..].Trim()
                : Request.Query["access_token"].ToString();
            if (string.IsNullOrEmpty(ticket)) return AuthenticateResult.NoResult();
            var rt = jwtService.ValidateRealtimeTicket(ticket);
            if (rt is null) return AuthenticateResult.Fail("Ticket de tempo real inválido ou vencido.");
            _ = int.TryParse(rt.FindFirstValue("tv"), out var rtv);
            return await sessions.IsCurrentAsync(rt.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", rtv, Context.RequestAborted)
                ? AuthenticateResult.Success(new AuthenticationTicket(rt, SchemeName))
                : AuthenticateResult.Fail("Sessão encerrada. Entre novamente.");
        }

        // 2. Standard Bearer JWT authentication
        if (!Request.Headers.TryGetValue("Authorization", out var headerVals))
            return AuthenticateResult.NoResult();

        var authHeader = headerVals.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var token = authHeader["Bearer ".Length..].Trim();
        var principal = jwtService.ValidateToken(token);
        if (principal is null)
            return AuthenticateResult.Fail("Token JWT inválido ou expirado.");

        // Sessao revogada (troca de senha / sair de todos os aparelhos) ou conta removida.
        var uid = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        _ = int.TryParse(principal.FindFirstValue("tv"), out var tv);
        if (!await sessions.IsCurrentAsync(uid, tv, Context.RequestAborted))
            return AuthenticateResult.Fail("Sessão encerrada. Entre novamente.");

        // Equipe: as permissões vêm do banco a cada requisição (revogar vale na hora).
        if (principal.IsInRole("admin") || principal.HasClaim(ClaimTypes.Role, "admin"))
            await Fruvi.Api.Team.StaffAccess.ApplyAsync(principal, Context.RequestServices.GetRequiredService<FruviDbContext>(),
                Context.RequestServices.GetRequiredService<IConfiguration>(), Context.RequestAborted);

        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }
}

public static class HttpContextAuthExtensions
{
    /// <summary>Id do usuário logado, ou string vazia para visitante. Nunca cai em outro usuário.</summary>
    public static string GetFruviUserId(this HttpContext ctx)
        => ctx.IsFruviAuthenticated() && ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } uid ? uid : string.Empty;

    public static bool IsFruviAuthenticated(this HttpContext ctx)
        => ctx.User.Identity?.IsAuthenticated == true;

    public static bool IsFruviAdmin(this HttpContext ctx)
        => string.Equals(ctx.User.FindFirstValue(ClaimTypes.Role), "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>Cliente ou admin logado com JWT (agentes externos não compram nem mexem em perfil).</summary>
    public static bool IsFruviCustomerOrAdmin(this HttpContext ctx)
    {
        var role = ctx.User.FindFirstValue(ClaimTypes.Role);
        return ctx.IsFruviAuthenticated()
            && (string.Equals(role, "customer", StringComparison.OrdinalIgnoreCase) || string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsFruviAdminOrAgent(this HttpContext ctx)
    {
        var role = ctx.User.FindFirstValue(ClaimTypes.Role);
        return string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "agent", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Confere se a versao de sessao do token ainda e a da conta. Cache curto (10 s); invalidado na hora ao revogar.</summary>
public interface ISessionVersionStore
{
    Task<bool> IsCurrentAsync(string userId, int tokenVersion, CancellationToken ct);
    void Invalidate(string userId);
}

public sealed class SessionVersionStore(IServiceScopeFactory scopes, IMemoryCache cache, Fruvi.Api.Hubs.RealtimeConnections? realtime = null) : ISessionVersionStore
{
    private static string Key(string id) => "sv:" + id;

    public async Task<bool> IsCurrentAsync(string userId, int tokenVersion, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(userId)) return false;
        // token mais novo que o guardado: outra instância trocou a versão, então relê do banco
        if (!cache.TryGetValue(Key(userId), out int current) || current < tokenVersion)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
            var v = await db.UserProfiles.AsNoTracking().Where(u => u.Id == userId).Select(u => (int?)u.TokenVersion).FirstOrDefaultAsync(ct);
            current = v ?? -1; // -1 = conta nao existe mais
            cache.Set(Key(userId), current, TimeSpan.FromSeconds(10));
        }
        return current >= 0 && current == tokenVersion;
    }

    public void Invalidate(string userId)
    {
        cache.Remove(Key(userId));
        realtime?.Drop(userId); // sessão encerrada também perde o tempo real
    }
}
