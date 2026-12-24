using System.Globalization;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>Devoluções: acompanha o pedido de devolução e registra o dinheiro pelo mesmo ajuste que já existia.</summary>
public static class ReturnsLedger
{
    public static readonly string[] GoodsStates = ["pending_assessment", "recovered", "lost", "discarded", "none"];
    public sealed record Result(ReturnDetail? Item, string? Error = null, bool NotFound = false);

    /// <summary>Quanto ainda dá para pedir de volta: o disponível menos o que já está solicitado.</summary>
    private static async Task<decimal> AvailableAsync(FruviDbContext db, Order order, int ignoreId, CancellationToken ct)
    {
        var summary = await Adjustments.SummaryAsync(db, order, ct);
        var requested = await db.ReturnDetails.AsNoTracking().Where(r => r.OrderId == order.Id && r.State == "requested" && r.Id != ignoreId).ToListAsync(ct);
        return summary.Available - requested.Sum(r => r.Amount);
    }

    public static Task<Result> RequestAsync(FruviDbContext db, string orderId, string productId, decimal amount, string note, string requestKey, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null) return new Result(null, "Pedido não encontrado.", true);
            if (requestKey.Length > 0 && await db.ReturnDetails.AsNoTracking().FirstOrDefaultAsync(r => r.OrderId == orderId && r.RequestKey == requestKey, ct) is { } same)
                return new Result(same);
            if (productId.Length > 0 && order.LineItems.All(i => i.ProductId != productId)) return new Result(null, "Esse produto não está no pedido.");
            if (amount <= 0) return new Result(null, "Informe o valor.");
            if (amount > await AvailableAsync(db, order, 0, ct)) return new Result(null, "O valor passa do que foi recebido e ainda não devolvido neste pedido.");
            var item = new ReturnDetail { OrderId = orderId, ProductId = productId, Amount = amount, Note = note, RequestKey = requestKey, CreatedBy = db.Actor };
            db.ReturnDetails.Add(item);
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return new Result(item);
        }, ct);

    public sealed record Change(string? State, decimal? FeeRecovered, string? GoodsState, decimal? RecoveredValue, decimal? LossValue, string? Note);

    public static async Task<Result> ChangeAsync(FruviDbContext db, int id, Change change, CancellationToken ct)
    {
        var orderId = await db.ReturnDetails.AsNoTracking().Where(r => r.Id == id).Select(r => r.OrderId).FirstOrDefaultAsync(ct);
        if (orderId is null) return new Result(null, "Devolução não encontrada.", true);
        return await OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var item = await db.ReturnDetails.FirstAsync(r => r.Id == id, ct);
            await db.Entry(item).ReloadAsync(ct);
            var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstAsync(o => o.Id == orderId, ct);
            var note = change.Note?.Trim() ?? "";
            if (change.GoodsState is { } goods && !GoodsStates.Contains(goods)) return new Result(null, "Situação da mercadoria inválida.");
            if (change.FeeRecovered is < 0 || change.RecoveredValue is < 0 || change.LossValue is < 0) return new Result(null, "Valor negativo não vale.");
            if (change.FeeRecovered > order.Total || change.RecoveredValue > order.Total || change.LossValue > order.Total)
                return new Result(null, "Valor maior que o do pedido.");

            var target = change.State ?? item.State;
            if (target != item.State)
            {
                var allowed = item.State switch { "requested" => target is "pending" or "done" or "rejected", "pending" => target is "done" or "rejected", _ => false };
                if (!allowed) return new Result(null, "Essa devolução já foi encerrada ou a mudança não é permitida.");
                if (note.Length < 3) return new Result(null, "Explique o que aconteceu.");
                if (item.State == "requested" && target != "rejected")
                {
                    if (item.Amount > await AvailableAsync(db, order, item.Id, ct)) return new Result(null, "O valor passa do que ainda pode ser devolvido neste pedido.");
                    var added = await Adjustments.AddAsync(db, orderId, "return", item.ProductId, item.Amount, note, $"ret-{item.Id}", ct);
                    if (added.Adjustment is null) return new Result(null, added.Error);
                    item.AdjustmentId = added.Adjustment.Id;
                }
                if (item.AdjustmentId is { } adjustment && target is "done" or "rejected"
                    && await Adjustments.CloseAsync(db, adjustment, target == "done" ? "settled" : "void", note, ct) != true)
                    return new Result(null, "O ajuste ligado a esta devolução já foi encerrado.");
                item.State = target;
                if (target is "done" or "rejected") { item.ClosedAtUtc = DateTime.UtcNow; item.ClosedBy = db.Actor; }
            }
            item.FeeRecovered = change.FeeRecovered ?? item.FeeRecovered;
            item.GoodsState = change.GoodsState ?? item.GoodsState;
            item.RecoveredValue = change.RecoveredValue ?? item.RecoveredValue;
            item.LossValue = change.LossValue ?? item.LossValue;
            // só mercadoria recuperada volta a valer; perda e descarte continuam no custo
            if (item.GoodsState != "recovered") item.RecoveredValue = null;
            if (note.Length > 0) { item.Note = note; db.ChangeReason = note; }
            item.Version++;
            await db.SaveChangesAsync(ct);
            return new Result(item);
        }, ct);
    }
}

