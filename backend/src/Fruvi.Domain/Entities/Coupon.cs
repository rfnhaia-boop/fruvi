namespace Fruvi.Domain.Entities;

public sealed class Coupon
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Type { get; set; } = "fixed"; // "fixed" | "pct" | "shipping"
    public decimal Value { get; set; }
    public decimal MinOrder { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Conditions { get; set; } = string.Empty;
    public string Expires { get; set; } = "Tempo limitado";
    public bool Active { get; set; } = true;
    /// <summary>Quando true, o cupom só vale para clientes sem nenhum pedido anterior (ex.: BEMVINDO15).</summary>
    public bool FirstOrderOnly { get; set; }
    /// <summary>Dono do cupom ganho. null = cupom aberto, criado pela equipe.</summary>
    public string? UserId { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public DateTime? StartsAtUtc { get; set; }
    /// <summary>Quantas vezes ao todo; nulo = sem limite.</summary>
    public int? MaxUses { get; set; }
    public int? MaxPerCustomer { get; set; }
    public int? MaxPerPeriod { get; set; }
    /// <summary>day, week ou month: a que se refere MaxPerPeriod.</summary>
    public string Period { get; set; } = string.Empty;
    /// <summary>Teto do desconto em reais.</summary>
    public decimal? MaxDiscount { get; set; }
    /// <summary>Vale só para estas categorias ou estes produtos (as duas listas somam); vazias = toda a feira.</summary>
    public string CategoriesCsv { get; set; } = string.Empty;
    public string ProductIdsCsv { get; set; } = string.Empty;
    public string ExcludedIdsCsv { get; set; } = string.Empty;
    /// <summary>Item em promoção não recebe o cupom.</summary>
    public bool ExcludePromo { get; set; }
    /// <summary>Item com desconto por peso (5 kg ou mais) não recebe o cupom.</summary>
    public bool ExcludeBulk { get; set; }
    /// <summary>Quando o uso volta: vazio = pedido cancelado; "refund" = também no estorno total; "never" = nunca.</summary>
    public string ReturnRule { get; set; } = string.Empty;
    /// <summary>Alguém viu o impacto e confirmou que este valor fixo vale mesmo sem pedido mínimo.</summary>
    public bool NoMinimumOk { get; set; }

    public const string ReturnOnRefund = "refund", ReturnNever = "never";
    public static string[] List(string? csv) => (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
