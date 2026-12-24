using System.Globalization;
using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Money;
using Fruvi.Api.Payments;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Resultado, conciliação, devoluções e despesas. Tudo interno: exige equipe, finance.view e costs.view.</summary>
public static class FinanceReportEndpoints
{
    public sealed record CostRequest(int? LineId, decimal? UnitCost, string? Note);
    public sealed record ManualPaymentRequest(decimal? Fee, decimal? Net, bool? Released, string? Note);
    public sealed record ReturnRequest(string? OrderId, string? ProductId, decimal? Amount, string? Note, string? RequestKey);

    public sealed record DecisionRequest(bool? Same, string? Note);
    public sealed record ResolveCostsRequest(List<PendingCosts.Item>? Items, string? Note);

    private static IResult Bad(string error) => Results.BadRequest(new { error });

    private static FinanceRanges.Range? Range(string? range, string? from, string? to)
    {
        static DateOnly? Day(string? s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        return FinanceRanges.Parse(range, Day(from), Day(to), DateTime.UtcNow);
    }

    public static IEndpointRouteBuilder MapFinanceReportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/finance").WithTags("Finance").RequireAuthorization("AdminOnly")
            .RequirePermission(Permissions.FinanceView).RequirePermission(Permissions.CostsView);
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Outra pessoa mexeu nisso ao mesmo tempo. Recarregue." }); }
        });

        group.MapGet("/overview", async (string? range, string? from, string? to, string? basis, FruviDbContext db, CancellationToken ct) =>
            Range(range, from, to) is { } r ? Results.Ok(await FinanceQueries.OverviewAsync(db, r, basis == "delivery" ? "delivery" : "sale", ct)) : Bad("Período inválido."));

        group.MapGet("/orders", async (string? range, string? from, string? to, string? basis, FruviDbContext db, CancellationToken ct) =>
            Range(range, from, to) is { } r ? Results.Ok(await FinanceQueries.OrdersAsync(db, r, basis == "delivery" ? "delivery" : "sale", ct)) : Bad("Período inválido."));

        group.MapGet("/orders/{id}", async (string id, FruviDbContext db, CancellationToken ct) =>
            await FinanceReader.OneAsync(db, id, ct) is { } sale ? Results.Ok(await FinanceQueries.OrderAsync(db, sale, ct)) : Results.NotFound(new { error = "Pedido não encontrado." }));

        group.MapPost("/orders/{id}/cost", async (string id, CostRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = Redact.Text(req.Note?.Trim());
            if (req.LineId is null || req.UnitCost is not (> 0m and <= 1_000_000m)) return Bad("Informe o item e o custo por unidade.");
            if (note.Length is < 3 or > 200) return Bad("Diga de onde veio esse custo (nota, box, recibo).");
            var result = await OrderCostRecorder.ConfirmCostAsync(db, id, req.LineId.Value, req.UnitCost.Value, note, ct);
            return result.Ok ? Results.NoContent() : result.NotFound ? Results.NotFound(new { error = result.Error }) : Bad(result.Error!);
        }).RequirePermission(Permissions.FinanceManage);

        group.MapPatch("/orders/{id}/costs", async (string id, JsonElement body, FruviDbContext db, CancellationToken ct) =>
        {
            if (body.ValueKind != JsonValueKind.Object) return Bad("Envie os valores.");
            var values = new Dictionary<string, decimal?>();
            var note = "";
            foreach (var p in body.EnumerateObject())
            {
                if (p.Name == "note") { note = Redact.Text(p.Value.GetString()?.Trim()); continue; }
                if (p.Name is not ("tax" or "packaging" or "logistics" or "other")) return Bad($"Campo desconhecido: {p.Name}.");
                if (p.Value.ValueKind == JsonValueKind.Null) values[p.Name] = null;
                else if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out var v) && v is >= 0 and <= 1_000_000) values[p.Name] = v;
                else return Bad($"Valor inválido em {p.Name}.");
            }
            if (values.Count == 0 || note.Length is < 3 or > 200) return Bad("Informe os valores e o motivo.");
            var result = await OrderCostRecorder.ConfirmExtrasAsync(db, id, values, note, ct);
            return result.Ok ? Results.NoContent() : Results.NotFound(new { error = result.Error });
        }).RequirePermission(Permissions.FinanceManage);

        group.MapGet("/products", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await FinanceQueries.ProductsAsync(db, ct)));
        // peso e quantidades vendidas, na tela e em planilha
        group.MapGet("/weight", async (string? range, string? from, string? to, string? basis, string? category, string? product, FruviDbContext db, CancellationToken ct) =>
            Range(range, from, to) is { } r ? Results.Ok(await WeightReport.BuildAsync(db, r, basis == "delivery" ? "delivery" : "sale", category, product, ct)) : Bad("Período inválido."));
        group.MapGet("/weight.csv", async (string? range, string? from, string? to, string? basis, string? category, string? product, HttpContext http, FruviDbContext db, CancellationToken ct) =>
        {
            if (Range(range, from, to) is not { } r) return Bad("Período inválido.");
            http.Response.Headers.CacheControl = "private, no-store";
            var csv = WeightReport.Csv(await WeightReport.BuildAsync(db, r, basis == "delivery" ? "delivery" : "sale", category, product, ct));
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", $"peso-vendido-{r.From:yyyy-MM-dd}-a-{r.To:yyyy-MM-dd}.csv");
        });
        group.MapGet("/breakeven", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await FinanceQueries.BreakevenAsync(db, DateTime.UtcNow, ct)));
        group.MapGet("/answers", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await FinanceQueries.AnswersAsync(db, DateTime.UtcNow, ct)));

        group.MapGet("/impact", async (int priceList, FruviDbContext db, CancellationToken ct) =>
            await FinanceQueries.ImpactAsync(db, priceList, DateTime.UtcNow, ct) is { } impact ? Results.Ok(impact) : Results.NotFound(new { error = "Tabela não encontrada." }));

        group.MapGet("/payment-modes", async (FruviDbContext db, CancellationToken ct) => Results.Ok(await FinanceQueries.ModesAsync(db, DateTime.UtcNow, ct)));

        group.MapGet("/expenses/summary", async (string? range, string? from, string? to, FruviDbContext db, CancellationToken ct) =>
            Range(range, from, to) is { } r ? Results.Ok(await ExpenseTotals.LoadAsync(db, r, FinanceRanges.Day(DateTime.UtcNow), ct)) : Bad("Período inválido."));

        // ---------- vendas sem custo ----------
        group.MapGet("/pending-costs", async (string? range, string? from, string? to, FruviDbContext db, CancellationToken ct) =>
        {
            var period = range is null ? null : Range(range, from, to);
            if (range is not null && period is null) return Bad("Período inválido.");
            var lines = await PendingCosts.ListAsync(db, period, ct);
            return Results.Ok(new
            {
                orders = lines.Select(l => l.OrderId).Distinct().Count(), lines = lines.Count, withEvidence = lines.Count(l => l.Evidence is not null),
                revenue = lines.Sum(l => l.Revenue), items = lines.Take(500)
            });
        });

        group.MapPost("/pending-costs/resolve", async (ResolveCostsRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = Redact.Text(req.Note?.Trim());
            if (note.Length is < 3 or > 120) return Bad("Diga como conferiu (de 3 a 120 caracteres).");
            var result = await PendingCosts.ResolveAsync(db, req.Items ?? [], note, ct);
            return result.Error is null ? Results.Ok(new { done = result.Done }) : Results.UnprocessableEntity(new { error = result.Error });
        }).RequirePermission(Permissions.FinanceManage);

        // ---------- devoluções que não batem ----------
        group.MapGet("/refund-reviews", async (FruviDbContext db, CancellationToken ct) =>
        {
            var views = (await RefundReader.LoadAsync(db, null, ct)).Values.Where(v => v.NeedsPerson).ToList();
            var ids = views.Select(v => v.OrderId).ToList();
            var names = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.CustomerName, ct);
            return Results.Ok(views.Select(v => new
            {
                v.OrderId, customer = names.GetValueOrDefault(v.OrderId, ""), v.OrderTotal, total = v.Result.Total, possible = v.Result.Possible,
                pendingMatch = v.PendingIds.Count > 0, v.Entries
            }));
        });

        group.MapPost("/orders/{id}/refund-decision", async (string id, DecisionRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = Redact.Text(req.Note?.Trim());
            if (req.Same is null) return Bad("Diga se é o mesmo dinheiro ou se são dois.");
            if (note.Length is < 3 or > 200) return Bad("Diga onde conferiu.");
            return await RefundReader.DecideAsync(db, id, req.Same.Value, note, ct) is { } error ? Results.UnprocessableEntity(new { error }) : Results.NoContent();
        }).RequirePermission(Permissions.FinanceManage);

        // ---------- conciliação ----------
        group.MapGet("/payments", async (string? status, FruviDbContext db, IPaymentGateway gw, CancellationToken ct) =>
        {
            var query = db.PaymentFinancialRecords.AsNoTracking().Include(r => r.Components).AsQueryable();
            if (status is "pending" or "confirmed" or "review" or "unavailable") query = query.Where(r => r.Status == status);
            return Results.Ok(new { provider = gw.Name, simulated = gw.IsFake, items = await query.OrderByDescending(r => r.Id).Take(300).ToListAsync(ct) });
        });

        group.MapPost("/payments/sync", async (FruviDbContext db, IPaymentGateway gw, CancellationToken ct) =>
        {
            if (!gw.IsConfigured) return Bad("Pagamento online não está configurado.");
            var options = new SyncOptions();
            var created = await Reconciliation.EnsureRecordsAsync(db, gw.Name, 50, ct);
            // pedido à mão: revê o que está pendente mesmo antes da próxima tentativa automática
            var ids = await db.PaymentFinancialRecords.AsNoTracking()
                .Where(r => r.Source != "manual" && (r.Status != "confirmed" || r.ReleaseStatus != "released"))
                .OrderByDescending(r => r.Id).Take(50).Select(r => r.Id).ToListAsync(ct);
            foreach (var id in ids)
            {
                await Reconciliation.SyncAsync(db, gw, id, options, ct);
                db.ChangeTracker.Clear();
            }
            return Results.Ok(new { created, checkedRecords = ids.Count });
        }).RequirePermission(Permissions.FinanceManage).RequireRateLimiting("pay");

        group.MapPost("/payments/{id:int}/confirm", async (int id, ManualPaymentRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = Redact.Text(req.Note?.Trim());
            var record = await db.PaymentFinancialRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            if (record is null) return Results.NotFound();
            if (req.Fee is not >= 0m || req.Fee > record.GrossAmount) return Bad("Informe a taxa (de zero até o valor cobrado).");
            if (req.Net is < 0m || req.Net > record.GrossAmount) return Bad("Valor líquido inválido.");
            if (note.Length is < 3 or > 200) return Bad("Diga onde conferiu (ex.: extrato do Mercado Pago).");
            await Reconciliation.ConfirmManuallyAsync(db, id, req.Fee.Value, req.Net, req.Released == true, note, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.FinanceManage);

        // ---------- devoluções ----------
        group.MapGet("/returns", async (string? state, FruviDbContext db, CancellationToken ct) =>
        {
            var query = db.ReturnDetails.AsNoTracking();
            if (state is "requested" or "pending" or "done" or "rejected") query = query.Where(r => r.State == state);
            return Results.Ok(await query.OrderByDescending(r => r.Id).Take(300).ToListAsync(ct));
        });

        group.MapPost("/returns", async (ReturnRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var note = Redact.Text(req.Note?.Trim());
            if (note.Length is < 3 or > 200) return Bad("Descreva o motivo (de 3 a 200 caracteres).");
            var key = req.RequestKey?.Trim() ?? "";
            var result = await ReturnsLedger.RequestAsync(db, req.OrderId?.Trim().ToUpperInvariant() ?? "", req.ProductId?.Trim() ?? "",
                Math.Round(req.Amount ?? 0m, 2, MidpointRounding.AwayFromZero), note, key.Length > 64 ? key[..64] : key, ct);
            return result.Item is { } item ? Results.Ok(item) : result.NotFound ? Results.NotFound(new { error = result.Error }) : Results.UnprocessableEntity(new { error = result.Error });
        }).RequirePermission(Permissions.FinanceManage);

        group.MapPatch("/returns/{id:int}", async (int id, ReturnsLedger.Change change, FruviDbContext db, CancellationToken ct) =>
        {
            if (change.Note is { Length: > 200 }) return Bad("Texto longo demais.");
            var result = await ReturnsLedger.ChangeAsync(db, id, change with { Note = change.Note is null ? null : Redact.Text(change.Note) }, ct);
            return result.Item is { } item ? Results.Ok(item) : result.NotFound ? Results.NotFound(new { error = result.Error }) : Results.UnprocessableEntity(new { error = result.Error });
        }).RequirePermission(Permissions.FinanceManage);

        // ---------- despesas ----------
        group.MapGet("/expenses", async (string? month, FruviDbContext db, CancellationToken ct) =>
        {
            await Expenses.EnsureRecurringAsync(db, FinanceRanges.Day(DateTime.UtcNow), ct);
            var query = db.Expenses.AsNoTracking();
            if (DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) query = query.Where(x => x.Competence == m);
            return Results.Ok(new { categories = Expenses.Categories, items = await query.OrderByDescending(x => x.Competence).ThenBy(x => x.Description).Take(500).ToListAsync(ct) });
        });

        group.MapGet("/expenses/{id:int}/history", async (int id, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await db.ExpenseRevisions.AsNoTracking().Where(r => r.ExpenseId == id).OrderBy(r => r.Id).ToListAsync(ct)));

        group.MapPost("/expenses", async (Expenses.Input input, FruviDbContext db, CancellationToken ct) =>
        {
            var result = await Expenses.CreateAsync(db, input, ct);
            return result.Item is { } item ? Results.Ok(item) : result.Conflict ? Results.Conflict(new { error = result.Error, code = "duplicate" }) : Bad(result.Error!);
        }).RequirePermission(Permissions.FinanceManage);

        group.MapPatch("/expenses/{id:int}", async (int id, Expenses.Input input, FruviDbContext db, CancellationToken ct) =>
        {
            var result = await Expenses.UpdateAsync(db, id, input, ct);
            return result.Item is { } item ? Results.Ok(item)
                : result.NotFound ? Results.NotFound(new { error = result.Error })
                : result.Conflict ? Results.Conflict(new { error = result.Error }) : Bad(result.Error!);
        }).RequirePermission(Permissions.FinanceManage);

        return app;
    }
}
