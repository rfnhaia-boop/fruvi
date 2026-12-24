using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

public sealed record SyncOptions(int Batch = 20, int MaxAttempts = 12, int MaxWaitMinutes = 360);

/// <summary>Conciliação: o que o provedor confirma substitui a estimativa. Nada aqui cobra, estorna ou transfere.</summary>
public static class Reconciliation
{
    /// <summary>Cria o registro das cobranças pagas que ainda não têm um. Devolve quantos criou.</summary>
    public static async Task<int> EnsureRecordsAsync(FruviDbContext db, string provider, int batch, CancellationToken ct)
    {
        var missing = await db.Orders.AsNoTracking()
            .Where(o => (o.PaymentStatus == "paid" || o.PaymentStatus == "refunded") && o.PaymentProviderId != ""
                        && !db.PaymentFinancialRecords.Any(r => r.OrderId == o.Id && r.ProviderPaymentId == o.PaymentProviderId))
            .OrderByDescending(o => o.CreatedAtUtc).Take(batch)
            .Select(o => new { o.Id, o.PaymentProviderId, o.Total, o.PaymentMethod }).ToListAsync(ct);
        // cobrança paga em dobro também tem tarifa, que não volta sozinha
        missing.AddRange(await db.FinancialIssues.AsNoTracking()
            .Where(i => i.Kind == "duplicate_payment" && i.ProviderPaymentId != "" && !db.PaymentFinancialRecords.Any(r => r.ProviderPaymentId == i.ProviderPaymentId))
            .OrderByDescending(i => i.Id).Take(batch).Join(db.Orders, i => i.OrderId, o => o.Id, (i, o) => new { o.Id, PaymentProviderId = i.ProviderPaymentId, Total = i.Amount, o.PaymentMethod }).ToListAsync(ct));
        var created = 0;
        foreach (var o in missing)
            created += await OrderTransaction.RunAsync(db, OrderTransaction.For(o.Id), async () =>
            {
                // outra instância pode ter criado enquanto esperávamos a trava
                if (await db.PaymentFinancialRecords.AnyAsync(r => r.Provider == provider && r.ProviderPaymentId == o.PaymentProviderId, ct)) return 0;
                db.PaymentFinancialRecords.Add(new PaymentFinancialRecord
                {
                    OrderId = o.Id, Provider = provider, ProviderPaymentId = o.PaymentProviderId, GrossAmount = o.Total, Method = o.PaymentMethod
                });
                await db.SaveChangesAsync(ct);
                return 1;
            }, ct);
        return created;
    }

    /// <summary>Consulta o provedor (fora de qualquer transação) e aplica o resultado.</summary>
    public static async Task<string> SyncAsync(FruviDbContext db, IPaymentGateway gateway, int recordId, SyncOptions options, CancellationToken ct)
    {
        var target = await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.Id == recordId)
            .Select(r => new { r.OrderId, r.ProviderPaymentId }).FirstOrDefaultAsync(ct);
        if (target is null) return "not_found";
        ProviderFinancials? data = null;
        string? failure = null;
        if (gateway is not IPaymentFinancials source) failure = "O provedor configurado não informa valores.";
        else
            try { data = await source.GetFinancialsAsync(target.ProviderPaymentId, ct); }
            catch (Exception ex) when (ex is PaymentGatewayException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                failure = "Não deu para consultar o provedor agora.";
            }

