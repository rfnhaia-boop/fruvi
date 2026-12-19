using Fruvi.Api.Hubs;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Fruvi.Tests;

public class Phase02Tests : IDisposable
{
    private sealed class NullProxy : IClientProxy { public Task SendCoreAsync(string m, object?[] a, CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class NullClients : IHubClients
    {
        private static readonly NullProxy P = new();
        public IClientProxy All => P;
        public IClientProxy AllExcept(IReadOnlyList<string> e) => P;
        public IClientProxy Client(string c) => P;
        public IClientProxy Clients(IReadOnlyList<string> c) => P;
        public IClientProxy Group(string g) => P;
        public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => P;
        public IClientProxy Groups(IReadOnlyList<string> g) => P;
        public IClientProxy User(string u) => P;
        public IClientProxy Users(IReadOnlyList<string> u) => P;
    }
    internal sealed class NullHub : IHubContext<FruviHub>
    {
        public IHubClients Clients { get; } = new NullClients();
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private readonly NullHub _hub = new();
    private readonly FakePaymentGateway _gw = new();
    // arquivo em disco: simula desligar e ligar o servidor e permite várias conexões ao mesmo tempo
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f02-{Guid.NewGuid():N}.db");

    private FruviDbContext Db()
    {
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite($"Data Source={_file}").Options);
        db.Database.EnsureCreated();
        return db;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch (IOException) { /* some na limpeza do sistema */ }
    }

    private static Product Fruit() => new() { Id = "limao", Name = "Limão", Price = 25m, Active = true, TrackStock = true, StockMilli = 3000, Stock = 3 };

    /// <summary>Pedido que já baixou 2 do estoque (sobra 1 dos 3).</summary>
    private async Task<FruviDbContext> WithOrder(string status = "pending", OrderStage stage = OrderStage.Novo)
    {
        var db = Db();
        var fruit = Fruit(); fruit.StockMilli = 1000; fruit.Stock = 1;
        db.Products.Add(fruit);
        db.Orders.Add(new Order
        {
            Id = "FRV-1", UserId = "u1", Total = 50m, PaymentMethod = "pix", PaymentStatus = status, Stage = stage,
            PaymentProviderId = "111", PaymentExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1), DeliveryDate = "2030-01-07", DeliverySlotId = "s1",
            LineItems = [new OrderLineItem { OrderId = "FRV-1", ProductId = "limao", ProductName = "Limão", Quantity = 2, UnitPrice = 25m, StockMilli = 2000 }]
        });
        await db.SaveChangesAsync();
        return db;
    }

    private async Task<int> StockAsync() { await using var db = Db(); return (await db.Products.AsNoTracking().FirstAsync()).StockMilli; }
    private static Task<Order> Load(FruviDbContext db) => db.Orders.Include(o => o.LineItems).FirstAsync();
    private static ProviderPayment Approved(string id = "111", decimal amount = 50m) => new(id, "approved", "FRV-1", amount, null, null);

    [Fact]
    public async Task Vencimento_em_paralelo_libera_uma_vez_so()
    {
        await using var seed = await WithOrder();
        await using var a = Db(); await using var b = Db();
        var (oa, ob) = (await Load(a), await Load(b)); // as duas leram "pendente"
        await Task.WhenAll(PaymentService.ExpireAsync(a, _hub, oa, "venceu", default), PaymentService.ExpireAsync(b, _hub, ob, "venceu", default));

        Assert.Equal(3000, await StockAsync()); // voltou 2, não 4
        await using var check = Db();
        var o = await Load(check);
        Assert.Equal(("expired", "expired"), (o.PaymentStatus, o.ReservationStatus));
        Assert.NotNull(o.ReleasedAtUtc);
        Assert.Equal(0, await check.Orders.CountAsync(x => x.ReleasedAtUtc == null)); // vaga livre
    }

    [Fact]
    public async Task Pagamento_tardio_nao_reabre_e_vai_para_analise()
    {
        await using var db = await WithOrder();
        var order = await Load(db);
        await PaymentService.ExpireAsync(db, _hub, order, "venceu", default);

        Assert.Equal("paid_late", await PaymentService.ApplyAsync(db, _hub, _gw, order, Approved(), default));
        Assert.Equal("already_paid", await PaymentService.ApplyAsync(db, _hub, _gw, order, Approved(), default));
        var issue = Assert.Single(await db.FinancialIssues.ToListAsync());
        Assert.Equal(("late_payment", "open"), (issue.Kind, issue.Status));
        Assert.Equal(OrderStage.Recusado, order.Stage);
        Assert.Equal(3000, await StockAsync());
    }

