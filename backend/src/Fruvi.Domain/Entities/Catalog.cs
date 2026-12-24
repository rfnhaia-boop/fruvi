namespace Fruvi.Domain.Entities;

/// <summary>
/// Ficha de catálogo de um produto. Fica ao lado do produto (que continua sendo o que se vende, com preço,
/// custo, estoque e foto próprios). Apresentações do mesmo item se agrupam por BaseKey.
/// </summary>
public sealed class ProductProfile
{
    public string ProductId { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    /// <summary>Como o fornecedor escreve.</summary>
    public string SupplierName { get; set; } = string.Empty;
    /// <summary>Apelidos confirmados pela equipe, separados por ";".</summary>
    public string Aliases { get; set; } = string.Empty;
    public string Subcategory { get; set; } = string.Empty;
    public string Variety { get; set; } = string.Empty;
    public string Classification { get; set; } = string.Empty;
    public string Caliber { get; set; } = string.Empty;
    public string Origin { get; set; } = string.Empty;
    public string ShortDescription { get; set; } = string.Empty;
    public string PurchaseUnit { get; set; } = string.Empty;
    public string StockUnit { get; set; } = string.Empty;
    public int? WeightGrams { get; set; }
    /// <summary>A granel, bandeja, saco, caixa, maço...</summary>
    public string Presentation { get; set; } = string.Empty;
    public decimal? PackQuantity { get; set; }
    public string BaseKey { get; set; } = string.Empty;
    public int? MainSupplierId { get; set; }
    public string AltSupplierIds { get; set; } = string.Empty;
    /// <summary>Chaves das imagens secundárias, separadas por ";".</summary>
    public string SecondaryImages { get; set; } = string.Empty;
    /// <summary>"", draft, waiting_image, review, ready, paused, archived. Produto à venda é sempre "ativo".</summary>
    public string State { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>Conferência de uma imagem (do app ou enviada). Sem linha = nunca conferida.</summary>
public sealed class CatalogImage
{
    public string Key { get; set; } = string.Empty;
    /// <summary>"app" (vem com o sistema) ou "upload".</summary>
    public string Origin { get; set; } = "upload";
    /// <summary>pending, approved, rejected.</summary>
    public string Status { get; set; } = "pending";
    public string RejectReason { get; set; } = string.Empty;
    /// <summary>Nulo = não informado.</summary>
    public bool? AiGenerated { get; set; }
    public string Label { get; set; } = string.Empty;
    /// <summary>Hash do arquivo original, para não processar duas vezes a mesma foto.</summary>
    public string Sha256 { get; set; } = string.Empty;
    public string Dhash { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
    public int Version { get; set; } = 1;
}

/// <summary>Troca de foto de um produto. Só se acrescenta: é o que permite voltar à anterior.</summary>
public sealed class ProductImageChange
{
    public long Id { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string OldKey { get; set; } = string.Empty;
    public string OldUrl { get; set; } = string.Empty;
    public string NewKey { get; set; } = string.Empty;
    public string NewUrl { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string By { get; set; } = string.Empty;
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CatalogCategory
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ImageKey { get; set; } = string.Empty;
    public string Icon { get; set; } = string.Empty;
    public int Order { get; set; }
    public bool Visible { get; set; } = true;
    public bool Featured { get; set; }
    public string ParentKey { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
