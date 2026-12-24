using Fruvi.Algorithms.Pricing;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Pricing;

/// <summary>
/// Perguntas prontas sobre preço, com resposta estruturada e repetível (base para o agente Coelho).
/// Nada de texto gerado: são os mesmos números da central.
/// </summary>
public static class PricingAnswers
{
    public sealed record Answer(string Id, string Question, string Status, string Criteria, IReadOnlyList<object> Items, IReadOnlyList<string> Missing);

    public static async Task<IReadOnlyList<Answer>> AllAsync(FruviDbContext db, string? productId, decimal marginPct, decimal discountPct, CancellationToken ct)
    {
        var context = await PricingContext.LoadAsync(db, ct);
        var rows = context.Products.Where(p => p.Active && (productId is null || p.Id == productId)).Select(context.Analyze).ToList();
        var pending = await db.PriceRecommendations.AsNoTracking().Where(r => r.Status == "pending").OrderBy(r => r.ProductName).ToListAsync(ct);
        var names = context.Products.ToDictionary(p => p.Id, p => p);
        var costMissing = rows.Count(r => r.Cost is null);
        var noMarket = rows.Count(r => r.Market.Count == 0);
        var variable = context.Variable.Missing;

        Answer A(string id, string question, string criteria, IEnumerable<object> items, IReadOnlyList<string>? missing = null)
        {
            var list = items.ToList();
            missing ??= [];
            return new Answer(id, question, missing.Count == 0 ? "ok" : list.Count > 0 ? "partial" : "unknown", criteria, list, missing);
        }

        var marketGap = noMarket > 0 ? new[] { $"{noMarket} produto(s) sem referência de mercado comparável" } : [];
        var costGap = costMissing > 0 ? new[] { $"{costMissing} produto(s) sem custo" } : [];

        return
        [
            A("caros", "Estamos caros?", "Mais de 5% acima da mediana dos concorrentes comparáveis.",
                rows.Where(r => r.Market.Position == "above").OrderByDescending(r => r.Market.DifferencePct)
                    .Select(r => new { r.Id, r.Name, r.Price, r.Market.Median, r.Market.DifferencePct, r.Market.Count }), marketGap),
            A("baratos", "Estamos baratos?", "Mais de 5% abaixo da mediana dos concorrentes comparáveis.",
                rows.Where(r => r.Market.Position == "below").OrderBy(r => r.Market.DifferencePct)
                    .Select(r => new { r.Id, r.Name, r.Price, r.Market.Median, r.Market.DifferencePct, r.Market.Count }), marketGap),
            A("subir", "Qual produto permite aumentar o preço?", "Sugestão do motor é subir. Não é previsão de que continue vendendo igual.",
                rows.Where(r => r.Advice.Action == "raise").Select(r => new { r.Id, r.Name, r.Price, proposed = r.Advice.ProposedPrice, r.Advice.Reason }), costGap),
            A("revisar", "Qual precisa de revisão?", "Prejuízo, margem baixa, ou o motor pede revisão de fornecedor/apresentação.",
                rows.Where(r => r.Flags.Contains("loss") || r.Flags.Contains("low_margin") || r.Advice.Action is "review_supplier" or "review_presentation" or "hold_no_info")
                    .Select(r => new { r.Id, r.Name, r.Price, health = r.Health.Label, r.Advice.Action, r.Advice.Reason }), costGap),
            A("desconto", "Quanto posso descontar?", "Do preço atual até o mínimo protegido.",
                rows.Where(r => r.Minimum.Price is not null).Select(r => new
                {
                    r.Id, r.Name, r.Price, minimum = r.Minimum.Price,
                    maxDiscountPct = r.Price > 0 ? Math.Max(0m, PricingGuard.Cents((r.Price - r.Minimum.Price!.Value) * 100m / r.Price)) : 0m,
                    r.Minimum.Complete
                }), [.. costGap, .. variable]),
            A("margem", $"Qual preço mantém {marginPct:0.#}% de contribuição?", "Menor preço que deixa essa margem, respeitando o piso sobre o custo.",
                rows.Where(r => r.Cost is not null).Select(r =>
                {
                    var m = PricingGuard.Minimum(r.Cost, context.Variable, context.Policy.FloorMarkupPct, marginPct);
                    return new { r.Id, r.Name, current = r.Price, price = m.Complete ? m.Price : null, m.Feasible, m.Note };
                }), [.. costGap, .. variable]),
            A("abaixo_minimo", "Qual está abaixo do mínimo?", "Preço publicado menor que o mínimo protegido.",
                rows.Where(r => r.Minimum.Price is { } m && r.Price < m).Select(r => new { r.Id, r.Name, r.Price, minimum = r.Minimum.Price }), costGap),
            A("fornecedor", "Qual fornecedor está prejudicando a margem?", "Produtos em prejuízo, margem baixa ou com custo que subiu, por fornecedor.",
                rows.Where(r => r.Flags.Contains("loss") || r.Flags.Contains("low_margin") || r.Flags.Contains("cost_up"))
                    .GroupBy(r => r.Supplier.Length == 0 ? "sem fornecedor" : r.Supplier).OrderByDescending(g => g.Count())
                    .Select(g => new { supplier = g.Key, products = g.Count(), costUp = g.Count(r => r.Flags.Contains("cost_up")), names = g.Select(r => r.Name).Take(8) }), costGap),
            A("custo_desatualizado", "Quais produtos estão com custo desatualizado?", "Sem custo, ou custo sem atualização há mais de 14 dias.",
                rows.Where(r => r.Cost is null || r.CostDate is null || r.CostDate.Value.AddDays(14) < context.Today)
                    .Select(r => new { r.Id, r.Name, r.Cost, r.CostDate })),
            A("aprovacoes", "Quais preços precisam de aprovação?", "Sugestões esperando decisão na Caixa de aprovação.",
                pending.Where(r => productId is null || r.ProductId == productId)
                    .Select(r => new { r.Id, productId = r.ProductId, name = r.ProductName, r.CurrentPrice, r.ProposedPrice, r.Reason })),
            A("vendas_extras", $"Um desconto de {discountPct:0.#}% exige quanto a mais de vendas?", "Para manter a mesma contribuição total. Não é previsão de demanda.",
                rows.Where(r => r.Current.Contribution is not null).Select(r =>
                {
                    var after = PricingGuard.Scenario(PricingGuard.Cents(names[r.Id].Price * (1m - discountPct / 100m)), r.Cost, context.Variable);
                    return new { r.Id, r.Name, before = r.Current.Contribution, after = after.Contribution, extraQuantityPct = PricingGuard.ExtraQuantityPct(r.Current.Contribution, after.Contribution) };
                }), [.. costGap, .. variable])
        ];
    }
}
