namespace Fruvi.Domain.Entities;

/// <summary>O que a loja mostra nas fileiras da página inicial. Uma linha só.</summary>
public sealed class Storefront
{
    public int Id { get; set; } = 1;
    /// <summary>auto = pelas vendas, quando há pedidos suficientes; editorial = sempre a escolha da equipe.</summary>
    public string BestMode { get; set; } = "auto";
    /// <summary>orders = em quantos pedidos apareceu; kg = peso, só entre os vendidos por quilo; units = quantidade, só entre os vendidos por unidade ou embalagem.</summary>
    public string BestRank { get; set; } = "orders";
    public int BestDays { get; set; } = 30;
    /// <summary>Com menos pedidos que isto no período, a lista não é chamada de "Mais vendidos".</summary>
    public int BestMinOrders { get; set; } = 20;
    public int BestLimit { get; set; } = 10;
    /// <summary>Escolha da equipe, usada enquanto não há vendas suficientes.</summary>
    public string EditorialIdsCsv { get; set; } = string.Empty;
    public string PremiumIdsCsv { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
