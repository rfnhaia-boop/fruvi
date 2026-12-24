using System.Text.Json;
using Fruvi.Algorithms.Pricing;
using Fruvi.Api.Pricing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Research;

/// <summary>Quais produtos entram: tudo, categorias, situações e escolhidos à mão somam-se.</summary>
public sealed record ResearchCriteria(bool All = false, List<string>? ProductIds = null, List<string>? Categories = null, List<string>? Tags = null);

public sealed record ResearchSetup(string? Title, string? Model, ResearchCriteria? Criteria, string? Region, string? City, string? Establishments,
    int? WantedSources, int? MinIndependent, int? MaxAgeDays, int? DueDays, string? Priority, string? Responsible, int? BatchSize);

public sealed record ResearchProduct(string Id, string Name, string Category, string Unit, string? Image, string ImgKey, decimal Price, string[] Tags, DateOnly? LastSeen);

public static class ResearchSelection
{
    /// <summary>Situações que revelam custo só aparecem para quem pode ver custo.</summary>
    public static readonly string[] CostTags = ["cost_up", "low_margin"];
    public static readonly string[] Tags = [.. CostTags, "no_reference", "expired", "best_seller", "strategic"];

    public static readonly (string Key, string Label, string Text)[] Models =
    [
        ("quick", "Pesquisa rápida", "Até 15 produtos estratégicos."),
        ("category", "Por categoria", "Os produtos das categorias escolhidas."),
        ("opportunity", "Oportunidade", "O que subiu de custo ou perdeu margem."),
        ("full", "Completa", "Catálogo ativo, dividido em lotes."),
        ("custom", "Personalizada", "Você escolhe um a um.")
    ];

    public static async Task<List<ResearchProduct>> ProductsAsync(FruviDbContext db, ResearchSettings settings, bool canCosts, CancellationToken ct)
    {
        var context = await PricingContext.LoadAsync(db, ct);
        var strategic = Split(settings.StrategicProducts, ',').ToHashSet();
        var best = context.Sold30.Where(s => s.Value > 0).OrderByDescending(s => s.Value).ThenBy(s => s.Key).Take(15).Select(s => s.Key).ToHashSet();
        return context.Products.Where(p => p.Active).Select(p =>
        {
            var row = context.Analyze(p);
            var tags = new List<string>();
            if (canCosts && row.Flags.Contains("cost_up")) tags.Add("cost_up");
            if (canCosts && (row.Flags.Contains("low_margin") || row.Flags.Contains("loss"))) tags.Add("low_margin");
            if (row.Market.Count == 0) tags.Add(row.Market.Items.Any(i => i.Why == "vencida") ? "expired" : "no_reference");
            if (best.Contains(p.Id)) tags.Add("best_seller");
            if (strategic.Contains(p.Id)) tags.Add("strategic");
            return new ResearchProduct(p.Id, p.Name, p.Category, p.Unit, p.CustomImageUrl, p.ImgKey, p.Price, [.. tags],
                row.Market.Items.Count > 0 ? row.Market.Items.Max(i => i.CollectedOn) : null);
        }).ToList();
    }

    public static List<ResearchProduct> Pick(List<ResearchProduct> all, ResearchCriteria c)
    {
        var ids = (c.ProductIds ?? []).ToHashSet();
        var categories = (c.Categories ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tags = (c.Tags ?? []).ToHashSet();
        return all.Where(p => c.All || ids.Contains(p.Id) || categories.Contains(p.Category) || p.Tags.Any(tags.Contains)).ToList();
    }

    public static string[] Split(string text, char by) => text.Split(by, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static async Task<Dictionary<string, ProductProfile>> ProfilesAsync(FruviDbContext db, CancellationToken ct) =>
        await db.Set<ProductProfile>().AsNoTracking().ToDictionaryAsync(p => p.ProductId, ct);

    public static ResearchItem Item(string requestId, int n, Product p, ProductProfile? profile) => new()
    {
        RequestId = requestId, ItemId = "it_" + n, ProductId = p.Id, Name = p.Name, SaleUnit = p.Unit, Variety = profile?.Variety ?? "",
        Classification = ResearchQuality.Plain(p.Name + " " + profile?.Classification).Contains("organic") ? "organic" : "conventional",
        WeightGrams = profile?.WeightGrams, Presentation = profile?.Presentation ?? ""
    };
}
