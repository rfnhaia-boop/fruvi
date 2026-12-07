using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Bridge;

/// <summary>Configuração da ponte (seção "Agents"). O token nunca fica no banco nem em log.</summary>
public sealed class AgentsBridgeOptions
{
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "";
    public string Tenant { get; set; } = "";
    public string Region { get; set; } = "jundiai";
    public string Token { get; set; } = "";
    /// <summary>Arquivo com o token (relido a cada envio, permite rotação sem reiniciar).</summary>
    public string TokenFile { get; set; } = "";
    /// <summary>SHA-256 (hex) do certificado do motor — só para certificado autoassinado em testes.</summary>
    public string PinnedCertSha256 { get; set; } = "";
    /// <summary>M3 — identidades separadas do motor (arquivos com JWT). Proposta, aprovação e execução usam tokens diferentes.</summary>
    public string ProposerTokenFile { get; set; } = "";
    public string ApproverTokenFile { get; set; } = "";
    public string ExecutorTokenFile { get; set; } = "";
    /// <summary>Valor "sub" do token do executor (o motor exige que o aprovador indique quem executa).</summary>
    public string ExecutorSubject { get; set; } = "";
    /// <summary>Custo operacional por unidade vendida declarado pelo operador (centavos). O Fruvi ainda não calcula isso.</summary>
    public long FulfillmentCostCents { get; set; }
    /// <summary>Taxa variável do meio de pagamento em bps declarada pelo operador (0 até o gateway existir).</summary>
    public int VariableFeeBps { get; set; }
    public int SalesWindowDays { get; set; } = 14;
    public int MaxProducts { get; set; } = 500;
    /// <summary>Espera entre chamadas; o motor limita 120 req/min por IP.</summary>
    public int PaceMs { get; set; } = 560;
}

public sealed record BridgeOffer(string Id, string Region, string Unit, long Version, long LandedCostCents, long FulfillmentCostCents,
    int VariableFeeBps, DateTimeOffset CostAt, long SalePriceCents, long AvailableMilli, DateTimeOffset StockAt, DateTimeOffset SellableUntil, bool Active);
public sealed record BridgeOfferWrite(BridgeOffer Offer, long ExpectedVersion);
public sealed record BridgeSalesDay(DateOnly Date, int Orders, long QuantityMilli, long RevenueCents, bool Complete);
public sealed record BridgeSalesWrite(string Region, string Unit, BridgeSalesDay[] Days, long ExpectedVersion);

public sealed record BridgeRun(string State, DateTime StartedUtc, DateTime? FinishedUtc, int Total, int Done, int Ok, int Rejected, int Errors, int Skipped, string? Fatal);

/// <summary>Funções puras (testáveis) que traduzem produto e pedidos do Fruvi para o contrato do motor.</summary>
public static class BridgeMapping
{
    public static long Cents(decimal value) => (long)Math.Round(value * 100m, 0, MidpointRounding.AwayFromZero);

