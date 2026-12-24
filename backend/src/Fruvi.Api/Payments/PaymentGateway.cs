using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fruvi.Api.Money;
using Fruvi.Domain.Entities;

namespace Fruvi.Api.Payments;

public sealed record PixCharge(string ProviderId, string CopyPaste, string? QrBase64, DateTime ExpiresAtUtc);
public sealed record CheckoutLink(string ProviderId, string Url);
/// <summary>Status ja traduzido: approved | pending | rejected | cancelled | refunded.</summary>
public sealed record ProviderPayment(string ProviderId, string Status, string? ExternalReference, decimal Amount, string? CopyPaste, string? QrBase64);

/// <summary>Resposta da cobranca no cartao: approved | pending | rejected. Detail = motivo do provedor.</summary>
public sealed record CardCharge(string ProviderId, string Status, string Detail);

public interface IPaymentGateway
{
    string Name { get; }
    bool IsFake { get; }
    bool IsConfigured { get; }
    /// <summary>attempt: 0 na primeira cobranca; sobe a cada troca de forma de pagamento (chave de idempotencia nova, senao o provedor devolve a cobranca cancelada).</summary>
    Task<PixCharge> CreatePixAsync(Order order, string payerEmail, string? notificationUrl, DateTime expiresAtUtc, CancellationToken ct, int attempt = 0);
    Task<CheckoutLink> CreateCheckoutAsync(Order order, string payerEmail, string? notificationUrl, string backUrl, DateTime expiresAtUtc, CancellationToken ct, int attempt = 0);
    /// <summary>Cobra o cartao ja transformado em codigo (token) pelo navegador; o numero nunca chega aqui.</summary>
    Task<CardCharge> CreateCardAsync(Order order, string payerEmail, string cardToken, string brand, CancellationToken ct);
    Task<ProviderPayment?> GetPaymentAsync(string providerId, CancellationToken ct);
    /// <summary>Procura um pagamento aprovado pelo numero do pedido (cartao: nao sabemos o id antes do aviso chegar).</summary>
    Task<ProviderPayment?> FindApprovedAsync(string orderId, CancellationToken ct);
    /// <summary>Cancela um Pix ainda nao pago (para o cliente trocar de forma de pagamento sem risco de pagar duas vezes). true = nao ficou nada aberto.</summary>
    Task<bool> CancelAsync(string providerId, CancellationToken ct);
    /// <summary>Confere a assinatura x-signature do webhook (HMAC-SHA256 com o segredo).</summary>
    bool VerifyWebhook(string? dataId, string? xSignature, string? xRequestId);
}

/// <summary>Mercado Pago: Pix pela API de Orders, cartao pelo Checkout Pro (o cartao nunca passa pelo nosso servidor).</summary>
public sealed class MercadoPagoGateway(HttpClient http, IConfiguration config) : IPaymentGateway, IPaymentFinancials
{
    /// <summary>Valores da cobrança para a conciliação. A API de Orders não informa tarifa: procura o pagamento ligado a ela.</summary>
    public async Task<ProviderFinancials?> GetFinancialsAsync(string providerPaymentId, CancellationToken ct)
    {
        if (providerPaymentId.Length is 0 or > 40 || !providerPaymentId.All(char.IsAsciiLetterOrDigit)) return null;
        var id = providerPaymentId;
        string? orderReference = null;
        try
        {
            if (id.StartsWith("ORD", StringComparison.OrdinalIgnoreCase))
            {
                using var order = await SendAsync(HttpMethod.Get, $"https://api.mercadopago.com/v1/orders/{id}", null, null, ct);
                orderReference = Text(order.RootElement, "external_reference");
                if (!order.RootElement.TryGetProperty("transactions", out var t) || !t.TryGetProperty("payments", out var list)
                    || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0) return null;
                id = Text(list[0], "reference_id") ?? "";
                if (id.Length is 0 or > 30 || !id.All(char.IsAsciiDigit)) return null;
            }
            else if (!id.All(char.IsAsciiDigit)) return null;
            using var doc = await SendAsync(HttpMethod.Get, $"https://api.mercadopago.com/v1/payments/{id}", null, null, ct);
            var data = MercadoPagoFinancials.Read(doc.RootElement);
            return data is null || orderReference is null ? data : data with { ProviderPaymentId = providerPaymentId, ExternalReference = data.ExternalReference is { Length: > 0 } r ? r : orderReference };
        }
        catch (PaymentGatewayException ex) when (ex.StatusCode == 404) { return null; }
    }