/// <summary>Despesas da empresa, com histórico. Nada é apagado: cancela-se.</summary>
public static class Expenses
{
    public static readonly string[] Categories =
        ["servidor", "ia", "assinaturas", "marketing", "funcionarios", "pro_labore", "contabilidade", "impostos", "embalagens", "transporte", "manutencao", "outros"];

    public sealed record Input(string? Description, string? Category, decimal? Amount, string? Competence, string? DueDate, string? PaidDate,
        string? Recurrence, string? Responsible, string? Note, string? Status, bool? InOrders, bool? AllowDuplicate, string? Reason, int? Version);

    public sealed record Result(Expense? Item, string? Error = null, bool Conflict = false, bool NotFound = false);

    private static DateOnly? Month(string? text) =>
        DateOnly.TryParseExact(text?.Length == 7 ? text + "-01" : text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? new DateOnly(d.Year, d.Month, 1) : null;

    private static bool TryDay(string? text, DateOnly? current, out DateOnly? value)
    {
        value = current;
        if (text is null) return true;           // não veio: mantém
        if (text.Length == 0) { value = null; return true; } // vazio: apaga
        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        value = d;
        return true;
    }

    private static string Snapshot(Expense x) =>
        string.Create(CultureInfo.InvariantCulture, $"{x.Description} | {x.Category} | {x.Amount} | {x.Competence:yyyy-MM} | venc {x.DueDate:yyyy-MM-dd} | pago {x.PaidDate:yyyy-MM-dd} | {x.Recurrence} | {x.Status} | noPedido={x.InOrders} | {x.Responsible} | {x.Note}");

    private static string Clean(string? value, int max) => Redact.Text((value ?? "").Trim() is { } t && t.Length > max ? t[..max] : (value ?? "").Trim());

    public static Task<Result> CreateAsync(FruviDbContext db, Input input, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, "expenses", async () =>
        {
            var description = Clean(input.Description, 120);
            var category = (input.Category ?? "").Trim().ToLowerInvariant();
            if (description.Length < 2) return new Result(null, "Descreva a despesa.");
            if (!Categories.Contains(category)) return new Result(null, "Categoria inválida.");
            if (input.Amount is not (> 0m and <= 10_000_000m)) return new Result(null, "Informe o valor.");
            if (Month(input.Competence) is not { } competence) return new Result(null, "Informe o mês (AAAA-MM).");
            var recurrence = input.Recurrence == "monthly" ? "monthly" : "none";
            if (!TryDay(input.DueDate, null, out var due) || !TryDay(input.PaidDate, null, out var paid)) return new Result(null, "Data inválida.");
            var amount = Math.Round(input.Amount.Value, 2, MidpointRounding.AwayFromZero);
            if (input.AllowDuplicate != true)
            {
                var same = await db.Expenses.AsNoTracking().Where(x => x.Competence == competence && x.Category == category && x.Status != "cancelled").ToListAsync(ct);
                if (same.Any(x => x.Amount == amount && string.Equals(x.Description, description, StringComparison.OrdinalIgnoreCase)))
                    return new Result(null, "Já existe uma despesa igual neste mês.", true);
            }
            var item = new Expense
            {
                SeriesId = Guid.NewGuid().ToString("N"), Description = description, Category = category, Amount = amount, Competence = competence,
                DueDate = due, PaidDate = paid, Recurrence = recurrence, Responsible = Clean(input.Responsible, 80), Note = Clean(input.Note, 300),
                Status = paid is null ? "open" : "paid", InOrders = input.InOrders ?? false, CreatedBy = db.Actor
            };
            db.Expenses.Add(item);
            await db.SaveChangesAsync(ct);
            db.ExpenseRevisions.Add(new ExpenseRevision { ExpenseId = item.Id, By = db.Actor, Reason = "criada", After = Snapshot(item) });
            await db.SaveChangesAsync(ct);
            return new Result(item);
        }, ct);

    public static Task<Result> UpdateAsync(FruviDbContext db, int id, Input input, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, "expenses", async () =>
        {
            var item = await db.Expenses.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (item is null) return new Result(null, "Despesa não encontrada.", NotFound: true);
            await db.Entry(item).ReloadAsync(ct);
            if (input.Version != item.Version) return new Result(null, "A despesa mudou enquanto você editava. Recarregue.", true);
            var reason = Clean(input.Reason, 200);
            if (reason.Length < 3) return new Result(null, "Diga o motivo da mudança.");
            var before = Snapshot(item);
            // campo que não veio continua como está
            if (input.Description is not null) { var d = Clean(input.Description, 120); if (d.Length < 2) return new Result(null, "Descreva a despesa."); item.Description = d; }
            if (input.Category is not null) { if (!Categories.Contains(input.Category)) return new Result(null, "Categoria inválida."); item.Category = input.Category; }
            if (input.Amount is { } a) { if (a <= 0 || a > 10_000_000) return new Result(null, "Valor inválido."); item.Amount = Math.Round(a, 2, MidpointRounding.AwayFromZero); }
            if (!TryDay(input.DueDate, item.DueDate, out var due) || !TryDay(input.PaidDate, item.PaidDate, out var paid)) return new Result(null, "Data inválida.");
            item.DueDate = due;
            item.PaidDate = paid;
            if (input.Recurrence is "none" or "monthly") item.Recurrence = input.Recurrence;
            if (input.Responsible is not null) item.Responsible = Clean(input.Responsible, 80);
            if (input.Note is not null) item.Note = Clean(input.Note, 300);
            if (input.InOrders is { } inOrders) item.InOrders = inOrders;
            if (input.Status is "cancelled") item.Status = "cancelled";
            else if (input.Status is "open" or "paid" || input.PaidDate is not null) item.Status = item.PaidDate is null ? "open" : "paid";
            item.Version++;
            db.ExpenseRevisions.Add(new ExpenseRevision { ExpenseId = item.Id, By = db.Actor, Reason = reason, Before = before, After = Snapshot(item) });
            db.ChangeReason = reason;
            await db.SaveChangesAsync(ct);
            return new Result(item);
        }, ct);

    /// <summary>
    /// Cria as parcelas dos meses que já começaram, a partir da última de cada série. A série para quando a última
    /// parcela é cancelada ou deixa de ser mensal. Repetir não duplica.
    /// </summary>
    public static async Task<int> EnsureRecurringAsync(FruviDbContext db, DateOnly today, CancellationToken ct)
    {
        var until = new DateOnly(today.Year, today.Month, 1);
        if (!await db.Expenses.AnyAsync(x => x.Recurrence == "monthly" && x.Status != "cancelled" && x.Competence < until, ct)) return 0;
        return await OrderTransaction.RunAsync(db, "expenses", async () =>
        {
            var all = await db.Expenses.AsNoTracking().Where(x => x.SeriesId != "").ToListAsync(ct);
            var created = 0;
            foreach (var series in all.GroupBy(x => x.SeriesId))
            {
                var last = series.OrderByDescending(x => x.Competence).First();
                if (last.Recurrence != "monthly" || last.Status == "cancelled") continue;
                for (var month = last.Competence.AddMonths(1); month <= until && created < 500; month = month.AddMonths(1))
                {
                    var due = last.DueDate is { } d ? d.AddMonths((month.Year - last.Competence.Year) * 12 + month.Month - last.Competence.Month) : (DateOnly?)null;
                    db.Expenses.Add(new Expense
                    {
                        SeriesId = last.SeriesId, Description = last.Description, Category = last.Category, Amount = last.Amount, Competence = month,
                        DueDate = due, Recurrence = "monthly", Responsible = last.Responsible, Note = last.Note, InOrders = last.InOrders, CreatedBy = "recorrência"
                    });
                    created++;
                }
            }
            if (created > 0) await db.SaveChangesAsync(ct);
            return created;
        }, ct);
    }
}
