using Fruvi.Algorithms.Intelligence;
using Fruvi.Algorithms.Pricing;
using Fruvi.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Intelligence;

/// <summary>
/// Vinte perguntas prontas, para gente e para um futuro assistente. Conta fechada, sem texto gerado e sem IA:
/// a mesma pergunta com os mesmos dados dá sempre a mesma resposta, com fonte, data, critério e o que falta.
/// </summary>
public static class IntelligenceAnswers
{
    public sealed record Coverage(int Covered, int Total, decimal Pct);
    /// <param name="Status">ok, partial, unknown ou denied.</param>
    public sealed record Answer(string Id, string Question, string Status, string Source, DateTime AsOfUtc, string Period, string Criteria, Coverage? Coverage, string Confidence,
        IReadOnlyList<object> Items, IReadOnlyList<string> Missing, IReadOnlyList<string> Permissions);

    public sealed record Options(string? ProductId, decimal DiscountPct);
    private sealed record Found(IEnumerable<object> Items, string Criteria, int Covered, int Total, string Confidence, IEnumerable<string> Missing);
    private sealed record Query(string Id, string Question, string Source, string[] Needs, Func<IntelligenceData, Options, Task<Found>> Run);

    private static readonly string[] Money = [Permissions.FinanceView], Suppliers = [Permissions.SuppliersView], None = [];
    private const string Catalog = "catálogo, política comercial e pesquisa de mercado", Sales = "pedidos válidos e custo do dia", Bought = "custos aprovados, tabelas e cotações";

    private static decimal? Total(IEnumerable<decimal?> v) => v.Any(x => x is not null) ? v.Sum(x => x ?? 0m) : null;
    private static string Weakest(IEnumerable<string> all) => all.Select(c => Array.IndexOf(["none", "low", "medium", "high"], c)).DefaultIfEmpty(0).Min() switch { 3 => "high", 2 => "medium", 1 => "low", _ => "none" };

    private static Found FromMarket(IntelligenceData d, string[] keys, string criteria, bool descending)
    {
        var rows = d.Market().Where(r => keys.Contains(r.Reading.Key)).ToList();
        rows = (descending ? rows.OrderByDescending(r => r.Reading.DifferencePct) : rows.OrderBy(r => r.Reading.DifferencePct)).ToList();
        return new(rows.Select(r => (object)new { r.Id, r.Name, r.Price, r.Market.Median, r.Reading.DifferencePct, stores = r.Market.Count, r.Reading.Label, confidence = r.Reading.DataConfidence }),
            criteria, d.Readings.Values.Count(r => r.Key is not ("insufficient" or "expired")), d.Rows.Count, Weakest(rows.Select(r => r.Reading.DataConfidence)), Gap(d));
    }
    private static IEnumerable<string> Gap(IntelligenceData d) =>
        d.Readings.Values.Count(r => r.Key is "insufficient" or "expired") is > 0 and var n ? [$"{n} produto(s) sem mercado comparável"] : [];
    private static IEnumerable<string> CostGap(IntelligenceData d) =>
        [.. d.Rows.Count(r => r.Cost is null) is > 0 and var n ? new[] { $"{n} produto(s) sem custo" } : [], .. d.Pricing.Variable.Missing];
    private static async Task<IEnumerable<string>> FewAsync(IntelligenceData d) =>
        (await d.SalesAsync()).Orders is var n && n < d.MinOrders ? [$"{d.MinOrders} pedidos no período (há {n})"] : [];

    private static async Task<Found> ByClass(IntelligenceData d, string criterion, string criteria)
    {
        var abc = (await d.AbcAsync(criterion))[0];
        var few = (await FewAsync(d)).ToList();
        var by = (await d.PortfolioAsync()).ToDictionary(p => p.ProductId);
        return new(abc.Rows.Where(r => r.Class == "A").Select(r => (object)new { id = r.ProductId, r.Name, r.Value, r.SharePct, r.CumulativePct, by[r.ProductId].Orders, by[r.ProductId].Contribution }),
            criteria, abc.Rows.Count(r => r.Class is "A" or "B" or "C"), abc.Rows.Count, few.Count > 0 ? "low" : "high", [.. few, .. abc.Rows.Count(r => r.Class == "unknown") is > 0 and var u ? new[] { $"{u} produto(s) vendidos sem custo" } : []]);
    }

