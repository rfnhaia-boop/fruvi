using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Money;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Fase 04G: perdas de cancelados, devoluções sem contagem dupla, custos pendentes. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04GTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04g-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04g_{Guid.NewGuid():N}";
    private static readonly IPricingEngine Pricing = new FruviPricingEngine();
    private static readonly IProfitabilityEngine Engine = new ProfitabilityEngine();

    private FruviDbContext New()
    {
        if (Postgres is null)
            return new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options);
        var connection = new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString();
        return new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(connection).Options);
    }

    private FruviDbContext Actor()
    {
        var db = New();
        db.ActorId = "u1";
        db.Actor = "equipe: teste";
        return db;
    }

    private async Task<FruviDbContext> Fresh(params Product[] products)
    {
        await using (var setup = New())
        {
            await TestDb.PrepareAsync(setup);
            setup.Products.AddRange(products.Length > 0 ? products : [Banana()]);
            setup.Suppliers.Add(new Supplier { Name = "Fornecedor Teste", BoxLocation = "Box 000", DefaultDiscountPct = 10 });
            await setup.SaveChangesAsync();
        }
        return Actor();
    }

    public void Dispose()
    {
        if (Postgres is null)
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(_file); } catch (IOException) { /* some na limpeza do sistema */ }
        }
        else
        {
            using var db = New();
            NpgsqlConnection.ClearAllPools();
            db.Database.EnsureDeleted();
        }
    }

    private static Product Banana(decimal cost = 4.05m, decimal price = 6.08m) =>
        new() { Id = "banana-nanica", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Cost = cost, Price = price, ImgKey = "banana", Stock = 100 };

    private static async Task<PriceList> Import(FruviDbContext db, string text)
    {
        var supplier = await db.Suppliers.FirstAsync();
        return await PriceListService.CreateAsync(db, new(supplier.Id, PriceListService.Today, null, "partial", null), "text", "",
            Encoding.UTF8.GetBytes(text), "text/plain", TableText.FromText(text), "Texto colado.", default);
    }

    private static Task<PriceListService.Approval> Approve(FruviDbContext db, PriceList list) =>
        PriceListService.ApproveAsync(db, list.Id, list.Version, null, "teste", default);

    private static int _orders;

    /// <summary>Cria o pedido como a loja cria: preço calculado pelo motor e retrato de custo na sequência.</summary>
    private static async Task<Order> Sell(FruviDbContext db, string method = "pix", string label = "1 kg", int quantity = 1, decimal coupon = 0m,
        decimal delivery = 0m, string productId = "banana-nanica", DateTime? paidAt = null, string? providerId = null, List<Campaign>? campaigns = null)
    {
        var product = await db.Products.AsNoTracking().FirstAsync(p => p.Id == productId);
        var price = Pricing.ResolveLinePrice(product, label, campaigns ?? []).UnitPrice;
        var subtotal = price * quantity;
        var at = paidAt ?? DateTime.UtcNow;
        var id = $"FRV-G{Interlocked.Increment(ref _orders):0000}-{Guid.NewGuid():N}"[..16];
        var order = new Order
        {
            Id = id, UserId = "c1", CustomerName = "Cliente Ficticio", Subtotal = subtotal, CouponDiscount = coupon, DeliveryFee = delivery,
            Total = subtotal - coupon + delivery, PaymentMethod = method, PaymentStatus = method == "none" ? "none" : "paid",
            PaidAtUtc = method == "none" ? null : at, CreatedAtUtc = at, AcceptedAtUtc = at, Stage = OrderStage.Separacao,
            PaymentProviderId = providerId ?? (method == "none" ? "" : "9" + id),
            LineItems = [new() { OrderId = id, ProductId = productId, ProductName = product.Name, Label = label, Quantity = quantity, UnitPrice = price }]
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        await OrderCostRecorder.RecordAsync(db, order, new Dictionary<string, Product> { [productId] = product }, Pricing, default);
        await db.SaveChangesAsync();
        return order;
    }

    private static async Task<Sale> Result(FruviDbContext db, Order order) => (await FinanceReader.OneAsync(db, order.Id, default))!;

    private static async Task Policy(FruviDbContext db, string json)
    {
        var policy = await db.CommercialPolicies.FirstOrDefaultAsync();
        if (policy is null) db.CommercialPolicies.Add(policy = new CommercialPolicy());
        Assert.Null(PurchasingMath.Patch(policy, JsonDocument.Parse(json).RootElement));
        policy.Version++;
        await db.SaveChangesAsync();
    }

    private const string FullPolicy = """{"pixFeePct":1,"cardFeePct":5,"cashFeePct":0,"taxPct":0,"packagingPerOrder":0.5,"logisticsPerOrder":2,"otherCostPerUnit":0}""";

    // ---------- perdas de pedidos cancelados ----------

    private static ProviderFinancials Info(Order order, decimal refunded, decimal fee, DateTime updated) =>
        new(order.PaymentProviderId, refunded >= order.Total ? "refunded" : "approved", order.Id, order.Total, order.Total - fee, refunded, "credit_card", "card", 1,
            updated, updated, updated.AddDays(14), "released", [new("mercadopago_fee", "collector", fee)]);

    private static readonly SyncOptions Options = new();

    private static async Task<PaymentFinancialRecord> Sync(FruviDbContext db, FakePaymentGateway gateway, Order order, decimal refunded, decimal fee, DateTime updated)
    {
        gateway.SetFinancials(order.PaymentProviderId, Info(order, refunded, fee, updated));
        await Reconciliation.EnsureRecordsAsync(db, gateway.Name, 20, default);
        var id = await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.OrderId == order.Id).Select(r => r.Id).FirstAsync();
        await Reconciliation.SyncAsync(db, gateway, id, Options, default);
        db.ChangeTracker.Clear();
        return await db.PaymentFinancialRecords.AsNoTracking().FirstAsync(r => r.Id == id);
    }

    /// <summary>Pedido de exatos R$ 100 (10 unidades de R$ 10, custo 6).</summary>
    private static async Task<(FruviDbContext Db, Order Order)> Hundred(Phase04GTests t, string method = "card")
    {
        var db = await t.Fresh(Banana(cost: 6m, price: 10m));
        await Policy(db, FullPolicy);
        return (db, await Sell(db, method, quantity: 10));
    }

    private static async Task Cancel(FruviDbContext db, string id, bool returned = true)
    {
        var order = await db.Orders.Include(o => o.LineItems).FirstAsync(o => o.Id == id);
        await Reservations.CancelAsync(db, order, "cliente desistiu", default);
        await db.SaveChangesAsync();
        if (returned)
            foreach (var i in await db.FinancialIssues.Where(i => i.OrderId == id && i.Kind == "cancelled_paid").ToListAsync())
                (i.Status, i.ResolvedAtUtc, i.Resolution) = ("resolved", DateTime.UtcNow, "Pix devolvido");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static readonly FinanceRanges.Range Always = new(new DateOnly(2020, 1, 1), new DateOnly(2100, 1, 1), "tudo");
    private static async Task<JsonElement> Overview(FruviDbContext db, FinanceRanges.Range? range = null) =>
        JsonSerializer.SerializeToElement(await FinanceQueries.OverviewAsync(db, range ?? FinanceRanges.Parse("30d", null, null, DateTime.UtcNow)!, "sale", default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static decimal Value(JsonElement overview, string field) => overview.GetProperty("statement").GetProperty(field).GetProperty("value").GetDecimal();
    private static string Status(JsonElement overview, string field) => overview.GetProperty("statement").GetProperty(field).GetProperty("status").GetString()!;

    [Fact]
    public async Task Pedido_de_100_devolvido_inteiro_com_taxa_de_4_da_prejuizo_de_4()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        Assert.Equal(100m, order.Total);
        await Sync(db, new FakePaymentGateway(), order, 0m, 4m, DateTime.UtcNow.AddMinutes(-5));
        await Cancel(db, order.Id);

        var o = await Overview(db);
        Assert.Equal((0m, 4m, -4m), (o.GetProperty("revenue").GetDecimal(), Value(o, "cancelledLosses"), Value(o, "operatingResult")));
        Assert.Equal(Certainty.Confirmed, Status(o, "cancelledLosses")); // devolvido por fora: a taxa não volta
        var one = await Result(db, order);
        Assert.Equal((-4m, 0m, 100m), (one.Result.Contribution.Value, one.Result.Cogs.Value, one.Result.Returns.Value));
        Assert.False(FinanceReader.IsSale(one.Order));

        // gasto que alguém confirma soma; estimativa de embalagem e entrega nunca entra sozinha
        await OrderCostRecorder.ConfirmExtrasAsync(db, order.Id, new Dictionary<string, decimal?> { ["packaging"] = 1.50m }, "caixa usada", default);
        db.ChangeTracker.Clear();
        Assert.Equal(-5.50m, Value(await Overview(db), "operatingResult"));
    }

    [Fact]
    public async Task Taxa_recuperada_depois_corrige_o_resultado_e_guarda_o_historico()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        var gateway = new FakePaymentGateway();
        await Sync(db, gateway, order, 0m, 4m, DateTime.UtcNow.AddMinutes(-9));
        await Cancel(db, order.Id, returned: false);
        Assert.Equal(Certainty.Estimated, Status(await Overview(db), "cancelledLosses")); // o dinheiro ainda não voltou

        await Sync(db, gateway, order, 100m, 4m, DateTime.UtcNow.AddMinutes(-8));
        Assert.Equal(4m, Value(await Overview(db), "cancelledLosses"));
        await Sync(db, gateway, order, 100m, 1.50m, DateTime.UtcNow.AddMinutes(-7));
        await Sync(db, gateway, order, 100m, 1.50m, DateTime.UtcNow.AddMinutes(-6)); // repetir não registra de novo

        var o = await Overview(db);
        Assert.Equal((1.50m, Certainty.Confirmed), (Value(o, "cancelledLosses"), Status(o, "cancelledLosses")));
        var loss = Assert.Single(await FinanceReader.LossesAsync(db, null, default));
        Assert.Equal((4m, 2.50m, 1.50m), (loss.FeeCharged, loss.FeeRecovered, loss.Loss.Value));
        var events = await db.FinancialEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        Assert.Equal([("gateway_refund", 100m), ("fee_adjusted", 2.50m)], events.Select(e => (e.Kind, e.Amount)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => { (await db.FinancialEvents.FirstAsync()).Amount = 0m; await db.SaveChangesAsync(); });
    }

    [Fact]
    public async Task Taxa_sem_confirmacao_nao_vira_zero_calado()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        await Cancel(db, order.Id);
        var o = await Overview(db);
        Assert.Equal(Certainty.Partial, Status(o, "cancelledLosses"));
        Assert.Equal(1, o.GetProperty("cancelled").GetProperty("waitingFee").GetInt32());
        Assert.NotEqual(Certainty.Confirmed, Status(o, "operatingResult"));
    }

    [Fact]
    public async Task Pedido_vencido_sem_pagar_nao_tem_perda()
    {
        await using var db = await Fresh(Banana());
        var order = await Sell(db);
        (order.PaymentStatus, order.PaidAtUtc) = ("pending", null);
        await db.SaveChangesAsync();
        await Cancel(db, order.Id);
        Assert.Empty(await FinanceReader.LossesAsync(db, null, default));
        Assert.Equal(0m, (await Result(db, order)).Result.Contribution.Value);
    }

    [Fact]
    public async Task Estornado_antes_de_sair_deixa_de_ser_venda_e_depois_de_entregue_continua_com_o_prejuizo_inteiro()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        await Sync(db, new FakePaymentGateway(), order, 0m, 4m, DateTime.UtcNow.AddMinutes(-5));
        var tracked = await db.Orders.FirstAsync();
        (tracked.PaymentStatus, tracked.ReleasedAtUtc) = ("refunded", DateTime.UtcNow);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Empty(await FinanceReader.LoadAsync(db, null, "sale", default));
        Assert.Equal(4m, Assert.Single(await FinanceReader.LossesAsync(db, null, default)).Loss.Value);

        tracked = await db.Orders.FirstAsync();
        (tracked.ReleasedAtUtc, tracked.Stage) = (null, OrderStage.Entregue);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Empty(await FinanceReader.LossesAsync(db, null, default));
        // mercadoria 60 + taxa 4 + embalagem 0,50 + entrega 2
        Assert.Equal(-66.50m, Assert.Single(await FinanceReader.LoadAsync(db, null, "sale", default)).Result.Contribution.Value);
    }

    // ---------- devoluções ----------

    private static async Task<int> Adjust(FruviDbContext db, Order order, decimal amount, bool settle = true)
    {
        var added = await Adjustments.AddAsync(db, order.Id, "commercial", "", amount, "teste", "", default);
        Assert.NotNull(added.Adjustment);
        if (settle) await Adjustments.CloseAsync(db, added.Adjustment.Id, "settled", "pix", default);
        db.ChangeTracker.Clear();
        return added.Adjustment.Id;
    }

    [Fact]
    public async Task Ajuste_a_mao_e_estorno_do_provedor_do_mesmo_valor_contam_uma_vez_em_todas_as_telas()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        await Adjust(db, order, 10m);
        await Sync(db, new FakePaymentGateway(), order, 10m, 4m, DateTime.UtcNow);
        Assert.Equal(10m, (await Result(db, order)).Result.Returns.Value);
        Assert.Equal(10m, (await MoneyBack.LoadAsync(db, default)).Returned.Sum(m => m.Amount));
        Assert.Equal(90m, (await Adjustments.SummaryAsync(db, order, default)).Available);
    }

    [Fact]
    public async Task Valores_diferentes_pedem_conferencia_e_a_decisao_vale_ate_chegar_dinheiro_novo()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        var gateway = new FakePaymentGateway();
        await Adjust(db, order, 6m);
        await Sync(db, gateway, order, 10m, 4m, DateTime.UtcNow.AddMinutes(-9));
        var sale = await Result(db, order);
        Assert.Equal((10m, Certainty.Partial), (sale.Result.Returns.Value, sale.Result.Contribution.Status));
        Assert.Equal(1, (await MoneyBack.LoadAsync(db, default)).Reviews);
        Assert.Equal(84m, (await Adjustments.SummaryAsync(db, order, default)).Available); // na dúvida, limita pelo maior

        Assert.Null(await RefundReader.DecideAsync(db, order.Id, false, "conferido no extrato", default));
        db.ChangeTracker.Clear();
        Assert.Equal((16m, false), ((await Result(db, order)).Result.Returns.Value, (await RefundReader.OneAsync(db, order.Id, default)).NeedsPerson));
        Assert.Null(await RefundReader.DecideAsync(db, order.Id, true, "olhei de novo: é o mesmo", default));
        db.ChangeTracker.Clear();
        Assert.Equal(10m, (await Result(db, order)).Result.Returns.Value);
        Assert.Equal(2, await db.FinancialEvents.CountAsync(e => e.Source == "manual")); // as duas decisões ficam

        await Sync(db, gateway, order, 25m, 4m, DateTime.UtcNow.AddMinutes(-5));
        Assert.True((await RefundReader.OneAsync(db, order.Id, default)).NeedsPerson);
    }

    [Fact]
    public async Task Ajuste_ainda_aberto_com_o_valor_do_estorno_pode_ser_encerrado_como_o_mesmo_dinheiro()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        var id = await Adjust(db, order, 10m, settle: false);
        await Sync(db, new FakePaymentGateway(), order, 10m, 4m, DateTime.UtcNow);
        var view = await RefundReader.OneAsync(db, order.Id, default);
        Assert.Equal((id, 10m), (Assert.Single(view.PendingIds), view.Pending));
        Assert.Null(await RefundReader.DecideAsync(db, order.Id, true, "estornei no painel", default));
        db.ChangeTracker.Clear();
        view = await RefundReader.OneAsync(db, order.Id, default);
        Assert.Equal((10m, 0m, false), (view.Result.Total, view.Pending, view.NeedsPerson));
        Assert.Equal("settled", (await db.FinancialAdjustments.FirstAsync()).Status);
    }

    [Fact]
    public async Task Cancelar_depois_de_estorno_parcial_so_promete_o_que_falta()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        await Sync(db, new FakePaymentGateway(), order, 30m, 4m, DateTime.UtcNow);
        await Cancel(db, order.Id, returned: false);
        Assert.Equal(70m, (await db.FinancialIssues.SingleAsync(i => i.Kind == "cancelled_paid")).Amount);
        Assert.Equal(70m, (await MoneyBack.LoadAsync(db, default)).Owed);
    }

    [Fact]
    public async Task Taxa_que_voltou_nao_e_descontada_duas_vezes()
    {
        var (db, order) = await Hundred(this);
        await using var _ = db;
        var gateway = new FakePaymentGateway();
        await Sync(db, gateway, order, 0m, 4m, DateTime.UtcNow.AddMinutes(-9));
        var item = (await ReturnsLedger.RequestAsync(db, order.Id, "", 20m, "fruta passada", "", default)).Item!;
        Assert.Null((await ReturnsLedger.ChangeAsync(db, item.Id, new("done", 1m, "discarded", null, null, "devolvido"), default)).Error);
        db.ChangeTracker.Clear();
        Assert.Equal(3m, (await Result(db, order)).Result.PaymentFee.Value);
        await Sync(db, gateway, order, 20m, 3m, DateTime.UtcNow.AddMinutes(-5)); // o provedor confirma a mesma recuperação
        Assert.Equal(3m, (await Result(db, order)).Result.PaymentFee.Value);
    }

    // ---------- custo que faltava ----------

    private static void History(FruviDbContext db, decimal cost, int daysAgo, string kind = "approved") =>
        db.ProductCostHistory.Add(new ProductCostHistory { ProductId = "banana-nanica", SupplierId = 1, Kind = kind, Cost = cost, Date = FinanceRanges.Day(DateTime.UtcNow).AddDays(-daysAgo), By = "teste" });

    [Fact]
    public async Task Venda_sem_custo_usa_a_prova_do_dia_e_nunca_o_custo_atual()
    {
        await using var db = await Fresh(Banana(cost: 0m, price: 10m));
        await Policy(db, FullPolicy);
        var known = await Sell(db, quantity: 3);
        var sold = await Sell(db, quantity: 1, paidAt: DateTime.UtcNow.AddDays(-10));
        History(db, 5m, 12); History(db, 9m, 2);
        await db.SaveChangesAsync();
        var product = await db.Products.FirstAsync();
        product.Cost = 9m;
        await db.SaveChangesAsync();
        await OrderCostRecorder.ConfirmCostAsync(db, known.Id, known.LineItems[0].Id, 6m, "nota 123", default);
        db.ChangeTracker.Clear();

        var coverage = (await Overview(db)).GetProperty("coverage");
        Assert.Equal((40m, 30m, 10m, 75m), (coverage.GetProperty("revenueTotal").GetDecimal(), coverage.GetProperty("revenueKnown").GetDecimal(), coverage.GetProperty("revenueUnknown").GetDecimal(), coverage.GetProperty("revenuePct").GetDecimal()));
        Assert.Equal(Certainty.Partial, Status(await Overview(db), "operatingResult"));

        var line = Assert.Single(await PendingCosts.ListAsync(db, null, default));
        Assert.Equal((sold.Id, 5m, 2), (line.OrderId, line.Evidence!.UnitCost, line.Evidence.DaysBefore));
        var wrong = await db.ProductCostHistory.Where(h => h.Cost == 9m).Select(h => h.Id).FirstAsync();
        Assert.StartsWith("Nada foi gravado", (await PendingCosts.ResolveAsync(db, [new(sold.Id, line.LineId, wrong, null, null)], "teste", default)).Error);
        Assert.Equal(new PendingCosts.Outcome(1, null), await PendingCosts.ResolveAsync(db, [new(sold.Id, line.LineId, line.Evidence.HistoryId, null, null)], "tabela do dia", default));
        db.ChangeTracker.Clear();
        var sale = await Result(db, sold);
        Assert.Equal((5m, "history", Certainty.Estimated), (sale.Entries[0].ExpectedUnitCost, sale.Entries[0].CostSource, sale.Result.Cogs.Status)); // tabela não é nota
        Assert.NotNull((await PendingCosts.ResolveAsync(db, [new(sold.Id, line.LineId, line.Evidence.HistoryId, null, null)], "de novo", default)).Error);
    }

    [Fact]
    public async Task Lote_de_custos_grava_tudo_ou_nada()
    {
        await using var db = await Fresh(Banana(cost: 0m, price: 10m));
        var a = await Sell(db);
        var b = await Sell(db);
        db.ChangeTracker.Clear();
        PendingCosts.Item I(Order o, decimal? cost, string? doc) => new(o.Id, o.LineItems[0].Id, null, cost, doc);
        Assert.NotNull((await PendingCosts.ResolveAsync(db, [I(a, 4m, "nota fiscal 10"), I(b, 4m, "")], "conferido", default)).Error);
        Assert.Equal(2, (await PendingCosts.ListAsync(db, null, default)).Count);
        Assert.Equal(2, (await PendingCosts.ResolveAsync(db, [I(a, 4m, "nota fiscal 10"), I(b, 4m, "nota fiscal 10")], "conferido", default)).Done);
        db.ChangeTracker.Clear();
        Assert.Empty(await PendingCosts.ListAsync(db, null, default));
        Assert.Equal(Certainty.Confirmed, (await Result(db, a)).Result.Cogs.Status);
    }

    [Theory]
    [InlineData("1 kg", 40, "too_old")]
    [InlineData("1 kg", -1, "no_history")]
    [InlineData("Caixa fechada", 1, "closed_box")]
    public void Sem_prova_confiavel_nao_ha_sugestao(string label, int days, string reason)
    {
        var day = new DateOnly(2026, 12, 10);
        var found = PendingCosts.Find([new ProductCostHistory { Kind = "approved", Cost = 5m, Date = day.AddDays(-days) }], label, day);
        Assert.Equal((null, reason), found);
    }

    // ---------- mesma pergunta, mesmo número ----------

    [Fact]
    public async Task Despesa_do_periodo_e_a_mesma_no_resultado_no_caixa_e_nas_respostas()
    {
        var (db, _) = await Hundred(this);
        await using var __ = db;
        var today = FinanceRanges.Day(DateTime.UtcNow);
        db.Expenses.Add(new Expense { SeriesId = "s1", Description = "Servidor", Amount = 310m, Competence = new DateOnly(today.Year, today.Month, 1), PaidDate = today, Status = "paid" });
        await db.SaveChangesAsync();
        var month = FinanceRanges.Parse("month", null, null, DateTime.UtcNow)!;
        var totals = await ExpenseTotals.LoadAsync(db, month, today, default);
        var o = await Overview(db, month);
        Assert.Equal((totals.Prorated, totals.Paid), (Value(o, "fixedExpenses"), o.GetProperty("cash").GetProperty("expensesPaid").GetDecimal()));
        var br = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var answers = await FinanceQueries.AnswersAsync(db, DateTime.UtcNow, default);
        Assert.Contains(totals.Prorated.ToString("C", br), answers.Single(a => a.Question == "Quanto gastamos?").Text);
        Assert.Contains(totals.FullMonths.ToString("C", br), answers.Single(a => a.Question == "Quanto gastamos?").Text);
        Assert.Equal(310m, JsonSerializer.SerializeToElement(await FinanceQueries.BreakevenAsync(db, DateTime.UtcNow, default)).GetProperty("fixedMonthly").GetDecimal());
    }
}
