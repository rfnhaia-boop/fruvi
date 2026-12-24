namespace Fruvi.Algorithms.Catalog;

/// <summary>Completude e situação do cadastro. É um aviso para a equipe: não impede venda nenhuma.</summary>
public static class CatalogQuality
{
    public sealed record Input(string Name, string Category, string Unit, decimal Price, decimal Cost, string Description,
        string Presentation, bool HasImage, bool ImageApproved, bool HasSupplier, bool Draft);

    public sealed record Missing(string Key, string Label, bool Required);
    public sealed record Result(int Percent, IReadOnlyList<Missing> Pending, int MissingRequired);

    public static Result Evaluate(Input i)
    {
        var pending = new List<Missing>();
        void Check(bool ok, string key, string label, bool required) { if (!ok) pending.Add(new(key, label, required)); }
        Check(i.Name.Trim().Length > 1, "name", "nome", true);
        Check(i.Category.Trim().Length > 0, "category", "categoria", true);
        Check(i.Unit.Trim().Length > 0, "unit", "unidade de venda", true);
        Check(i.Price > 0, "price", "preço", true);
        Check(!i.Draft, "availability", "disponibilidade (ainda é rascunho)", true);
        Check(i.HasImage && i.ImageApproved, "image", i.HasImage ? "imagem aprovada" : "imagem", !i.HasImage);
        Check(i.Description.Trim().Length >= 10, "description", "descrição", false);
        var loose = i.Unit.Trim() is "1 kg" or "1 un" or "";
        Check(!loose || i.Presentation.Trim().Length > 0, "presentation", "apresentação", false);
        Check(i.Cost > 0, "cost", "custo", false);
        Check(i.HasSupplier, "supplier", "fornecedor", false);
        return new((10 - pending.Count) * 10, pending, pending.Count(p => p.Required));
    }

    public static readonly string[] States = ["draft", "waiting_image", "review", "ready", "paused", "archived"];
    public static readonly string[] BeforePublication = ["draft", "waiting_image", "review", "ready"];

    /// <summary>À venda manda mais que o que estiver anotado na ficha.</summary>
    public static (string Key, string Label) State(bool active, bool soldOut, string? saved)
    {
        if (active) return soldOut ? ("unavailable", "Temporariamente indisponível") : ("active", "Ativo");
        return saved switch
        {
            "draft" => ("draft", "Rascunho"), "waiting_image" => ("waiting_image", "Aguardando imagem"),
            "review" => ("review", "Aguardando conferência"), "ready" => ("ready", "Pronto para publicação"),
            "archived" => ("archived", "Arquivado"), _ => ("paused", "Pausado")
        };
    }
}
