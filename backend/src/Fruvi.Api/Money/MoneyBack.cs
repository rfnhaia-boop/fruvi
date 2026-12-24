using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>
/// O caixa das devoluções: o que já voltou e o que falta voltar. A conta de cada pedido é a mesma do resultado
/// (<see cref="RefundReader"/>); aqui entram também as cobranças pagas em dobro.
/// </summary>
public static class MoneyBack
{
    public sealed record Moved(decimal Amount, DateTime AtUtc);
    /// <param name="Returned">O que já voltou, na data em que voltou.</param>
    /// <param name="Owed">O que ainda falta devolver.</param>
    /// <param name="ExtraReceived">Cobranças pagas em dobro: entraram no caixa além do total do pedido.</param>
    /// <param name="Reviews">Pedidos com devolução para alguém conferir.</param>
    public sealed record Flow(IReadOnlyList<Moved> Returned, decimal Owed, IReadOnlyList<Moved> ExtraReceived, int Reviews);

    public static async Task<Flow> LoadAsync(FruviDbContext db, CancellationToken ct)
    {
        var views = (await RefundReader.LoadAsync(db, null, ct)).Values;
        var returned = views.SelectMany(v => v.Result.Moves).Select(m => new Moved(m.Amount, m.AtUtc)).ToList();
        var owed = views.Sum(v => v.Pending);
        var extra = new List<Moved>();
        foreach (var i in await db.FinancialIssues.AsNoTracking().Where(i => i.Kind == "duplicate_payment").ToListAsync(ct))
        {
            extra.Add(new(i.Amount, i.CreatedAtUtc));
            if (i.Status == "resolved") returned.Add(new(i.Amount, i.ResolvedAtUtc ?? i.CreatedAtUtc));
            else owed += i.Amount;
        }
        return new(returned, owed, extra, views.Count(v => v.NeedsPerson));
    }
}