    public static bool IdOk(string? id) => id is { Length: > 0 and <= 80 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Estoque NÃO é enviado: o Fruvi não tem lotes nem validade, e o motor só aceita lote com validade real da origem.</summary>
    public static BridgeOffer? Offer(Product p, AgentsBridgeOptions o, DateTimeOffset now, out string? skip)
    {
        skip = null;
        if (!IdOk(p.Id)) { skip = "id_invalido"; return null; }
        if (p.Cost <= 0) { skip = "sem_custo"; return null; }
        if (p.Price <= 0) { skip = "sem_preco"; return null; }
        var unit = p.SaleMode == "un" ? "un" : "kg";
        var costAt = new DateTimeOffset(DateTime.SpecifyKind(p.UpdatedAtUtc, DateTimeKind.Utc));
        if (costAt > now) costAt = now;
        return new BridgeOffer(p.Id, o.Region, unit, 0, Cents(p.Cost), o.FulfillmentCostCents, o.VariableFeeBps, costAt,
            Cents(p.Price), 0, now, now, p.Active);
    }

    /// <summary>
    /// Quantidade em milésimos de kg (ou de unidade) de UMA porção do rótulo. Só aceita o que é inequívoco:
    /// "500g", "2 kg", ou a própria unidade do produto. Caixa, kit ou texto desconhecido → null (o dia fica incompleto).
    /// O multiplicador do motor de preço NÃO serve aqui: ele é multiplicador de preço (500g custa 55% do kg), não de peso.
    /// </summary>
    public static long? PortionMilli(Product p, string? label)
    {
        var raw = (label ?? "").Trim();
        var dot = raw.IndexOf('·');
        var portion = (dot >= 0 ? raw[..dot] : raw).Trim();
        portion = System.Text.RegularExpressions.Regex.Replace(portion, @"\s*\(-\d{1,2}%\)$", "");
        if (portion.Length == 0) portion = (p.Unit ?? "").Trim();
        if (portion.Contains("caixa", StringComparison.OrdinalIgnoreCase)) return null;
        var ic = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        if (p.SaleMode == "un")
        {
            if (string.Equals(portion, (p.Unit ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return 1000;
            var mu = System.Text.RegularExpressions.Regex.Match(portion, @"^(\d{1,3})\s*un$", ic);
            return mu.Success && System.Text.RegularExpressions.Regex.IsMatch((p.Unit ?? "").Trim(), @"^1\s*un$", ic) ? long.Parse(mu.Groups[1].Value) * 1000 : null;
        }
        var m = System.Text.RegularExpressions.Regex.Match(portion, @"^(\d{1,4})\s*(kg|g)$", ic);
        if (!m.Success) return null;
        var n = long.Parse(m.Groups[1].Value);
        return string.Equals(m.Groups[2].Value, "kg", StringComparison.OrdinalIgnoreCase) ? n * 1000 : n;
    }

    /// <summary>
    /// Vendas por dia a partir dos pedidos não recusados. Quantidade vem da porção reconhecida pelo motor de preço do app;
    /// porção desconhecida marca o dia como incompleto em vez de adivinhar. Dias antes do primeiro pedido da loja são desconhecidos, não zero.
    /// </summary>
    public static BridgeSalesDay[] SalesDays(Product p, IReadOnlyCollection<Order> orders, DateOnly firstOrderDay, DateOnly today, int windowDays, IPricingEngine pricing)
    {
        var from = today.AddDays(-Math.Clamp(windowDays, 7, 60));
        if (from < firstOrderDay) from = firstOrderDay;
        var last = today.AddDays(-1);
        if (from > last) return [];
        var perDay = new Dictionary<DateOnly, (HashSet<string> Orders, long Milli, long Revenue, bool Complete)>();
        for (var d = from; d <= last; d = d.AddDays(1)) perDay[d] = ([], 0, 0, true);
        foreach (var o in orders.Where(x => x.Stage > Fruvi.Domain.Enums.OrderStage.Recusado))
        {
            var day = DateOnly.FromDateTime(o.CreatedAtUtc.AddHours(-3));
            if (!perDay.TryGetValue(day, out var cur)) continue;
            foreach (var li in o.LineItems.Where(l => l.ProductId == p.Id))
            {
                cur.Orders.Add(o.Id);
                cur.Revenue += Cents(li.UnitPrice * li.Quantity);
                var per = PortionMilli(p, li.Label);
                if (per is null) cur.Complete = false;
                else cur.Milli += checked(li.Quantity * per.Value);
                perDay[day] = cur;
            }
        }
        return perDay.OrderBy(x => x.Key).Select(x => new BridgeSalesDay(x.Key, x.Value.Orders.Count, x.Value.Milli, x.Value.Revenue, x.Value.Complete)).ToArray();
    }
}

/// <summary>Envia catálogo (preço/custo) e vendas diárias ao motor de agentes. Só leitura do Fruvi; nunca muda preço aqui.</summary>
public sealed class AgentsBridge(IServiceScopeFactory scopes, AgentsBridgeOptions options, ILogger<AgentsBridge> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile BridgeRun? run;
    private volatile string lastHealth = "unknown";

    public AgentsBridgeOptions Options => options;
    public BridgeRun? Run => run;

    public string Configuration()
    {
        if (!options.Enabled) return "off";
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return "invalid_url";
        if (!BridgeMapping.IdOk(options.Tenant)) return "invalid_tenant";
        if (string.IsNullOrWhiteSpace(Token())) return "no_token";
        return "ready";
    }

    private string Token() => TokenFrom(options.TokenFile) is { Length: > 0 } t ? t : options.Token?.Trim() ?? "";

    internal static string TokenFrom(string file)
    {
        try { if (!string.IsNullOrWhiteSpace(file) && File.Exists(file)) return File.ReadAllText(file).Trim(); }
        catch { /* sem detalhe: o caminho do segredo não vai para log */ }
        return "";
    }

    /// <summary>Cliente HTTPS para o motor com o token de uma identidade específica (sincronização usa o token padrão).</summary>
    internal HttpClient NewClient(string? tokenFile = null)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) };
        if (!string.IsNullOrWhiteSpace(options.PinnedCertSha256))
        {
            var pin = options.PinnedCertSha256.Replace(":", "").Trim();
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null
                && string.Equals(Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())), pin, StringComparison.OrdinalIgnoreCase);
        }
        var c = new HttpClient(handler) { BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenFile is null ? Token() : TokenFrom(tokenFile));
        return c;
    }

    /// <summary>Teste de conexão: o motor responde vivo? (rota pública, não usa o token.)</summary>
    public async Task<string> Ping(CancellationToken ct)
    {
        if (Configuration() != "ready") return lastHealth = "not_configured";
        try
        {
            using var c = NewClient();
            using var res = await c.GetAsync("health/live", ct);
            return lastHealth = res.IsSuccessStatusCode ? "alive" : "unhealthy";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) { return lastHealth = "unreachable"; }
    }

    public string LastHealth => lastHealth;

    /// <summary>Inicia o envio em segundo plano. Retorna false se já houver um em andamento.</summary>
    public bool Start()
    {
        if (!gate.Wait(0)) return false;
        run = new BridgeRun("running", DateTime.UtcNow, null, 0, 0, 0, 0, 0, 0, null);
        _ = Task.Run(async () =>
        {
            try { await Execute(); }
            catch (Exception e) { log.LogError("Falha no envio ao motor: {Type}", e.GetType().Name); run = (run ?? new BridgeRun("error", DateTime.UtcNow, null, 0, 0, 0, 0, 0, 0, null)) with { State = "error", FinishedUtc = DateTime.UtcNow, Fatal = e.GetType().Name }; }
            finally { gate.Release(); }
        });
        return true;
    }

    private void Progress(Func<BridgeRun, BridgeRun> f) => run = f(run!);

    private async Task Execute()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        var pricing = scope.ServiceProvider.GetRequiredService<IPricingEngine>();
        if ((await db.Set<BridgeControl>().AsNoTracking().FirstOrDefaultAsync())?.Paused == true)
        {
            Progress(r => r with { State = "error", FinishedUtc = DateTime.UtcNow, Fatal = "pausado" });
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime.AddHours(-3));
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Id).Take(Math.Clamp(options.MaxProducts, 1, 1000)).ToListAsync();
        var states = await db.Set<BridgeSyncState>().ToDictionaryAsync(s => s.ProductId);
        var firstOrder = await db.Orders.AsNoTracking().MinAsync(o => (DateTime?)o.CreatedAtUtc);
        var window = DateTime.UtcNow.AddDays(-Math.Clamp(options.SalesWindowDays, 7, 60) - 2);
        var orders = firstOrder is null ? new List<Order>() : await db.Orders.AsNoTracking().Include(o => o.LineItems)
            .Where(o => o.CreatedAtUtc >= window && o.Stage > Fruvi.Domain.Enums.OrderStage.Recusado).ToListAsync();
        var firstDay = firstOrder is null ? today : DateOnly.FromDateTime(firstOrder.Value.AddHours(-3));
        Progress(r => r with { Total = products.Count });

        using var http = NewClient();
        var consecutiveNetwork = 0;
        foreach (var p in products)
        {
            var st = states.GetValueOrDefault(p.Id) ?? new BridgeSyncState { ProductId = p.Id };
            if (!states.ContainsKey(p.Id)) { db.Add(st); states[p.Id] = st; }
            st.LastAttemptUtc = DateTime.UtcNow;
            var offer = BridgeMapping.Offer(p, options, now, out var skip);
            if (offer is null)
            {
                (st.Status, st.Detail) = ("skipped", skip ?? "");
                Progress(r => r with { Done = r.Done + 1, Skipped = r.Skipped + 1 });
                continue;
            }
            try
            {
                var (code, body, recovered) = await PutVersioned(http, $"v1/tenants/{options.Tenant}/offers/{Uri.EscapeDataString(p.Id)}", st.OfferVersion, "offer_version_conflict", v => new BridgeOfferWrite(offer, v));
                consecutiveNetwork = 0;
                if (code == 200 && Version(body) is long ov) { st.OfferVersion = ov; if (recovered) st.Detail = "versao_recuperada"; }
                else { Classify(st, code, body); Progress(r => r with { Done = r.Done + 1, Rejected = r.Rejected + (st.Status == "error" ? 0 : 1), Errors = r.Errors + (st.Status == "error" ? 1 : 0) }); await db.SaveChangesAsync(); continue; }

                var days = BridgeMapping.SalesDays(p, orders, firstDay, today, options.SalesWindowDays, pricing);
                if (days.Length == 0) { (st.Status, st.Detail, st.LastOkUtc) = ("ok", "catalogo_ok;sem_vendas_ainda", DateTime.UtcNow); }
                else
                {
                    var (sc, sb, _) = await PutVersioned(http, $"v1/tenants/{options.Tenant}/radar/sales/{Uri.EscapeDataString(p.Id)}", st.SalesVersion, "sales_version_conflict",
                        v => new BridgeSalesWrite(offer.Region, offer.Unit, days, v));
                    if (sc == 200 && Version(sb) is long sv) { st.SalesVersion = sv; (st.Status, st.Detail, st.LastOkUtc) = ("ok", "catalogo_ok;vendas_ok", DateTime.UtcNow); }
                    else { Classify(st, sc, sb); st.Detail = "catalogo_ok;vendas:" + st.Detail; }
                }
                var good = st.Status == "ok";
                Progress(r => r with { Done = r.Done + 1, Ok = r.Ok + (good ? 1 : 0), Rejected = r.Rejected + (!good && st.Status != "error" ? 1 : 0), Errors = r.Errors + (st.Status == "error" ? 1 : 0) });
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                (st.Status, st.Detail) = ("error", "motor_inacessivel");
                Progress(r => r with { Done = r.Done + 1, Errors = r.Errors + 1 });
                if (++consecutiveNetwork >= 3) { Progress(r => r with { Fatal = "motor_inacessivel" }); break; }
            }
            await db.SaveChangesAsync();
        }
        await db.SaveChangesAsync();
        Progress(r => r with { State = r.Fatal is null ? "done" : "error", FinishedUtc = DateTime.UtcNow });
    }

    private static void Classify(BridgeSyncState st, int code, string body)
    {
        var err = ErrorCode(body);
        st.Detail = err ?? ("http_" + code);
        st.Status = code switch { 409 when err is "offer_version_conflict" or "sales_version_conflict" => "conflict", 401 or 403 => "error", 429 => "error", >= 500 => "error", _ => "rejected" };
        if (code is 401 or 403) st.Detail = "token_recusado";
        if (code == 429) st.Detail = "limite_do_motor";
    }

    /// <summary>
    /// Envio com controle de versão. Se o app caiu entre o motor aceitar e o app gravar a versão, o motor está 1 à frente:
    /// tenta as próximas poucas versões (o motor só aceita a certa; as outras voltam 409), sem nunca sobrescrever às cegas.
    /// </summary>
    private async Task<(int Code, string Body, bool Recovered)> PutVersioned(HttpClient http, string path, long known, string conflictCode, Func<long, object> payload)
    {
        for (var step = 0; step <= 3; step++)
        {
            var (code, body) = await Send(http, HttpMethod.Put, path, payload(known + step));
            if (!(code == 409 && ErrorCode(body) == conflictCode)) return (code, body, step > 0);
        }
        return (409, "{\"error\":\"" + conflictCode + "\"}", false);
    }

    private async Task<(int Code, string Body)> Send(HttpClient http, HttpMethod method, string path, object payload)
    {
        for (var attempt = 0; ; attempt++)
        {
            await Task.Delay(Math.Clamp(options.PaceMs, 0, 5000));
            using var req = new HttpRequestMessage(method, path) { Content = new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json") };
            using var res = await http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if ((int)res.StatusCode == 429 && attempt == 0) { await Task.Delay(5000); continue; }
            return ((int)res.StatusCode, body.Length > 4000 ? body[..4000] : body);
        }
    }

    private static long? Version(string body)
    {
        try { using var d = JsonDocument.Parse(body); return d.RootElement.TryGetProperty("version", out var v) && v.TryGetInt64(out var n) ? n : null; }
        catch (JsonException) { return null; }
    }
    private static string? ErrorCode(string body)
    {
        try { using var d = JsonDocument.Parse(body); return d.RootElement.TryGetProperty("error", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
        catch (JsonException) { return null; }
    }
}
