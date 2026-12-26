namespace Fruvi.Domain.Entities;

public sealed class Product
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = "frutas";
    public string Name { get; set; } = string.Empty;
    public string ImgKey { get; set; } = string.Empty;
    public string? CustomImageUrl { get; set; }
    public string Unit { get; set; } = "1 kg";
    public string SaleMode { get; set; } = "kg"; // "kg" | "un"
    /// <summary>Menor porção à venda, em gramas (100, 200 ou 300), para o que se leva pouco, como alho. Zero = a loja começa em 500g. Só vale no produto de 1 kg.</summary>
    public int MinPortionG { get; set; }
    public decimal Cost { get; set; }
    public decimal MarkupPct { get; set; } = 70m;
    public decimal? BoxCost { get; set; }
    public string Supplier { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Badge { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public int Stock { get; set; } = 24;
    /// <summary>A equipe informou quanto tem: baixa a cada venda e some da loja no zero.</summary>
    public bool TrackStock { get; set; }
    /// <summary>Quanto sobra, em milésimos (gramas para quem vende por kg).</summary>
    public int StockMilli { get; set; }
    /// <summary>Exceção deste produto: on_demand (o fornecedor separa por pedido), own (estoque próprio) ou hybrid (reservado). Vazio = segue a loja.</summary>
    public string SupplyMode { get; set; } = string.Empty;
    /// <summary>O que vale agora para este produto, já juntando a regra da loja com a exceção. A contagem fica guardada, mas não trava a venda.</summary>
    public bool OnDemand { get; set; }
    /// <summary>Disponibilidade no fornecedor, separada do estoque: vazio = disponível, consult, limited ou unavailable. Pausado é Active = false.</summary>
    public string Availability { get; set; } = string.Empty;
    /// <summary>Quanto ainda pode ser vendido quando está limitado, em milésimos.</summary>
    public int AvailableMilli { get; set; }
    /// <summary>Até quando o aviso vale. Depois disso o produto volta a vender e a equipe recebe um lembrete.</summary>
    public DateTime? AvailableUntilUtc { get; set; }
    public string AvailabilityNote { get; set; } = string.Empty;
    public string AvailabilityBy { get; set; } = string.Empty;
    public DateTime? AvailabilityAtUtc { get; set; }
    /// <summary>Sobe a cada aviso novo: pedido antigo cancelado não devolve quantidade para um limite que já é outro.</summary>
    public int AvailabilitySeq { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsSeasonalPeak { get; set; }
    /// <summary>Preço de mercado que aparece riscado na loja. Só vale quando é maior que o preço.</summary>
    public decimal? RefPrice { get; set; }

    /// <summary>De cada venda, isto fica com a Fruvi mesmo com todos os descontos somados (campanha, peso e cupom).</summary>
    public const decimal MinSaleMarginPct = 20m;

    /// <summary>A mesma trava escrita sobre o custo: 25% a mais no custo deixa 20% da venda.</summary>
    public const decimal MinMarkupPct = 25m;

    /// <summary>Menor preço de venda para este custo. Vale em toda gravação de preço, mesmo que passe do mercado. Zero = sem custo, sem trava.</summary>
    public static decimal LowestPrice(decimal cost) => cost > 0m ? Math.Ceiling(cost / (1m - MinSaleMarginPct / 100m) * 100m) / 100m : 0m;

    /// <summary>Piso extra de margem de contribuição; preenchido só quando a política manda travar. Não é gravado.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal? ProtectedFloor { get; set; }

    /// <summary>Porções pequenas que existem na loja. Com porção mínima, todas custam o peso exato do quilo (200g = 0,2).</summary>
    public static readonly int[] SmallPortions = [100, 200, 300, 500];

    /// <summary>As porções pequenas deste produto, em gramas. Vazio = segue a regra normal de 500g.</summary>
    public IEnumerable<int> SmallPortionsG() => MinPortionG <= 0 || SaleMode != "kg" || Unit.Trim() != "1 kg" ? [] : SmallPortions.Where(g => g >= MinPortionG);

    private decimal DiscountFloor => Math.Max(Cost / (1m - MinSaleMarginPct / 100m), ProtectedFloor ?? 0m);

    /// <summary>
    /// Produto que nem no preço cheio deixa a margem mínima: quanto (%) ele segura do cupom dos outros itens,
    /// para o pedido inteiro não furar a trava. De 5 em 5, para cima, até 25. Zero = não segura nada.
    /// </summary>
    public int HoldPct => Cost <= 0m || Price <= 0m ? 0 : Math.Clamp((int)Math.Ceiling((DiscountFloor / Price - 1m) * 100m / 5m) * 5, 0, 25);

    /// <summary>
    /// Maior desconto (%) que o preço aguenta. Vai para o app no lugar do custo, arredondado para baixo
    /// de 5 em 5 (até 35) para não entregar a margem. 100 = sem custo cadastrado, sem trava.
    /// </summary>
    public int MaxOffPct
    {
        get
        {
            if (Cost <= 0m || Price <= 0m) return 100;
            var room = (1m - DiscountFloor / Price) * 100m;
            return Math.Clamp((int)Math.Floor(room / 5m) * 5, 0, 35);
        }
    }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public decimal UnitProfit => Math.Round(Price - Cost, 2, MidpointRounding.AwayFromZero);
    public decimal MarginPct => Price > 0 ? Math.Round(((Price - Cost) / Price) * 100m, 1) : 0m;
}
