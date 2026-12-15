using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Tests;

public class CouponRewardsTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
    private static readonly CancellationToken None = CancellationToken.None;

    private static FruviDbContext Db()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        db.UserProfiles.Add(new UserProfile { Id = "u1", Name = "Ana", Email = "ana@teste.fruvi.dev" });
        db.UserProfiles.Add(new UserProfile { Id = "u2", Name = "Bia", Email = "bia@teste.fruvi.dev" });
        db.SaveChanges();
        return db;
    }

    private static Order Delivered(string id, DateTime at, string? coupon = null) =>
        new() { Id = id, UserId = "u1", CreatedAtUtc = at, Stage = OrderStage.Entregue, AppliedCouponCode = coupon };

    [Fact]
    public async Task New_customer_gets_only_the_welcome_shipping_coupon_once()
    {
        var db = Db();
        Assert.Empty(await CouponRewards.AvailableAsync(db, "u1", Start, None));
        var first = Assert.Single(await CouponRewards.GrantAsync(db, "u1", Start, None));
        Assert.Equal("shipping", first.Type);
        Assert.Equal(80m, first.MinOrder);
        Assert.Empty(await CouponRewards.GrantAsync(db, "u1", Start.AddDays(1), None));
        Assert.Empty(await CouponRewards.AvailableAsync(db, "u2", Start, None)); // é só de quem ganhou
    }

    [Fact]
    public async Task Rewards_follow_purchases_and_quiet_days_and_never_pass_15_percent()
    {
        var db = Db();
        await CouponRewards.GrantAsync(db, "u1", Start, None);
        db.Orders.Add(Delivered("p1", Start));
        await db.SaveChangesAsync();
        Assert.Equal(0.10m, Assert.Single(await CouponRewards.GrantAsync(db, "u1", Start.AddDays(1), None)).Value);

        var quiet = Assert.Single(await CouponRewards.GrantAsync(db, "u1", Start.AddDays(11), None));
        Assert.Equal(0.15m, quiet.Value);
        Assert.Empty(await CouponRewards.GrantAsync(db, "u1", Start.AddDays(25), None)); // um por período parado

        db.Orders.AddRange(Delivered("p2", Start.AddDays(26)), Delivered("p3", Start.AddDays(27)));
        await db.SaveChangesAsync();
        Assert.Equal("shipping", Assert.Single(await CouponRewards.GrantAsync(db, "u1", Start.AddDays(28), None)).Type);
        Assert.All(await db.Coupons.ToListAsync(), c => Assert.True(c.Value <= 0.15m));
    }

    [Fact]
    public async Task Used_or_expired_coupon_leaves_the_wallet_and_comes_back_if_the_payment_expires()
    {
        var db = Db();
        var welcome = Assert.Single(await CouponRewards.GrantAsync(db, "u1", Start, None));
        Assert.Empty(await CouponRewards.AvailableAsync(db, "u1", Start.AddDays(31), None));

        var order = new Order { Id = "p1", UserId = "u1", CreatedAtUtc = Start, AppliedCouponCode = welcome.Code, PaymentStatus = "pending" };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        Assert.Empty(await CouponRewards.AvailableAsync(db, "u1", Start.AddDays(1), None));

        order.PaymentStatus = "expired";
        await db.SaveChangesAsync();
        Assert.Single(await CouponRewards.AvailableAsync(db, "u1", Start.AddDays(1), None));
    }
}
