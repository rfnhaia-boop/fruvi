using Fruvi.Algorithms.Services;
using Fruvi.Api.Catalog;
using Fruvi.Api.Orders;
using Fruvi.Api.Push;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fruvi.Tests;

/// <summary>Comportamentos prometidos pela Fase 03 que a Fase 03B confere.</summary>
public sealed class Phase03BTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f03b-{Guid.NewGuid():N}.db");
    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Team:ApprovalEmail"] = "dono@loja.com" }).Build();

    private DbContextOptions<SqliteFruviDbContext> Options => new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options;

    private async Task<SqliteFruviDbContext> Fresh()
    {
        var db = new SqliteFruviDbContext(Options);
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

    private static Order Order(string id, decimal total, string method, string status, OrderStage stage) => new()
    {
        Id = id, UserId = "c1", CustomerName = "Cliente Ficticio", Address = "Rua Inventada, 10", DeliveryWindow = "Hoje, 14h-15h",
        Total = total, PaymentMethod = method, PaymentStatus = status, Stage = stage, CreatedAtUtc = DateTime.UtcNow, PaidAtUtc = DateTime.UtcNow,
        LineItems = [new OrderLineItem { OrderId = id, ProductId = "limao", ProductName = "Limão", Quantity = 1, UnitPrice = total }]
    };

    // ---------- ajustes e cancelamento ----------

    /// <summary>Tudo o que ainda se deve ou já se devolveu deste pedido.</summary>
    private static async Task<decimal> Obligations(FruviDbContext db, string orderId)
    {
        var adjustments = await db.FinancialAdjustments.AsNoTracking().Where(a => a.OrderId == orderId && a.Status != "void").ToListAsync();
        var issues = await db.FinancialIssues.AsNoTracking().Where(i => i.OrderId == orderId && i.Kind == "cancelled_paid").ToListAsync();
        return adjustments.Sum(a => a.Amount) + issues.Sum(i => i.Amount);
    }

    private static async Task Cancel(FruviDbContext db, string orderId)
    {
        var order = await db.Orders.Include(o => o.LineItems).FirstAsync(o => o.Id == orderId);
        await OrderTransaction.RunAsync(db, OrderTransaction.For(orderId), async () =>
        {
            await Reservations.CancelAsync(db, order, "teste de cancelamento", default);
            await db.SaveChangesAsync();
            return true;
        }, default);
    }

    [Theory]
    [InlineData(true)]  // R$ 20 já devolvidos
    [InlineData(false)] // R$ 20 ainda pendentes
    public async Task Cancelar_depois_de_ajuste_nao_passa_do_recebido(bool settled)
    {
        await using var db = await Fresh();
        db.Orders.Add(Order("FRV-1", 100m, "pix", "paid", OrderStage.Novo));
        await db.SaveChangesAsync();
        var added = await Adjustments.AddAsync(db, "FRV-1", "missing", "", 20m, "faltou item", "chave-1", default);
        if (settled) await Adjustments.CloseAsync(db, added.Adjustment!.Id, "settled", "devolvido por fora", default);

        await Cancel(db, "FRV-1");

        Assert.Equal(100m, await Obligations(db, "FRV-1"));
        var issue = await db.FinancialIssues.AsNoTracking().SingleAsync(i => i.OrderId == "FRV-1");
        Assert.Equal(settled ? 80m : 100m, issue.Amount);
        Assert.Equal(1, await db.FinancialAdjustments.CountAsync(a => a.OrderId == "FRV-1")); // histórico preservado
        // reenvio do mesmo lançamento e tentativa de um novo não criam obrigação
        await Adjustments.AddAsync(db, "FRV-1", "missing", "", 20m, "faltou item", "chave-1", default);
        Assert.Null((await Adjustments.AddAsync(db, "FRV-1", "missing", "", 1m, "mais um", "chave-2", default)).Adjustment);
        // um ajuste absorvido pelo cancelamento não pode mais ser marcado como devolvido
        if (!settled) Assert.False(await Adjustments.CloseAsync(db, added.Adjustment.Id, "settled", "depois", default));
        Assert.Equal(100m, await Obligations(db, "FRV-1"));
    }

    [Fact]
    public async Task Dinheiro_so_conta_depois_de_confirmado_nao_so_pela_entrega()
    {
        await using var db = await Fresh();
        db.Orders.Add(Order("FRV-2", 60m, "none", "none", OrderStage.Entregue));
        await db.SaveChangesAsync();

        var summary = await Adjustments.SummaryAsync(db, await db.Orders.AsNoTracking().FirstAsync(), default);

        Assert.Equal(0m, summary.Received);
    }

    [Fact]
    public async Task Dinheiro_confirmado_passa_a_contar_uma_vez()
    {
        await using var db = await Fresh();
        db.Orders.Add(Order("FRV-5", 60m, "none", "none", OrderStage.EmRota));
        await db.SaveChangesAsync();
        Assert.False((await Adjustments.ConfirmCashAsync(db, "FRV-5", default)).Ok); // ainda não entregue

        await db.Orders.ExecuteUpdateAsync(s => s.SetProperty(o => o.Stage, OrderStage.Entregue));
        var order = await db.Orders.AsNoTracking().FirstAsync();
        Assert.True((await Adjustments.SummaryAsync(db, order, default)).CashToConfirm);
        Assert.True((await Adjustments.ConfirmCashAsync(db, "FRV-5", default)).Ok);
        Assert.True((await Adjustments.ConfirmCashAsync(db, "FRV-5", default)).Ok);

        var summary = await Adjustments.SummaryAsync(db, order, default);
        Assert.Equal((60m, false), (summary.Received, summary.CashToConfirm));
        Assert.Equal(1, await db.PaymentLogs.CountAsync(l => l.Event == Adjustments.CashEvent));
    }

    // ---------- preço e disponibilidade ----------

    [Fact]
    public async Task Edicao_conjunta_grava_os_dois_ou_nenhum()
    {
        await using var db = await Fresh();
        db.Products.Add(new Product { Id = "kiwi", Name = "Kiwi", Price = 10m, Cost = 5m, MarkupPct = 100m, Active = true });
        await db.SaveChangesAsync();
        var pricing = new FruviPricingEngine();
        var change = new ProductEdit.Change(Price: 12m, Quantity: 7m);

        // falha no meio da gravação (o banco recusa o estoque): nem o preço pode ficar
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER falha_estoque BEFORE UPDATE OF StockMilli ON Products BEGIN SELECT RAISE(ABORT, 'falha simulada'); END");
        await Assert.ThrowsAnyAsync<Exception>(() => ProductEdit.ApplyAsync(db, "kiwi", change, "Custo mudou", pricing, default));
        await using (var reload = new SqliteFruviDbContext(Options))
        {
            var p = await reload.Products.AsNoTracking().FirstAsync(x => x.Id == "kiwi");
            Assert.Equal((10m, false, 0), (p.Price, p.TrackStock, p.StockMilli));
        }

        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER falha_estoque");
        db.ChangeTracker.Clear();
        await ProductEdit.ApplyAsync(db, "kiwi", change, "Custo mudou", pricing, default);
        await using var after = new SqliteFruviDbContext(Options);
        var saved = await after.Products.AsNoTracking().FirstAsync(x => x.Id == "kiwi");
        Assert.Equal((12m, true, 7000), (saved.Price, saved.TrackStock, saved.StockMilli));
    }

    [Fact]
    public async Task Banco_novo_tambem_recusa_email_repetido()
    {
        await using var db = new SqliteFruviDbContext(Options);
        await SchemaManager.PrepareAsync(db, null, default);
        db.UserProfiles.Add(User("a", "igual@exemplo.test"));
        await db.SaveChangesAsync();
        db.UserProfiles.Add(User("b", "IGUAL@exemplo.test"));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ---------- textos livres ----------

    [Theory]
    [InlineData("cliente joao.silva@exemplo.test pediu", "joao.silva")]
    [InlineData("ligar no (11) 98888-7777", "98888")]
    [InlineData("CPF 123.456.789-09 informado", "456.789")]
    [InlineData("cartao 4111 1111 1111 1111", "4111")]
    [InlineData("senha: abc12345 da loja", "abc12345")]
    [InlineData("usei APP_USR-1234567890abcdef aqui", "1234567890abcdef")]
    public void Motivo_livre_nao_guarda_dado_pessoal_nem_segredo(string typed, string secret)
    {
        Assert.DoesNotContain(secret, Redact.Text(typed));
    }

    [Theory]
    [InlineData("faltou 1 kg de banana, devolver R$ 7,50")]
    [InlineData("pedido FRV-20261218-0001 trocado em 18/12/2026")]
    public void Motivo_comum_continua_igual(string typed) => Assert.Equal(typed, Redact.Text(typed));

    // ---------- avisos da equipe ----------

    private sealed class Outbox : IPushSender
    {
        public readonly List<(string User, string Title, string Body)> Sent = [];
        public Task<PushResult> SendAsync(PushDevice device, PushMessage message, CancellationToken ct)
        {
            lock (Sent) Sent.Add((device.UserId, message.Title, message.Body));
            return Task.FromResult(PushResult.Sent);
        }
    }

    [Fact]
    public async Task Aviso_de_pedido_vai_so_para_membro_ativo_que_ve_pedidos()
    {
        await using var db = await Fresh();
        foreach (var id in new[] { "dono", "operacao", "comercial", "desligado", "sem-cadastro" })
        {
            db.UserProfiles.Add(User(id, id == "dono" ? "dono@loja.com" : id + "@exemplo.test"));
            db.PushDevices.Add(new PushDevice { Id = id, UserId = id, Endpoint = "https://push.exemplo.test/" + id, Team = true });
        }
        db.StaffMembers.AddRange(Member("operacao", Permissions.Operation), Member("comercial", Permissions.Commercial),
            Member("desligado", Permissions.Operation, active: false));
        db.Orders.Add(Order("FRV-3", 40m, "none", "none", OrderStage.Novo));
        await db.SaveChangesAsync();

        var services = new ServiceCollection();
        services.AddDbContext<FruviDbContext, SqliteFruviDbContext>(o => o.UseSqlite($"Data Source={_file}"));
        using var provider = services.BuildServiceProvider();
        var outbox = new Outbox();
        var worker = new PushWorker(provider.GetRequiredService<IServiceScopeFactory>(), outbox, Config, NullLogger<PushWorker>.Instance);

        await worker.SendPendingAsync(DateTime.UtcNow, default);
        Assert.Equal(["dono", "operacao"], outbox.Sent.Select(s => s.User).Order());
        Assert.All(outbox.Sent, s => Assert.DoesNotContain("Rua Inventada", s.Body));
        Assert.All(outbox.Sent, s => Assert.DoesNotContain("Cliente Ficticio", s.Body));

        // revogou: o próximo pedido já não chega
        var member = await db.StaffMembers.FirstAsync(m => m.UserId == "operacao");
        member.PermissionsCsv = Permissions.ProductsView;
        db.Orders.Add(Order("FRV-4", 41m, "none", "none", OrderStage.Novo));
        await db.SaveChangesAsync();
        outbox.Sent.Clear();
        await worker.SendPendingAsync(DateTime.UtcNow, default);
        Assert.Equal(["dono"], outbox.Sent.Select(s => s.User));
    }

    // ---------- adoção da equipe ----------

    [Theory]
    [InlineData("ausente")]
    [InlineData("duplicado")]
    public async Task Sem_proprietario_inequivoco_ninguem_recebe_poder_total(string scenario)
    {
        await using var db = await Fresh();
        db.UserProfiles.AddRange(User("user-rafael", "um@exemplo.test"), User("outro", "outro@exemplo.test"));
        if (scenario == "duplicado") db.UserProfiles.AddRange(User("d1", "dono@loja.com"), User("d2", "DONO@loja.com"));
        await db.SaveChangesAsync();

        await StaffAccess.AdoptExistingAsync(db, Config, NullLogger.Instance, default);

        Assert.False(await db.StaffMembers.AnyAsync());
        foreach (var id in await db.UserProfiles.Select(u => u.Id).ToListAsync())
            Assert.Empty(await StaffAccess.PermissionsAsync(db, Config, id, default));
        Assert.All(await db.UserProfiles.ToListAsync(), u => Assert.Equal("admin", u.Role)); // ninguém é rebaixado
    }

    /// <summary>A conta do proprietário só nasce depois da subida (aprovada pelo app, entrando como Operação).</summary>
    [Fact]
    public async Task Proprietario_criado_depois_ainda_recupera_toda_a_equipe()
    {
        await using var db = await Fresh();
        db.UserProfiles.Add(User("antigo", "antigo@exemplo.test"));
        await db.SaveChangesAsync();
        await StaffAccess.AdoptExistingAsync(db, Config, NullLogger.Instance, default); // sem dono: não adota

        db.UserProfiles.Add(User("novo-dono", "dono@loja.com"));
        await StaffAccess.GrantDefaultAsync(db, "novo-dono", "aprovação", DateTime.UtcNow, default);
        await db.SaveChangesAsync();
        await StaffAccess.AdoptExistingAsync(db, Config, NullLogger.Instance, default); // reinício

        var roles = await db.StaffMembers.AsNoTracking().OrderBy(m => m.UserId).Select(m => m.UserId + "=" + m.Role).ToListAsync();
        Assert.Equal(["antigo=" + Permissions.Administrator, "novo-dono=" + Permissions.Owner], roles);
    }
}