        return await OrderTransaction.RunAsync(db, OrderTransaction.For(target.OrderId), async () =>
        {
            var record = await db.PaymentFinancialRecords.Include(r => r.Components).FirstAsync(r => r.Id == recordId, ct);
            await db.Entry(record).ReloadAsync(ct);
            record.Attempts++;
            record.LastCheckedAtUtc = DateTime.UtcNow;
            var fee = record.FeeAmount;
            var source = gateway.IsFake ? "simulated" : "provider";
            var outcome = data is null ? Unavailable(record, failure) : Apply(db, record, data, source);
            if (outcome is not ("mismatch" or "stale"))
            {
                await FinancialEvents.RefundAsync(db, record.OrderId, record.ProviderPaymentId, record.RefundedAmount, source, ct);
                if (fee is { } before && record.FeeAmount is { } now) await FinancialEvents.FeeAsync(db, record.OrderId, record.ProviderPaymentId, before, now, source, "", ct);
            }
            var wait = Math.Min(options.MaxWaitMinutes, (int)Math.Pow(2, Math.Min(record.Attempts, 20)));
            record.NextAttemptAtUtc = Done(record) || record.Attempts >= options.MaxAttempts ? null : DateTime.UtcNow.AddMinutes(wait);
            record.Version++;
            await db.SaveChangesAsync(ct);
            return outcome;
        }, ct);
    }

    private static bool Done(PaymentFinancialRecord r) => r.Status == "confirmed" && r.ReleaseStatus == "released";

    private static string Unavailable(PaymentFinancialRecord record, string? failure)
    {
        // uma falha nunca apaga o que já foi confirmado
        if (record.Status is "confirmed" or "review") return "kept";
        record.Status = "unavailable";
        record.ReviewNote = failure ?? "O provedor não informou a tarifa desta cobrança. Informe à mão.";
        record.UpdatedAtUtc = DateTime.UtcNow;
        return "unavailable";
    }

    private static string Apply(FruviDbContext db, PaymentFinancialRecord record, ProviderFinancials data, string source)
    {
        if (data.ExternalReference is { Length: > 0 } reference && reference != record.OrderId)
        {
            if (record.Status != "confirmed") { record.Status = "review"; record.ReviewNote = "A cobrança aponta para outro pedido."; }
            return "mismatch";
        }
        // aviso atrasado não sobrescreve o mais novo
        if (data.UpdatedAtUtc is { } incoming && record.ProviderUpdatedAtUtc is { } known && incoming < known) return "stale";

        var approved = data.Status is "approved" or "refunded" or "charged_back";
        var classified = GatewayFeeClassifier.Classify(data.Fees);
        var before = (record.FeeAmount, record.NetAmount, record.Status, record.ReleaseStatus, record.RefundedAmount);

        record.GrossAmount = data.Gross;
        record.PaymentType = data.PaymentType;
        if (data.Method.Length > 0) record.Method = data.Method;
        record.Installments = data.Installments ?? record.Installments;
        record.ApprovedAtUtc = data.ApprovedAtUtc ?? record.ApprovedAtUtc;
        record.ProviderUpdatedAtUtc = data.UpdatedAtUtc ?? record.ProviderUpdatedAtUtc;
        record.RefundedAmount = Math.Max(record.RefundedAmount, data.Refunded);
        record.ReleaseExpectedAtUtc = data.ReleaseDateUtc ?? record.ReleaseExpectedAtUtc;
        // previsão não é liquidação: só "released" do provedor conta como dinheiro liberado
        if (data.ReleaseStatus == "released")
        {
            record.ReleaseStatus = "released";
            record.SettledAtUtc ??= data.ReleaseDateUtc ?? DateTime.UtcNow;
        }
        else if (record.ReleaseStatus != "released" && (data.ReleaseStatus == "pending" || data.ReleaseDateUtc is not null))
            record.ReleaseStatus = "pending";

        // o que uma pessoa confirmou à mão só é trocado por uma confirmação do provedor
        if (approved && data.Fees.Count > 0)
        {
            db.PaymentFeeComponents.RemoveRange(record.Components);
            record.Components = classified.Items.Select((c, i) => new PaymentFeeComponent
            {
                Seq = i, ProviderType = c.Type, Payer = c.Payer, Kind = c.Kind, Amount = c.Amount
            }).ToList();
            record.NetAmount = data.Net ?? record.NetAmount;
            var note = classified.Note;
            if (!classified.NeedsReview && data.Net is { } net && data.Refunded == 0 && Math.Abs(data.Gross - classified.OurCost - net) > 0.01m)
                note = "Tarifas informadas não batem com o valor líquido.";
            if (note.Length > 0) { record.Status = "review"; record.FeeAmount = null; record.ReviewNote = note; }
            else { record.Status = "confirmed"; record.FeeAmount = classified.OurCost; record.ReviewNote = ""; record.Source = source; }
        }
        else if (approved && record.Status != "confirmed")
        {
            // sem a lista de tarifas não se deduz a taxa pela diferença entre bruto e líquido
            record.NetAmount = data.Net ?? record.NetAmount;
            record.Status = "review";
            record.ReviewNote = "O provedor não listou as tarifas desta cobrança. Confira e informe à mão.";
        }
        else if (!approved && record.Status != "confirmed") record.Status = "pending";

        record.UpdatedAtUtc = DateTime.UtcNow;
        var after = (record.FeeAmount, record.NetAmount, record.Status, record.ReleaseStatus, record.RefundedAmount);
        return before == after ? "unchanged" : record.Status;
    }

    /// <summary>Alguém conferiu no extrato do provedor e informa os valores. Fica registrado quem e por quê.</summary>
    public static async Task<bool> ConfirmManuallyAsync(FruviDbContext db, int recordId, decimal fee, decimal? net, bool released, string note, CancellationToken ct)
    {
        var orderId = await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.Id == recordId).Select(r => r.OrderId).FirstOrDefaultAsync(ct);
        if (orderId is null) return false;
        return await OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            var record = await db.PaymentFinancialRecords.FirstAsync(r => r.Id == recordId, ct);
            await db.Entry(record).ReloadAsync(ct);
            var charged = Math.Round(fee, 2, MidpointRounding.AwayFromZero);
            if (record.FeeAmount is { } before) await FinancialEvents.FeeAsync(db, orderId, record.ProviderPaymentId, before, charged, "manual", note, ct);
            record.FeeAmount = charged;
            record.NetAmount = net is { } n ? Math.Round(n, 2, MidpointRounding.AwayFromZero) : record.NetAmount;
            record.Status = "confirmed";
            record.Source = "manual";
            record.ReviewNote = note;
            if (released) { record.ReleaseStatus = "released"; record.SettledAtUtc ??= DateTime.UtcNow; record.NextAttemptAtUtc = null; }
            record.UpdatedAtUtc = DateTime.UtcNow;
            record.Version++;
            db.ChangeReason = note;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    public static async Task<List<int>> DueAsync(FruviDbContext db, SyncOptions options, DateTime now, CancellationToken ct) =>
        await db.PaymentFinancialRecords.AsNoTracking()
            .Where(r => r.Attempts < options.MaxAttempts && (r.Status != "confirmed" || r.ReleaseStatus != "released" || r.NextAttemptAtUtc != null)
                        && r.Source != "manual" && (r.LastCheckedAtUtc == null || (r.NextAttemptAtUtc != null && r.NextAttemptAtUtc <= now)))
            .OrderBy(r => r.Id).Take(options.Batch).Select(r => r.Id).ToListAsync(ct);
}