    private static async Task<(int Id, DateOnly Date, List<(string Product, decimal? Before, decimal After)> Lines)?> LastTableAsync(IntelligenceData d)
    {
        var list = await d.Db.PriceLists.AsNoTracking().Where(l => l.Status == "approved" || l.Status == "partial").OrderByDescending(l => l.TableDate).ThenByDescending(l => l.Id).FirstOrDefaultAsync();
        if (list is null) return null;
        var lines = await d.Db.PriceListLines.AsNoTracking().Where(l => l.PriceListId == list.Id && l.Status == "approved" && l.AppliedCost != null && l.ProductId != "")
            .Select(l => new { l.ProductId, l.PreviousCost, l.AppliedCost }).ToListAsync();
        return (list.Id, list.TableDate, lines.Select(l => (l.ProductId, l.PreviousCost, l.AppliedCost!.Value)).ToList());
    }

    private static readonly Query[] All =
    [
        new("comprando_bem", "Estamos comprando bem?", Bought, Suppliers, async (d, _) =>
        {
            var rows = await d.BuyingAsync();
            var known = rows.Where(r => r.Reading.Key != "unknown").ToList();
            return new(rows.GroupBy(r => r.Reading.Key).OrderByDescending(g => g.Count()).Select(g => (object)new { situation = g.First().Reading.Label, products = g.Count(),
                    savingInPeriod = Total(g.Select(r => r.Reading.SavingInPeriod)), names = g.OrderByDescending(r => r.Reading.SavingInPeriod).Take(8).Select(r => r.Name) }),
                "Compara o custo com o teto que a venda aguenta, com outras cotações, com a média histórica e com o atacado. Preço de supermercado não entra.",
                known.Count, rows.Count, Weakest(known.Select(r => r.Reading.Confidence)), rows.SelectMany(r => r.Reading.Missing).GroupBy(m => m).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key} ({g.Count()} produtos)"));
        }),
        new("mais_caros", "O que está mais caro que o mercado?", Catalog, None, (d, _) => Task.FromResult(FromMarket(d, ["above", "very_above"], $"Mais de {d.Bands[2]:0.#}% acima do preço do meio, com {d.MinStores} lojas ou mais.", true))),
        new("baratos_demais", "O que está barato demais?", Catalog, None, (d, _) => Task.FromResult(FromMarket(d, ["very_below"], $"Mais de {-d.Bands[0]:0.#}% abaixo do preço do meio, com {d.MinStores} lojas ou mais.", false))),
        new("quanto_aumentar", "Quanto dá para aumentar?", Catalog, None, async (d, _) =>
        {
            var up = (await d.RadarAsync()).Where(o => o.Kind == "very_below").ToList();
            return new(up.Select(o => (object)new { id = o.ProductId, name = o.Product, price = o.Current, upTo = o.Simulated, o.MonthlyImpact, o.Confidence }),
                $"Até {-d.Bands[1]:0.#}% abaixo do preço do meio. O ganho supõe vender a mesma quantidade.", d.Readings.Values.Count(r => r.Key is not ("insufficient" or "expired")), d.Rows.Count, Weakest(up.Select(o => o.Confidence)), Gap(d));
        }),
        new("promocao", "O que pode entrar em promoção?", Catalog, Money, async (d, _) =>
        {
            var can = d.Rows.Where(r => r.MaxDiscountPct is >= 10m && r.Minimum.Price is not null).OrderByDescending(r => r.MaxDiscountPct).ToList();
            var by = (await d.PortfolioAsync()).ToDictionary(p => p.ProductId);
            return new(can.Select(r => (object)new { r.Id, r.Name, r.Price, minimum = r.Minimum.Price, r.MaxDiscountPct, by[r.Id].Orders, market = d.Readings[r.Id].Label }),
                "Aguenta 10% ou mais de desconto sem furar o preço mínimo.", d.Rows.Count(r => r.Minimum.Price is not null), d.Rows.Count, d.Pricing.Variable.Missing.Count == 0 ? "high" : "low", CostGap(d));
        }),
        new("quanto_descontar", "Quanto posso descontar?", Catalog, None, (d, o) => Task.FromResult(new Found(
            d.Rows.Where(r => (o.ProductId is null || r.Id == o.ProductId) && r.MaxDiscountPct is not null).Select(r => (object)new
            {
                r.Id, r.Name, r.Price, minimum = r.Minimum.Price, r.MaxDiscountPct,
                steps = new[] { 5m, 10m, 15m, 20m }.Where(p => p <= r.MaxDiscountPct).Select(p =>
                {
                    var price = PricingGuard.Cents(r.Price * (1m - p / 100m));
                    var even = PriceResponse.Equilibrium(d.Pricing.Sold30.GetValueOrDefault(r.Id), r.Current.Contribution, PricingGuard.Scenario(price, r.Cost, d.Pricing.Variable).Contribution);
                    return new { discountPct = p, price, sellMorePct = even.ChangePct };
                })
            }), "Do preço de hoje até o mínimo protegido.", d.Rows.Count(r => r.MaxDiscountPct is not null), d.Rows.Count, d.Pricing.Variable.Missing.Count == 0 ? "high" : "low", CostGap(d)))),
        new("fornecedor_aumentou", "Qual fornecedor mais aumentou?", Bought, Suppliers, async (d, _) =>
        {
            var all = await d.SupplierChangesAsync();
            return new(all.Select(s => (object)new { supplier = s.Name, averagePct = s.AveragePct, s.Products, worst = s.Worst.Select(w => new { name = w.Product, pct = w.Pct }) }),
                "Média da mudança de custo dos produtos de cada fornecedor em 30 dias.", all.Sum(s => s.Products), d.Rows.Count, all.Count > 0 ? "high" : "none", all.Count == 0 ? ["histórico de custo"] : []);
        }),
        new("economia_renegociando", "Quanto economizo renegociando?", Bought, Suppliers, async (d, _) =>
        {
            var rows = (await d.BuyingAsync()).Where(r => r.Reading.SavingPerUnit is > 0m).OrderByDescending(r => r.Reading.SavingInPeriod ?? 0m).ToList();
            return new(rows.Select(r => (object)new { r.Id, r.Name, r.Supplier, paying = r.Cost, target = r.Cost - r.Reading.SavingPerUnit, r.Reading.SavingPerUnit, r.Reading.SavingInPeriod,
                    r.Reading.MarginNowPct, r.Reading.MarginAfterPct, r.Reading.Confidence }), "Custo de hoje menos o menor alvo conhecido: outra cotação ou o teto que o preço aguenta. Vezes o vendido em 30 dias.",
                rows.Count, d.Rows.Count, Weakest(rows.Select(r => r.Reading.Confidence)), CostGap(d));
        }),
        new("sustentam", "Quais produtos sustentam a operação?", Sales, Money, (d, _) => ByClass(d, "contribution", $"Juntos somam os primeiros {d.Cuts.A:0.#}% da contribuição.")),
        new("atraem", "Quais atraem clientes?", Sales, Money, (d, _) => ByClass(d, "orders", $"Aparecem em mais pedidos: os primeiros {d.Cuts.A:0.#}% das presenças em pedidos.")),
        new("juntos", "O que as pessoas compram junto?", Sales, Money, async (d, _) =>
        {
            var b = await d.BasketAsync();
            return new(b.Pairs.Take(20).Select(p => (object)new { a = d.Names.GetValueOrDefault(p.A, p.A), b = d.Names.GetValueOrDefault(p.B, p.B), p.Orders, p.ConfidencePct, p.Lift, p.Evidence }),
                "Pares que saem juntos mais que o acaso, com menos de 1% de chance de coincidência. Não prova causa.", b.MultiItem, b.Orders, b.Enough ? "medium" : "none", b.Enough ? [] : [b.Reason]);
        }),
        new("cestas", "Quais têm potencial para cesta?", Sales, Money, async (d, _) =>
        {
            var rows = (await d.StrategiesAsync()).Where(s => s.Reading.Tags.Any(t => t.Key == "basket")).ToList();
            return new(rows.Select(s => (object)new { s.Id, s.Name, why = s.Reading.Tags.First(t => t.Key == "basket").Reason, data = s.Reading.Tags.First(t => t.Key == "basket").Data }),
                "Sai bastante, deixa contribuição e combina com outro produto.", rows.Count, d.Rows.Count, (await d.BasketAsync()).Enough ? "medium" : "none", await FewAsync(d));
        }),
        new("sem_pesquisa", "Quais precisam de pesquisa de mercado?", Catalog, None, (d, _) => Task.FromResult(new Found(
            d.Market().Where(r => r.Reading.Key is "insufficient" or "expired").Select(r => (object)new { r.Id, r.Name, r.Reading.Label, why = r.Reading.Text, stores = r.Market.Count, close = r.Reading.GradeC }),
            $"Menos de {d.MinStores} lojas comparáveis, ou tudo vencido.", d.Readings.Values.Count(r => r.Key is not ("insufficient" or "expired")), d.Rows.Count, "high", []))),
        new("nova_tabela", "A nova tabela mexe na margem de quais produtos?", Bought, Suppliers, async (d, _) =>
        {
            if (await LastTableAsync(d) is not { } t) return new([], "Última tabela aprovada.", 0, d.Rows.Count, "none", ["uma tabela aprovada"]);
            var by = d.Rows.ToDictionary(r => r.Id);
            var hit = t.Lines.Where(l => by.ContainsKey(l.Product) && l.Before is > 0m && l.Before != l.After).Select(l =>
            {
                var r = by[l.Product];
                return new { r.Id, r.Name, r.Price, costBefore = l.Before, costAfter = l.After, marginBefore = PricingGuard.Scenario(r.Price, l.Before, d.Pricing.Variable).ContributionMarginPct,
                    marginAfter = PricingGuard.Scenario(r.Price, l.After, d.Pricing.Variable).ContributionMarginPct, belowMinimum = r.Minimum.Price is { } m && r.Price < m };
            }).OrderByDescending(x => x.costAfter / x.costBefore).ToList();
            return new(hit, $"Tabela de {t.Date:dd/MM/yyyy}, com o preço de venda de hoje.", t.Lines.Count, d.Rows.Count, d.Pricing.Variable.Missing.Count == 0 ? "high" : "low", d.Pricing.Variable.Missing);
        }),
        new("melhor_estrategia", "Qual estratégia dá mais resultado na simulação?", Catalog + " e quantidade vendida", Money, (d, _) =>
        {
            var all = d.Presets().Take(3).Select(p => d.Simulate(p)).OrderByDescending(r => r.Impact).ToList();
            return Task.FromResult(new Found(all.Select(r => (object)new { r.Name, r.Impact, contribution = r.After.Contribution, marginPct = r.After.AverageMarginPct, r.After.BelowMinimum, r.After.Competitive, r.Up, r.Down, r.CoveragePct }),
                "Vendendo a mesma quantidade dos últimos 30 dias. Preço maior quase sempre ganha nesta conta: ela não mede cliente perdido.", all[0].Counted, all[0].Total, all[0].Counted > 0 ? "low" : "none",
                [.. d.Pricing.Variable.Missing, "como o cliente reage ao preço"]));
        }),
        new("abaixo_minimo", "O que está abaixo do preço mínimo?", Catalog, None, (d, _) => Task.FromResult(new Found(
            d.Rows.Where(r => r.Minimum.Price is { } m && r.Price < m).OrderByDescending(r => (r.Minimum.Price - r.Price) / r.Price).Select(r => (object)new { r.Id, r.Name, r.Price, minimum = r.Minimum.Price, r.Cost, loss = r.Cost > r.Price }),
            "Preço publicado menor que o mínimo protegido.", d.Rows.Count(r => r.Minimum.Price is not null), d.Rows.Count, d.Pricing.Variable.Missing.Count == 0 ? "high" : "medium", CostGap(d)))),
        new("margem_insuficiente", "Quais têm margem insuficiente?", Catalog, None, (d, _) => Task.FromResult(new Found(
            d.Rows.Where(r => r.Flags.Contains("low_margin") || r.Flags.Contains("loss")).OrderBy(r => r.Current.ContributionMarginPct).Select(r => (object)new { r.Id, r.Name, r.Price, r.Cost, marginPct = r.Current.ContributionMarginPct, wanted = r.Rule.MinContributionPct, r.Health.Label }),
            "Margem de contribuição menor que a mínima da regra, ou prejuízo.", d.Rows.Count(r => r.Current.ContributionMarginPct is not null), d.Rows.Count, d.Pricing.Variable.Missing.Count == 0 ? "high" : "low", CostGap(d)))),
        new("compensar_promocao", "Quanto preciso vender para compensar a promoção?", Catalog + " e quantidade vendida", None, (d, o) => Task.FromResult(new Found(
            d.Rows.Where(r => (o.ProductId is null || r.Id == o.ProductId) && r.Current.Contribution is not null).Select(r =>
            {
                var price = PricingGuard.Cents(r.Price * (1m - o.DiscountPct / 100m));
                var sold = d.Pricing.Sold30.GetValueOrDefault(r.Id);
                var even = PriceResponse.Equilibrium(sold, r.Current.Contribution, PricingGuard.Scenario(price, r.Cost, d.Pricing.Variable).Contribution);
                return (object)new { r.Id, r.Name, r.Price, promo = price, sold30 = sold, need = sold > 0m ? even.RequiredQuantity : null, sellMorePct = even.ChangePct, even.Text };
            }), $"Desconto de {o.DiscountPct:0.#}%. Quantidade = quantidade de hoje × sobra de hoje ÷ sobra com desconto.", d.Rows.Count(r => r.Current.Contribution is not null), d.Rows.Count,
            d.Pricing.Variable.Missing.Count == 0 ? "high" : "none", CostGap(d)))),
        new("mudou_ultima_tabela", "O que mudou desde a última tabela?", Bought, Suppliers, async (d, _) =>
        {
            if (await LastTableAsync(d) is not { } t) return new([], "Última tabela aprovada.", 0, d.Rows.Count, "none", ["uma tabela aprovada"]);
            var moved = t.Lines.Where(l => l.Before != l.After && d.Names.ContainsKey(l.Product)).Select(l => new { id = l.Product, name = d.Names[l.Product], before = l.Before, after = l.After,
                changePct = l.Before is > 0m ? PricingGuard.Cents((l.After / l.Before.Value - 1m) * 100m) : (decimal?)null }).OrderByDescending(x => Math.Abs(x.changePct ?? 0m)).ToList();
            return new(moved, $"Tabela de {t.Date:dd/MM/yyyy} contra o custo que valia antes dela.", t.Lines.Count, d.Rows.Count, "high", []);
        }),
        new("cinco_decisoes", "Quais são as cinco decisões mais importantes de hoje?", "radar de oportunidades", [Permissions.FinanceView, Permissions.SuppliersView], async (d, _) =>
        {
            var radar = await RadarStore.OpenAsync(d);
            return new(radar.Take(5).Select(o => (object)new { o.Key, o.Title, o.Product, o.Diagnosis, o.ActionLabel, o.MonthlyImpact, o.Priority, o.Confidence }),
                "Os cinco primeiros do radar que ninguém decidiu ainda.", Math.Min(5, radar.Count), radar.Count, Weakest(radar.Take(5).Select(o => o.Confidence)), await FewAsync(d));
        })
    ];

