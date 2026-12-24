using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>O que uma linha de pedido tirou de verdade da banca, na medida em que foi vendida.</summary>
/// <param name="Measure">kg, un, maco, bandeja, caixa, pacote, saco, duzia ou conjunto.</param>
/// <param name="PackKg">Peso escrito na embalagem ("Bandeja 500 g"). Fica à parte: não entra no peso vendido a granel.</param>
/// <param name="Estimated">Pedido antigo, sem retrato do dia: a porção veio do cadastro atual.</param>
public sealed record SoldLine(string OrderId, DateOnly Day, string ProductId, string Name, string Measure, decimal Quantity, decimal? PackKg,
    decimal Revenue, decimal Returned, decimal? Contribution, bool Estimated)
{
    public decimal Kg => Measure == "kg" ? Quantity : 0m;
}

public static class SoldQuantities
{
    /// <summary>Ajustes em que a mercadoria não ficou com o cliente (ou foi menos do que o combinado).</summary>
    private static readonly string[] GoodsBack = ["unavailable", "missing", "return", "weight"];

    /// <summary>Vendas válidas do período, com o resultado de cada linha.</summary>
    public static async Task<(List<SoldLine> Lines, decimal LooseReturns, int Orders)> LoadAsync(FruviDbContext db, FinanceRanges.Range range, string basis, CancellationToken ct)
    {
        var sales = await FinanceReader.LoadAsync(db, range, basis, ct);
        var ids = sales.Select(s => s.Order.Id).ToList();
        var back = await BackAsync(db, ids, ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var lines = new List<SoldLine>();
        var loose = 0m;
        foreach (var s in sales)
        {
            var full = s.Order.Total > 0 && s.Input.Returns >= s.Order.Total;
            var mine = Of(s.Order, s.Day, s.Entries.ToDictionary(e => e.OrderLineItemId), back, products, full, s.Result.Lines.ToDictionary(l => l.LineId));
            lines.AddRange(mine);
            // devolução que ninguém ligou a um produto não some: aparece separada, sem inventar de qual item foi
            if (!full) loose += Math.Max(0m, s.Input.Returns - mine.Sum(l => l.Returned));
        }
        return (lines, loose, sales.Count);
    }

    /// <summary>Só o que o ranking precisa, sem calcular resultado.</summary>
    public static async Task<List<SoldLine>> LightAsync(FruviDbContext db, DateTime sinceUtc, CancellationToken ct)
    {
        var orders = (await db.Orders.AsNoTracking().Include(o => o.LineItems).Where(o => o.CreatedAtUtc >= sinceUtc).ToListAsync(ct))
            .Where(o => FinanceReader.IsSale(o) && o.PaymentStatus != "refunded").ToList();
        var ids = orders.Select(o => o.Id).ToList();
        var entries = (await db.OrderCostEntries.AsNoTracking().Where(e => ids.Contains(e.OrderId)).ToListAsync(ct)).ToLookup(e => e.OrderId);
        var back = await BackAsync(db, ids, ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        return orders.SelectMany(o => Of(o, FinanceRanges.Day(o.CreatedAtUtc), entries[o.Id].ToDictionary(e => e.OrderLineItemId), back, products, false, null)).ToList();
    }

    private static async Task<Dictionary<(string Order, string Product), decimal>> BackAsync(FruviDbContext db, List<string> ids, CancellationToken ct) =>
        (await db.FinancialAdjustments.AsNoTracking().Where(a => ids.Contains(a.OrderId) && a.Status != "void" && a.ProductId != "" && (GoodsBack.Contains(a.Kind) || a.Kind == "substitution")).ToListAsync(ct))
            .GroupBy(a => (a.OrderId, a.Kind == "substitution" ? "=" + a.ProductId : a.ProductId)).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));

    private static List<SoldLine> Of(Order o, DateOnly day, Dictionary<int, OrderCostEntry> entries, Dictionary<(string, string), decimal> back,
        Dictionary<string, Product> products, bool full, Dictionary<int, LineResult>? results)
    {
        // troca ou diminuição devolve dinheiro, mas a quantidade já está certa no retrato: não desconta fruta de novo
        decimal Swapped(string productId) => back.GetValueOrDefault((o.Id, "=" + productId));
        decimal Net(OrderLineItem l) => entries.GetValueOrDefault(l.Id)?.NetRevenue ?? results?.GetValueOrDefault(l.Id)?.Revenue ?? l.UnitPrice * l.Quantity;
        var paid = o.LineItems.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(Net));
        return o.LineItems.OrderBy(l => l.Id).Select(l =>
        {
            var entry = entries.GetValueOrDefault(l.Id);
            var product = products.GetValueOrDefault(l.NowProductId);
            var label = entry?.CommercialUnit is { Length: > 0 } unit ? unit : l.NowLabel;
            var mode = entry?.SaleMode ?? product?.SaleMode ?? "un";
            var (measure, quantity, packKg) = Measure(mode, product?.Unit ?? label, label, entry?.WeightKg, entry?.CostQuantity, l.NowQuantity);
            var revenue = Net(l);
            var share = full ? 1m : paid[l.ProductId] > 0 ? Math.Min(1m, back.GetValueOrDefault((o.Id, l.ProductId)) / paid[l.ProductId]) : 0m;
            var money = full || paid[l.ProductId] <= 0 ? 0m : Math.Min(revenue - revenue * share, Swapped(l.ProductId) * revenue / paid[l.ProductId]);
            var returned = ProfitabilityEngine.Cents(revenue * share + money);
            var contribution = results?.GetValueOrDefault(l.Id)?.Contribution;
            return new SoldLine(o.Id, day, l.NowProductId, l.NowName, measure, quantity * (1 - share), packKg * (1 - share), revenue, returned, contribution - returned, entry is null);
        }).ToList();
    }

    /// <summary>
    /// A medida em que a linha foi vendida. Quilo só quando foi vendido a peso; unidade nunca vira quilo.
    /// O peso escrito na embalagem é informação confiável, mas volta separado.
    /// </summary>
    public static (string Measure, decimal Quantity, decimal? PackKg) Measure(string saleMode, string productUnit, string label, decimal? weightKg, decimal? costQuantity, int quantity)
    {
        if (CostUnits.IsBox(label)) return ("caixa", quantity, null);
        var portion = CostUnits.PerPortion(saleMode, productUnit, label);
        // o retrato guarda o total da linha; sem retrato, porção × quantidade
        var kg = weightKg ?? portion.WeightKg * quantity;
        if (saleMode == "kg" && kg is > 0) return ("kg", kg.Value, null);
        var units = costQuantity ?? portion.Units * quantity;
        var pack = TableText.ProductPackaging(productUnit, "un");
        if (pack.Unit == "conjunto" && pack.ContentUnit == "un" && pack.Content is > 0) return ("un", units * pack.Content.Value, null);
        return (pack.Unit is "kg" or "" ? "un" : pack.Unit, units, pack is { ContentUnit: "kg", Content: > 0 } ? units * pack.Content : null);
    }
}
