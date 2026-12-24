using Fruvi.Algorithms.Profitability;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>
/// Os critérios de despesa, num lugar só. Painel, Financeiro e perguntas usam estes números com o mesmo período.
/// Nada que já entra no custo de cada pedido (InOrders) é somado de novo como despesa fixa.
/// </summary>
/// <param name="FullMonths">Competência: valor cheio dos meses que o período toca.</param>
/// <param name="Prorated">Competência: só a parte dos dias do período. É a que entra no resultado.</param>
/// <param name="Paid">Caixa: pagas dentro do período, seja qual for o mês a que pertencem.</param>
/// <param name="Planned">Caixa: ainda não pagas, com vencimento no período (sem vencimento, vale o mês).</param>
/// <param name="Overdue">Ainda não pagas e já vencidas antes de hoje.</param>
/// <param name="InOrders">Despesas do período que já estão no custo dos pedidos (valor cheio dos meses).</param>
public sealed record ExpenseTotals(decimal FullMonths, decimal Prorated, decimal Paid, decimal Planned, decimal Overdue, decimal InOrders, int Count)
{
    public bool Any => Count > 0;

    public static async Task<ExpenseTotals> LoadAsync(FruviDbContext db, FinanceRanges.Range range, DateOnly today, CancellationToken ct)
    {
        var first = new DateOnly(range.From.Year, range.From.Month, 1);
        var list = await db.Expenses.AsNoTracking().Where(x => x.Status != "cancelled"
            && (x.Competence >= first && x.Competence <= range.To
                || x.PaidDate != null && x.PaidDate >= range.From && x.PaidDate <= range.To
                || x.PaidDate == null && x.DueDate != null && x.DueDate <= range.To)).ToListAsync(ct);
        return Of(list, range, today);
    }

    public static ExpenseTotals Of(IReadOnlyCollection<Expense> all, FinanceRanges.Range range, DateOnly today)
    {
        var first = new DateOnly(range.From.Year, range.From.Month, 1);
        var month = all.Where(x => x.Status != "cancelled" && x.Competence >= first && x.Competence <= range.To).ToList();
        var open = all.Where(x => x.Status != "cancelled" && x.PaidDate is null).ToList();
        decimal Cents(IEnumerable<decimal> values) => ProfitabilityEngine.Cents(values.Sum());
        return new(
            Cents(month.Where(x => !x.InOrders).Select(x => x.Amount)),
            Cents(month.Where(x => !x.InOrders).Select(x => FinanceRanges.Prorate(x.Amount, x.Competence, range))),
            Cents(all.Where(x => x.Status != "cancelled" && x.PaidDate is { } d && range.Contains(d)).Select(x => x.Amount)),
            Cents(open.Where(x => x.DueDate is { } d ? range.Contains(d) : x.Competence >= first && x.Competence <= range.To).Select(x => x.Amount)),
            Cents(open.Where(x => x.DueDate < today).Select(x => x.Amount)),
            Cents(month.Where(x => x.InOrders).Select(x => x.Amount)),
            month.Count);
    }
}
