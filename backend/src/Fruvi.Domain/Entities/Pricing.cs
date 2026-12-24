namespace Fruvi.Domain.Entities;

/// <summary>
/// Regra de sugestão de preço (acréscimo sobre a TABELA do fornecedor). Não muda preço sozinha:
/// só diz o que o motor sugere.
/// </summary>
public sealed class PricingRule
{
    public int Id { get; set; }
    /// <summary>campaign, presentation, product, supplier, category (nesta ordem de precedência).</summary>
    public string Scope { get; set; } = "product";
    /// <summary>Id do produto, do fornecedor, da campanha, nome da categoria ou "produto|apresentação".</summary>
    public string ScopeKey { get; set; } = string.Empty;
    /// <summary>attraction, competitive, standard, premium, special, custom.</summary>
    public string Strategy { get; set; } = "standard";
    public decimal SurchargePct { get; set; }
    public decimal? MinContributionMarginPct { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public bool Active { get; set; } = true;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Preço visto em um concorrente. Sempre registrado por alguém, com fonte e data.</summary>
public sealed class MarketReference
{
    public int Id { get; set; }
    public string Establishment { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;
    /// <summary>Vazio = ainda não ligado a um produto da Fruvi.</summary>
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Variety { get; set; } = string.Empty;
    /// <summary>conventional ou organic.</summary>
    public string Classification { get; set; } = "conventional";
    /// <summary>kg, g, un ou dz.</summary>
    public string Unit { get; set; } = "kg";
    /// <summary>Quanto vem na embalagem anunciada, na unidade acima.</summary>
    public decimal Quantity { get; set; } = 1m;
    /// <summary>loose (a granel), tray (bandeja) ou pack (pacote/caixa).</summary>
    public string Packaging { get; set; } = "loose";
    public bool Wholesale { get; set; }
    public decimal NormalPrice { get; set; }
    public decimal? PromoPrice { get; set; }
    /// <summary>Condição da promoção: clube, mínimo de compra, forma de pagamento. Vazio = sem condição.</summary>
    public string PromoCondition { get; set; } = string.Empty;
    public DateOnly CollectedOn { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public string Responsible { get; set; } = string.Empty;
    /// <summary>high, medium ou low.</summary>
    public string Confidence { get; set; } = "medium";
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Sugestão do motor esperando decisão. Só vira preço com aprovação de uma pessoa autorizada.</summary>
public sealed class PriceRecommendation
{
    public int Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    /// <summary>raise, lower, promote, keep, review_supplier, review_presentation, hold_no_info.</summary>
    public string Action { get; set; } = "keep";
    /// <summary>pending, applied, rejected, kept, postponed, review, invalidated, reverted.</summary>
    public string Status { get; set; } = "pending";
    public decimal CurrentPrice { get; set; }
    public decimal ProposedPrice { get; set; }
    public decimal? MinimumPrice { get; set; }
    public decimal? MarginBeforePct { get; set; }
    public decimal? MarginAfterPct { get; set; }
    public string Reason { get; set; } = string.Empty;
    /// <summary>Valores e critérios usados (JSON), como estavam na hora do cálculo.</summary>
    public string DetailJson { get; set; } = "{}";
    public string Confidence { get; set; } = "low";
    /// <summary>Resumo do que foi usado; se mudar, a sugestão perde a validade.</summary>
    public string Fingerprint { get; set; } = string.Empty;
    public int PolicyVersion { get; set; }
    public string Rule { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
    public string DecisionNote { get; set; } = string.Empty;
    public decimal? PreviousPrice { get; set; }
    public decimal? AppliedPrice { get; set; }
}

/// <summary>Toda mudança de preço publicado, venha de onde vier. Só cresce.</summary>
public sealed class PriceHistoryEntry
{
    public long Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public decimal PreviousPrice { get; set; }
    public decimal NewPrice { get; set; }
    public decimal Cost { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string By { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    /// <summary>manual, recommendation, revert.</summary>
    public string Origin { get; set; } = "manual";
}
