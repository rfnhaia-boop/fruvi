using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>
/// Vendas sem custo conhecido. A sugestão vem só do histórico de custo que já valia no dia da venda;
/// o custo atual do produto nunca entra aqui.
/// </summary>
public static class PendingCosts
{
    /// <summary>Tabela com mais dias que isto antes da venda não serve de prova sozinha.</summary>
    public const int MaxEvidenceDays = 30;
    public const int MaxBatch = 200;

    /// <param name="Reason">Por que não há sugestão: no_history, too_old ou closed_box.</param>
    public sealed record Evidence(long HistoryId, decimal UnitCost, DateOnly Date, string Kind, int DaysBefore);
    public sealed record Line(string OrderId, int LineId, DateOnly Day, string Customer, string ProductId, string Product, string Label, int Quantity, decimal Revenue, string CostUnit, Evidence? Evidence, string Reason);

    private static readonly string[] Kinds = ["approved", "manual", "revert", "purchase"];

    public static async Task<List<Line>> ListAsync(FruviDbContext db, FinanceRanges.Range? range, CancellationToken ct)
    {
        var sales = (await FinanceReader.LoadAsync(db, range, "sale", ct)).Where(s => !s.CostKnown).ToList();
        if (sales.Count == 0) return [];
        var ids = sales.SelectMany(s => s.Order.LineItems).Select(l => l.ProductId).Distinct().ToList();
        var history = (await db.ProductCostHistory.AsNoTracking().Where(h => ids.Contains(h.ProductId)).ToListAsync(ct)).ToLookup(h => h.ProductId);
        var units = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Unit, ct);
        return sales.OrderByDescending(s => s.Day).SelectMany(s => s.Order.LineItems.OrderBy(l => l.Id)
            .Where(l => s.Input.Lines.First(x => x.LineId == l.Id).UnitCost is null)
            .Select(l =>
            {
                var (evidence, reason) = Find(history[l.ProductId], l.Label, s.Day);
                return new Line(s.Order.Id, l.Id, s.Day, s.Order.CustomerName, l.ProductId, l.ProductName, l.Label, l.Quantity,
                    ProfitabilityEngine.Cents(s.Input.Lines.First(x => x.LineId == l.Id).Revenue), CostUnits.IsBox(l.Label) ? "caixa" : units.GetValueOrDefault(l.ProductId, ""), evidence, reason);
            })).ToList();
    }

    public static (Evidence? Evidence, string Reason) Find(IEnumerable<ProductCostHistory> history, string label, DateOnly day)
    {
        // o histórico guarda o custo por unidade, não o da caixa fechada
        if (CostUnits.IsBox(label)) return (null, "closed_box");
        var valid = history.Where(h => Kinds.Contains(h.Kind) && h.Cost > 0 && h.Date <= day && h.Date.Year > 2000)
            .OrderByDescending(h => h.Date).ThenByDescending(h => h.Id).FirstOrDefault();
        if (valid is null) return (null, "no_history");
        var days = day.DayNumber - valid.Date.DayNumber;
        return days > MaxEvidenceDays ? (null, "too_old") : (new(valid.Id, valid.Cost, valid.Date, valid.Kind, days), "");
    }

    /// <param name="HistoryId">Usar o custo histórico (o servidor confere se valia no dia).</param>
    /// <param name="UnitCost">Ou o custo lido num documento...</param>
    /// <param name="Document">...com o documento de onde saiu.</param>
    public sealed record Item(string? OrderId, int LineId, long? HistoryId, decimal? UnitCost, string? Document);
    public sealed record Outcome(int Done, string? Error);

    private sealed class Refused(string message) : Exception(message);

    /// <summary>Tudo ou nada. Linha que já tem custo não é tocada; cada uma guarda a prova usada.</summary>
    public static async Task<Outcome> ResolveAsync(FruviDbContext db, IReadOnlyList<Item> items, string note, CancellationToken ct)
    {
        if (items.Count is 0 or > MaxBatch) return new(0, $"Escolha de 1 a {MaxBatch} itens.");
        if (items.Select(i => i.LineId).Distinct().Count() != items.Count) return new(0, "Há item repetido.");
        try
        {
            return await OrderTransaction.RunAsync(db, "pending-costs", async () =>
            {
                foreach (var item in items.OrderBy(i => i.OrderId, StringComparer.Ordinal).ThenBy(i => i.LineId))
                {
                    var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == item.OrderId, ct);
                    var line = order?.LineItems.FirstOrDefault(l => l.Id == item.LineId) ?? throw new Refused("Item não encontrado.");
                    var entry = await db.OrderCostEntries.AsNoTracking().FirstOrDefaultAsync(e => e.OrderLineItemId == line.Id, ct);
                    if (entry?.ConfirmedUnitCost is not null || entry?.ExpectedUnitCost is not null) throw new Refused($"{line.ProductName} já tem custo neste pedido. Recarregue.");
                    OrderCostRecorder.Result result;
                    if (item.HistoryId is { } id)
                    {
                        var day = FinanceRanges.Day(FinanceReader.SaleDate(order!, "sale")!.Value);
                        var (evidence, _) = Find(await db.ProductCostHistory.AsNoTracking().Where(h => h.ProductId == line.ProductId).ToListAsync(ct), line.Label, day);
                        if (evidence?.HistoryId != id) throw new Refused($"Esse custo não é a prova certa para {line.ProductName} no dia da venda.");
                        result = await OrderCostRecorder.UseHistoryAsync(db, order!, line, evidence, note, ct);
                    }
                    else
                    {
                        var document = Redact.Text(item.Document?.Trim());
                        if (item.UnitCost is not (> 0m and <= 1_000_000m) || document.Length is < 5 or > 120) throw new Refused($"Informe o custo e o documento de {line.ProductName}.");
                        result = await OrderCostRecorder.ConfirmCostAsync(db, order!.Id, line.Id, item.UnitCost.Value, $"{document} · {note}", ct);
                    }
                    if (!result.Ok) throw new Refused(result.Error!);
                }
                return new Outcome(items.Count, null);
            }, ct);
        }
        catch (Refused ex)
        {
            db.ChangeTracker.Clear();
            return new(0, "Nada foi gravado. " + ex.Message);
        }
    }
}
