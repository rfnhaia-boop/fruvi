using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Fruvi.Tests;

public class FirstPurchaseTests
{
    private static readonly Campaign[] Campaigns =
    [
        new() { Id = "primeira", FirstOrderOnly = true, DiscountPct = 15m },
        new() { Id = "semana" }
    ];

    [Fact]
    public void Quem_nunca_comprou_ve_a_promocao_de_primeira_compra()
        => Assert.Equal(2, FirstPurchase.For(Campaigns, 0).Count);

    [Fact]
    public void Quem_ja_comprou_nao_ve()
        => Assert.Equal("semana", Assert.Single(FirstPurchase.For(Campaigns, 1)).Id);

    [Fact]
    public async Task Pedido_vencido_ou_recusado_nao_gasta_a_primeira_compra()
    {
        await using var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        await using var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        await db.Database.EnsureCreatedAsync();
        db.Orders.AddRange(
            new Order { Id = "A", UserId = "u", PaymentStatus = "expired" },
            new Order { Id = "B", UserId = "u", PaymentStatus = "none", RejectedAtUtc = DateTime.UtcNow },
            new Order { Id = "C", UserId = "outra", PaymentStatus = "paid" });
        await db.SaveChangesAsync();
        Assert.Equal(0, await FirstPurchase.PriorAsync(db, "u", default));

        db.Orders.Add(new Order { Id = "D", UserId = "u", PaymentStatus = "none" }); // dinheiro na entrega conta
        await db.SaveChangesAsync();
        Assert.Equal(1, await FirstPurchase.PriorAsync(db, "u", default));
    }
}
