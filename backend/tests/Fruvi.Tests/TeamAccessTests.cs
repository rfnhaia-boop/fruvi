using Fruvi.Api.Auth;
using Fruvi.Api.Push;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Fruvi.Tests;

public class TeamAccessTests
{
    private sealed class FakeMail : IEmailSender
    {
        public List<(string To, string Text)> Sent { get; } = [];
        public bool IsConfigured => true;
        public Task<bool> SendAsync(string to, string subject, string textBody, CancellationToken ct, string? htmlBody = null)
        {
            Sent.Add((to, textBody));
            return Task.FromResult(true);
        }
    }

    private sealed class FakePush : IPushSender
    {
        public List<string> Sent { get; } = [];
        public Task<PushResult> SendAsync(PushDevice device, PushMessage message, CancellationToken ct)
        {
            Sent.Add(device.Id);
            return Task.FromResult(PushResult.Sent);
        }
    }

    private static readonly DateTime Now = new(2026, 12, 11, 14, 0, 0, DateTimeKind.Utc);
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["App:PublicBaseUrl"] = "https://loja.teste",
        ["Email:Smtp:From"] = "Fruvi <dono@loja.teste>"
    }).Build();

    private static (FruviDbContext Db, UserProfile Nando, FakeMail Mail, FakePush Push) Setup()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        var nando = new UserProfile { Id = "u-nando", Name = "Nando", Email = "nando@teste.fruvi.dev", Role = "customer" };
        db.UserProfiles.Add(nando);
        db.PushDevices.Add(new PushDevice { Id = "cel-nando", UserId = nando.Id });
        db.SaveChanges();
        return (db, nando, new FakeMail(), new FakePush());
    }

    private static string TokenFrom(string text) => text.Split("#t=")[1].Split('\n')[0].Trim();

    [Fact]
    public async Task Pedir_nao_da_acesso_e_avisa_o_dono_uma_vez()
    {
        var (db, nando, mail, _) = Setup();

        var first = await TeamAccess.AskAsync(db, mail, Config, nando, Now, default);
        var again = await TeamAccess.AskAsync(db, mail, Config, nando, Now.AddMinutes(2), default);

        Assert.Equal(TeamAccess.Pending, first.Status);
        Assert.Equal(TeamAccess.Pending, again.Status);
        Assert.Equal("customer", db.UserProfiles.AsNoTracking().Single().Role);
        var sent = Assert.Single(mail.Sent);
        Assert.Equal("dono@loja.teste", sent.To);
        Assert.Contains("https://loja.teste/equipe/aprovar.html#t=", sent.Text);
    }

    [Fact]
    public async Task Aprovar_vira_equipe_e_avisa_a_pessoa_e_o_link_nao_vale_de_novo()
    {
        var (db, nando, mail, push) = Setup();
        await TeamAccess.AskAsync(db, mail, Config, nando, Now, default);
        var token = TokenFrom(mail.Sent[0].Text);

        Assert.Equal(TeamAccess.Approved, await TeamAccess.DecideAsync(db, mail, push, Config, token, true, Now.AddHours(1), default));
        // um segundo toque em "recusar" não desfaz
        Assert.Equal(TeamAccess.Approved, await TeamAccess.DecideAsync(db, mail, push, Config, token, false, Now.AddHours(2), default));

        Assert.Equal("admin", db.UserProfiles.AsNoTracking().Single().Role);
        Assert.Equal(nando.Email, mail.Sent[1].To);
        Assert.Equal(2, mail.Sent.Count);
        Assert.Equal("cel-nando", Assert.Single(push.Sent));
    }

    [Fact]
    public async Task So_o_dono_aprova_pelo_app()
    {
        var (db, nando, mail, push) = Setup();
        await TeamAccess.AskAsync(db, mail, Config, nando, Now, default);

        Assert.True(TeamAccess.IsOwner(Config, new UserProfile { Email = "Dono@loja.teste", Role = "admin" }));
        Assert.False(TeamAccess.IsOwner(Config, new UserProfile { Email = "outro@loja.teste", Role = "admin" }));
        Assert.False(TeamAccess.IsOwner(Config, new UserProfile { Email = "dono@loja.teste", Role = "customer" }));
        Assert.Equal(TeamAccess.Approved, await TeamAccess.DecideByUserAsync(db, mail, push, Config, nando.Id, true, Now, default));
        Assert.Equal("admin", db.UserProfiles.AsNoTracking().Single().Role);
    }

    [Fact]
    public async Task Recusado_nao_entra_e_link_vencido_ou_inventado_nao_vale()
    {
        var (db, nando, mail, push) = Setup();
        await TeamAccess.AskAsync(db, mail, Config, nando, Now, default);
        var token = TokenFrom(mail.Sent[0].Text);

        Assert.Null(await TeamAccess.DecideAsync(db, mail, push, Config, token, true, Now.AddDays(4), default));
        Assert.Null(await TeamAccess.DecideAsync(db, mail, push, Config, "codigo-inventado-com-mais-de-vinte", true, Now, default));
        Assert.Equal(TeamAccess.Rejected, await TeamAccess.DecideAsync(db, mail, push, Config, token, false, Now, default));
        Assert.Equal(TeamAccess.Rejected, await TeamAccess.StatusAsync(db, nando.Id, default));
        Assert.Equal("customer", db.UserProfiles.AsNoTracking().Single().Role);
        Assert.Empty(push.Sent);
        Assert.Equal(TeamAccess.Rejected, (await TeamAccess.AskAsync(db, mail, Config, nando, Now.AddHours(1), default)).Status);
        Assert.Single(mail.Sent);
    }
}
