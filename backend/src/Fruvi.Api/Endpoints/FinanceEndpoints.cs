using Fruvi.Domain.Entities;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Orders;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Central de pendências financeiras. Registra o que a equipe decidiu; não estorna nada sozinha.</summary>
public static class FinanceEndpoints
{
    public sealed record NewIssueRequest(string? OrderId, string? Kind, decimal? Amount, string? Note);
    public sealed record ResolveRequest(string? Resolution);

    public sealed record NewAdjustmentRequest(string? OrderId, string? Kind, string? ProductId, decimal? Amount, string? Note, string? RequestKey);
    public sealed record CloseAdjustmentRequest(string? Note);

    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/finance/issues").WithTags("Finance").RequireAuthorization("AdminOnly");

        group.MapGet("/", async (string? status, FruviDbContext db, CancellationToken ct) =>
        {
            var query = db.FinancialIssues.AsNoTracking();
            if (status is "open" or "resolved") query = query.Where(i => i.Status == status);
            return Results.Ok(await query.OrderByDescending(i => i.Id).Take(300).ToListAsync(ct));
        }).RequirePermission(Permissions.FinanceView);

        group.MapPost("/", async (NewIssueRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = req.Note?.Trim() ?? "";
            if (req.Kind is null || !Finance.Kinds.Contains(req.Kind)) return Results.BadRequest(new { error = "Tipo de pendência inválido." });
            if (note.Length < 3) return Results.BadRequest(new { error = "Descreva o que aconteceu." });
            var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == req.OrderId, ct);
            if (order is null) return Results.NotFound();
            var refund = Adjustments.RefundKinds.Contains(req.Kind);
            // devolução registrada à mão respeita o que ainda cabe devolver, na mesma fila dos ajustes
            var problem = await OrderTransaction.RunAsync<string?>(db, OrderTransaction.For(order.Id), async () =>
            {
                var exists = await db.FinancialIssues.AnyAsync(i => i.OrderId == order.Id && i.Kind == req.Kind && i.ProviderPaymentId == "", ct);
                if (exists) return null; // reenvio: a pendência que já existe é devolvida
                var available = refund ? (await Adjustments.SummaryAsync(db, order, ct)).Available : order.Total * 2;
                var amount = req.Amount ?? (refund ? available : order.Total);
                if (amount <= 0 || amount > available)
                    return refund ? "O valor passa do que ainda pode ser devolvido neste pedido." : "Valor fora do esperado para este pedido.";
                await Finance.OpenAsync(db, order, req.Kind, amount, "", note, ct);
                await db.SaveChangesAsync(ct);
                return null;
            }, ct);
            if (problem is not null) return Results.BadRequest(new { error = problem });
            return Results.Ok(await db.FinancialIssues.AsNoTracking().FirstAsync(i => i.OrderId == order.Id && i.Kind == req.Kind && i.ProviderPaymentId == "", ct));
        }).RequirePermission(Permissions.FinanceManage);

        group.MapPost("/{id:int}/resolve", async (int id, ResolveRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var text = Redact.Text(req.Resolution?.Trim());
            if (text.Length < 5) return Results.BadRequest(new { error = "Explique como foi resolvido (ex.: devolvido por Pix, comprovante X)." });
            var by = db.Actor;
            // uma instrução só: duas pessoas resolvendo juntas, vale a primeira
            var rows = await db.FinancialIssues.Where(i => i.Id == id && i.Status == "open")
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "resolved").SetProperty(i => i.Resolution, text)
                    .SetProperty(i => i.ResolvedBy, by).SetProperty(i => i.ResolvedAtUtc, DateTime.UtcNow), ct);
            if (rows == 1)
            {
                // a atualização acima é direta no banco, então a auditoria é escrita aqui
                var issue = await db.FinancialIssues.AsNoTracking().FirstAsync(i => i.Id == id, ct);
                db.AuditEntries.Add(new AuditEntry
                {
                    ActorId = db.ActorId, ActorName = by, Operation = "alterar", Entity = nameof(FinancialIssue), EntityId = issue.OrderId,
                    Before = "Status=open", After = "Status=resolved", Reason = text
                });
                await db.SaveChangesAsync(ct);
            }
            return rows == 1 ? Results.NoContent() : Results.Conflict(new { error = "Essa pendência já foi resolvida ou não existe." });
        }).RequirePermission(Permissions.FinanceManage);

        var adjustments = app.MapGroup("/api/finance/adjustments").WithTags("Finance").RequireAuthorization("AdminOnly");

        adjustments.MapGet("/", async (string orderId, FruviDbContext db, CancellationToken ct) =>
        {
            var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstOrDefaultAsync(o => o.Id == orderId, ct);
            if (order is null) return Results.NotFound(new { error = "Pedido não encontrado." });
            return Results.Ok(new
            {
                summary = await Adjustments.SummaryAsync(db, order, ct),
                items = order.LineItems.Select(l => new { l.ProductId, l.ProductName, l.Label, l.Quantity, l.UnitPrice }),
                adjustments = await db.FinancialAdjustments.AsNoTracking().Where(a => a.OrderId == orderId).OrderBy(a => a.Id).ToListAsync(ct)
            });
        }).RequirePermission(Permissions.FinanceView);

        adjustments.MapPost("/", async (NewAdjustmentRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = req.Note?.Trim() ?? "";
            var amount = Math.Round(req.Amount ?? 0m, 2, MidpointRounding.AwayFromZero);
            if (req.Kind is null || !Adjustments.Kinds.Contains(req.Kind)) return Results.BadRequest(new { error = "Tipo de ajuste inválido." });
            if (amount <= 0) return Results.BadRequest(new { error = "Informe o valor do ajuste." });
            if (note.Length is < 3 or > 300) return Results.BadRequest(new { error = "Descreva o motivo (de 3 a 300 caracteres)." });
            var key = req.RequestKey?.Trim() ?? "";
            var result = await Adjustments.AddAsync(db, req.OrderId?.Trim() ?? "", req.Kind, req.ProductId?.Trim() ?? "", amount, note, key.Length > 64 ? key[..64] : key, ct);
            if (result.Adjustment is { } ok) return Results.Ok(ok);
            return result.Code == "not_found" ? Results.NotFound(new { error = result.Error })
                : Results.UnprocessableEntity(new { error = result.Error, code = result.Code, summary = result.Summary });
        }).RequirePermission(Permissions.FinanceManage);

        adjustments.MapPost("/cash-received", async (string orderId, FruviDbContext db, CancellationToken ct) =>
        {
            var (ok, error) = await Adjustments.ConfirmCashAsync(db, orderId, ct);
            return ok ? Results.NoContent() : error is null ? Results.NotFound() : Results.Conflict(new { error });
        }).RequirePermission(Permissions.FinanceManage);

        foreach (var (route, status) in new[] { ("/{id:int}/settle", "settled"), ("/{id:int}/void", "void") })
            adjustments.MapPost(route, async (int id, CloseAdjustmentRequest req, FruviDbContext db, CancellationToken ct) =>
            {
                var note = req.Note?.Trim() ?? "";
                if (note.Length is < 3 or > 300) return Results.BadRequest(new { error = "Explique como foi devolvido ou por que está anulando." });
                return await Adjustments.CloseAsync(db, id, status, note, ct) switch
                {
                    true => Results.NoContent(),
                    false => Results.Conflict(new { error = "Esse ajuste já foi encerrado." }),
                    null => Results.NotFound()
                };
            }).RequirePermission(Permissions.FinanceManage);

        return app;
    }
}
