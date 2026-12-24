using System.Text.Json;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Catalog;
using Fruvi.Api.Money;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Api.Pricing;
using Fruvi.Api.Suppliers;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Fase 04H: venda sob demanda, disponibilidade, demanda do dia, trocas e dinheiro atrasado. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04HTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04h-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04h_{Guid.NewGuid():N}";
    private static readonly IPricingEngine Pricing = new FruviPricingEngine();
    private static int _n;
    private int _supplier;
    private const string Day = "2026-12-24";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private DbContextOptions<T> Options<T>() where T : DbContext => Postgres is null
        ? new DbContextOptionsBuilder<T>().UseSqlite($"Data Source={_file};Default Timeout=30").Options
        : new DbContextOptionsBuilder<T>().UseNpgsql(new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString()).Options;

    private FruviDbContext New() => Postgres is null ? new SqliteFruviDbContext(Options<SqliteFruviDbContext>()) : new PostgresFruviDbContext(Options<PostgresFruviDbContext>());

    private FruviDbContext Actor()
    {
        var db = New();
        (db.ActorId, db.Actor) = ("u1", "equipe: teste");
        return db;
    }

    private async Task<FruviDbContext> Fresh()
    {
        await using var db = New();
        await TestDb.PrepareAsync(db);
        db.Products.AddRange(
            new Product { Id = "banana", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Cost = 4m, Price = 6m, ImgKey = "banana", Stock = 0, TrackStock = true },
            new Product { Id = "kiwi", Name = "Kiwi", Unit = "500 g", SaleMode = "un", Cost = 8m, Price = 12m, ImgKey = "kiwi" },
            new Product { Id = "coco", Name = "Coco Verde", Unit = "10 un", SaleMode = "un", Cost = 30m, Price = 45m, ImgKey = "coco" },
            new Product { Id = "manga", Name = "Manga Palmer", Unit = "1 kg", SaleMode = "kg", Cost = 5m, Price = 9m, ImgKey = "manga" });
        var s = new Supplier { Name = "Fornecedor Teste", DefaultDiscountPct = 10 };
        db.Suppliers.Add(s);
        db.UserProfiles.Add(new UserProfile { Id = "forn", Name = "Fornecedor Teste", Email = "f@teste.fruvi.dev" });
        db.AppConfigSettings.Add(new AppConfigSetting());
        await db.SaveChangesAsync();
        _supplier = s.Id;
        return Actor();
    }

    public void Dispose()
    {
        if (Postgres is null) { SqliteConnection.ClearAllPools(); try { File.Delete(_file); } catch (IOException) { } return; }
        using var db = New();
        NpgsqlConnection.ClearAllPools();
        db.Database.EnsureDeleted();
    }

    private async Task<Product> P(string id) { await using var db = New(); return await db.Products.AsNoTracking().FirstAsync(p => p.Id == id); }

    private static Dictionary<string, Product> Map(params Product[] p) => p.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);

    private async Task<string> Sell((string Id, string Label, int Qty)[] items, string method = "pix", string status = "paid", OrderStage stage = OrderStage.Agendado, decimal coupon = 0m, string slot = "s1", string day = Day, string user = "c1")
    {
        await using var db = New();
        var id = $"FRV-H{Interlocked.Increment(ref _n):00000}";
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id);
        var lines = items.Select(i => new OrderLineItem { OrderId = id, ProductId = i.Id, ProductName = products[i.Id].Name, Label = i.Label, Quantity = i.Qty, UnitPrice = Pricing.ResolveLinePrice(products[i.Id], i.Label, []).UnitPrice }).ToList();
        var subtotal = lines.Sum(l => l.UnitPrice * l.Quantity);
        db.Orders.Add(new Order
        {
            Id = id, UserId = user, CustomerName = "Marina Souza", Address = "Rua Sigilosa, 120", DeliveryWindow = "24/12 · 08h às 13h", DeliveryDate = day, DeliverySlotId = slot,
            Subtotal = subtotal, CouponDiscount = coupon, Total = subtotal - coupon, PaymentMethod = method, PaymentStatus = status, PaidAtUtc = status == "paid" ? DateTime.UtcNow : null,
            PaymentProviderId = method == "none" ? "" : "9" + id, Stage = stage, LineItems = lines
        });
        await db.SaveChangesAsync();
        var order = await db.Orders.Include(o => o.LineItems).FirstAsync(o => o.Id == id);
        await OrderCostRecorder.RecordAsync(db, order, products, Pricing, default);
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Order> O(string id) { await using var db = New(); return await db.Orders.AsNoTracking().Include(o => o.LineItems).FirstAsync(o => o.Id == id); }
    private async Task<int> LineOf(string order, string product) => (await O(order)).LineItems.First(l => l.ProductId == product).Id;
    private async Task<JsonElement> Read(bool costs = true, string day = Day) { await using var db = New(); return JsonSerializer.SerializeToElement(await Demand.DayAsync(db, day, costs, default), Web); }
    private static JsonElement Group(JsonElement day, string product, string? measure = null) => day.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("productId").GetString() == product && (measure is null || g.GetProperty("measure").GetString() == measure));
    private static decimal N(JsonElement e, string name) => e.GetProperty(name).GetDecimal();

    // ---------- sob demanda ----------

    [Fact]
    public async Task Sob_demanda_vende_com_contagem_zero_sem_baixa_e_sem_reposicao()
    {
        await using var db = await Fresh();
        Assert.True(Supply.Out(await P("banana"), DateTime.UtcNow)); // estoque próprio zerado: continua como sempre foi
        Assert.Equal(4, await Supply.SetModeAsync(db, "on_demand", default));
        var banana = await P("banana");
        Assert.False(Supply.Out(banana, DateTime.UtcNow));

        await using var buy = New();
        var line = new OrderLineItem { ProductId = "banana", Label = "5 kg", Quantity = 40 };
        Assert.Null(await StockControl.TakeAsync(buy, Map(banana), [line], default));
        Assert.Equal(0, line.StockMilli);
        await StockControl.ReturnAsync(buy, new Order { LineItems = [line] }, default);
        Assert.Equal(0, (await P("banana")).StockMilli);
    }

    [Fact]
    public async Task Ligar_sob_demanda_mostra_antes_nao_apaga_a_contagem_e_da_para_voltar()
    {
        await using var db = await Fresh();
        await db.Products.Where(p => p.Id == "manga").ExecuteUpdateAsync(s => s.SetProperty(p => p.TrackStock, true).SetProperty(p => p.StockMilli, 7000));
        var (current, changes, total, exceptions) = await Supply.PreviewAsync(db, "on_demand", default);
        Assert.Equal(("own", 4, 4, 0), (current, changes.Count, total, exceptions));
        Assert.Contains(changes, c => c.Id == "banana" && c.Effect.StartsWith("Volta a vender"));
        Assert.False((await P("banana")).OnDemand); // só olhar não muda
        await Supply.SetModeAsync(db, "on_demand", default);
        Assert.Equal(7000, (await P("manga")).StockMilli);
        await Supply.SetModeAsync(db, "own", default);
        var manga = await P("manga");
        Assert.Equal((false, 7000), (manga.OnDemand, manga.StockMilli));
        Assert.True(Supply.Out(await P("banana"), DateTime.UtcNow));
    }

    [Fact]
    public async Task Excecao_por_produto_vale_mais_que_a_regra_da_loja_e_o_novo_ja_nasce_certo()
    {
        await using var db = await Fresh();
        Assert.Null(await Supply.SetProductModeAsync(db, ["banana"], "own", "tenho em casa", default));
        await Supply.SetModeAsync(db, "on_demand", default);
        Assert.Equal((false, true), ((await P("banana")).OnDemand, (await P("kiwi")).OnDemand));
        await using var other = Actor();
        other.Products.Add(new Product { Id = "novo", Name = "Novo", Unit = "1 kg", Price = 5m });
        await other.SaveChangesAsync();
        Assert.True((await P("novo")).OnDemand);

        // um pedido com os dois modos: só o contado dá baixa
        await db.Products.Where(p => p.Id == "banana").ExecuteUpdateAsync(s => s.SetProperty(p => p.StockMilli, 3000));
        var lines = new List<OrderLineItem> { new() { ProductId = "banana", Label = "1 kg", Quantity = 2 }, new() { ProductId = "kiwi", Label = "500 g", Quantity = 9 } };
        await using var buy = New();
        Assert.Null(await StockControl.TakeAsync(buy, Map(await P("banana"), await P("kiwi")), lines, default));
        Assert.Equal((2000, 0, 1000), (lines[0].StockMilli, lines[1].StockMilli, (await P("banana")).StockMilli));
        Assert.NotNull(await StockControl.TakeAsync(buy, Map(await P("banana")), [new OrderLineItem { ProductId = "banana", Label = "2 kg", Quantity = 1 }], default));
    }

    // ---------- disponibilidade ----------

    [Fact]
    public async Task Situacoes_do_produto_bloqueiam_so_o_que_devem()
    {
        await using var db = await Fresh();
        await Supply.SetModeAsync(db, "on_demand", default);
        var now = DateTime.UtcNow;
        Assert.Null(await Supply.SetAsync(db, ["banana", "manga"], new(Supply.Unavailable, Reason: "Chuva na roça"), "equipe: teste", default));
        Assert.Null(await Supply.SetAsync(db, ["kiwi"], new(Supply.Consult, Reason: "Confirmar antes"), "equipe: teste", default));
        Assert.True(Supply.Out(await P("banana"), now) && Supply.Out(await P("manga"), now));
        var kiwi = await P("kiwi");
        Assert.False(Supply.Out(kiwi, now));
        var view = JsonSerializer.SerializeToElement(PublicProduct.View(kiwi, 10), Web);
        Assert.True(view.GetProperty("consult").GetBoolean());
        foreach (var hidden in new[] { "availabilityNote", "availabilityBy", "availableMilli", "supplyMode", "onDemand", "cost", "markupPct", "stockMilli" })
            Assert.False(view.TryGetProperty(hidden, out _), hidden);
        Assert.Null(await Supply.SetAsync(db, ["banana"], new(Supply.Available), "equipe: teste", default));
        Assert.False(Supply.Out(await P("banana"), now));

        Assert.Equal("Escreva o motivo.", Supply.Check(new(Supply.Unavailable), now));
        Assert.NotNull(Supply.Check(new("qualquer", Reason: "x"), now));
        Assert.NotNull(Supply.Check(new(Supply.Limited, Reason: "pouco"), now));
        Assert.NotNull(Supply.Check(new(Supply.Unavailable, UntilUtc: now.AddMinutes(-1), Reason: "x"), now));
        Assert.StartsWith("Tem produto que não existe", await Supply.SetAsync(db, ["banana", "sumiu"], new(Supply.Unavailable, Reason: "x"), "e", default));
        Assert.False(Supply.Out(await P("banana"), now)); // ou todos, ou nenhum

        var history = JsonSerializer.SerializeToElement(await Supply.HistoryAsync(db, "banana", default), Web);
        Assert.Equal(2, history.EnumerateArray().Count(h => h.GetProperty("after").TryGetProperty("availability", out _)));
        Assert.Contains(history.EnumerateArray(), h => h.GetProperty("reason").GetString() == "Chuva na roça" && h.GetProperty("by").GetString() == "equipe: teste");
    }

    [Fact]
    public async Task Aviso_vencido_volta_a_vender_e_aparece_para_conferir()
    {
        await using var db = await Fresh();
        await Supply.SetModeAsync(db, "on_demand", default);
        await Supply.SetAsync(db, ["banana"], new(Supply.Unavailable, UntilUtc: DateTime.UtcNow.AddHours(1), Reason: "Volta mais tarde"), "e", default);
        await db.Products.Where(p => p.Id == "banana").ExecuteUpdateAsync(s => s.SetProperty(p => p.AvailableUntilUtc, DateTime.UtcNow.AddMinutes(-1)));
        Assert.False(Supply.Out(await P("banana"), DateTime.UtcNow));
        await using var read = New();
        var panel = JsonSerializer.SerializeToElement(await Supply.PanelAsync(read, default), Web);
        Assert.Contains(panel.GetProperty("checks").EnumerateArray(), c => c.GetProperty("kind").GetString() == "expired" && c.GetProperty("productId").GetString() == "banana");
    }

    [Fact]
    public async Task Quantidade_limitada_nao_vende_a_mais_com_compras_juntas_e_so_volta_para_o_mesmo_aviso()
    {
        await using var db = await Fresh();
        await Supply.SetModeAsync(db, "on_demand", default);
        await Supply.SetAsync(db, ["banana"], new(Supply.Limited, 10m, Reason: "Só 10 kg"), "e", default);
        var banana = await P("banana");
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var buy = New();
            var line = new OrderLineItem { ProductId = "banana", Label = "2 kg", Quantity = 1 };
            return (Failed: await Supply.TakeAsync(buy, Map(banana), [line], default), line);
        }));
        Assert.Equal(5, results.Count(r => r.Failed is null));
        Assert.Equal(0, (await P("banana")).AvailableMilli);
        Assert.True(Supply.Out(await P("banana"), DateTime.UtcNow));

        var bought = results.Where(r => r.Failed is null).Select(r => r.line).ToList();
        await using var back = New();
        await Supply.ReturnAsync(back, new Order { LineItems = [bought[0]] }, default);
        Assert.Equal(2000, (await P("banana")).AvailableMilli);
        await Supply.SetAsync(db, ["banana"], new(Supply.Limited, 4m, Reason: "Novo número"), "e", default);
        await Supply.ReturnAsync(back, new Order { LineItems = [bought[1]] }, default); // pedido do aviso antigo
        Assert.Equal(4000, (await P("banana")).AvailableMilli);
    }

    [Fact]
    public async Task Produto_fora_da_tabela_completa_vira_pendencia_e_nunca_sai_sozinho()
    {
        await using var db = await Fresh();
        await Supply.SetModeAsync(db, "on_demand", default);
        db.SupplierItems.AddRange(new SupplierItem { SupplierId = _supplier, ProductId = "banana", Key = "banana" }, new SupplierItem { SupplierId = _supplier, ProductId = "kiwi", Key = "kiwi" });
        var list = new PriceList { SupplierId = _supplier, Scope = "full", TableDate = new(2026, 12, 23) };
        db.PriceLists.Add(list);
        await db.SaveChangesAsync();
        db.PriceListLines.Add(new PriceListLine { PriceListId = list.Id, ProductId = "banana" });
        await db.SaveChangesAsync();
        await Supply.ReviewTableAsync(db, list, default);
        await Supply.ReviewTableAsync(db, list, default);
        await db.SaveChangesAsync();
        var check = Assert.Single(await db.SupplyChecks.AsNoTracking().ToListAsync());
        Assert.Equal(("kiwi", "missing_table", "open"), (check.ProductId, check.Kind, check.Status));
        Assert.False(Supply.Out(await P("kiwi"), DateTime.UtcNow));
        Assert.Null(await Supply.DecideAsync(db, check.Id, Supply.Unavailable, "equipe: teste", default));
        Assert.True(Supply.Out(await P("kiwi"), DateTime.UtcNow));
        Assert.Equal("Outra pessoa já resolveu essa pendência.", await Supply.DecideAsync(db, check.Id, "keep", "e", default));
    }

    // ---------- demanda ----------

    [Fact]
    public async Task Cem_pedidos_somam_certo_sem_misturar_apresentacoes()
    {
        await using var db = await Fresh();
        for (var i = 0; i < 100; i++)
            await Sell(i % 2 == 0 ? [("banana", "500g", 1), ("kiwi", "500 g", 2)] : [("banana", "2 kg", 1), ("coco", "10 un", 1)]);
        var day = await Read();
        Assert.Equal((125m, "kg"), (N(Group(day, "banana"), "confirmed"), Group(day, "banana").GetProperty("measure").GetString()));
        Assert.Equal((100m, "500 g"), (N(Group(day, "kiwi"), "confirmed"), Group(day, "kiwi").GetProperty("measure").GetString()));
        Assert.Equal((50m, "10 un"), (N(Group(day, "coco"), "confirmed"), Group(day, "coco").GetProperty("measure").GetString()));
        Assert.Equal((100, 0), (day.GetProperty("totals").GetProperty("confirmedOrders").GetInt32(), day.GetProperty("totals").GetProperty("waitingPix").GetInt32()));
        // 125 kg x 4 + 100 x 8 + 50 x 30
        Assert.Equal(2800m, day.GetProperty("totals").GetProperty("money").GetProperty("expected").GetDecimal());
        Assert.Equal(JsonValueKind.Null, (await Read(costs: false)).GetProperty("totals").GetProperty("money").ValueKind);

        var (list, error) = await Demand.CreateListAsync(db, Day, _supplier, default);
        Assert.Null(error);
        Assert.Equal(200, list!.Items.Count);
        await using var read = New();
        var sheet = (await Demand.SheetAsync(read, list.Id, default))!;
        Assert.Contains("• Banana Nanica: 125 kg", sheet.Message);
        Assert.Contains("• Kiwi: 100 × 500 g", sheet.Message);
        Assert.Contains("• Coco Verde: 50 × 10 un", sheet.Message);
    }

    [Fact]
    public async Task Previsto_confirmado_e_fora_da_demanda()
    {
        await using var db = await Fresh();
        await Sell([("banana", "1 kg", 1)]);
        await Sell([("banana", "1 kg", 2)], status: "pending", stage: OrderStage.Novo);
        await Sell([("banana", "1 kg", 4)], "card", "pending", OrderStage.Novo);
        await Sell([("banana", "1 kg", 8)], "none", "none", OrderStage.Novo);
        await Sell([("banana", "1 kg", 16)], "none", "none");
        await Sell([("banana", "1 kg", 32)], status: "expired", stage: OrderStage.Recusado);
        await Sell([("banana", "1 kg", 64)], status: "refunded", stage: OrderStage.Recusado);
        var g = Group(await Read(), "banana");
        Assert.Equal((17m, 14m, 2m, 4m, 8m), (N(g, "confirmed"), N(g, "forecast"), N(g, "waitingPix"), N(g, "waitingCard"), N(g, "waitingCash")));
        Assert.Equal((0m, 17m), (N(g, "asked"), N(g, "missing")));
        var (list, _) = await Demand.CreateListAsync(db, Day, _supplier, default);
        Assert.Equal(17, list!.Items.Sum(i => i.Quantity));
    }

    [Fact]
    public async Task Segunda_lista_leva_so_a_diferenca_e_avisa_o_que_nao_separar()
    {
        await using var db = await Fresh();
        var a = await Sell([("banana", "1 kg", 3), ("kiwi", "500 g", 1)]);
        var (first, _) = await Demand.CreateListAsync(db, Day, _supplier, default);
        Assert.Equal(1, first!.Number);
        var again = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ => { await using var x = Actor(); return await Demand.CreateListAsync(x, Day, _supplier, default); }));
        Assert.All(again, r => Assert.Null(r.List)); // repetir não pede outra vez

        await Sell([("banana", "1 kg", 2)]);
        await db.Orders.Where(o => o.Id == a).ExecuteUpdateAsync(s => s.SetProperty(o => o.Stage, OrderStage.Recusado));
        var (second, _) = await Demand.CreateListAsync(db, Day, _supplier, default);
        Assert.Equal([-3, -1, 2], second!.Items.Select(i => i.Quantity).Order());
        await using var read = New();
        var sheet = (await Demand.SheetAsync(read, second.Id, default))!;
        Assert.Contains("*Não separar mais*", sheet.Message);
        var g = Group(await Read(), "banana");
        Assert.Equal((2m, 2m, 0m), (N(g, "confirmed"), N(g, "asked"), N(g, "missing")));

        Assert.Equal("Anule primeiro a lista mais nova.", await Demand.CloseListAsync(db, first.Id, "void", default));
        Assert.Null(await Demand.CloseListAsync(db, second.Id, "void", default));
        Assert.Equal(2m, N(Group(await Read(), "banana"), "missing"));
    }

    [Fact]
    public async Task Lista_do_fornecedor_nao_leva_dado_do_cliente_nem_dinheiro_e_planilha_nao_executa_formula()
    {
        await using var db = await Fresh();
        await db.Products.Where(p => p.Id == "kiwi").ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "=HYPERLINK(\"x\")"));
        await Sell([("banana", "5 kg (-5%)", 1), ("kiwi", "500 g", 1)]);
        var (list, _) = await Demand.CreateListAsync(db, Day, _supplier, default);
        await using var read = New();
        var sheet = (await Demand.SheetAsync(read, list!.Id, default))!;
        var all = JsonSerializer.Serialize(sheet) + Demand.Csv(sheet);
        foreach (var hidden in new[] { "Souza", "Sigilosa", "R$", "-5%", "ost", "argin" }) Assert.DoesNotContain(hidden, all);
        Assert.Contains("Marina", all);
        Assert.Contains("'=HYPERLINK", Demand.Csv(sheet));
        Assert.DoesNotContain(";=HYPERLINK", Demand.Csv(sheet));
    }

    [Fact]
    public async Task Estoque_proprio_aparece_mas_nao_e_pedido()
    {
        await using var db = await Fresh();
        var id = await Sell([("banana", "1 kg", 3)]);
        await db.OrderLineItems.Where(l => l.OrderId == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.StockMilli, 3000));
        var g = Group(await Read(), "banana");
        Assert.Equal((3m, 3m, 0m), (N(g, "confirmed"), N(g, "own"), N(g, "missing")));
        Assert.Null((await Demand.CreateListAsync(db, Day, _supplier, default)).List);
    }

    // ---------- falta e troca ----------

    private async Task<int> Shortage(FruviDbContext db, string order, string product, string reason = "Acabou", int? has = null)
    {
        Assert.Null(await OrderChanges.ReportAsync(db, order, await LineOf(order, product), reason, has, default));
        await using var read = New();
        var line = await LineOf(order, product);
        return (await read.SupplierShortages.AsNoTracking().FirstAsync(f => f.OrderLineItemId == line)).Id;
    }

    [Fact]
    public async Task Troca_so_vale_com_o_sim_do_cliente_e_devolve_a_diferenca_uma_vez()
    {
        await using var db = await Fresh();
        var id = await Sell([("coco", "10 un", 1), ("banana", "1 kg", 1)]);
        await Shortage(db, id, "coco");
        var (change, problem) = await OrderChanges.ProposeAsync(db, id, new(await LineOf(id, "coco"), "manga", "2 kg", 2, "Acabou"), Pricing, default);
        Assert.Null(problem);
        Assert.Equal((34.2m, 10.8m, 0m), (change!.Total, change.Refund, change.Absorbed));
        var line = (await O(id)).LineItems.First(l => l.ProductId == "coco");
        Assert.Null(line.ChangedProductId);
        Assert.Equal("Substituição solicitada", Group(await Read(), "coco").GetProperty("orders")[0].GetProperty("status").GetString());

        Assert.Equal("not_found", (await OrderChanges.AnswerAsync(db, change.Id, true, "app", "", "outro-cliente", default))!.Code);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ => { await using var x = Actor(); await OrderChanges.AnswerAsync(x, change.Id, true, "app", "", "c1", default); }));
        line = (await O(id)).LineItems.First(l => l.ProductId == "coco");
        Assert.Equal(("coco", "Coco Verde", 1, "manga", "2 kg", 2), (line.ProductId, line.ProductName, line.Quantity, line.ChangedProductId!, line.ChangedLabel!, line.ChangedQuantity!.Value));
        await using var read = New();
        var back = Assert.Single(await read.FinancialAdjustments.AsNoTracking().Where(a => a.OrderId == id).ToListAsync());
        Assert.Equal((10.8m, "substitution", "pending"), (back.Amount, back.Kind, back.Status));
        var entry = await read.OrderCostEntries.AsNoTracking().FirstAsync(e => e.OrderLineItemId == line.Id);
        Assert.Equal(("manga", 4m, 5m, 45m), (entry.ProductId, entry.CostQuantity, entry.ExpectedUnitCost!.Value, entry.NetRevenue));
        var saved = await read.OrderChanges.AsNoTracking().FirstAsync();
        Assert.Equal((30m, 20m, "app"), (saved.FromCost!.Value, saved.Cost!.Value, saved.Channel));
        Assert.Equal("kept", (await read.SupplierShortages.AsNoTracking().FirstAsync()).Status);
        var sale = (await FinanceReader.OneAsync(read, id, default))!;
        Assert.Contains(sale.Result.Lines, l => l.ProductId == "manga");
        Assert.DoesNotContain(sale.Result.Lines, l => l.ProductId == "coco");
    }

    [Fact]
    public async Task Troca_mais_cara_nao_e_cobrada_e_recusa_mantem_o_pedido()
    {
        await using var db = await Fresh();
        var id = await Sell([("banana", "1 kg", 1)]);
        var before = (await O(id)).Total;
        await Shortage(db, id, "banana");
        var (no, _) = await OrderChanges.ProposeAsync(db, id, new(await LineOf(id, "banana"), "coco", "10 un", 1, null), Pricing, default);
        Assert.Equal((0m, 39m), (no!.Refund, no.Absorbed));
        Assert.DoesNotContain("bsorbed", JsonSerializer.Serialize(OrderChanges.ForCustomer(no)));
        Assert.Equal("waiting", (await OrderChanges.ProposeAsync(db, id, new(await LineOf(id, "banana"), "kiwi", "500 g", 1, null), Pricing, default)).Problem!.Code);
        Assert.Null(await OrderChanges.AnswerAsync(db, no.Id, false, "whatsapp", "não quer coco", null, default));
        Assert.Null((await O(id)).LineItems[0].ChangedProductId);
        Assert.Equal("open", (await db.SupplierShortages.AsNoTracking().FirstAsync()).Status); // falta continua para a equipe resolver

        var (yes, _) = await OrderChanges.ProposeAsync(db, id, new(await LineOf(id, "banana"), "coco", "10 un", 1, null), Pricing, default);
        Assert.Null(await OrderChanges.AnswerAsync(db, yes!.Id, true, "phone", "aceitou", null, default));
        Assert.Equal(before, (await O(id)).Total);
        Assert.Empty(await db.FinancialAdjustments.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Mandar_menos_devolve_so_a_parte_e_tirar_depois_devolve_o_resto()
    {
        await using var db = await Fresh();
        var id = await Sell([("kiwi", "500 g", 4), ("banana", "1 kg", 1)], coupon: 5.4m); // 48 + 6 = 54, cupom de 10%
        var f = await Shortage(db, id, "kiwi", "Tem menos que o pedido", 3);
        Assert.Equal("Parcialmente atendido", Group(await Read(), "kiwi").GetProperty("orders")[0].GetProperty("status").GetString());
        Assert.NotNull(await OrderChanges.ReduceAsync(db, f, 4, default));
        Assert.Null(await OrderChanges.ReduceAsync(db, f, 3, default));
        Assert.Equal(10.8m, (await db.FinancialAdjustments.AsNoTracking().SingleAsync()).Amount);
        Assert.Equal(3m, N(Group(await Read(), "kiwi"), "confirmed"));
        var cost = await db.OrderCostEntries.AsNoTracking().FirstAsync(e => e.ProductId == "kiwi");
        Assert.Equal((3m, 3), (cost.CostQuantity, cost.Quantity));

        f = await Shortage(db, id, "kiwi");
        Assert.Null(await SupplierPortal.DecidirAsync(db, f, true, default));
        var back = await db.FinancialAdjustments.AsNoTracking().ToListAsync();
        Assert.Equal(43.2m, back.Sum(a => a.Amount)); // tudo que foi pago pelo kiwi, nem um centavo a mais
        Assert.Contains(await db.SupplyChecks.AsNoTracking().ToListAsync(), c => c.ProductId == "kiwi" && c.Kind == "supplier_out");
    }

    [Fact]
    public async Task Custo_que_muda_depois_nao_mexe_no_que_ja_foi_vendido()
    {
        await using var db = await Fresh();
        var id = await Sell([("banana", "1 kg", 10)]);
        await db.Products.Where(p => p.Id == "banana").ExecuteUpdateAsync(s => s.SetProperty(p => p.Cost, 9m).SetProperty(p => p.Price, 14m));
        var g = Group(await Read(), "banana").GetProperty("money");
        Assert.Equal((40m, 60m, 20m), (N(g, "expected"), N(g, "revenue"), N(g, "margin")));
        Assert.Null((await OrderCostRecorder.ConfirmCostAsync(db, id, await LineOf(id, "banana"), 4.5m, "nota", default)).Error);
        g = Group(await Read(), "banana").GetProperty("money");
        Assert.Equal((40m, 45m, -5m, 15m), (N(g, "expected"), N(g, "confirmed"), N(g, "impact"), N(g, "margin")));
    }

    // ---------- cupom ----------

    [Theory]
    [InlineData("10,20,30", 0, 6, "1", "0,6,0")]
    [InlineData("10,20,30", 6, 5, "0,2", "2.25,2,6.75")]
    [InlineData("0.99,0.99,0.99,0.99", 0, 0.02, "0,1,2,3", "0.01,0,0.01,0")]
    [InlineData("33.33,33.33,33.34", 10, 0, "0,1,2", "3.33,3.34,3.33")]
    public void Rateio_do_cupom_fecha_em_centavos_e_so_nos_itens_dele(string lines, decimal auto, decimal coupon, string eligible, string expected)
    {
        static List<decimal> D(string s) => s.Split(',').Select(x => decimal.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var chosen = D(eligible).Select(x => (int)x).ToHashSet();
        var r = DiscountShares.Split(D(lines), auto, coupon, chosen.Contains);
        Assert.Equal(auto + coupon, r.Sum());
        Assert.Equal(D(expected), r);
        Assert.All(r, v => Assert.True(v >= 0m));
    }

    [Fact]
    public async Task Simulador_respeita_o_limite_de_uso_do_cupom()
    {
        await using var db = await Fresh();
        db.Coupons.Add(new Coupon { Code = "UM", Type = "pct", Value = 0.1m, Active = true, MaxUses = 2, CreatedAtUtc = DateTime.UtcNow.AddDays(-1), ProductIdsCsv = "coco" });
        await db.SaveChangesAsync();
        PromotionSimulator.Request Req() => new([new("coco", "10 un"), new("kiwi", "500 g")], CouponCode: "UM");
        var (open, _) = await PromotionSimulator.RunAsync(db, Pricing, Req(), default);
        Assert.Equal((40.5m, 12m), (open!.Lines[0].Price, open.Lines[1].Price)); // só o coco tem desconto
        Assert.Contains(open.Notes, n => n.Contains("restam 2 usos") && n.Contains("9,00"));
        db.CouponUses.AddRange(new CouponUse { OrderId = "a", Code = "UM", UserId = "c1" }, new CouponUse { OrderId = "b", Code = "UM", UserId = "c2" });
        await db.SaveChangesAsync();
        var (closed, _) = await PromotionSimulator.RunAsync(db, Pricing, Req(), default);
        Assert.Equal(0m, closed!.Discount);
        Assert.Contains("Este cupom já foi todo usado.", closed.Notes);
    }

    [Fact]
    public async Task Cupom_fixo_sem_minimo_mostra_o_estrago_e_nao_entrega_a_folga_real()
    {
        await using var db = await Fresh();
        var open = new Coupon { Code = "DEZ", Type = "fixed", Value = 10m, Active = true };
        // com custo cadastrado, a trava de cada produto já segura o cupom
        var held = await OpenCoupon.ImpactAsync(db, Pricing, open, default);
        Assert.Equal((0, 0, 40m), (held.Free, held.Unprotected, held.SuggestedMinimum));
        Assert.All(held.Examples, e => Assert.True(e.Pays >= e.Price * 0.65m));
        // sem custo a margem é desconhecida, mas o cupom leva no máximo 25%: nada sai de graça
        foreach (var p in await db.Products.Where(p => p.Id == "banana" || p.Id == "kiwi").ToListAsync()) p.Cost = 0m;
        await db.SaveChangesAsync();
        var loose = await OpenCoupon.ImpactAsync(db, Pricing, open, default);
        Assert.Equal((0, 2), (loose.Free, loose.Unprotected));
        Assert.All(loose.Examples, e => Assert.True(e.Pays >= e.Price * 0.75m - 0.01m));
        var cap = PublicProduct.DiscountCaps([], [open], 0);
        Assert.Equal(100, cap("kiwi", 12m));
        Assert.Equal(27, cap("caro", 160m)); // 15% por peso, depois 10 de 80, e um ponto de sobra: antes entregava 100
    }

    // ---------- pago fora do prazo ----------

    [Fact]
    public async Task Pix_atrasado_nunca_some_e_so_refaz_o_pedido_se_ainda_couber()
    {
        await using var db = await Fresh();
        await Supply.SetModeAsync(db, "on_demand", default);
        var id = await Sell([("banana", "1 kg", 2)], stage: OrderStage.Recusado, day: "2020-01-01");
        await db.Orders.Where(o => o.Id == id).ExecuteUpdateAsync(s => s.SetProperty(o => o.ReleasedAtUtc, DateTime.UtcNow));
        db.FinancialIssues.Add(new FinancialIssue { OrderId = id, Kind = "late_payment", Amount = 12m, ProviderPaymentId = "p1", Status = "open" });
        await db.SaveChangesAsync();
        Assert.Single(await LatePayments.OpenAsync(db, default));
        Assert.Empty((await Read(day: "2020-01-01")).GetProperty("groups").EnumerateArray()); // sem demanda ativa
        await Supply.SetAsync(db, ["banana"], new(Supply.Unavailable, Reason: "acabou"), "e", default);
        var refused = await LatePayments.ReopenAsync(db, id, null, null, false, default);
        Assert.Equal((false, "limits", 2), (refused.Ok, refused.Code, refused.Problems!.Count)); // dia que passou e fruta que acabou
        Assert.Equal("open", (await db.FinancialIssues.AsNoTracking().SingleAsync()).Status);
        Assert.Equal((OrderStage.Recusado, "paid"), ((await O(id)).Stage, (await O(id)).PaymentStatus));
    }

    [Fact]
    public void Ovos_sao_unidades_e_nunca_quilos_na_tabela_do_fornecedor()
    {
        foreach (var text in new[] { "Ovos;Bandeja 30 ovos;15,30", "Ovos;30 ovos;15,30" })
        {
            var line = TableText.FromRows(TableText.Split(text, ';'))[0];
            Assert.Equal((30m, "un"), (line.Content, line.ContentUnit));
        }
        var tray = TableText.FromRows(TableText.Split("Ovos;Bandeja 30 ovos;15,30", ';'))[0];
        Assert.Equal((15.30m, ""), Pair(TableText.Convert(tray.Price!.Value, tray.Unit, tray.Content, tray.ContentUnit, TableText.ProductPackaging("Bandeja 30 ovos", "un"))));
        Assert.Equal("unit_mismatch", TableText.Convert(15.30m, tray.Unit, tray.Content, tray.ContentUnit, TableText.ProductPackaging("1 kg", "kg")).Problem);

        static (decimal?, string) Pair(TableText.Converted c) => (c.Price, c.Problem);
    }

    [Fact]
    public void Taxa_do_pior_caso_inclui_pagar_na_entrega()
    {
        var policy = new CommercialPolicy { PixFeePct = 1m, CardFeePct = 4m };
        Assert.Equal((4m, "cartão"), (PricingCosts.From(policy, 50m, 0m).FeePct, PricingCosts.From(policy, 50m, 0m).FeeSource));
        policy.CashFeePct = 6m;
        Assert.Equal((6m, "na entrega"), (PricingCosts.From(policy, 50m, 0m).FeePct, PricingCosts.From(policy, 50m, 0m).FeeSource));
        policy.CardFeePct = null;
        Assert.Null(PricingCosts.From(policy, 50m, 0m).FeePct); // falta uma: continua desconhecida
    }
}