    private readonly string _token = config["MercadoPago:AccessToken"]?.Trim() ?? string.Empty;
    private readonly string _secret = config["MercadoPago:WebhookSecret"]?.Trim() ?? string.Empty;

    // So em desenvolvimento: o ambiente de teste do Mercado Pago usa o primeiro nome do pagador ("APRO") para simular o Pix pago.
    private readonly string _testPayer = string.Equals(config["environment"], "Development", StringComparison.OrdinalIgnoreCase)
        ? config["MercadoPago:TestPayerFirstName"]?.Trim() ?? string.Empty : string.Empty;

    public string Name => "mercadopago";
    public bool IsFake => false;
    public bool IsConfigured => _token.Length > 20;

    private static string Money(decimal v) => Math.Round(v, 2).ToString("0.00", CultureInfo.InvariantCulture);
    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static decimal Number(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && decimal.TryParse(v.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0m;

    // Horario de Brasilia (-03:00). O banco devolve a data sem "tipo", por isso marcamos como UTC antes de converter.
    private static string Iso(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(TimeSpan.FromHours(-3))
        .ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string url, object? body, string? idempotencyKey, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        if (idempotencyKey is not null) req.Headers.Add("X-Idempotency-Key", idempotencyKey);
        if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new PaymentGatewayException($"Mercado Pago respondeu {(int)resp.StatusCode}: {(text.Length > 600 ? text[..600] : text)}", (int)resp.StatusCode);
        return JsonDocument.Parse(text);
    }

    // API de Orders: valores vao como texto e o aviso (webhook) e configurado no painel, nao na chamada.
    public async Task<PixCharge> CreatePixAsync(Order order, string payerEmail, string? notificationUrl, DateTime expiresAtUtc, CancellationToken ct, int attempt = 0)
    {
        var payer = _testPayer.Length > 0
            ? new Dictionary<string, object?> { ["email"] = "test_payer@testuser.com", ["first_name"] = _testPayer }
            : new Dictionary<string, object?> { ["email"] = payerEmail };
        var body = new
        {
            type = "online",
            processing_mode = "automatic",
            external_reference = order.Id,
            total_amount = Money(order.Total),
            payer,
            transactions = new
            {
                // 30 minutos e o minimo que o Mercado Pago aceita para Pix
                payments = new[] { new { amount = Money(order.Total), payment_method = new { id = "pix", type = "bank_transfer" }, expiration_time = "PT30M" } }
            }
        };
        using var doc = await SendAsync(HttpMethod.Post, "https://api.mercadopago.com/v1/orders", body, $"fruvi-pix-{order.Id}" + (attempt > 0 ? $"-{attempt}" : ""), ct);
        var root = doc.RootElement;
        var (copy, qr) = PixData(root);
        var id = Text(root, "id");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(copy)) throw new PaymentGatewayException("Mercado Pago nao devolveu o codigo Pix.", 502);
        return new PixCharge(id, copy, qr, expiresAtUtc);
    }

    public async Task<CardCharge> CreateCardAsync(Order order, string payerEmail, string cardToken, string brand, CancellationToken ct)
    {
        var body = new
        {
            type = "online",
            processing_mode = "automatic",
            external_reference = order.Id,
            total_amount = Money(order.Total),
            payer = new { email = _testPayer.Length > 0 ? "test_payer@testuser.com" : payerEmail },
            transactions = new
            {
                payments = new[] { new { amount = Money(order.Total), payment_method = new { id = brand, type = "credit_card", token = cardToken, installments = 1, statement_descriptor = "FRUVI" } } }
            }
        };
        // cada codigo de cartao vale uma cobranca: repetir o mesmo envio nao cobra duas vezes
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{order.Id}:{cardToken}")))[..40];
        try
        {
            using var doc = await SendAsync(HttpMethod.Post, "https://api.mercadopago.com/v1/orders", body, $"fruvi-{key}", ct);
            return ReadCard(doc.RootElement);
        }
        // 402 = o banco recusou; o corpo traz a ordem com o motivo
        catch (PaymentGatewayException ex) when (ex.StatusCode == 402)
        {
            return new CardCharge("", "rejected", RefusalReason(ex.Message));
        }
    }

    /// <summary>Tira so o motivo da recusa (ex.: "insufficient_amount") da resposta 402; o resto do texto tem datas e confunde.</summary>
    public static string RefusalReason(string error)
    {
        var m = System.Text.RegularExpressions.Regex.Match(error ?? "", @"""details""\s*:\s*\[\s*""[^""]*?:\s*([a-z0-9_]+)");
        return m.Success ? m.Groups[1].Value : "";
    }

    public static CardCharge ReadCard(JsonElement root)
    {
        var id = Text(root, "id") ?? "";
        var status = Text(root, "status") ?? "";
        var detail = Text(root, "status_detail") ?? "";
        if (root.TryGetProperty("transactions", out var t) && t.TryGetProperty("payments", out var list)
            && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 && Text(list[0], "status_detail") is { Length: > 0 } d) detail = d;
        var mapped = status switch { "processed" => "approved", "failed" or "canceled" => "rejected", _ => "pending" };
        return new CardCharge(id, mapped, detail);
    }

    private static (string? copy, string? qr) PixData(JsonElement order)
    {
        if (!order.TryGetProperty("transactions", out var t) || !t.TryGetProperty("payments", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0
            || !list[0].TryGetProperty("payment_method", out var pm)) return (null, null);
        var qr = Text(pm, "qr_code_base64");
        return (Text(pm, "qr_code"), string.IsNullOrEmpty(qr) ? null : qr);
    }

    public async Task<CheckoutLink> CreateCheckoutAsync(Order order, string payerEmail, string? notificationUrl, string backUrl, DateTime expiresAtUtc, CancellationToken ct, int attempt = 0)
    {
        var body = new Dictionary<string, object?>
        {
            ["items"] = new[] { new { id = order.Id, title = $"Pedido Fruvi {order.Id}", quantity = 1, currency_id = "BRL", unit_price = Math.Round(order.Total, 2) } },
            ["external_reference"] = order.Id,
            ["payer"] = new { email = payerEmail },
            ["back_urls"] = new { success = backUrl, pending = backUrl, failure = backUrl },
            ["expires"] = true,
            ["expiration_date_to"] = Iso(expiresAtUtc),
            ["payment_methods"] = new { excluded_payment_types = new[] { new { id = "ticket" }, new { id = "atm" } } }
        };
        if (notificationUrl is not null) body["notification_url"] = notificationUrl;
        if (backUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) body["auto_return"] = "approved";
        using var doc = await SendAsync(HttpMethod.Post, "https://api.mercadopago.com/checkout/preferences", body, $"fruvi-card-{order.Id}" + (attempt > 0 ? $"-{attempt}" : ""), ct);
        var root = doc.RootElement;
        return new CheckoutLink(root.GetProperty("id").GetString() ?? "", root.GetProperty("init_point").GetString() ?? "");
    }

    /// <summary>Aceita a Order do Pix ("ORD...") e o id numerico de pagamento (cartao no Checkout Pro).</summary>
    public async Task<ProviderPayment?> GetPaymentAsync(string providerId, CancellationToken ct)
    {
        if (providerId.Length is 0 or > 40 || !providerId.All(char.IsAsciiLetterOrDigit)) return null;
        var isOrder = providerId.StartsWith("ORD", StringComparison.OrdinalIgnoreCase);
        if (!isOrder && !providerId.All(char.IsAsciiDigit)) return null;
        try
        {
            using var doc = await SendAsync(HttpMethod.Get, $"https://api.mercadopago.com/v1/{(isOrder ? "orders" : "payments")}/{providerId}", null, null, ct);
            var r = doc.RootElement;
            var status = Text(r, "status") ?? "";
            if (isOrder)
            {
                var mappedOrder = status switch
                {
                    "processed" => "approved",
                    "refunded" or "charged_back" => "refunded",
                    "canceled" => "cancelled",
                    "failed" => "rejected",
                    _ => "pending"   // created, processing, action_required
                };
                var paid = mappedOrder == "approved" && r.TryGetProperty("total_paid_amount", out _) ? Number(r, "total_paid_amount") : Number(r, "total_amount");
                var (copy, qr) = PixData(r);
                return new ProviderPayment(providerId, mappedOrder, Text(r, "external_reference"), paid, copy, qr);
            }
            var mapped = status switch
            {
                "approved" => "approved",
                "refunded" or "charged_back" => "refunded",
                "cancelled" => "cancelled",
                "rejected" => "rejected",
                _ => "pending"   // pending, in_process, authorized, in_mediation
            };
            return new ProviderPayment(providerId, mapped, Text(r, "external_reference"), Number(r, "transaction_amount"), null, null);
        }
        catch (PaymentGatewayException ex) when (ex.StatusCode == 404) { return null; }
    }

    public async Task<bool> CancelAsync(string providerId, CancellationToken ct)
    {
        if (!providerId.StartsWith("ORD", StringComparison.OrdinalIgnoreCase) || providerId.Length > 40 || !providerId.All(char.IsAsciiLetterOrDigit)) return false;
        try
        {
            using var doc = await SendAsync(HttpMethod.Post, $"https://api.mercadopago.com/v1/orders/{providerId}/cancel", null, $"fruvi-cancel-{providerId}", ct);
            return true;
        }
        catch (PaymentGatewayException)
        {
            // ja cancelado/expirado tambem serve; pago ou em processamento nao
            var p = await GetPaymentAsync(providerId, ct);
            return p?.Status == "cancelled";
        }
    }

    public async Task<ProviderPayment?> FindApprovedAsync(string orderId, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, $"https://api.mercadopago.com/v1/payments/search?external_reference={Uri.EscapeDataString(orderId)}&sort=date_created&criteria=desc", null, null, ct);
        if (!doc.RootElement.TryGetProperty("results", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in list.EnumerateArray())
            if (Text(r, "status") == "approved" && Text(r, "external_reference") == orderId && r.TryGetProperty("id", out var id))
                return new ProviderPayment(id.ToString(), "approved", orderId, Number(r, "transaction_amount"), null, null);
        return null;
    }

    public bool VerifyWebhook(string? dataId, string? xSignature, string? xRequestId)
    {
        if (_secret.Length == 0 || string.IsNullOrWhiteSpace(xSignature) || string.IsNullOrWhiteSpace(dataId)) return false;
        string? ts = null, v1 = null;
        foreach (var part in xSignature.Split(','))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0].Trim() == "ts") ts = kv[1].Trim();
            else if (kv[0].Trim() == "v1") v1 = kv[1].Trim();
        }
        if (ts is null || v1 is null) return false;
        var id = dataId.All(c => char.IsAsciiLetterOrDigit(c)) ? dataId.ToLowerInvariant() : dataId;
        // sem x-request-id o trecho sai do texto assinado (regra do Mercado Pago)
        var manifest = $"id:{id};" + (string.IsNullOrEmpty(xRequestId) ? "" : $"request-id:{xRequestId};") + $"ts:{ts};";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_secret));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(v1.ToLowerInvariant()));
    }
}

public sealed class PaymentGatewayException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>Gateway de mentira, SO para desenvolvimento/testes: nunca e usado em producao.</summary>
public sealed class FakePaymentGateway : IPaymentGateway, IPaymentFinancials
{
    private readonly Dictionary<string, ProviderPayment> _payments = new();
    private readonly Dictionary<string, ProviderFinancials?> _financials = new();

    /// <summary>Teste: dita exatamente o que o "banco" vai informar (nulo = não informa nada).</summary>
    public void SetFinancials(string providerId, ProviderFinancials? data) { lock (_lock) _financials[providerId] = data; }

    /// <summary>Simulação: tarifa de 0,99% no Pix e 4,98% no cartão, liberação prevista em 14 dias.</summary>
    public Task<ProviderFinancials?> GetFinancialsAsync(string providerPaymentId, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_financials.TryGetValue(providerPaymentId, out var set)) return Task.FromResult(set);
            if (!_payments.TryGetValue(providerPaymentId, out var p) || p.Status is not ("approved" or "refunded")) return Task.FromResult<ProviderFinancials?>(null);
            var pix = p.CopyPaste is not null;
            var fee = Math.Round(p.Amount * (pix ? 0.0099m : 0.0498m), 2);
            var now = DateTime.UtcNow;
            return Task.FromResult<ProviderFinancials?>(new ProviderFinancials(providerPaymentId, p.Status, p.ExternalReference, p.Amount, p.Amount - fee,
                p.Status == "refunded" ? p.Amount : 0m, pix ? "bank_transfer" : "credit_card", pix ? "pix" : "card", 1, now, now, now.AddDays(14), "pending",
                [new("mercadopago_fee", "collector", fee)]));
        }
    }
    private readonly object _lock = new();
    public string Name => "fake";
    public bool IsFake => true;
    public bool IsConfigured => true;

    public Task<PixCharge> CreatePixAsync(Order order, string payerEmail, string? notificationUrl, DateTime expiresAtUtc, CancellationToken ct, int attempt = 0)
    {
        var id = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        var code = $"00020126FAKE-PIX-{order.Id}-{id}";
        lock (_lock) _payments[id] = new ProviderPayment(id, "pending", order.Id, Math.Round(order.Total, 2), code, null);
        return Task.FromResult(new PixCharge(id, code, null, expiresAtUtc));
    }

    public Task<CheckoutLink> CreateCheckoutAsync(Order order, string payerEmail, string? notificationUrl, string backUrl, DateTime expiresAtUtc, CancellationToken ct, int attempt = 0)
    {
        var id = "8" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        lock (_lock) _payments[id] = new ProviderPayment(id, "pending", order.Id, Math.Round(order.Total, 2), null, null);
        return Task.FromResult(new CheckoutLink(id, $"https://fake.checkout.local/{id}"));
    }

    /// <summary>Teste: codigo que comeca com "recusar" e recusado; o resto aprova.</summary>
    public Task<CardCharge> CreateCardAsync(Order order, string payerEmail, string cardToken, string brand, CancellationToken ct)
    {
        if (cardToken.StartsWith("recusar", StringComparison.Ordinal)) return Task.FromResult(new CardCharge("", "rejected", "insufficient_amount"));
        var id = "ORDFAKE" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        lock (_lock) _payments[id] = new ProviderPayment(id, "approved", order.Id, Math.Round(order.Total, 2), null, null);
        return Task.FromResult(new CardCharge(id, "approved", "accredited"));
    }

    public Task<ProviderPayment?> GetPaymentAsync(string providerId, CancellationToken ct)
    {
        lock (_lock) return Task.FromResult(_payments.TryGetValue(providerId, out var p) ? p : null);
    }

    public Task<ProviderPayment?> FindApprovedAsync(string orderId, CancellationToken ct)
    {
        lock (_lock) return Task.FromResult(_payments.Values.FirstOrDefault(p => p.ExternalReference == orderId && p.Status == "approved"));
    }

    public Task<bool> CancelAsync(string providerId, CancellationToken ct)
    {
        lock (_lock)
        {
            if (!_payments.TryGetValue(providerId, out var p)) return Task.FromResult(true);
            if (p.Status != "pending") return Task.FromResult(p.Status == "cancelled");
            _payments[providerId] = p with { Status = "cancelled" };
            return Task.FromResult(true);
        }
    }

    /// <summary>Teste: muda o status como se o banco tivesse confirmado.</summary>
    public bool Set(string providerId, string status, decimal? amount = null)
    {
        lock (_lock)
        {
            if (!_payments.TryGetValue(providerId, out var p)) return false;
            _payments[providerId] = p with { Status = status, Amount = amount ?? p.Amount };
            return true;
        }
    }

    public bool VerifyWebhook(string? dataId, string? xSignature, string? xRequestId) => !string.IsNullOrEmpty(dataId);
}
