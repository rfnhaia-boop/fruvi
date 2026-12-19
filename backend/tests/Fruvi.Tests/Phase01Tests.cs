using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fruvi.Algorithms.Models;
using Fruvi.Api.Auth;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Fruvi.Tests;

/// <summary>Regressão da fase 01 (SEG-01, 02, 03 e 06).</summary>
public class Phase01Tests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "src", "fruvi-os-template.html"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("raiz do repositório");
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative));

    // ---------- SEG-01 ----------
    [Theory]
    [InlineData("src/fruvi-os-template.html")]
    [InlineData("index.html")]
    [InlineData("backend/src/Fruvi.Api/wwwroot/index.html")]
    public void Pagina_do_cliente_nao_carrega_custo_margem_nem_fornecedor(string file)
    {
        var html = Source(file);
        Assert.DoesNotMatch(new Regex(@"\b(cost|boxCost|markupPct)\s*:\s*['""]?\d"), html);
        Assert.DoesNotMatch(new Regex(@"\bsupplier\s*:\s*['""][^'""]+ · "), html);
    }

    [Fact]
    public void Recomendacao_para_cliente_nao_leva_nota_nem_criterios()
    {
        var breakdown = Activator.CreateInstance(typeof(ScoreBreakdown), typeof(ScoreBreakdown).GetConstructors()[0]
            .GetParameters().Select(p => (object?)Convert.ChangeType(0.5, p.ParameterType)).ToArray()) as ScoreBreakdown;
        var ranked = new[] { new ProductRecommendation("p1", "Banana", "frutas", 5m, "1 kg", "banana", 0.9, null, ["da semana"], breakdown!) };

        var customer = JsonSerializer.Serialize(PublicViews.Recommendations(ranked, false));
        Assert.DoesNotContain("Breakdown", customer);
        Assert.DoesNotContain("TotalScore", customer);
        Assert.Contains("Banana", customer);
        Assert.Contains("Breakdown", JsonSerializer.Serialize(PublicViews.Recommendations(ranked, true)));
    }

    // ---------- PAG-01 ----------
    [Fact]
    public async Task Mesmo_codigo_de_envio_nao_vira_dois_pedidos()
    {
        var db = NewDb();
        db.Orders.Add(new Order { Id = "A", UserId = "u1", RequestKey = "chave-de-envio-0001" });
        db.Orders.Add(new Order { Id = "B", UserId = "u1" });
        db.Orders.Add(new Order { Id = "C", UserId = "u1" }); // sem código pode repetir
        await db.SaveChangesAsync();
        db.Orders.Add(new Order { Id = "D", UserId = "u1", RequestKey = "chave-de-envio-0001" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void Sem_servidor_a_loja_nao_finge_pedido()
    {
        var html = Source("src/fruvi-os-template.html");
        Assert.DoesNotContain("if (!api.connected || !state.cart.length)", html);
        Assert.Contains("ddSubmitOrder(body)", html);
    }

    // ---------- SEG-02 ----------
    [Fact]
    public void Links_de_senha_e_aprovacao_saem_do_log_sem_o_token()
    {
        var safe = LogRedaction.Secrets("Abra https://loja/#reset=abc123 ou https://loja/equipe/#t=xyz789&x=1 e ?token=qwe");
        Assert.DoesNotContain("abc123", safe);
        Assert.DoesNotContain("xyz789", safe);
        Assert.DoesNotContain("qwe", safe);
        Assert.Contains("#reset=[oculto]", safe);
    }

    // ---------- SEG-03 ----------
    private static FruviDbContext NewDb()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        return db;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curta1")]
    [InlineData("fruvi123fruvi123")]
    [InlineData("TROQUE-esta-senha-1")]
    [InlineData("somenteletrasgrandes")]
    public void Senha_fraca_nao_serve_para_admin_de_producao(string? password) =>
        Assert.False(FruviDataSeeder.IsProductionAdminPassword(password));

    [Fact]
    public async Task Producao_sem_admin_proprio_nao_sobe()
    {
        var db = NewDb();
        await Assert.ThrowsAsync<InvalidOperationException>(() => FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(false)));
    }

    [Fact]
    public async Task Producao_cria_o_admin_informado_e_nada_de_demonstracao()
    {
        var db = NewDb();
        await FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(false, "dono@loja.teste", "Senha-Forte-2026!"));
        var admin = await db.UserProfiles.SingleAsync(u => u.Role == "admin");
        Assert.Equal("dono@loja.teste", admin.Email);
        Assert.False(PasswordHasher.Verify(FruviDataSeeder.DevDemoPassword, admin.PasswordHash));
        Assert.Empty(db.UserAddresses);
        Assert.Empty(db.UserPaymentMethods);
    }

    [Fact]
    public async Task Admin_com_senha_de_demonstracao_nao_fica_valendo_em_producao()
    {
        var db = NewDb();
        await FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(false)));

        await FruviDataSeeder.SeedAsync(db, new FruviSeedOptions(false, null, "Senha-Forte-2026!"));
        foreach (var admin in await db.UserProfiles.Where(u => u.Role == "admin").ToListAsync())
            Assert.False(!string.IsNullOrEmpty(admin.PasswordHash) && PasswordHasher.Verify(FruviDataSeeder.DevDemoPassword, admin.PasswordHash));
    }

    // ---------- SEG-06 ----------
    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public void Ticket_de_tempo_real_nao_vale_como_login_e_login_nao_vale_como_ticket()
    {
        var jwt = new JwtTokenService(new ConfigurationBuilder().Build(), new Env());
        var login = jwt.GenerateToken(new UserProfile { Id = "u1", Role = "customer" }, out _);
        var ticket = jwt.GenerateRealtimeTicket(jwt.ValidateToken(login)!);

        Assert.Equal("u1", jwt.ValidateRealtimeTicket(ticket)!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Null(jwt.ValidateToken(ticket));
        Assert.Null(jwt.ValidateRealtimeTicket(login));
    }

    [Fact]
    public void Evento_privado_vai_so_para_a_equipe_e_o_dono()
    {
        Assert.Equal(["staff", "user:u1"], RealtimeEvents.Audience("u1"));
        Assert.Equal(["staff"], RealtimeEvents.Audience(null));
        Assert.Equal(["staff"], RealtimeEvents.Audience(""));
    }

    [Fact]
    public void Sessao_encerrada_derruba_so_as_conexoes_daquele_usuario()
    {
        var open = new RealtimeConnections();
        var dropped = new List<string>();
        open.Add("u1", "c1", () => dropped.Add("c1"));
        open.Add("u2", "c2", () => dropped.Add("c2"));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        new SessionVersionStore(scopes, cache, open).Invalidate("u1");

        Assert.Equal(["c1"], dropped);
    }

    [Fact]
    public void Nenhum_envio_para_todos_fora_do_hub()
    {
        var api = Path.Combine(RepoRoot(), "backend", "src", "Fruvi.Api");
        var offenders = Directory.EnumerateFiles(api, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.EndsWith("FruviHub.cs"))
            .Where(f => File.ReadAllText(f).Contains("Clients.All"))
            .Select(Path.GetFileName);
        Assert.Empty(offenders);
        Assert.DoesNotContain("JoinChannel", Source("backend/src/Fruvi.Api/Hubs/FruviHub.cs"));
    }
}