    [Fact]
    public async Task Aprovacao_e_vencimento_juntos_nunca_liberam_pedido_pago()
    {
        await using var seed = await WithOrder();
        await using var a = Db(); await using var b = Db();
        var (oa, ob) = (await Load(a), await Load(b));
        await Task.WhenAll(PaymentService.ApplyAsync(a, _hub, _gw, oa, Approved(), default), PaymentService.ExpireAsync(b, _hub, ob, "venceu", default));

        await using var check = Db();
        var o = await Load(check);
        Assert.Equal("paid", o.PaymentStatus);
        if (o.Stage == OrderStage.Recusado) // venceu primeiro: vaga liberada e dinheiro em análise
            Assert.Contains(await check.FinancialIssues.ToListAsync(), i => i.Kind == "late_payment");
        else
        {
            Assert.Equal((1000, "confirmed"), (await StockAsync(), o.ReservationStatus));
            Assert.Null(o.ReleasedAtUtc);
        }
    }

    [Fact]
    public async Task Segundo_pagamento_e_valor_menor_viram_pendencia_uma_vez()
    {
        await using var db = await WithOrder();
        var order = await Load(db);
        Assert.Equal("mismatch", await PaymentService.ApplyAsync(db, _hub, _gw, order, Approved(amount: 10m), default));
        Assert.Equal("paid", await PaymentService.ApplyAsync(db, _hub, _gw, order, Approved(), default));
        await PaymentService.ApplyAsync(db, _hub, _gw, order, Approved("222"), default);
        await PaymentService.ApplyAsync(db, _hub, _gw, order, Approved("222"), default);
        Assert.Equal(["amount_mismatch", "duplicate_payment"], (await db.FinancialIssues.ToListAsync()).Select(i => i.Kind).Order());
    }

    [Fact]
    public async Task Cancelar_pago_devolve_vaga_uma_vez_e_registra_quem_e_por_que()
    {
        await using var db = await WithOrder("paid", OrderStage.Agendado);
        db.Actor = "equipe: teste";
        var order = await Load(db);
        await OrderTransaction.RunAsync(db, OrderTransaction.For(order.Id), async () =>
        {
            await Reservations.CancelAsync(db, order, "cliente desistiu", default);
            await db.SaveChangesAsync();
            Assert.False(await Reservations.ReleaseAsync(db, order, default));
            return true;
        }, default);

        Assert.Equal(3000, await StockAsync());
        Assert.Equal("cancelled", order.ReservationStatus);
        Assert.Equal("cancelled_paid", Assert.Single(await db.FinancialIssues.ToListAsync()).Kind);
        var last = await db.OrderHistories.OrderBy(h => h.Id).LastAsync();
        Assert.Equal(("equipe: teste", "cliente desistiu"), (last.Actor, last.Reason));
        Assert.Contains("Stage: Agendado → Recusado", last.Detail);
    }

    [Fact]
    public async Task Pedido_e_registros_financeiros_nao_podem_ser_apagados()
    {
        await using var db = await WithOrder();
        db.Orders.Remove(await Load(db));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Falha_no_meio_nao_deixa_movimentacao_parcial()
    {
        await using var db = Db();
        db.Products.Add(Fruit());
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => OrderTransaction.RunAsync<bool>(db, OrderTransaction.Create, async () =>
        {
            await db.Products.ExecuteUpdateAsync(s => s.SetProperty(p => p.StockMilli, 0)); // estoque já baixado
            db.Orders.Add(new Order { Id = "FRV-9", UserId = "u1" });
            await db.SaveChangesAsync();
            throw new InvalidOperationException("caiu antes de terminar");
        }, default));

        Assert.Equal(3000, await StockAsync());
        await using var check = Db();
        Assert.Equal(0, await check.Orders.CountAsync());
        Assert.Equal(0, await check.OrderHistories.CountAsync());
    }

    [Fact]
    public async Task Depois_de_reiniciar_o_varredor_vence_o_que_ficou_pendente()
    {
        await (await WithOrder()).DisposeAsync(); // servidor caiu
        await using var db = Db();                // subiu de novo
        var due = await db.Orders.Include(o => o.LineItems).Where(o => o.PaymentStatus == "pending" && o.PaymentExpiresAtUtc < DateTime.UtcNow).ToListAsync();
        foreach (var o in due) await PaymentService.ExpireAsync(db, _hub, o, "venceu", default);
        Assert.Single(due);
        Assert.Equal(3000, await StockAsync());
    }
}
