using Fruvi.Algorithms.Catalog;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Catalog;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Money;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Fase 04G: vitrines pelas vendas, peso vendido, calendário de entrega e trava de desconto pública. O que passa por HTTP está em scripts/test-loja-operacao.py.</summary>
public sealed class Phase04GStoreTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04gs-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04gs_{Guid.NewGuid():N}";
    private static readonly string[] Ids = ["a", "b", "c", "d", "e"];
    private static Product[] Goods => Ids.Select(id => new Product { Id = id, Name = "Produto " + id, Unit = "1 un", SaleMode = "un", Category = "frutas", Price = 10, Active = true }).ToArray();

    private FruviDbContext New() => Postgres is null
        ? new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options)
        : new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString()).Options);

    private async Task<FruviDbContext> Fresh(params Product[] products)
    {
        await using (var setup = New())
        {
            await TestDb.PrepareAsync(setup);
            setup.Products.AddRange(products);
            await setup.SaveChangesAsync();
        }
        var db = New();
        (db.ActorId, db.Actor) = ("u1", "equipe: teste");
        return db;
    }

    public void Dispose()
    {
        if (Postgres is null)
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(_file); } catch (IOException) { /* some na limpeza do sistema */ }
            return;
        }
        using var db = New();
        NpgsqlConnection.ClearAllPools();
        db.Database.EnsureDeleted();
    }

    // ---------- ranking ----------
    private static BestSellers.Sold S(string order, string product, string measure, decimal q) => new(order, product, measure, q);

    [Fact]
    public void Ranking_por_pedidos_nao_deixa_quilo_competir_com_unidade()
    {
        var sold = new[] { S("1", "melancia", "kg", 40), S("2", "alface", "un", 1), S("3", "alface", "un", 1), S("3", "ovo", "un", 90) };

        Assert.Equal(["alface", "ovo", "melancia"], BestSellers.Rank(sold, "orders").OrderByDescending(r => r.Orders).ThenBy(r => r.ProductId == "melancia").Select(r => r.ProductId));
        Assert.Equal("alface", BestSellers.Rank(sold, "orders")[0].ProductId);
        Assert.Equal(["melancia"], BestSellers.Rank(sold, "kg").Select(r => r.ProductId));
        Assert.Equal(["ovo", "alface"], BestSellers.Rank(sold, "units").Select(r => r.ProductId));
    }

    [Fact]
    public void Mesmo_pedido_com_duas_linhas_conta_uma_vez_e_devolvido_nao_conta()
    {
        var rows = BestSellers.Rank([S("1", "a", "kg", 1), S("1", "a", "kg", 2), S("2", "b", "kg", 0), S("3", "b", "kg", 1)], "orders");

        Assert.Equal([("a", 1, 3m), ("b", 1, 1m)], rows.Select(r => (r.ProductId, r.Orders, r.Quantity)));
    }

    // ---------- medida vendida ----------
    [Theory]
    [InlineData("kg", "1 kg", "3 kg", 3.0, null, 1, "kg", 3.0, null)]
    [InlineData("un", "Maço", "Maço", null, 2.0, 2, "maco", 2.0, null)]
    [InlineData("un", "Bandeja 500g", "Bandeja 500g", null, 3.0, 3, "bandeja", 3.0, 1.5)]
    [InlineData("un", "10 un", "10 un", null, 2.0, 2, "un", 20.0, null)]
    [InlineData("un", "1 un", "1 un", null, 4.0, 4, "un", 4.0, null)]
    public void Cada_venda_fica_na_medida_em_que_saiu(string mode, string unit, string label, double? kg, double? cost, int quantity, string measure, double expected, double? pack)
    {
        var got = SoldQuantities.Measure(mode, unit, label, (decimal?)kg, (decimal?)cost, quantity);

        Assert.Equal((measure, (decimal)expected, (decimal?)pack), got);
    }

    [Fact]
    public void Caixa_fechada_nao_vira_quilo()
    {
        Assert.Equal(("caixa", 2m, (decimal?)null), SoldQuantities.Measure("kg", "1 kg", "Caixa fechada", null, 2m, 2));
    }

    // ---------- calendário ----------
    private static readonly DeliverySlot[] Slots =
    [
        new() { Id = "manha", Label = "07h–09h", StartHour = 7, Capacity = 10, CutoffMinutes = 120, Active = true, SortOrder = 1 },
        new() { Id = "almoco", Label = "11h–13h", StartHour = 11, Capacity = 5, CutoffMinutes = 120, Active = true, SortOrder = 2 },
        new() { Id = "tarde", Label = "17h–19h", StartHour = 17, Capacity = 8, CutoffMinutes = 60, Active = false, SortOrder = 3 }
    ];
    private static DeliveryPlan Plan(DeliveryCalendar? c = null, params DeliveryException[] days) => new(c ?? new DeliveryCalendar(), days, Slots);
    private static readonly DateTime Wednesday = new(2026, 12, 16, 10, 0, 0);

    [Fact]
    public void Sem_mexer_no_calendario_a_loja_continua_como_era()
    {
        Assert.Equal(DeliveryRules.BusinessDays(Wednesday.Date, 5), Plan().NextDays(Wednesday));
        Assert.Equal(["manha", "almoco"], Plan().SlotsOf(new DateTime(2026, 12, 17)).Select(s => s.Slot.Id));
        Assert.Equal("de segunda a sábado", Plan().WeekText);
    }

    [Fact]
    public void Feriado_sozinho_nao_fecha_a_loja()
    {
        Assert.Contains(DeliveryPlan.Holidays(2026), h => h.Day == new DateTime(2026, 12, 25));
        Assert.True(Plan().Opens(new DateTime(2026, 12, 25)));
    }

    [Theory]
    [InlineData(2026, 4, 3)]
    [InlineData(2027, 3, 26)]
    [InlineData(2028, 4, 14)]
    public void Sexta_feira_santa_cai_no_dia_certo(int year, int month, int day) =>
        Assert.Contains(DeliveryPlan.Holidays(year), h => h.Name == "Sexta-feira Santa" && h.Day == new DateTime(year, month, day));

    [Fact]
    public void Dia_bloqueado_sai_da_lista_e_domingo_especial_entra_com_seus_horarios()
    {
        var plan = Plan(null, new DeliveryException { Date = "2026-12-17", Kind = "closed" }, new DeliveryException { Date = "2026-12-20", Kind = "open", Slots = "tarde=3" });

        Assert.Equal([18, 19, 20, 21, 22], plan.NextDays(Wednesday).Select(d => d.Day));
        var (slot, capacity) = Assert.Single(plan.SlotsOf(new DateTime(2026, 12, 20)));
        Assert.Equal(("tarde", 3), (slot.Id, capacity));
    }

    [Fact]
    public void Antecedencia_e_hora_limite_fecham_o_dia_seguinte()
    {
        var calendar = new DeliveryCalendar { MinLeadDays = 1, OrderUntilMinutes = 18 * 60 };
        Assert.Equal(17, Plan(calendar).NextDays(Wednesday)[0].Day);
        Assert.Equal(18, Plan(calendar).NextDays(Wednesday.Date.AddHours(18))[0].Day);

        calendar = new DeliveryCalendar { MinLeadDays = 2 };
        Assert.Equal(18, Plan(calendar).NextDays(Wednesday)[0].Day);
    }

    [Fact]
    public void Limite_proprio_do_dia_vale_mais_que_a_regra()
    {
        var plan = Plan(null, new DeliveryException { Date = "2026-12-19", Kind = "open", OrderUntil = "2026-12-16T09:00" });
        Assert.DoesNotContain(plan.NextDays(Wednesday), d => d.Day == 19);
        Assert.Contains(plan.NextDays(Wednesday.Date.AddHours(8)), d => d.Day == 19);
    }

    [Fact]
    public void Mudanca_que_deixa_pedido_de_fora_aparece_com_o_motivo()
    {
        DeliveryPlan.Booked B(string id, string date, string slot) => new(id, "Cliente", date, slot);
        var booked = new[] { B("A", "2026-12-17", "manha"), B("B", "2026-12-18", "almoco"), B("C", "2026-12-18", "almoco"), B("D", "2026-12-19", "almoco"), B("E", "2026-12-21", "manha") };
        var plan = Plan(null, new DeliveryException { Date = "2026-12-17", Kind = "closed" }, new DeliveryException { Date = "2026-12-18", Kind = "open", Slots = "almoco=1" }, new DeliveryException { Date = "2026-12-19", Kind = "open", Slots = "manha=9" });

        Assert.Equal([("closed_day", "A"), ("over_capacity", "C"), ("closed_slot", "D")], plan.Conflicts(booked).Select(c => (c.Reason, Assert.Single(c.Orders).Id)));
        Assert.Empty(Plan().Conflicts(booked));
    }

    // ---------- vitrines ----------
    private static async Task SellAsync(FruviDbContext db, int orders, params string[] products)
    {
        for (var i = 0; i < orders; i++)
        {
            var o = new Order { Id = $"FRV-V{i:000}", UserId = "u", PaymentStatus = "paid", Stage = OrderStage.Entregue, CreatedAtUtc = DateTime.UtcNow.AddDays(-1), Total = 10 * products.Length };
            // o primeiro produto entra em todos os pedidos, o segundo em todos menos um, e assim por diante
            foreach (var (id, n) in products.Select((p, n) => (p, n))) if (i >= n) o.LineItems.Add(new OrderLineItem { ProductId = id, ProductName = id, Label = "1 un", Quantity = 1, UnitPrice = 10 });
            db.Orders.Add(o);
        }
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(19, false)]
    [InlineData(25, true)]
    public async Task So_diz_mais_vendidos_com_pedidos_suficientes(int orders, bool real)
    {
        await using var db = await Fresh(Goods);
        await SellAsync(db, orders, Ids);

        var best = await Shelves.RankAsync(db, await Shelves.SettingsAsync(db, default), DateTime.UtcNow, default);

        Assert.Equal((orders, real), (best.Orders, best.Real));
        Assert.Equal(Ids, best.Rows.Select(r => r.ProductId));
    }

    [Fact]
    public async Task Pedido_cancelado_e_estornado_nao_entram_no_ranking()
    {
        await using var db = await Fresh(Goods);
        await SellAsync(db, 25, Ids);
        var all = await db.Orders.OrderBy(o => o.Id).ToListAsync();
        foreach (var o in all.Take(4)) o.PaymentStatus = "refunded";
        foreach (var o in all.Skip(4).Take(3)) o.Stage = OrderStage.Recusado;
        await db.SaveChangesAsync();

        var best = await Shelves.RankAsync(db, await Shelves.SettingsAsync(db, default), DateTime.UtcNow, default);

        Assert.Equal((18, false), (best.Orders, best.Real));
    }

    [Fact]
    public async Task Vitrine_mudada_por_duas_pessoas_avisa_a_segunda_e_fica_no_historico()
    {
        await using var db = await Fresh(Goods);
        var first = await Shelves.SaveAsync(db, new Shelves.Change(1, "editorial", null, null, null, null, [.. Ids], null), default);
        var second = await Shelves.SaveAsync(db, new Shelves.Change(1, null, null, 60, null, null, null, null), default);
        var unknown = await Shelves.SaveAsync(db, new Shelves.Change(first.Saved!.Version, null, null, null, null, null, null, ["nao-existe"]), default);

        Assert.Null(first.Error);
        Assert.True(second.Conflict);
        Assert.NotNull(unknown.Error);
        Assert.True(await db.AuditEntries.AnyAsync(a => a.Entity == "Storefront"));
    }

    // ---------- peso vendido ----------
    [Fact]
    public async Task Peso_separa_as_medidas_e_desconta_o_que_voltou()
    {
        await using var db = await Fresh();
            db.Orders.Add(new Order
            {
                Id = "FRV-PESO", PaymentStatus = "paid", Stage = OrderStage.Entregue, CreatedAtUtc = DateTime.UtcNow, Subtotal = 60, Total = 60,
                LineItems = [new() { ProductId = "w-kg", ProductName = "Tomate", Label = "4 kg", Quantity = 1, UnitPrice = 40 }, new() { ProductId = "w-maco", ProductName = "Couve", Label = "Maço", Quantity = 4, UnitPrice = 5 }]
            });
            db.Products.AddRange(new Product { Id = "w-kg", Name = "Tomate", Unit = "1 kg", SaleMode = "kg", Category = "legumes", Price = 10 }, new Product { Id = "w-maco", Name = "Couve", Unit = "Maço", SaleMode = "un", Category = "folhas", Price = 5 });
            db.FinancialAdjustments.Add(new FinancialAdjustment { OrderId = "FRV-PESO", ProductId = "w-kg", Kind = "weight", Amount = 10, Status = "settled", RequestKey = "k1" });
            await db.SaveChangesAsync();

        var report = await WeightReport.BuildAsync(db, FinanceRanges.Parse("7d", null, null, DateTime.UtcNow)!, "sale", null, null, default);

        var kg = report.Totals.Single(t => t.Measure == "kg");
        var bunch = report.Totals.Single(t => t.Measure == "maco");
        Assert.Equal((3m, 30m, 10m), (kg.Quantity, kg.Revenue, kg.PerUnit));
        Assert.Equal((4m, 20m, 5m), (bunch.Quantity, bunch.Revenue, bunch.PerUnit));
        Assert.Equal(2, report.Totals.Count); // quilo e maço nunca viram uma soma só
        Assert.Null(kg.Contribution);          // sem custo no dia, não inventa contribuição

        var only = await WeightReport.BuildAsync(db, FinanceRanges.Parse("7d", null, null, DateTime.UtcNow)!, "sale", "folhas", null, default);
        Assert.Equal("Couve", Assert.Single(only.Products).Name);

        Assert.Contains("Tomate;", WeightReport.Csv(report));
    }

    // ---------- o que sai para o público ----------
    [Fact]
    public void Trava_de_desconto_reduzida_cobre_todas_as_promocoes_do_dia()
    {
        var cap = PublicProduct.DiscountCaps([new Campaign { Active = true, DiscountPct = 30, ProductIdsCsv = "a" }, new Campaign { Active = false, DiscountPct = 80, ProductIdsCsv = "b" }],
            [new Coupon { Active = true, Type = "fixed", Value = 15, MinOrder = 60 }, new Coupon { Active = true, Type = "pct", Value = 0.10m }], 5);

        Assert.True(cap("a") >= (int)((1 - 0.70 * 0.75 * 0.95) * 100));
        Assert.InRange(cap("b"), (int)((1 - 0.85 * 0.75 * 0.95) * 100), 42);
        Assert.Equal(16, PublicProduct.DiscountCaps([], [], 0)("x"));
        // peso de 15% com cupom de 15% (guardado como 0,15): a loja precisa conhecer a trava até 28%
        Assert.InRange(PublicProduct.DiscountCaps([], [new Coupon { Active = true, Type = "pct", Value = 0.15m }], 0)("x"), 28, 29);
        Assert.Equal(100, PublicProduct.DiscountCaps([], [new Coupon { Active = true, Type = "fixed", Value = 5 }], 0)("x"));
    }


    // ---------- textos antigos ----------
    [Fact]
    public async Task Texto_antigo_com_codigo_sai_limpo_e_o_banco_guarda_como_foi_escrito()
    {
        const string raw = "<img src=x onerror=\"alert(1)\">";
        await using (var db = await Fresh(Goods))
        {
            db.Orders.Add(new Order { Id = "FRV-ANTIGO", CustomerName = "Ana", Address = "Rua A", Total = 10 });
            await db.SaveChangesAsync();
            // do jeito que ficou gravado antes da limpeza existir
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Products\" SET \"Name\" = {0} WHERE \"Id\" = 'a'", raw);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Orders\" SET \"CustomerName\" = {0}", raw);
        }
        await using var read = New();

        var whole = await read.Products.FirstAsync(p => p.Id == "a");
        Assert.DoesNotContain('<', whole.Name);
        Assert.DoesNotContain('<', await read.Products.Where(p => p.Id == "a").Select(p => p.Name).SingleAsync());
        Assert.DoesNotContain('"', await read.Orders.Select(o => o.CustomerName).SingleAsync());

        // mexer em outro campo não reescreve o texto antigo
        whole.Price = 12;
        await read.SaveChangesAsync();
        Assert.Equal(raw, await read.Database.SqlQueryRaw<string>("SELECT \"Name\" AS \"Value\" FROM \"Products\" WHERE \"Id\" = 'a'").SingleAsync());
        Assert.Equal(raw, await read.Database.SqlQueryRaw<string>("SELECT \"CustomerName\" AS \"Value\" FROM \"Orders\"").SingleAsync());
        Assert.False(read.Database.HasPendingModelChanges());
    }
}