/// <summary>Atualiza sozinho o que está pendente, dentro dos limites configurados (Finance:Sync*).</summary>
public sealed class FinancialSyncSweeper(IServiceScopeFactory scopes, IPaymentGateway gateway, IConfiguration config, ILogger<FinancialSyncSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var seconds = config.GetValue("Finance:SyncIntervalSeconds", 300);
        if (seconds <= 0) return;
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, seconds)), stop); await SweepAsync(stop); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogError(ex, "Falha ao conciliar pagamentos."); }
        }
    }

    public async Task SweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FruviDbContext>();
        await Expenses.EnsureRecurringAsync(db, FinanceRanges.Day(DateTime.UtcNow), ct);
        if (!gateway.IsConfigured) return;
        var options = new SyncOptions(config.GetValue("Finance:SyncBatch", 20), config.GetValue("Finance:SyncMaxAttempts", 12));
        await Reconciliation.EnsureRecordsAsync(db, gateway.Name, options.Batch, ct);
        foreach (var id in await Reconciliation.DueAsync(db, options, DateTime.UtcNow, ct))
        {
            try { await Reconciliation.SyncAsync(db, gateway, id, options, ct); }
            catch (DbUpdateException ex) { log.LogWarning(ex, "Registro {Id} mexido por outra instância; tenta depois.", id); }
            db.ChangeTracker.Clear();
        }
    }
}