    public static IEnumerable<object> Index() => All.Select(q => new { q.Id, q.Question, q.Source, permissions = q.Needs });

    public static async Task<List<Answer>?> RunAsync(IntelligenceData d, string? id, Options options, Func<string, bool> can)
    {
        var wanted = id is null ? All : All.Where(q => q.Id == id).ToArray();
        if (wanted.Length == 0) return null;
        var now = DateTime.UtcNow;
        var list = new List<Answer>();
        foreach (var q in wanted)
        {
            string[] needs = [Permissions.PricingView, Permissions.CostsView, .. q.Needs];
            if (!needs.All(can)) { list.Add(new(q.Id, q.Question, "denied", q.Source, now, d.Range.Label, "", null, "none", [], ["acesso a esta informação"], needs)); continue; }
            var f = await q.Run(d, options);
            var items = f.Items.ToList();
            var missing = f.Missing.Distinct().ToList();
            list.Add(new(q.Id, q.Question, missing.Count == 0 ? "ok" : items.Count > 0 ? "partial" : "unknown", q.Source, now, d.Range.Label, f.Criteria,
                new(f.Covered, f.Total, f.Total > 0 ? PricingGuard.Cents(f.Covered * 100m / f.Total) : 0m), items.Count == 0 && missing.Count == 0 ? "high" : f.Confidence, items, missing, needs));
        }
        return list;
    }
}
