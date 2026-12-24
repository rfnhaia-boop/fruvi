using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Tests;

/// <summary>Decisões do fundador em 23/12/2026: 20% em tudo que se vende, pedido mínimo e cupom por valor.</summary>
public class RegrasDaCasaTests
{
    private static async Task<FruviDbContext> Db()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }
    private static Product P(string id, decimal cost, decimal price) => new() { Id = id, Name = id, Unit = "1 kg", SaleMode = "kg", Cost = cost, Price = price, Active = true };

    [Fact]
    public void Menor_preco_deixa_20_por_cento_e_um_centavo_a_menos_nao()
    {
        for (var cents = 1; cents <= 20_000; cents += 7)
        {
            var cost = cents / 100m;
            var low = Product.LowestPrice(cost);
            Assert.True((low - cost) / low >= 0.20m, $"custo {cost}");
            Assert.True((low - 0.01m - cost) < (low - 0.01m) * 0.20m, $"custo {cost}: dava para ser menor");
        }
        Assert.Equal(0m, Product.LowestPrice(0m));
    }

    [Fact]
    public async Task Nenhum_preco_gravado_fica_abaixo_da_trava_e_custo_que_sobe_leva_o_preco()
    {
        await using var db = await Db();
        db.Products.AddRange(P("mandioquinha", 12.60m, 14.49m), P("folga", 5m, 9m), P("sem-custo", 0m, 3m));
        await db.SaveChangesAsync();
        Assert.Equal(15.75m, (await db.Products.SingleAsync(p => p.Id == "mandioquinha")).Price);
        var p = await db.Products.SingleAsync(x => x.Id == "folga");
        p.Cost = 8m; // tabela nova do fornecedor, sem mexer no preço
        await db.SaveChangesAsync();
        Assert.Equal((10m, 25m), (p.Price, p.MarkupPct));
        p.Price = 9.99m;
        await db.SaveChangesAsync();
        Assert.Equal(10m, p.Price);
        p.Price = 12m; // acima da trava ninguém mexe
        await db.SaveChangesAsync();
        Assert.Equal(12m, p.Price);
        Assert.Equal(3m, (await db.Products.SingleAsync(x => x.Id == "sem-custo")).Price);
    }

    [Fact]
    public async Task Regra_da_casa_entra_uma_vez_e_depois_vale_o_que_a_equipe_mudar()
    {
        await using var db = await Db();
        db.AppConfigSettings.Add(new AppConfigSetting { Id = 1 });
        db.CommercialPolicies.Add(new CommercialPolicy { FloorMarkupPct = 15m });
        db.UserProfiles.Add(new UserProfile { Id = "u1", Name = "Ana", Email = "ana@teste.fruvi.dev" });
        db.Coupons.AddRange(
            new Coupon { Code = "BEMVINDO15", Label = "15% OFF", Type = "pct", Value = 0.15m, MinOrder = 50m, FirstOrderOnly = true },
            new Coupon { Code = "FRUVI10", Label = "R$ 10 OFF", Type = "fixed", Value = 10m, MinOrder = 60m },
            new Coupon { Code = "FRETEZERO", Type = "shipping" },
            new Coupon { Code = "GANHO", UserId = "u1", Type = "pct", Value = 0.10m, MinOrder = 0m });
        await db.SaveChangesAsync();

        await HouseRules.ApplyAsync(db, null, default);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var all = await db.Coupons.ToDictionaryAsync(c => c.Code);
        Assert.Equal((80m, 25m), ((await db.AppConfigSettings.SingleAsync()).MinOrderValue, (await db.CommercialPolicies.SingleAsync()).FloorMarkupPct));
        Assert.Equal((150m, "Até 15% OFF"), (all["BEMVINDO15"].MinOrder, all["BEMVINDO15"].Label));
        Assert.Equal((150m, false, 0m), (all["FRUVI10"].MinOrder, all["FRETEZERO"].Active, all["GANHO"].MinOrder)); // o que a pessoa já ganhou vale como foi prometido
        Assert.Equal([(0.05m, 150m), (0.10m, 250m), (0.15m, 400m)], new[] { "CUPOM5", "CUPOM10", "CUPOM15" }.Select(c => (all[c].Value, all[c].MinOrder)));

        db.Coupons.Remove(all["CUPOM5"]);
        all["FRUVI10"].MinOrder = 40m;
        (await db.AppConfigSettings.SingleAsync()).MinOrderValue = 0m;
        await db.SaveChangesAsync();
        await HouseRules.ApplyAsync(db, null, default);
        await db.SaveChangesAsync();
        Assert.Equal(0m, (await db.AppConfigSettings.SingleAsync()).MinOrderValue);
        Assert.False(await db.Coupons.AnyAsync(c => c.Code == "CUPOM5"));
        Assert.Equal(40m, (await db.Coupons.SingleAsync(c => c.Code == "FRUVI10")).MinOrder);
    }

    [Fact]
    public async Task Produto_antigo_abaixo_da_trava_sobe_na_subida_com_historico()
    {
        await using var db = await Db();
        db.AppConfigSettings.Add(new AppConfigSetting { Id = 1, HouseRulesVersion = HouseRules.Version });
        db.Products.Add(P("gengibre", 20m, 30m));
        await db.SaveChangesAsync();
        await db.Products.ExecuteUpdateAsync(s => s.SetProperty(p => p.Price, 23m)); // banco de antes da trava
        db.ChangeTracker.Clear();
        await HouseRules.ApplyAsync(db, null, default);
        await db.SaveChangesAsync();
        Assert.Equal(25m, (await db.Products.AsNoTracking().SingleAsync()).Price);
        var h = await db.PriceHistory.SingleAsync();
        Assert.Equal((23m, 25m, "trava"), (h.PreviousPrice, h.NewPrice, h.Origin));
    }

    [Fact]
    public void Caixa_fechada_e_piso_da_politica_respeitam_a_trava()
    {
        var p = P("laranja", 4m, 6m); p.BoxCost = 80m; p.MarkupPct = 5m;
        Assert.Equal(100m, new FruviPricingEngine().ResolveLinePrice(p, "Caixa fechada", []).UnitPrice);
        Assert.Equal(12.50m, PurchasingMath.Floor(10m, new CommercialPolicy { FloorMarkupPct = 15m }));
    }
}
