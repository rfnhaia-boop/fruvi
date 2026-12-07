namespace Fruvi.Domain.Entities;

/// <summary>M1 — último resultado do envio de cada produto ao motor de agentes (e as versões que o motor confirmou).</summary>
public sealed class BridgeSyncState
{
    public string ProductId { get; set; } = string.Empty;
    public long OfferVersion { get; set; }
    public long SalesVersion { get; set; }
    /// <summary>ok | rejected | conflict | error | skipped</summary>
    public string Status { get; set; } = "skipped";
    public string Detail { get; set; } = string.Empty;
    public DateTime LastAttemptUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastOkUtc { get; set; }
}
