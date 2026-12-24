using System.Globalization;
using System.Text.Json;
using Fruvi.Algorithms.Profitability;

namespace Fruvi.Api.Money;

/// <summary>Os números de uma cobrança como o provedor os informa. Nulo = não informado.</summary>
public sealed record ProviderFinancials(
    string ProviderPaymentId, string Status, string? ExternalReference, decimal Gross, decimal? Net, decimal Refunded,
    string PaymentType, string Method, int? Installments, DateTime? ApprovedAtUtc, DateTime? UpdatedAtUtc,
    DateTime? ReleaseDateUtc, string ReleaseStatus, IReadOnlyList<GatewayFeeClassifier.Fee> Fees);

public interface IPaymentFinancials
{
    /// <summary>Nulo = o provedor não tem (ou não expõe) os valores dessa cobrança.</summary>
    Task<ProviderFinancials?> GetFinancialsAsync(string providerPaymentId, CancellationToken ct);
}

/// <summary>
/// Leitura da resposta de pagamento do Mercado Pago (/v1/payments/{id}). Os nomes vêm da documentação oficial
/// consultada em 22/12/2026; a tabela de tarifas (fee_details) e o estado de liberação ainda precisam ser
/// conferidos com uma resposta real da conta.
/// </summary>
public static class MercadoPagoFinancials
{
    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : "";

    private static decimal? Number(JsonElement e, string name) =>
        decimal.TryParse(Text(e, name), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static DateTime? Date(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Text(e, name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.UtcDateTime : null;

    public static ProviderFinancials? Read(JsonElement r)
    {
        var id = Text(r, "id");
        var gross = Number(r, "transaction_amount");
        if (id.Length == 0 || gross is null) return null;
        var net = r.TryGetProperty("transaction_details", out var td) ? Number(td, "net_received_amount") : null;
        var status = Text(r, "status");
        var fees = new List<GatewayFeeClassifier.Fee>();
        if (r.TryGetProperty("fee_details", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var f in list.EnumerateArray())
                if (Number(f, "amount") is { } amount) fees.Add(new(Text(f, "type"), Text(f, "fee_payer"), amount));
        var release = Text(r, "money_release_status").ToLowerInvariant();
        return new ProviderFinancials(id, status, Text(r, "external_reference"), gross.Value,
            // líquido zerado antes da aprovação não é informação
            status == "approved" || status == "refunded" ? net : null,
            Number(r, "transaction_amount_refunded") ?? 0m,
            Text(r, "payment_type_id"), Text(r, "payment_method_id"),
            int.TryParse(Text(r, "installments"), out var n) && n > 0 ? n : null,
            Date(r, "date_approved"), Date(r, "date_last_updated"), Date(r, "money_release_date"),
            release is "released" or "pending" ? release : "unknown", fees);
    }
}
