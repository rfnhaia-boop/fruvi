using Fruvi.Api.Catalog;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Orders;

public static class OrderTransaction
{
    /// <summary>Uma chave só para criar pedido: vaga, cupom, primeira compra e número do pedido são conferidos um de cada vez.</summary>
    public const string Create = "order-create";
    public static string For(string orderId) => "order:" + orderId;

    // SQLite (desenvolvimento e testes) roda numa instância só: a trava em memória basta.
    private static readonly SemaphoreSlim Local = new(1, 1);

    /// <summary>
    /// Executa tudo numa transação e com a trava da chave: ou grava inteiro, ou não grava nada.
    /// Quem chama relê os registros lá dentro. Nada de chamada externa (banco de pagamento) aqui.
    /// </summary>
    public static async Task<T> RunAsync<T>(FruviDbContext db, string key, Func<Task<T>> work, CancellationToken ct)
    {
        var postgres = db.Database.ProviderName?.Contains("Npgsql", StringComparison.Ordinal) == true;
        Task LockAsync() => postgres ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext({0}))", [key], ct) : Task.CompletedTask;

        if (db.Database.CurrentTransaction is not null)
        {
            await LockAsync();
            return await work();
        }

        if (!postgres) await Local.WaitAsync(ct);
        try
        {
            var attempts = 0;
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                if (attempts++ > 0) await DiscardAsync(db, ct);
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await LockAsync();
                var result = await work();
                await tx.CommitAsync(ct);
                return result;
            });
        }
        finally { if (!postgres) Local.Release(); }
    }

    private static async Task DiscardAsync(FruviDbContext db, CancellationToken ct)
    {
        foreach (var e in db.ChangeTracker.Entries().ToList())
            if (e.State == EntityState.Added) e.State = EntityState.Detached;
            else if (e.State != EntityState.Unchanged) await e.ReloadAsync(ct);
    }
}

public static class Reservations
{
    /// <summary>Libera a vaga do horário e devolve o estoque, uma única vez. Chamar dentro da trava do pedido, já relido.</summary>
    public static async Task<bool> ReleaseAsync(FruviDbContext db, Order order, CancellationToken ct)
    {
        if (order.ReleasedAtUtc is not null) return false;
        if (order.Stage != OrderStage.Entregue) await StockControl.ReturnAsync(db, order, ct);
        order.ReleasedAtUtc = DateTime.UtcNow;
        return true;
    }

    /// <summary>Cancela com motivo. Quem já tinha pago vira pendência financeira: nada é estornado sozinho.</summary>
    public static async Task CancelAsync(FruviDbContext db, Order order, string reason, CancellationToken ct)
    {
        await ReleaseAsync(db, order, ct);
        order.Stage = OrderStage.Recusado;
        order.RejectReason = Redact.Text(reason);
        order.RejectedAtUtc = DateTime.UtcNow;
        if (order.PaymentStatus == "pending") order.PaymentStatus = "cancelled";
        else if (order.PaymentStatus == "paid")
        {
            var due = await Adjustments.AbsorbForCancelAsync(db, order, ct);
            if (due > 0)
                await Finance.OpenAsync(db, order, "cancelled_paid", due, order.PaymentProviderId, "Pedido cancelado depois de pago: devolver o dinheiro.", ct);
        }
        db.ChangeReason = reason;
    }
}

public static class Finance
{
    public static readonly string[] Kinds =
        ["late_payment", "duplicate_payment", "cancelled_paid", "amount_mismatch", "refund_requested", "refund_partial", "refund_done", "under_review"];

    /// <summary>Abre a pendência uma vez só por pedido, tipo e cobrança. Quem chama salva.</summary>
    public static async Task OpenAsync(FruviDbContext db, Order order, string kind, decimal amount, string providerId, string note, CancellationToken ct)
    {
        bool Same(FinancialIssue i) => i.OrderId == order.Id && i.Kind == kind && i.ProviderPaymentId == providerId;
        if (db.FinancialIssues.Local.Any(Same)) return;
        if (await db.FinancialIssues.AnyAsync(i => i.OrderId == order.Id && i.Kind == kind && i.ProviderPaymentId == providerId, ct)) return;
        db.FinancialIssues.Add(new FinancialIssue
        {
            OrderId = order.Id, Kind = kind, Amount = amount, ProviderPaymentId = providerId,
            Note = Redact.Text(note.Length > 300 ? note[..300] : note), CreatedBy = db.Actor, CreatedAtUtc = DateTime.UtcNow
        });
    }
}
