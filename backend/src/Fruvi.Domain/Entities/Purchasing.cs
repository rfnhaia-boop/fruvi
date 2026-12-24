namespace Fruvi.Domain.Entities;

/// <summary>Fornecedor da Fruvi. Nada daqui vai para o app do cliente.</summary>
public sealed class Supplier
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string LegalName { get; set; } = string.Empty;
    public string Cnpj { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string WhatsApp { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string BoxLocation { get; set; } = string.Empty;
    public string ServiceDays { get; set; } = string.Empty;
    public string OrderCutoff { get; set; } = string.Empty;
    public decimal? MinOrder { get; set; }
    public int? LeadTimeDays { get; set; }
    public string PaymentTerms { get; set; } = string.Empty;
    public decimal DefaultDiscountPct { get; set; }
    /// <summary>"supplier", "fruvi" ou vazio (não informado).</summary>
    public string SeparationBy { get; set; } = string.Empty;
    public string DeliveryBy { get; set; } = string.Empty;
    /// <summary>Nulo = não informado; zero = informado como zero.</summary>
    public decimal? DeliveryCost { get; set; }
    public decimal? SeparationCost { get; set; }
    public string Notes { get; set; } = string.Empty;
    public bool Active { get; set; } = true;
    public int Version { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Condição do fornecedor que vale só num período. Fora dele vale o cadastro.</summary>
public sealed class SupplierTerm
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public decimal DiscountPct { get; set; }
    public decimal? MinOrder { get; set; }
    public decimal? DeliveryCost { get; set; }
    public decimal? SeparationCost { get; set; }
    public string PaymentTerms { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

/// <summary>Vínculo confirmado entre o que o fornecedor escreve e um produto do catálogo.</summary>
public sealed class SupplierItem
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    /// <summary>Nome e embalagem normalizados.</summary>
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    /// <summary>Quanto vem em uma unidade de compra (caixa de 20 kg = 20).</summary>
    public decimal? Content { get; set; }
    public string ContentUnit { get; set; } = string.Empty;
    /// <summary>Desconto só deste produto; nulo = o do fornecedor.</summary>
    public decimal? DiscountPct { get; set; }
    /// <summary>Nome como veio na tabela, sem mexer.</summary>
    public string OriginalName { get; set; } = string.Empty;
    public string Variety { get; set; } = string.Empty;
    public string Grade { get; set; } = string.Empty;
    /// <summary>Calibre: G, graúdo, tipo 12, cx 3.</summary>
    public string Size { get; set; } = string.Empty;
    /// <summary>Quantas unidades de venda saem de uma unidade de compra; nulo = não calculado.</summary>
    public decimal? Factor { get; set; }
    /// <summary>A pessoa informou o fator (ex.: 1 maço industrial = 8 maços); vale no lugar da conta automática.</summary>
    public bool FactorManual { get; set; }
    /// <summary>Quanto vem na caixa fechada; 0 = não compramos por caixa; nulo = ainda não informado.</summary>
    public decimal? BoxContent { get; set; }
    /// <summary>Desligado: o nome volta a pedir confirmação, sem perder o histórico.</summary>
    public bool Disabled { get; set; }
    /// <summary>Sobe quando muda o produto, a unidade ou a embalagem.</summary>
    public int Version { get; set; } = 1;
    public DateTime? LastSeenAtUtc { get; set; }
    public string ConfirmedBy { get; set; } = string.Empty;
    public DateTime ConfirmedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Uma tabela de preços recebida.</summary>
public sealed class PriceList
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public DateOnly TableDate { get; set; }
    public DateOnly? ValidUntil { get; set; }
    /// <summary>"full" (lista inteira) ou "partial" (só o que mudou).</summary>
    public string Scope { get; set; } = "partial";
    public string Source { get; set; } = "text";
    public string FileName { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;
    /// <summary>draft, approved, partial, cancelled.</summary>
    public string Status { get; set; } = "draft";
    public int Version { get; set; } = 1;
    public string Note { get; set; } = string.Empty;
    /// <summary>Como o conteúdo foi lido (texto, OCR, só revisão manual).</summary>
    public string ReadNote { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
}

/// <summary>Arquivo original, guardado no banco: fica privado e entra no backup.</summary>
public sealed class PriceListFile
{
    public int PriceListId { get; set; }
    public byte[] Content { get; set; } = [];
    public string ContentType { get; set; } = string.Empty;
}

public sealed class PriceListLine
{
    public int Id { get; set; }
    public int PriceListId { get; set; }
    public int Number { get; set; }
    public string RawText { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Variety { get; set; } = string.Empty;
    public string Grade { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal? Price { get; set; }
    public decimal? Content { get; set; }
    public string ContentUnit { get; set; } = string.Empty;
    public decimal? BoxPrice { get; set; }
    public decimal? BoxContent { get; set; }
    public decimal? DiscountPct { get; set; }
    public string ProductId { get; set; } = string.Empty;
    /// <summary>confirmed (já aprendido), similar (aprendido, lido com uma letra trocada), exact, manual, changed (nome conhecido com outra unidade ou embalagem), suggested, none.</summary>
    public string Match { get; set; } = "none";
    /// <summary>pending, approved, ignored, kept, review.</summary>
    public string Status { get; set; } = "pending";
    public decimal? AppliedCost { get; set; }
    public decimal? PreviousCost { get; set; }
    public decimal? PreviousBoxCost { get; set; }
    public string PreviousSupplier { get; set; } = string.Empty;
    public DateTime? AppliedAtUtc { get; set; }
    /// <summary>Fator informado pela pessoa: uma unidade da tabela vale quantas unidades de venda.</summary>
    public decimal? Factor { get; set; }
    /// <summary>Valor que a leitura da foto não garantiu: "price:3,50|53,50". Vazio = certo ou já conferido.</summary>
    public string Doubt { get; set; } = string.Empty;
    /// <summary>Certeza da leitura do nome (0 a 100); nulo quando não veio de foto.</summary>
    public int? Confidence { get; set; }
    /// <summary>Onde a linha está na imagem: página;ângulo;começo;fim.</summary>
    public string Box { get; set; } = string.Empty;
}

/// <summary>Custo que passou a valer (ou foi efetivamente pago). Só se acrescenta.</summary>
public sealed class ProductCostHistory
{
    public long Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public int SupplierId { get; set; }
    /// <summary>approved (tabela aprovada), manual (editado à mão), purchase (compra efetiva), revert.</summary>
    public string Kind { get; set; } = "manual";
    public decimal? ListPrice { get; set; }
    public decimal DiscountPct { get; set; }
    public decimal Cost { get; set; }
    public int PriceListId { get; set; }
    public DateOnly Date { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string By { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

/// <summary>Intenção de compra. Não compra nada e não mexe no estoque.</summary>
public sealed class PlannedPurchase
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public decimal Demand { get; set; }
    public int Boxes { get; set; }
    public decimal BoxContent { get; set; }
    public decimal LooseQty { get; set; }
    public decimal Estimated { get; set; }
    /// <summary>planned, bought, cancelled.</summary>
    public string Status { get; set; } = "planned";
    public decimal? PaidTotal { get; set; }
    public decimal? BoughtQty { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? DoneAtUtc { get; set; }
}

/// <summary>Política comercial: como a venda sugerida e o piso são calculados. Uma linha só.</summary>
public sealed class CommercialPolicy
{
    public int Id { get; set; } = 1;
    /// <summary>Acréscimo sobre o preço de TABELA do fornecedor (não sobre o custo).</summary>
    public decimal SurchargeOnListPct { get; set; } = 35m;
    /// <summary>Piso: a venda não deve ficar abaixo de custo + este percentual.</summary>
    public decimal FloorMarkupPct { get; set; } = Product.MinMarkupPct;
    /// <summary>Taxa de pagamento sobre a venda; nulo = não informada.</summary>
    public decimal? PaymentFeePct { get; set; }
    public decimal? OtherCostPerUnit { get; set; }
    // Nulo = não informado. PaymentFeePct acima vale para Pix e cartão quando o específico está vazio.
    public decimal? PixFeePct { get; set; }
    public decimal? CardFeePct { get; set; }
    public decimal? CashFeePct { get; set; }
    /// <summary>Acréscimo de taxa por parcela além da primeira.</summary>
    public decimal? InstallmentFeePct { get; set; }
    public decimal? TaxPct { get; set; }
    public decimal? PackagingPerOrder { get; set; }
    public decimal? LogisticsPerOrder { get; set; }
    /// <summary>Margem de contribuição mínima desejada, sobre a venda (diferente do piso, que é sobre o custo).</summary>
    public decimal? MinContributionMarginPct { get; set; }
    public decimal? MaxDiscountPct { get; set; }
    /// <summary>Aumento de custo acima disso precisa ser escolhido à mão na tabela do fornecedor.</summary>
    public decimal? CostIncreaseLimitPct { get; set; }
    public int? OperatingDaysPerMonth { get; set; }
    /// <summary>Faixas de saúde da margem "excelente,saudável,atenção,limite" (em %); nulo = faixas de demonstração.</summary>
    public string? HealthBands { get; set; }
    /// <summary>Por quantos dias um preço de concorrente sem validade declarada ainda vale.</summary>
    public int? MarketValidityDays { get; set; }
    /// <summary>exact, x.99, x.90, x.49, x.50.</summary>
    public string? PriceRounding { get; set; }
    /// <summary>Ligado, a margem de contribuição mínima passa a travar desconto na loja. Desligado = só simulação.</summary>
    public bool EnforceContributionFloor { get; set; }
    /// <summary>Faixas de posição no mercado "muito abaixo,competitivo,acima,muito acima" em % da mediana; nulo = demonstração.</summary>
    public string? MarketBands { get; set; }
    /// <summary>Quantas lojas são precisas para dar uma posição; nulo = 2.</summary>
    public int? MarketMinStores { get; set; }
    /// <summary>Cortes da curva ABC em % acumulado, "80,95"; nulo = demonstração.</summary>
    public string? AbcCuts { get; set; }
    /// <summary>Quantos pedidos são precisos para falar de sacola e de classificação; nulo = 100.</summary>
    public int? AnalyticsMinOrders { get; set; }
    public int Version { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
