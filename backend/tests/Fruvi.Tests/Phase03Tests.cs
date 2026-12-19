using System.Security.Claims;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fruvi.Tests;

public sealed class Phase03Tests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f03-{Guid.NewGuid():N}.db");
    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Team:ApprovalEmail"] = "dono@loja.com" }).Build();

    private SqliteFruviDbContext Migrated() => new(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options);

    private async Task<SqliteFruviDbContext> Fresh()
    {
        var db = Migrated();
        await db.Database.MigrateAsync();
        return db;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_file); } catch (IOException) { /* some na limpeza do sistema */ }
    }

    private static UserProfile User(string id, string email, string role = "admin") => new() { Id = id, Name = id, Email = email, Role = role };

    private static StaffMember Member(string id, string role, bool active = true) =>
        new() { UserId = id, Role = role, PermissionsCsv = string.Join(",", Permissions.Roles[role]), Active = active };

    private static Order Paid(string id = "FRV-1", decimal total = 100m) => new()
    {
        Id = id, UserId = "c1", Total = total, PaymentMethod = "pix", PaymentStatus = "paid", Stage = OrderStage.Entregue,
        LineItems = [new OrderLineItem { OrderId = id, ProductId = "limao", ProductName = "Limão", Quantity = 1, UnitPrice = total }]
    };

    [Fact]
    public async Task Sessao_nova_de_outra_instancia_nao_e_recusada_pelo_cache()
    {
        await using var db = await Fresh();
        var user = User("u1", "u1@exemplo.test", "customer");
        db.UserProfiles.Add(user);
        await db.SaveChangesAsync();

        var services = new ServiceCollection();
        services.AddDbContext<FruviDbContext, SqliteFruviDbContext>(o => o.UseSqlite($"Data Source={_file}"));
        using var provider = services.BuildServiceProvider();
        var store = new Fruvi.Api.Auth.SessionVersionStore(provider.GetRequiredService<IServiceScopeFactory>(), new MemoryCache(new MemoryCacheOptions()));

        Assert.True(await store.IsCurrentAsync("u1", user.TokenVersion, default)); // fica no cache
        user.TokenVersion++; // trocado por outra instância: este cache não foi invalidado
        await db.SaveChangesAsync();
        Assert.True(await store.IsCurrentAsync("u1", user.TokenVersion, default));
        Assert.False(await store.IsCurrentAsync("u1", user.TokenVersion - 1, default));
    }

    // ---------- matriz de papéis ----------

    [Theory]
    [InlineData(Permissions.Owner, Permissions.TeamManage, true)]
    [InlineData(Permissions.Administrator, Permissions.TeamManage, false)]
    [InlineData(Permissions.Administrator, Permissions.PricesEdit, true)]
    [InlineData(Permissions.Commercial, Permissions.PricesEdit, true)]
    [InlineData(Permissions.Commercial, Permissions.OrdersView, false)]
    [InlineData(Permissions.Commercial, Permissions.FinanceView, false)]
    [InlineData(Permissions.Operation, Permissions.OrdersOperate, true)]
    [InlineData(Permissions.Operation, Permissions.StockEdit, true)]
    [InlineData(Permissions.Operation, Permissions.PricesEdit, false)]
    [InlineData(Permissions.Operation, Permissions.CostsView, false)]
    [InlineData(Permissions.Finance, Permissions.FinanceManage, true)]
    [InlineData(Permissions.Finance, Permissions.OrdersOperate, false)]
    [InlineData(Permissions.Support, Permissions.ChatReply, true)]
    [InlineData(Permissions.Support, Permissions.OrdersCancel, false)]
    public void Matriz_de_papeis(string role, string permission, bool allowed) =>
        Assert.Equal(allowed, Permissions.Roles[role].Contains(permission));

    [Fact]
    public async Task Dono_tem_tudo_desativado_nao_tem_nada_e_revogacao_vale_na_hora()
    {
        await using var db = await Fresh();
        db.UserProfiles.AddRange(User("dono", "dono@loja.com"), User("op", "op@loja.com"), User("cli", "cli@x.com", "customer"));
        db.StaffMembers.AddRange(Member("op", Permissions.Operation), Member("cli", Permissions.Administrator));
        await db.SaveChangesAsync();

        Assert.Equal(Permissions.All, await StaffAccess.PermissionsAsync(db, Config, "dono", default)); // sem linha e mesmo assim tudo
        Assert.Contains(Permissions.OrdersOperate, await StaffAccess.PermissionsAsync(db, Config, "op", default));
        Assert.Empty(await StaffAccess.PermissionsAsync(db, Config, "cli", default)); // conta de cliente não vira equipe pela linha

        var member = await db.StaffMembers.FirstAsync(m => m.UserId == "op");
        member.Active = false;
        await db.SaveChangesAsync();
        Assert.Empty(await StaffAccess.PermissionsAsync(db, Config, "op", default));

        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "op"), new Claim(ClaimTypes.Role, "admin")], "t"));
        await StaffAccess.ApplyAsync(principal, db, Config, default);
        Assert.False(principal.IsInRole("admin"));
        Assert.True(principal.IsInRole("customer"));
    }

    [Fact]
    public async Task Equipe_antiga_e_adotada_uma_vez_sem_trancar_o_dono()
    {
        await using var db = await Fresh();
        db.UserProfiles.AddRange(User("a", "dono@loja.com"), User("b", "b@loja.com"));
        await db.SaveChangesAsync();
        await StaffAccess.AdoptExistingAsync(db, Config, NullLogger.Instance, default);

        var roles = await db.StaffMembers.ToDictionaryAsync(m => m.UserId, m => m.Role);
        Assert.Equal((Permissions.Owner, Permissions.Administrator), (roles["a"], roles["b"]));

        db.UserProfiles.Add(User("c", "c@loja.com"));
        await db.SaveChangesAsync();
        await StaffAccess.AdoptExistingAsync(db, Config, NullLogger.Instance, default);
        Assert.Empty(await StaffAccess.PermissionsAsync(db, Config, "c", default)); // depois da adoção, sem linha = sem acesso
    }

    // ---------- auditoria ----------

    [Fact]
    public async Task Auditoria_guarda_antes_e_depois_sem_dados_sensiveis_e_nao_se_altera()
    {
        await using var db = await Fresh();
        db.Products.Add(new Product { Id = "limao", Name = "Limão", Price = 10m, Cost = 5m });
        db.UserProfiles.Add(User("u", "u@loja.com"));
        await db.SaveChangesAsync();
        Assert.Empty(await db.AuditEntries.ToListAsync()); // sem equipe identificada não há registro

        db.ActorId = "u"; db.Actor = "equipe: Ana"; db.ChangeReason = "tabela nova";
        (await db.Products.FirstAsync()).Price = 12.5m;
        var user = await db.UserProfiles.FirstAsync();
        user.PasswordHash = "segredo"; user.Phone = "11999999999";
        await db.SaveChangesAsync();

        var entry = Assert.Single(await db.AuditEntries.ToListAsync());
        Assert.Equal(("Product", "limao", "Price=10", "Price=12.5", "tabela nova", "equipe: Ana"),
            (entry.Entity, entry.EntityId, entry.Before, entry.After, entry.Reason, entry.ActorName));

        entry.After = "Price=1";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.AuditEntries.Remove(await db.AuditEntries.FirstAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    // ---------- ajustes parciais ----------

    [Fact]
    public async Task Ajustes_parciais_nunca_passam_do_recebido()
    {
        await using var db = await Fresh();
        db.Orders.Add(Paid());
        await db.SaveChangesAsync();

        var first = await Adjustments.AddAsync(db, "FRV-1", "weight", "limao", 30m, "veio menos peso", "k1", default);
        Assert.NotNull(first.Adjustment);
        var repeat = await Adjustments.AddAsync(db, "FRV-1", "weight", "limao", 30m, "veio menos peso", "k1", default);
        Assert.Equal(first.Adjustment!.Id, repeat.Adjustment!.Id); // clique duplo não lança duas vezes
        Assert.NotNull((await Adjustments.AddAsync(db, "FRV-1", "missing", "", 70m, "faltou", "k2", default)).Adjustment);
        Assert.Equal("over_received", (await Adjustments.AddAsync(db, "FRV-1", "commercial", "", 0.01m, "mais um", "k3", default)).Code);

        Assert.True(await Adjustments.CloseAsync(db, first.Adjustment.Id, "void", "lançado errado", default));
        Assert.False(await Adjustments.CloseAsync(db, first.Adjustment.Id, "settled", "de novo", default));
        var summary = await Adjustments.SummaryAsync(db, await db.Orders.FirstAsync(), default);
        Assert.Equal((100m, 70m, 0m, 30m), (summary.Received, summary.Pending, summary.Settled, summary.Available));
    }

    [Fact]
    public async Task Dois_ajustes_ao_mesmo_tempo_so_um_cabe()
    {
        await using var seed = await Fresh();
        seed.Orders.Add(Paid());
        await seed.SaveChangesAsync();
        await using var a = Migrated(); await using var b = Migrated();
        var results = await Task.WhenAll(
            Adjustments.AddAsync(a, "FRV-1", "return", "", 60m, "devolução A", "a", default),
            Adjustments.AddAsync(b, "FRV-1", "return", "", 60m, "devolução B", "b", default));
        Assert.Single(results, r => r.Adjustment is not null);
    }

    [Fact]
    public async Task Pedido_sem_dinheiro_recebido_ou_produto_de_fora_e_recusado()
    {
        await using var db = await Fresh();
        var unpaid = Paid(); unpaid.PaymentStatus = "pending"; unpaid.Stage = OrderStage.Novo;
        db.Orders.Add(unpaid);
        await db.SaveChangesAsync();
        Assert.Equal("not_received", (await Adjustments.AddAsync(db, "FRV-1", "return", "", 1m, "teste", "", default)).Code);
        Assert.Equal("product", (await Adjustments.AddAsync(db, "FRV-1", "return", "banana", 1m, "teste", "", default)).Code);
    }

    // ---------- migrations ----------

    [Fact]
    public async Task Banco_anterior_as_migrations_e_adotado_sem_perder_registro()
    {
        await using (var old = Migrated())
        {
            // o esquema de antes da Fase 03 é o da migration Baseline, sem a tabela de controle
            await old.GetService<IMigrator>().MigrateAsync(old.Database.GetMigrations().First());
            await old.Database.ExecuteSqlRawAsync("DROP TABLE \"__EFMigrationsHistory\"");
            await old.Database.ExecuteSqlRawAsync("INSERT INTO \"Coupons\" (\"Code\",\"Label\",\"Type\",\"Value\",\"MinOrder\",\"Description\",\"Conditions\",\"Expires\",\"Active\",\"FirstOrderOnly\",\"CreatedAtUtc\",\"UpdatedAtUtc\") VALUES ('BEMVINDO15','15','pct','0.15','50','','','',1,0,'2026-01-01 00:00:00','2026-01-01 00:00:00')");
        }

        await using var db = Migrated();
        await FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(true, null, null));

        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        var coupon = await db.Coupons.AsNoTracking().FirstAsync(c => c.Code == "BEMVINDO15");
        Assert.False(coupon.FirstOrderOnly); // coluna já existia: a escolha do dono não é sobrescrita
        Assert.Empty(await db.AuditEntries.ToListAsync());
    }

    [Fact]
    public async Task Banco_novo_nasce_pelas_migrations_e_a_volta_atras_preserva_pedidos()
    {
        await using var db = Migrated();
        await FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(true, null, null));
        db.Orders.Add(Paid());
        await db.SaveChangesAsync();

        await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().First()); // desfaz a Fase 03
        await db.Database.MigrateAsync();                                                   // e refaz
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.Orders.CountAsync());
        Assert.NotEmpty(await db.Products.ToListAsync());
    }

    // ---------- pagar na entrega ----------

    [Fact]
    public async Task Pedido_na_entrega_nao_aceito_no_prazo_e_cancelado()
    {
        await using var db = await Fresh();
        db.AppConfigSettings.Add(new AppConfigSetting { Id = 1, CashAcceptHours = 2 });
        var late = Paid("FRV-LATE"); late.PaymentMethod = "none"; late.PaymentStatus = "none"; late.Stage = OrderStage.Novo;
        late.CreatedAtUtc = DateTime.UtcNow.AddHours(-3);
        var recent = Paid("FRV-NEW"); recent.PaymentMethod = "none"; recent.PaymentStatus = "none"; recent.Stage = OrderStage.Novo;
        db.Orders.AddRange(late, recent);
        await db.SaveChangesAsync();

        var hub = new Phase02Tests.NullHub();
        await PendingPaymentSweeper.ExpireUnacceptedCashAsync(db, hub, DateTime.UtcNow, default);
        db.ChangeTracker.Clear();
        var orders = await db.Orders.ToDictionaryAsync(o => o.Id);
        Assert.Equal(OrderStage.Recusado, orders["FRV-LATE"].Stage);
        Assert.NotNull(orders["FRV-LATE"].ReleasedAtUtc);
        Assert.Equal(OrderStage.Novo, orders["FRV-NEW"].Stage);
    }
}
