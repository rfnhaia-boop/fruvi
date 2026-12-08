using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Fruvi.Api.Endpoints;

public sealed record ReverseRequest(double Lat, double Lng);
public sealed record FoundAddress(string Street, string Number, string Neighborhood, string City, bool InCity);

/// <summary>
/// "Usar minha localização": transforma a posição do aparelho em rua e bairro (OpenStreetMap, gratuito).
/// Passa pelo servidor para o serviço receber só a posição, sem o IP nem a conta de quem pediu, e para
/// respeitar o limite deles (1 consulta por segundo).
/// </summary>
public static class GeoEndpoints
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ConcurrentDictionary<string, FoundAddress> Cache = new();
    private static DateTime _last = DateTime.MinValue;

    public static IEndpointRouteBuilder MapGeoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/delivery/reverse", async (ReverseRequest req, IHttpClientFactory http, IConfiguration config, ILoggerFactory lf, CancellationToken ct) =>
        {
            if (!(req.Lat is >= -90 and <= 90) || !(req.Lng is >= -180 and <= 180))
                return Results.BadRequest(new { error = "Localização inválida." });

            // 4 casas ≈ 11 m: quem mora no mesmo lugar reaproveita a resposta
            var lat = Math.Round(req.Lat, 4).ToString(CultureInfo.InvariantCulture);
            var lng = Math.Round(req.Lng, 4).ToString(CultureInfo.InvariantCulture);
            var key = $"{lat},{lng}";
            if (Cache.TryGetValue(key, out var hit)) return Results.Ok(hit);

            if (!await Gate.WaitAsync(TimeSpan.FromSeconds(5), ct))
                return Results.Json(new { error = "Muita gente buscando agora. Escreva o endereço." }, statusCode: 503);
            try
            {
                var baseUrl = config["Geo:ReverseUrl"] ?? "https://nominatim.openstreetmap.org/reverse";
                var client = http.CreateClient("geo");
                client.Timeout = TimeSpan.FromSeconds(8);

                async Task<FoundAddress> Ask(int zoom)
                {
                    var wait = _last.AddSeconds(1.1) - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                    _last = DateTime.UtcNow;
                    using var message = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}?format=jsonv2&addressdetails=1&zoom={zoom}&accept-language=pt-BR&lat={lat}&lon={lng}");
                    message.Headers.UserAgent.ParseAdd(config["Geo:UserAgent"] ?? "hortifruti-delivery-app/1.0");
                    using var response = await client.SendAsync(message, ct);
                    response.EnsureSuccessStatusCode();
                    return Parse(await response.Content.ReadAsStringAsync(ct));
                }

                // No nível da casa o mapa às vezes cai num ponto sem rua (condomínio, praça): pede a rua mais próxima
                var found = await Ask(18);
                if (found.Street.Length == 0)
                {
                    var near = await Ask(17);
                    if (near.Street.Length > 0) found = near with { Number = "" };
                }
                if (Cache.Count > 2000) Cache.Clear();
                Cache[key] = found;
                return Results.Ok(found);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                lf.CreateLogger("Fruvi.Geo").LogWarning("Busca de endereço falhou: {Reason}", ex.Message);
                return Results.Json(new { error = "Não consegui achar o endereço agora. Escreva a rua." }, statusCode: 502);
            }
            finally { Gate.Release(); }
        }).RequireAuthorization("Customer").RequireRateLimiting("geo").WithTags("Delivery");
        return app;
    }

    public static FoundAddress Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("address", out var a)) return new("", "", "", "", false);
        string First(params string[] names)
        {
            foreach (var n in names)
                if (a.TryGetProperty(n, out var v) && v.GetString() is { Length: > 0 } s)
                    return s.Length > 100 ? s[..100] : s;
            return "";
        }
        var city = First("city", "town", "municipality", "village");
        return new(
            First("road", "pedestrian", "residential"),
            First("house_number"),
            First("suburb", "neighbourhood", "quarter", "city_district"),
            city,
            city.Equals("Jundiaí", StringComparison.OrdinalIgnoreCase));
    }
}
