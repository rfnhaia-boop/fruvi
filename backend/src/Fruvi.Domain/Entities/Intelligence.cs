namespace Fruvi.Domain.Entities;

/// <summary>
/// O que uma pessoa decidiu sobre uma oportunidade do radar. A oportunidade é recalculada sempre; aqui fica só a decisão.
/// Se os dados mudarem, a marca (Fingerprint) muda e a oportunidade volta.
/// </summary>
public sealed class RadarDecision
{
    public int Id { get; set; }
    /// <summary>tipo:produto, ex.: "negotiate:banana-nanica".</summary>
    public string Key { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    /// <summary>refused, postponed, ignored, done.</summary>
    public string Action { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTime UntilUtc { get; set; }
    /// <summary>Retrato da oportunidade na hora da decisão (JSON).</summary>
    public string DetailJson { get; set; } = "{}";
    public int PolicyVersion { get; set; }
    public string By { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
}
