using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Money;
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

/// <summary>Rentabilidade, conciliação, devoluções e despesas. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04B2Tests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04b2-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04b2_{Guid.NewGuid():N}";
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
        var id = $"FRV-T{Interlocked.Increment(ref _orders):0000}-{Guid.NewGuid():N}"[..16];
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

    // ---------- cenário principal ----------

    [Fact]
    public async Task Banana_pedido_antigo_guarda_o_custo_do_dia_e_o_novo_usa_o_atual()
    {
        await using var db = await Fresh(Banana(cost: 0m));
        await Policy(db, FullPolicy);
        var first = await Import(db, "Banana nanica;kg;4,50");
        Assert.Equal(1, (await Approve(db, first)).Applied);
        var product = await db.Products.FirstAsync();
        Assert.Equal(4.05m, product.Cost);
        Assert.Equal(6.08m, PurchasingMath.SuggestedSale(4.50m, 35m));
        product.Price = 6.08m;
        await db.SaveChangesAsync();

        var old = await Sell(db);
        var before = await Result(db, old);
        var oldEntry = Assert.Single(before.Entries);
        Assert.Equal((4.05m, "approved_table", 4.50m, 1m), (oldEntry.ExpectedUnitCost, oldEntry.CostSource, oldEntry.SupplierListPrice, oldEntry.CostQuantity));
        Assert.Equal(2.03m, before.Result.GrossResult.Value);
        Assert.Equal(-0.53m, before.Result.Contribution.Value); // 2,03 − 0,06 de taxa − 0,50 − 2,00

        var second = await Import(db, "Banana nanica;kg;4,80");
        var row = Assert.Single(await PriceListService.EvaluateAsync(db, second, default));
        Assert.Equal((4.32m, 6.48m), (row.NetCost, row.SuggestedPrice));
        Assert.Equal(1, (await Approve(db, second)).Applied);
        db.ChangeTracker.Clear();

        var after = await Result(db, old);
        Assert.Equal(4.05m, Assert.Single(after.Entries).ExpectedUnitCost);
        Assert.Equal((before.Result.Contribution.Value, before.Result.Cogs.Value), (after.Result.Contribution.Value, after.Result.Cogs.Value));
        var current = await db.Products.AsNoTracking().FirstAsync();
        Assert.Equal((4.32m, 6.08m, 100), (current.Cost, current.Price, current.Stock));

        var fresh = await Sell(db);
        Assert.Equal(4.32m, Assert.Single((await Result(db, fresh)).Entries).ExpectedUnitCost);
        var history = await db.ProductCostHistory.AsNoTracking().OrderBy(h => h.Id).Select(h => h.Cost).ToListAsync();
        Assert.Equal([4.05m, 4.32m], history);
        // o que o cliente recebe é o pedido, e ele não tem campo de custo
        var json = JsonSerializer.Serialize(await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstAsync(o => o.Id == old.Id));
        Assert.DoesNotContain("cost", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("supplier", json, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- conta do pedido ----------

    private static OrderEconomics One(decimal total, decimal? unitCost, decimal quantity = 1) => new()
    {
        Lines = [new(1, "p", "Produto", total, 0, unitCost, false, quantity)], Total = total,
        FeePct = 0, TaxPct = 0, PackagingEstimate = 0, LogisticsEstimate = 0, OtherCostPerUnit = 0
    };

    [Theory]
    [InlineData(10, 8, 2)]
    [InlineData(10, 10, 0)]
    [InlineData(10, 12.5, -2.5)]
    public void Lucro_zero_e_prejuizo(double total, double cost, double expected)
    {
        var result = Engine.Evaluate(One((decimal)total, (decimal)cost));
        Assert.Equal((decimal)expected, result.Contribution.Value);
        Assert.Equal(Certainty.Estimated, result.Contribution.Status);
    }

    [Fact]
    public void Custo_desconhecido_nao_vira_zero()
    {
        var result = Engine.Evaluate(One(10, null));
        Assert.Null(result.Cogs.Value);
        Assert.Null(result.GrossResult.Value);
        Assert.Null(result.Contribution.Value);
        Assert.Equal(Certainty.Pending, result.Contribution.Status);
        Assert.Contains("custo da mercadoria", result.Missing);
    }

    [Fact]
    public void Taxa_desconhecida_deixa_parcial_e_a_confirmada_substitui_a_estimada()
    {
        var partial = Engine.Evaluate(One(100, 50) with { FeePct = null });
        Assert.Null(partial.PaymentFee.Value);
        Assert.Equal((50m, Certainty.Partial), (partial.Contribution.Value, partial.Contribution.Status));

        var estimated = Engine.Evaluate(One(100, 50) with { FeePct = 5 });
        Assert.Equal((5m, Certainty.Estimated), (estimated.PaymentFee.Value, estimated.PaymentFee.Status));
        var confirmed = Engine.Evaluate(One(100, 50) with { FeePct = 5, ConfirmedFee = 4.20m });
        Assert.Equal((4.20m, Certainty.Confirmed, 45.80m), (confirmed.PaymentFee.Value, confirmed.PaymentFee.Status, confirmed.Contribution.Value));

        var installments = Engine.Evaluate(One(100, 50) with { FeePct = 5, Installments = 3, InstallmentFeePct = 2 });
        Assert.Equal(9m, installments.PaymentFee.Value);
        Assert.Null(Engine.Evaluate(One(100, 50) with { FeePct = 5, Installments = 3 }).PaymentFee.Value);
    }

    [Fact]
    public void Porcao_fracionada_pacote_e_unidade_do_produto()
    {
        Assert.Equal((0.5m, 0.5m), CostUnits.PerPortion("kg", "1 kg", "500g"));
        Assert.Equal((0.25m, 0.25m), CostUnits.PerPortion("kg", "1 kg", "250 g"));
        Assert.Equal((1m, 2m), CostUnits.PerPortion("kg", "2 kg", "2 kg"));
        Assert.Equal((0.25m, 0.5m), CostUnits.PerPortion("kg", "2 kg", "500g"));
        Assert.Equal((2m, 2m), CostUnits.PerPortion("kg", "1 kg", "2 kg · leve mais"));
        Assert.Equal(1m, CostUnits.PerPortion("un", "1 un", "1 un").Units);
        Assert.Equal(6m, CostUnits.PerPortion("un", "1 un", "6 un").Units);
        Assert.True(CostUnits.IsBox("Caixa fechada"));
    }

    [Fact]
    public async Task Peso_fracionado_cupom_promocao_e_caixa_fechada()
    {
        var boxed = Banana();
        boxed.BoxCost = 40m;

        await using var db = await Fresh(boxed);
        await Policy(db, FullPolicy);

        var half = await Sell(db, label: "500g", quantity: 3);
        var entry = Assert.Single((await Result(db, half)).Entries);
        Assert.Equal((1.5m, 1.5m, 4.05m), (entry.CostQuantity, entry.WeightKg, entry.ExpectedUnitCost));

        var withCoupon = await Sell(db, quantity: 2, coupon: 2m, delivery: 5m);
        var sale = await Result(db, withCoupon);
        var line = Assert.Single(sale.Entries);
        Assert.Equal(line.ListPrice * 2 - line.DiscountAmount, line.NetRevenue);
        Assert.Equal(2m, line.DiscountAmount);
        Assert.Equal(withCoupon.Total + 2m, sale.Result.GrossRevenue.Value);

        var campaign = new Campaign { Id = "c1", Title = "Oferta", Active = true, DiscountPct = 10, ProductIdsCsv = "banana-nanica" };
        var promo = await Sell(db, campaigns: [campaign]);
        var discounted = Assert.Single((await Result(db, promo)).Entries);
        Assert.True(discounted.DiscountAmount > 0);
        Assert.Equal(promo.LineItems[0].UnitPrice, discounted.NetRevenue);

        var box = await Sell(db, label: "Caixa fechada");
        var boxEntry = Assert.Single((await Result(db, box)).Entries);
        Assert.Equal((40m, "box", 1m), (boxEntry.ExpectedUnitCost, boxEntry.CostSource, boxEntry.CostQuantity));
    }

    [Fact]
    public async Task Pedido_antigo_fica_pendente_ate_alguem_confirmar_e_a_confirmacao_e_auditada()
    {
        await using var db = await Fresh();
        var old = new Order
        {
            Id = "FRV-ANTIGO", UserId = "c1", CustomerName = "Cliente Ficticio", Total = 6.08m, PaymentMethod = "pix", PaymentStatus = "paid",
            PaidAtUtc = DateTime.UtcNow, Stage = OrderStage.Entregue,
            LineItems = [new() { OrderId = "FRV-ANTIGO", ProductId = "banana-nanica", ProductName = "Banana Nanica", Label = "1 kg", Quantity = 1, UnitPrice = 6.08m }]
        };
        db.Orders.Add(old);
        await db.SaveChangesAsync();
        var pending = await Result(db, old);
        Assert.Empty(pending.Entries);
        Assert.False(pending.CostKnown);
        Assert.Null(pending.Result.Contribution.Value);

        var line = old.LineItems[0].Id;
        Assert.True((await OrderCostRecorder.ConfirmCostAsync(db, old.Id, line, 3.9m, "nota do box", default)).Ok);
        db.ChangeTracker.Clear();
        var confirmed = await Result(db, old);
        Assert.Equal((3.9m, Certainty.Confirmed, "confirmed"), (confirmed.Result.Cogs.Value, confirmed.Result.Cogs.Status, confirmed.Entries[0].CostSource));
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), a => a.Entity == nameof(OrderCostEntry));
        Assert.True((await OrderCostRecorder.ConfirmCostAsync(db, old.Id, 999999, 1m, "teste", default)).NotFound);
    }

    // ---------- conciliação ----------

    private static ProviderFinancials Info(Order order, decimal? net, DateTime updated, string release = "pending", params (string Type, decimal Amount)[] fees) =>
        new(order.PaymentProviderId, "approved", order.Id, order.Total, net, 0m, "credit_card", "card", 1, updated, updated, updated.AddDays(14), release,
            fees.Select(f => new GatewayFeeClassifier.Fee(f.Type, "collector", f.Amount)).ToList());

    private static async Task<int> RecordFor(FruviDbContext db, Order order)
    {
        await Reconciliation.EnsureRecordsAsync(db, "fake", 100, default);
        return await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.OrderId == order.Id).Select(r => r.Id).SingleAsync();
    }

    private static async Task<PaymentFinancialRecord> Sync(FruviDbContext db, FakePaymentGateway gateway, int id)
    {
        await Reconciliation.SyncAsync(db, gateway, id, new SyncOptions(), default);
        db.ChangeTracker.Clear();
        return await db.PaymentFinancialRecords.AsNoTracking().Include(r => r.Components).FirstAsync(r => r.Id == id);
    }

    [Fact]
    public async Task Taxa_confirmada_substitui_estimada_sem_duplicar_e_aviso_velho_nao_sobrescreve()
    {
        await using var db = await Fresh(Banana(price: 100m));
        await Policy(db, FullPolicy);
        var order = await Sell(db, method: "card");
        Assert.Equal((5m, Certainty.Estimated), ((await Result(db, order)).Result.PaymentFee.Value, (await Result(db, order)).Result.PaymentFee.Status));

        var gateway = new FakePaymentGateway();
        var id = await RecordFor(db, order);
        var now = DateTime.UtcNow;
        // duas tarifas de valor igual são duas tarifas
        gateway.SetFinancials(order.PaymentProviderId, Info(order, 96m, now, "pending", ("mercadopago_fee", 2m), ("financing_fee", 2m)));
        var record = await Sync(db, gateway, id);
        Assert.Equal(("confirmed", 4m, 96m, 2), (record.Status, record.FeeAmount, record.NetAmount, record.Components.Count));
        Assert.Equal(("pending", (DateTime?)null), (record.ReleaseStatus, record.SettledAtUtc));
        record = await Sync(db, gateway, id);
        Assert.Equal((4m, 2), (record.FeeAmount, record.Components.Count));
        var sale = await Result(db, order);
        Assert.Equal((4m, Certainty.Confirmed), (sale.Result.PaymentFee.Value, sale.Result.PaymentFee.Status));

        gateway.SetFinancials(order.PaymentProviderId, Info(order, 50m, now.AddHours(-1), "pending", ("mercadopago_fee", 50m)));
        Assert.Equal(4m, (await Sync(db, gateway, id)).FeeAmount);

        gateway.SetFinancials(order.PaymentProviderId, Info(order, 96m, now.AddHours(1), "released", ("mercadopago_fee", 2m), ("financing_fee", 2m)));
        record = await Sync(db, gateway, id);
        Assert.Equal("released", record.ReleaseStatus);
        Assert.NotNull(record.SettledAtUtc);
        Assert.Equal(1, await db.PaymentFinancialRecords.CountAsync());
    }

    [Fact]
    public async Task Sem_lista_de_tarifas_ou_com_tarifa_estranha_pede_revisao()
    {
        await using var db = await Fresh(Banana(price: 100m));
        var order = await Sell(db, method: "card");
        var gateway = new FakePaymentGateway();
        var id = await RecordFor(db, order);
        gateway.SetFinancials(order.PaymentProviderId, Info(order, 95m, DateTime.UtcNow));
        var record = await Sync(db, gateway, id);
        Assert.Equal(("review", (decimal?)null, 95m), (record.Status, record.FeeAmount, record.NetAmount)); // não deduz 5

        gateway.SetFinancials(order.PaymentProviderId, Info(order, 95m, DateTime.UtcNow.AddMinutes(1), "pending", ("taxa_nova", 5m)));
        Assert.Equal("review", (await Sync(db, gateway, id)).Status);
        gateway.SetFinancials(order.PaymentProviderId, Info(order, 90m, DateTime.UtcNow.AddMinutes(2), "pending", ("mercadopago_fee", 5m)));
        record = await Sync(db, gateway, id);
        Assert.Equal(("review", (decimal?)null), (record.Status, record.FeeAmount)); // bruto − tarifa não bate com o líquido

        Assert.True(await Reconciliation.ConfirmManuallyAsync(db, id, 5m, 95m, false, "extrato", default));
        gateway.SetFinancials(order.PaymentProviderId, null);
        record = await Sync(db, gateway, id);
        Assert.Equal(("confirmed", 5m, "manual"), (record.Status, record.FeeAmount, record.Source));
    }

    [Fact]
    public async Task Duas_conciliacoes_ao_mesmo_tempo_criam_um_registro_so()
    {
        await using var db = await Fresh(Banana(price: 100m));
        var order = await Sell(db);
        var gateway = new FakePaymentGateway();
        gateway.SetFinancials(order.PaymentProviderId, Info(order, 99m, DateTime.UtcNow, "pending", ("mercadopago_fee", 1m)));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = Actor();
            await Reconciliation.EnsureRecordsAsync(own, "fake", 100, default);
        }));
        var id = await db.PaymentFinancialRecords.AsNoTracking().Select(r => r.Id).SingleAsync();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = Actor();
            await Reconciliation.SyncAsync(own, gateway, id, new SyncOptions(), default);
        }));
        Assert.Equal(1, await db.PaymentFeeComponents.CountAsync());
    }

    // ---------- impacto de uma tabela nova ----------

    [Fact]
    public async Task Impacto_da_tabela_nova_usa_o_vendido_em_30_dias()
    {
        var maca = new Product { Id = "maca", Name = "Maca Gala", Unit = "1 kg", SaleMode = "kg", Cost = 4.50m, Price = 9m, ImgKey = "maca", Stock = 10 };
        await using var db = await Fresh(Banana(cost: 4.05m), maca);
        await Sell(db, quantity: 6);
        await Sell(db, label: "2 kg");
        await Sell(db, quantity: 50, paidAt: DateTime.UtcNow.AddDays(-45)); // fora da janela
        await Sell(db, productId: "maca", quantity: 3);

        var list = await Import(db, "Banana nanica;kg;5,00\nMaca gala;kg;5,00"); // líquido 4,50
        var json = JsonSerializer.SerializeToElement(await FinanceQueries.ImpactAsync(db, list.Id, DateTime.UtcNow, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var item = Assert.Single(json.GetProperty("items").EnumerateArray().ToList()); // maçã não mudou de custo
        Assert.Equal(("banana-nanica", 4.05m, 4.50m, 8m, -3.60m),
            (item.GetProperty("productId").GetString(), item.GetProperty("before").GetDecimal(), item.GetProperty("after").GetDecimal(),
             item.GetProperty("units30d").GetDecimal(), item.GetProperty("monthly").GetDecimal()));
        Assert.Equal((-3.60m, 3), (json.GetProperty("monthly").GetDecimal(), json.GetProperty("sample").GetProperty("orders").GetInt32()));

        await Approve(db, list);
        db.ChangeTracker.Clear();
        var after = JsonSerializer.SerializeToElement(await FinanceQueries.ImpactAsync(db, list.Id, DateTime.UtcNow, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(-3.60m, after.GetProperty("monthly").GetDecimal()); // aprovada: compara com o custo anterior
        Assert.Null(await FinanceQueries.ImpactAsync(db, 999999, DateTime.UtcNow, default));
    }

    // ---------- atualização automática em segundo plano ----------

    private FinancialSyncSweeper Sweeper(IPaymentGateway gateway, params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddScoped<FruviDbContext>(_ => New());
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value)).Build();
        return new FinancialSyncSweeper(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), gateway, config, NullLogger<FinancialSyncSweeper>.Instance);
    }

    [Fact]
    public async Task Varredura_cria_o_registro_e_confirma_a_tarifa_sozinha()
    {
        await using var db = await Fresh(Banana(price: 100m));
        var order = await Sell(db);
        var gateway = new FakePaymentGateway();
        gateway.SetFinancials(order.PaymentProviderId, Info(order, 99m, DateTime.UtcNow, "released", ("mercadopago_fee", 1m)));
        await Sweeper(gateway).SweepAsync(default);
        await Sweeper(gateway).SweepAsync(default); // nada pendente: não repete
        var record = await db.PaymentFinancialRecords.AsNoTracking().SingleAsync();
        Assert.Equal(("confirmed", 1m, "released", 1), (record.Status, record.FeeAmount, record.ReleaseStatus, record.Attempts));
    }

    [Fact]
    public async Task Varredura_espera_para_tentar_de_novo_e_para_no_limite()
    {
        await using var db = await Fresh(Banana(price: 100m));
        var order = await Sell(db);
        var gateway = new FakePaymentGateway();
        gateway.SetFinancials(order.PaymentProviderId, null);
        var sweeper = Sweeper(gateway, ("Finance:SyncMaxAttempts", "2"));
        await sweeper.SweepAsync(default);
        await sweeper.SweepAsync(default); // ainda no intervalo de espera
        var record = await db.PaymentFinancialRecords.AsNoTracking().SingleAsync();
        Assert.Equal(("unavailable", 1), (record.Status, record.Attempts));
        Assert.True(record.NextAttemptAtUtc > DateTime.UtcNow);

        for (var i = 0; i < 3; i++)
        {
            await db.PaymentFinancialRecords.Where(r => r.NextAttemptAtUtc != null)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.NextAttemptAtUtc, DateTime.UtcNow.AddMinutes(-1)));
            await sweeper.SweepAsync(default);
        }
        record = await db.PaymentFinancialRecords.AsNoTracking().SingleAsync();
        Assert.Equal((2, (DateTime?)null), (record.Attempts, record.NextAttemptAtUtc));
    }

    [Fact]
    public async Task Varredura_respeita_o_lote_e_cria_a_despesa_do_mes_sem_provedor()
    {
        await using var db = await Fresh(Banana(price: 100m));
        await Sell(db);
        await Sell(db);
        await Sell(db);
        var month = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        db.Expenses.Add(new Expense { SeriesId = "aluguel", Description = "Aluguel (teste)", Amount = 100m, Competence = month.AddMonths(-1), Recurrence = "monthly" });
        await db.SaveChangesAsync();

        await Sweeper(new MercadoPagoGateway(new HttpClient(), new ConfigurationBuilder().Build())).SweepAsync(default); // sem chave: não consulta
        Assert.Equal(0, await db.PaymentFinancialRecords.CountAsync());
        Assert.Equal(2, await db.Expenses.CountAsync());

        await Sweeper(new FakePaymentGateway(), ("Finance:SyncBatch", "2")).SweepAsync(default);
        Assert.Equal(2, await db.PaymentFinancialRecords.CountAsync());
        Assert.Equal(2, await db.Expenses.CountAsync()); // a despesa não duplica
    }

    [Fact]
    public async Task Varredura_desligada_nao_roda()
    {
        await using var db = await Fresh();
        var sweeper = Sweeper(new FakePaymentGateway(), ("Finance:SyncIntervalSeconds", "0"));
        await sweeper.StartAsync(default);
        await sweeper.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sweeper.ExecuteTask.IsCompletedSuccessfully);
    }

    [Fact]
    public void Leitura_da_resposta_do_Mercado_Pago()
    {
        var doc = JsonDocument.Parse("""
            {"id":123,"status":"approved","external_reference":"FRV-1","transaction_amount":100.0,"transaction_amount_refunded":0,
             "installments":2,"payment_type_id":"credit_card","payment_method_id":"visa","date_approved":"2026-12-20T10:00:00.000-04:00",
             "money_release_date":"2027-01-03T10:00:00.000-04:00","transaction_details":{"net_received_amount":93.5},
             "fee_details":[{"type":"mercadopago_fee","fee_payer":"collector","amount":4.5},{"type":"financing_fee","fee_payer":"payer","amount":3}]}
            """);
        var data = MercadoPagoFinancials.Read(doc.RootElement)!;
        Assert.Equal((100m, 93.5m, "credit_card", 2, "unknown"), (data.Gross, data.Net, data.PaymentType, data.Installments, data.ReleaseStatus));
        var fees = GatewayFeeClassifier.Classify(data.Fees);
        Assert.Equal((4.5m, false), (fees.OurCost, fees.NeedsReview));
        Assert.Null(MercadoPagoFinancials.Read(JsonDocument.Parse("""{"status":"approved"}""").RootElement));
    }

    // ---------- devoluções ----------

    [Fact]
    public async Task Devolucao_parcial_e_integral_contam_uma_vez_e_nao_passam_do_recebido()
    {
        await using var db = await Fresh(Banana(price: 10m));
        await Policy(db, FullPolicy);
        var order = await Sell(db, quantity: 2);
        Assert.NotNull((await ReturnsLedger.RequestAsync(db, order.Id, "banana-nanica", 25m, "tudo e mais", "k0", default)).Error);
        var requested = (await ReturnsLedger.RequestAsync(db, order.Id, "banana-nanica", 8m, "veio amassada", "k1", default)).Item!;
        Assert.Equal(requested.Id, (await ReturnsLedger.RequestAsync(db, order.Id, "banana-nanica", 8m, "veio amassada", "k1", default)).Item!.Id);
        var sale = await Result(db, order);
        Assert.Equal((0m, 8m), (sale.Result.Returns.Value, sale.ReturnsProjected));

        var pending = await ReturnsLedger.ChangeAsync(db, requested.Id, new("pending", null, null, null, null, "aceito"), default);
        Assert.NotNull(pending.Item!.AdjustmentId);
        db.ChangeTracker.Clear();
        var done = await ReturnsLedger.ChangeAsync(db, requested.Id, new("done", 0.1m, "recovered", 4.05m, null, "devolvido"), default);
        Assert.Equal("done", done.Item!.State);
        db.ChangeTracker.Clear();
        sale = await Result(db, order);
        Assert.Equal((8m, 0m), (sale.Result.Returns.Value, sale.ReturnsProjected));
        Assert.Equal(4.05m, sale.Result.Cogs.Value); // 8,10 − 4,05 recuperado
        Assert.Equal(100, (await db.Products.AsNoTracking().FirstAsync()).Stock);
        Assert.NotNull((await ReturnsLedger.ChangeAsync(db, requested.Id, new("rejected", null, null, null, null, "tarde"), default)).Error);
        Assert.NotNull((await ReturnsLedger.RequestAsync(db, order.Id, "", 12.01m, "resto", "k2", default)).Error);

        // estorno integral avisado pelo provedor não soma com o ajuste já devolvido
        var stored = await db.Orders.FirstAsync(o => o.Id == order.Id);
        stored.PaymentStatus = "refunded";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(20m, (await Result(db, order)).Result.Returns.Value);
    }

    // ---------- despesas, ponto de equilíbrio e datas ----------

    private static Expenses.Input Expense(string description, decimal amount, DateOnly month, string recurrence = "none", bool inOrders = false, string category = "servidor") =>
        new(description, category, amount, month.ToString("yyyy-MM"), null, null, recurrence, "", "", null, inOrders, null, null, null);

    [Fact]
    public async Task Despesa_mensal_nasce_uma_vez_por_mes_guarda_historico_e_para_quando_cancelada()
    {
        await using var db = await Fresh();
        var today = FinanceRanges.Day(DateTime.UtcNow);
        var start = new DateOnly(today.Year, today.Month, 1).AddMonths(-3);
        var created = (await Expenses.CreateAsync(db, Expense("Servidor", 50m, start, "monthly"), default)).Item!;
        Assert.True((await Expenses.CreateAsync(db, Expense("Servidor", 50m, start), default)).Conflict);

        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var own = Actor();
            await Expenses.EnsureRecurringAsync(own, today, default);
        }));
        Assert.Equal(4, await db.Expenses.CountAsync());
        Assert.Equal(0, await Expenses.EnsureRecurringAsync(db, today, default));

        var last = await db.Expenses.AsNoTracking().OrderByDescending(x => x.Competence).FirstAsync();
        var cancel = new Expenses.Input(null, null, null, null, null, null, null, null, null, "cancelled", null, null, "contrato encerrado", last.Version);
        Assert.Equal("cancelled", (await Expenses.UpdateAsync(db, last.Id, cancel, default)).Item!.Status);
        Assert.Equal(0, await Expenses.EnsureRecurringAsync(db, today.AddMonths(2), default));
        db.ChangeTracker.Clear();
        Assert.True((await Expenses.UpdateAsync(db, last.Id, cancel, default)).Conflict);

        var edit = new Expenses.Input(null, null, 60m, null, null, today.ToString("yyyy-MM-dd"), null, null, null, null, null, null, "reajuste", created.Version);
        var edited = (await Expenses.UpdateAsync(db, created.Id, edit, default)).Item!;
        Assert.Equal((60m, "paid", "Servidor"), (edited.Amount, edited.Status, edited.Description));
        Assert.Equal(2, await db.ExpenseRevisions.CountAsync(r => r.ExpenseId == created.Id));
    }

    [Fact]
    public async Task Despesa_ja_contada_no_pedido_fica_fora_e_sem_custo_o_resumo_nao_mostra_zero()
    {
        await using var db = await Fresh();
        var today = FinanceRanges.Day(DateTime.UtcNow);
        var month = new DateOnly(today.Year, today.Month, 1);
        await Expenses.CreateAsync(db, Expense("Servidor", 310m, month), default);
        await Expenses.CreateAsync(db, Expense("Embalagem", 900m, month, inOrders: true, category: "embalagens"), default);
        var old = new Order
        {
            Id = "FRV-SEMCUSTO", UserId = "c1", CustomerName = "Cliente Ficticio", Total = 6.08m, PaymentMethod = "pix", PaymentStatus = "paid",
            PaidAtUtc = DateTime.UtcNow, Stage = OrderStage.Separacao,
            LineItems = [new() { OrderId = "FRV-SEMCUSTO", ProductId = "banana-nanica", ProductName = "Banana Nanica", Label = "1 kg", Quantity = 1, UnitPrice = 6.08m }]
        };
        db.Orders.Add(old);
        await db.SaveChangesAsync();

        var overview = JsonSerializer.SerializeToElement(await FinanceQueries.OverviewAsync(db, FinanceRanges.Parse("month", null, null, DateTime.UtcNow)!, "sale", default));
        var statement = overview.GetProperty("statement");
        Assert.Equal(JsonValueKind.Null, statement.GetProperty("Contribution").GetProperty("Value").ValueKind);
        Assert.Equal(JsonValueKind.Null, statement.GetProperty("Cogs").GetProperty("Value").ValueKind);
        var expected = Math.Round(310m * today.Day / DateTime.DaysInMonth(today.Year, today.Month), 2, MidpointRounding.AwayFromZero);
        Assert.Equal(expected, statement.GetProperty("FixedExpenses").GetProperty("Value").GetDecimal());
        Assert.Equal(1, overview.GetProperty("coverage").GetProperty("pendingCost").GetInt32());

        var answers = await FinanceQueries.AnswersAsync(db, DateTime.UtcNow, default);
        Assert.Equal(16, answers.Count); // 04G: mais duas perguntas (pedidos cancelados e despesas pagas)
        Assert.Contains(answers, a => a.Question == "Quanto sobrou hoje?" && a.Status == Certainty.Pending);
    }

    [Fact]
    public void Ponto_de_equilibrio_so_projeta_com_dados_confiaveis()
    {
        Assert.Null(Breakeven.Project(1000, 500, 2000, 2, 26, 0).RequiredRevenue);
        Assert.Null(Breakeven.Project(1000, -50, 2000, 10, 26, 0).RequiredRevenue);
        Assert.Null(Breakeven.Project(1000, 0, 2000, 10, 26, 0).OrdersPerMonth);
        Assert.Null(Breakeven.Project(0, 500, 2000, 10, 26, 0).RequiredRevenue);
        var ok = Breakeven.Project(1000, 250, 1000, 10, 25, 100);
        Assert.Equal((4000m, 40, 2, 900m), (ok.RequiredRevenue, ok.OrdersPerMonth, ok.OrdersPerDay, ok.Remaining));
        Assert.Null(Breakeven.Project(1000, 250, 1000, 10, null, 0).OrdersPerDay);
    }

    [Fact]
    public void Virada_do_dia_segue_Sao_Paulo()
    {
        var late = new DateTime(2027, 1, 1, 2, 30, 0, DateTimeKind.Utc); // 23h30 de 31/12 em São Paulo
        Assert.Equal(new DateOnly(2026, 12, 31), FinanceRanges.Day(late));
        Assert.Equal(new DateOnly(2027, 1, 1), FinanceRanges.Day(late.AddHours(1)));
        var now = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 12, 31), FinanceRanges.Parse("yesterday", null, null, now)!.From);
        Assert.Equal(new DateOnly(2027, 1, 1), FinanceRanges.Parse("month", null, null, now)!.From);
        Assert.Equal(7, FinanceRanges.Parse("7d", null, null, now)!.Days);
        Assert.Null(FinanceRanges.Parse("custom", new DateOnly(2027, 2, 1), new DateOnly(2027, 1, 1), now));
        Assert.Equal(100m, FinanceRanges.Prorate(310m, new DateOnly(2027, 1, 1), new(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 10), "")));
    }

    [Fact]
    public async Task Pagamento_na_entrega_so_conta_depois_de_aceito_e_o_banco_reaberto_mantem_tudo()
    {
        var order = default(Order)!;
        await using (var db = await Fresh())
        {
            await Policy(db, FullPolicy);
            order = await Sell(db, method: "none");
            var stored = await db.Orders.FirstAsync(o => o.Id == order.Id);
            stored.Stage = OrderStage.Novo;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            Assert.Empty(await FinanceReader.LoadAsync(db, null, "sale", default));
        }
        SqliteConnection.ClearAllPools();
        await using var again = Actor();
        await again.Database.MigrateAsync();
        var accepted = await again.Orders.FirstAsync(o => o.Id == order.Id);
        accepted.Stage = OrderStage.Separacao;
        await again.SaveChangesAsync();
        var sale = Assert.Single(await FinanceReader.LoadAsync(again, null, "sale", default));
        Assert.Equal((0m, 4.05m), (sale.Result.PaymentFee.Value, sale.Entries[0].ExpectedUnitCost));
        Assert.Empty(await FinanceReader.LoadAsync(again, null, "delivery", default));
    }

    // ---------- política ----------

    [Fact]
    public async Task Politica_nova_nao_apaga_o_que_nao_veio_e_o_limite_de_aumento_nao_marca_sozinho()
    {
        await using var db = await Fresh(Banana(cost: 4.05m));
        await Policy(db, """{"pixFeePct":1.5,"costIncreaseLimitPct":5}""");
        await Policy(db, """{"cardFeePct":4}""");
        var policy = await db.CommercialPolicies.AsNoTracking().FirstAsync();
        Assert.Equal((1.5m, 4m, 35m, 25m), (policy.PixFeePct, policy.CardFeePct, policy.SurchargeOnListPct, policy.FloorMarkupPct));
        await Policy(db, """{"pixFeePct":null}""");
        Assert.Null((await db.CommercialPolicies.AsNoTracking().FirstAsync()).PixFeePct);
        foreach (var bad in new[] { """{"taxa":1}""", """{"operatingDaysPerMonth":40}""", """{"maxDiscountPct":101}""", """{"surchargeOnListPct":null}""" })
            Assert.NotNull(PurchasingMath.Patch(new CommercialPolicy(), JsonDocument.Parse(bad).RootElement));

        await Approve(db, await Import(db, "Banana nanica;kg;4,50"));
        var up = await Import(db, "Banana nanica;kg;4,95"); // +10%, acima do limite de 5%
        var row = Assert.Single(await PriceListService.EvaluateAsync(db, up, default));
        Assert.Contains("over_limit", row.Flags);
        Assert.Equal((true, false), (row.Approvable, row.AutoSelect));
    }
}
