using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Models;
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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Fase 04G: limites, uso e alcance dos cupons. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04GCouponTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04gc-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04gc_{Guid.NewGuid():N}";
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
    private static Product Banana() => new() { Id = "banana-nanica", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Cost = 4m, Price = 10m, ImgKey = "banana", Stock = 100 };

    private static int _n;
    private static async Task<Order> Sell(FruviDbContext db, string code, string user = "c1", string status = "pending", OrderStage stage = OrderStage.Novo, DateTime? at = null)
    {
        var order = new Order
        {
            Id = $"FRV-C{Interlocked.Increment(ref _n):0000}-{Guid.NewGuid():N}"[..16], UserId = user, CustomerName = "Cliente Ficticio", Subtotal = 100m, CouponDiscount = 10m, Total = 90m,
            PaymentMethod = status == "none" ? "cash" : "pix", PaymentStatus = status, Stage = stage, AppliedCouponCode = code, CreatedAtUtc = at ?? DateTime.UtcNow
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order;
    }

    private static async Task<CouponUse> Use(FruviDbContext db, Order o) => await db.CouponUses.AsNoTracking().SingleAsync(u => u.OrderId == o.Id);
    private static async Task<Coupon> Add(FruviDbContext db, Action<Coupon>? set = null)
    {
        var c = new Coupon { Code = "DEZ", Type = "pct", Value = 0.10m, Active = true, CreatedAtUtc = DateTime.UtcNow.AddDays(-60) };
        set?.Invoke(c);
        db.Coupons.Add(c);
        await db.SaveChangesAsync();
        return c;
    }

    [Fact]
    public async Task Pix_que_vence_devolve_e_pix_pago_gasta()
    {
        await using var db = await Fresh();
        var coupon = await Add(db, c => c.MaxUses = 1);
        var first = await Sell(db, "DEZ");
        Assert.Equal(("reserved", true), ((await Use(db, first)).State, (await Use(db, first)).Counts));
        Assert.NotNull(await CouponUsage.BlockAsync(db, coupon, "c2", DateTime.UtcNow, default)); // reserva também ocupa a vaga

        (first.PaymentStatus, first.Stage) = ("expired", OrderStage.Recusado);
        await db.SaveChangesAsync();
        Assert.Equal(("released", false), ((await Use(db, first)).State, (await Use(db, first)).Counts));
        Assert.Null(await CouponUsage.BlockAsync(db, coupon, "c2", DateTime.UtcNow, default));

        var second = await Sell(db, "DEZ", "c2");
        second.PaymentStatus = "paid";
        await db.SaveChangesAsync();
        await db.SaveChangesAsync();
        var use = await Use(db, second);
        Assert.Equal("consumed", use.State);
        Assert.NotNull(use.ConsumedAtUtc);
        Assert.Equal(2, await db.CouponUses.CountAsync()); // uma linha por pedido, por mais que se grave
        Assert.Equal("Este cupom já foi todo usado.", await CouponUsage.BlockAsync(db, coupon, "c3", DateTime.UtcNow, default));
    }

    [Fact]
    public async Task Dinheiro_so_gasta_o_cupom_quando_a_loja_aceita()
    {
        await using var db = await Fresh();
        await Add(db);
        var order = await Sell(db, "DEZ", status: "none");
        Assert.Equal("reserved", (await Use(db, order)).State);
        order.Stage = OrderStage.Agendado;
        await db.SaveChangesAsync();
        Assert.Equal("consumed", (await Use(db, order)).State);
    }

    [Theory]
    [InlineData("", false, true)]
    [InlineData(Coupon.ReturnOnRefund, false, false)]
    [InlineData(Coupon.ReturnNever, true, true)]
    public async Task Regra_de_devolucao_decide_se_o_uso_volta(string rule, bool countsAfterCancel, bool countsAfterRefund)
    {
        await using var db = await Fresh();
        await Add(db, c => c.ReturnRule = rule);
        var cancelled = await Sell(db, "DEZ", status: "paid", stage: OrderStage.Separacao);
        await Reservations.CancelAsync(db, cancelled, "cliente desistiu", default);
        await db.SaveChangesAsync();
        Assert.Equal(("cancelled", countsAfterCancel), ((await Use(db, cancelled)).State, (await Use(db, cancelled)).Counts));

        var refunded = await Sell(db, "DEZ", status: "paid", stage: OrderStage.Entregue);
        refunded.PaymentStatus = "refunded";
        await db.SaveChangesAsync();
        Assert.Equal(("cancelled", countsAfterRefund), ((await Use(db, refunded)).State, (await Use(db, refunded)).Counts));
    }

    [Fact]
    public async Task Regra_mudada_depois_nao_muda_pedido_ja_feito()
    {
        await using var db = await Fresh();
        var coupon = await Add(db, c => c.ReturnRule = Coupon.ReturnNever);
        var order = await Sell(db, "DEZ", status: "paid", stage: OrderStage.Separacao);
        coupon.ReturnRule = "";
        await Reservations.CancelAsync(db, order, "teste", default);
        await db.SaveChangesAsync();
        Assert.True((await Use(db, order)).Counts);
    }

    [Fact]
    public async Task Limite_por_cliente_por_periodo_e_inicio()
    {
        await using var db = await Fresh();
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc); // quarta
        var coupon = await Add(db, c => (c.MaxPerCustomer, c.CreatedAtUtc) = (1, now.AddDays(-60)));
        await Sell(db, "DEZ", "c1", "paid", at: now.AddDays(-5));
        Assert.Equal("Você já usou este cupom.", await CouponUsage.BlockAsync(db, coupon, "c1", now, default));
        Assert.Null(await CouponUsage.BlockAsync(db, coupon, "c2", now, default));

        (coupon.MaxPerCustomer, coupon.MaxPerPeriod, coupon.Period) = (null, 1, "month");
        Assert.Equal("Este cupom acabou por este mês.", await CouponUsage.BlockAsync(db, coupon, "c2", now, default));
        coupon.Period = "week"; // o uso foi na semana anterior
        Assert.Null(await CouponUsage.BlockAsync(db, coupon, "c2", now, default));

        coupon.StartsAtUtc = now.AddHours(3);
        Assert.Contains("23/12 às 12:00", await CouponUsage.BlockAsync(db, coupon, "c2", now, default));
        Assert.Empty(await CouponUsage.ForStoreAsync(db, [coupon], "c2", now, default)); // nem aparece na carteira
        (coupon.StartsAtUtc, coupon.CreatedAtUtc) = (null, now.AddDays(-1));
        coupon.Period = "month"; // código criado de novo começa do zero
        Assert.Null(await CouponUsage.BlockAsync(db, coupon, "c2", now, default));
    }

    [Theory]
    [InlineData("day", "2026-12-23T02:59:00Z", "2026-12-22T03:00:00Z")] // 23h59 de terça em Brasília
    [InlineData("day", "2026-12-23T03:00:00Z", "2026-12-23T03:00:00Z")]
    [InlineData("week", "2026-12-27T12:00:00Z", "2026-12-21T03:00:00Z")] // domingo ainda é da semana que começou na segunda
    [InlineData("month", "2027-01-01T01:00:00Z", "2026-12-01T03:00:00Z")]
    public void Periodo_vira_a_meia_noite_de_Brasilia(string period, string now, string start) =>
        Assert.Equal(DateTime.Parse(start).ToUniversalTime(), CouponUsage.PeriodStart(period, DateTime.Parse(now).ToUniversalTime()));

    [Fact]
    public async Task Cupom_antigo_continua_igual_e_historico_entra_na_contagem()
    {
        await using (var db = await Fresh())
        {
            await Add(db);
            await Sell(db, "DEZ", status: "paid", stage: OrderStage.Entregue);
            await Sell(db, "DEZ", status: "expired", stage: OrderStage.Recusado);
            await Sell(db, "DEZ", status: "refunded", stage: OrderStage.Entregue);
            var before = db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("Fase04gEstabilizacao")).Last();
            await db.GetService<IMigrator>().MigrateAsync(before);
        }
        await using var after = New();
        await after.Database.MigrateAsync();
        Assert.Equal(["cancelled/True", "consumed/True", "released/False"], (await after.CouponUses.AsNoTracking().ToListAsync()).Select(u => $"{u.State}/{u.Counts}").Order());
        var coupon = await after.Coupons.AsNoTracking().SingleAsync();
        Assert.False(CouponUsage.HasRules(coupon) || coupon.ExcludePromo || coupon.ExcludeBulk || coupon.MaxDiscount is not null || coupon.CategoriesCsv + coupon.ProductIdsCsv + coupon.ExcludedIdsCsv + coupon.ReturnRule != "");
        Assert.Null(await CouponUsage.BlockAsync(after, coupon, "c1", DateTime.UtcNow, default));
    }

    [Fact]
    public async Task Resumo_conta_so_o_que_valeu_e_uso_nao_se_apaga()
    {
        await using var db = await Fresh();
        await Add(db, c => c.MaxUses = 5);
        await Sell(db, "DEZ", "c1", "paid", OrderStage.Entregue);
        await Sell(db, "DEZ", "c1", "paid", OrderStage.Entregue);
        await Sell(db, "DEZ", "c2");
        await Sell(db, "DEZ", "c3", "expired", OrderStage.Recusado);
        var s = Assert.Single(await CouponUsage.SummaryAsync(db, seesCosts: false, default));
        Assert.Equal((2, 1, 1, 2, 1, 180m, 20m), (s.Consumed, s.Reserved, s.Released, s.Remaining, s.Customers, s.Revenue, s.Discount));
        Assert.Null(s.Contribution); // sem permissão de custo, sem margem
        db.CouponUses.Remove(await db.CouponUses.FirstAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void Cliente_nao_recebe_limites_nem_contagem()
    {
        var json = JsonSerializer.Serialize(CouponView.Of(new Coupon { Code = "X", MaxUses = 7, MaxPerCustomer = 3, MaxPerPeriod = 2, Period = "day", ReturnRule = "never", UserId = "outra" }));
        foreach (var hidden in new[] { "MaxUses", "MaxPer", "Period", "ReturnRule", "UserId", "CreatedAt" }) Assert.DoesNotContain(hidden, json);
    }

    [Fact]
    public void Cupom_que_nao_vale_para_a_sacola_explica_o_motivo()
    {
        CartEvaluationResult Eval(Coupon c, params CartItemInput[] items) => Pricing.EvaluateCart(new(items, "X", new AppConfigSetting { MinOrderForFreeShipping = 500m }, [c]));
        var only = new Coupon { Code = "X", Type = "pct", Value = 0.5m, Active = true, CategoriesCsv = "frutas" };
        var r = Eval(only, new CartItemInput("a", 1, 10m, null, 0m, "folhas"));
        Assert.Equal((false, 0m, "Este cupom não vale para os itens da sacola."), (r.CouponValid, r.CouponDiscount, r.CouponMessage));
        Assert.Equal(5m, Eval(only, new CartItemInput("a", 1, 10m, null, 0m, "folhas"), new CartItemInput("b", 1, 10m, null, 0m, "frutas")).CouponDiscount);
        Assert.False(Eval(new Coupon { Code = "X", Type = "shipping", Active = true, ExcludePromo = true }, new CartItemInput("a", 1, 10m, null, 0m, null, OnPromo: true)).FreeShipping);
    }
}
