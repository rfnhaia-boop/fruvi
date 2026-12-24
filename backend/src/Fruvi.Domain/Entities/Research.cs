namespace Fruvi.Domain.Entities;

/// <summary>
/// Pedido de pesquisa de preço de concorrente. Quem pesquisa é uma pessoa com a ferramenta dela:
/// daqui sai um arquivo e para cá volta outro. Nada disso muda preço de venda.
/// </summary>
public sealed class ResearchRequest
{
    /// <summary>"rq_" + código. Vai no arquivo e volta no resultado.</summary>
    public string Id { get; set; } = string.Empty;
    public string Kind { get; set; } = "competitor_price";
    public string Title { get; set; } = string.Empty;
    /// <summary>quick, category, opportunity, full ou custom.</summary>
    public string Model { get; set; } = "custom";
    /// <summary>ready, exported, received, processing, review, partial, done, rejected, expired, cancelled, failed.</summary>
    public string Status { get; set; } = "ready";
    public string Region { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    /// <summary>Lojas desejadas, separadas por ";". Vazio = a ferramenta procura as da região.</summary>
    public string Establishments { get; set; } = string.Empty;
    public int WantedSources { get; set; } = 3;
    public int MinIndependent { get; set; } = 2;
    /// <summary>Por quantos dias o preço aceito serve de referência.</summary>
    public int MaxAgeDays { get; set; } = 3;
    /// <summary>low, normal ou high.</summary>
    public string Priority { get; set; } = "normal";
    public string Responsible { get; set; } = string.Empty;
    /// <summary>Pedidos do mesmo catálogo dividido em lotes têm o mesmo grupo.</summary>
    public string GroupId { get; set; } = string.Empty;
    public int BatchNo { get; set; } = 1;
    public int BatchOf { get; set; } = 1;
    /// <summary>Pedido que deu origem a este, quando é uma nova tentativa.</summary>
    public string ParentId { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Prazo. Depois dele o arquivo de resultado não é mais aceito.</summary>
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? ExportedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public int Version { get; set; } = 1;
}

/// <summary>Produto pedido. Guarda como ele era na hora do pedido, só com o que pode sair da Fruvi.</summary>
public sealed class ResearchItem
{
    public int Id { get; set; }
    public string RequestId { get; set; } = string.Empty;
    /// <summary>"it_1", "it_2"... O arquivo só fala deste código, nunca do produto interno.</summary>
    public string ItemId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Variety { get; set; } = string.Empty;
    public string Classification { get; set; } = "conventional";
    public string SaleUnit { get; set; } = string.Empty;
    public int? WeightGrams { get; set; }
    public string Presentation { get; set; } = string.Empty;
    /// <summary>pending (sem resposta), found, not_found, blocked ou ambiguous.</summary>
    public string Status { get; set; } = "pending";
    public string Reason { get; set; } = string.Empty;
}

/// <summary>Arquivo de resultado recebido, como chegou. É conferido em segundo plano.</summary>
public sealed class ResearchImport
{
    public int Id { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public string ResultId { get; set; } = string.Empty;
    /// <summary>Hash do conteúdo (não da formatação): o mesmo resultado não entra duas vezes.</summary>
    public string Sha256 { get; set; } = string.Empty;
    /// <summary>Ferramenta que o arquivo diz ter usado. É declaração, não prova.</summary>
    public string DeclaredOrigin { get; set; } = string.Empty;
    public DateTime CompletedAtUtc { get; set; }
    public string SentBy { get; set; } = string.Empty;
    public string SentById { get; set; } = string.Empty;
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public string Payload { get; set; } = string.Empty;
    /// <summary>received, processing, done ou failed.</summary>
    public string Status { get; set; } = "received";
    public int Attempts { get; set; }
    /// <summary>Quem está conferindo segura o arquivo até aqui; depois disso outra instância pode pegar.</summary>
    public DateTime? LeaseUntilUtc { get; set; }
    /// <summary>O que foi recusado e por quê, para a pessoa ver.</summary>
    public string NotesJson { get; set; } = "[]";
    public string Error { get; set; } = string.Empty;
    public DateTime? ProcessedAtUtc { get; set; }
}

/// <summary>Um preço encontrado. O que chegou fica em OriginalJson e nunca muda; correção fica à parte, com autor.</summary>
public sealed class ResearchFinding
{
    public int Id { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public int ImportId { get; set; }
    public string ItemId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public string OriginalJson { get; set; } = "{}";

    public string Establishment { get; set; } = string.Empty;
    public string Region { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Variety { get; set; } = string.Empty;
    public string Classification { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal? Quantity { get; set; }
    public string Packaging { get; set; } = string.Empty;
    public bool Wholesale { get; set; }
    /// <summary>Nulo = não informado. Falta de preço nunca vira zero.</summary>
    public decimal? NormalPrice { get; set; }
    public decimal? PromoPrice { get; set; }
    /// <summary>none, club, min_purchase, payment ou other.</summary>
    public string ConditionType { get; set; } = "none";
    public string PromoCondition { get; set; } = string.Empty;
    public DateOnly? CollectedOn { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    /// <summary>store_site, public_catalog, flyer, store_app ou secondary.</summary>
    public string SourceType { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public string DeclaredConfidence { get; set; } = string.Empty;

    /// <summary>Preço na unidade em que a Fruvi vende, quando dá para converter.</summary>
    public decimal? PricePerUnit { get; set; }
    public int Quality { get; set; }
    /// <summary>high, medium ou low, calculada aqui.</summary>
    public string Grade { get; set; } = "low";
    public string QualityJson { get; set; } = "[]";
    /// <summary>Motivos para conferir um a um, separados por ",".</summary>
    public string Flags { get; set; } = string.Empty;

    /// <summary>pending, accepted, rejected ou invalid (não passou na conferência).</summary>
    public string Status { get; set; } = "pending";
    public string Problem { get; set; } = string.Empty;
    public string DecidedBy { get; set; } = string.Empty;
    public DateTime? DecidedAtUtc { get; set; }
    public string DecisionNote { get; set; } = string.Empty;
    /// <summary>Lista que só cresce: campo, de, para, quem e quando.</summary>
    public string CorrectionsJson { get; set; } = "[]";
    public int? MarketReferenceId { get; set; }
    /// <summary>Falso quando já existia uma referência igual e o achado só foi ligado a ela.</summary>
    public bool CreatedReference { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Modelo de pesquisa salvo. Guardar um modelo não pesquisa nada.</summary>
public sealed class ResearchTemplate
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = "custom";
    public string SetupJson { get; set; } = "{}";
    public bool Active { get; set; } = true;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Uma linha só: pausa e valores padrão da central. Não mexe na política comercial.</summary>
public sealed class ResearchSettings
{
    public int Id { get; set; } = 1;
    public bool Paused { get; set; }
    public string PauseReason { get; set; } = string.Empty;
    public string Region { get; set; } = "Jundiaí/SP";
    public string City { get; set; } = "Jundiaí";
    public string Establishments { get; set; } = string.Empty;
    public int WantedSources { get; set; } = 3;
    public int MinIndependent { get; set; } = 2;
    public int MaxAgeDays { get; set; } = 3;
    public int DueDays { get; set; } = 7;
    public int QuickLimit { get; set; } = 15;
    public int BatchSize { get; set; } = 25;
    /// <summary>Abaixo desta parte da mediana vai para conferência (0,5 = metade).</summary>
    public decimal LowRatio { get; set; } = 0.5m;
    public decimal HighRatio { get; set; } = 2m;
    public int MaxFileKb { get; set; } = 2048;
    /// <summary>Produtos estratégicos, separados por ",".</summary>
    public string StrategicProducts { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
