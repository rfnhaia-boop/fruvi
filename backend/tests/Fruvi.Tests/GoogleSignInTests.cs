using Fruvi.Api.Auth;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fruvi.Tests;

public class GoogleSignInTests
{
    private static (FruviDbContext db, SqliteConnection conn) NewDb()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        return (db, conn);
    }

    private static GoogleIdentity Id(string email = "ana@gmail.com", string sub = "sub-1", bool verified = true, string? hd = null)
        => new(sub, email, verified, "Ana", null, hd);

    private static UserProfile Local(string email, string role = "customer") => new()
    {
        Id = "u-" + role, Name = "Conta", Email = email, Role = role, AuthProvider = "local", PasswordHash = PasswordHasher.Hash("SenhaDoCadastro1")
    };

    [Fact]
    public async Task Primeiro_acesso_cria_cliente_e_o_segundo_usa_a_mesma_conta()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var first = await GoogleSignIn.ResolveAsync(db, Id(), default);
        await db.SaveChangesAsync();
        Assert.Equal("customer", first.User!.Role);
        // mesmo "sub" com e-mail novo no Google continua sendo a mesma pessoa
        var again = await GoogleSignIn.ResolveAsync(db, Id("ana.nova@gmail.com"), default);
        Assert.Equal(first.User.Id, again.User!.Id);
        Assert.False(again.PasswordDisabled);
    }

    [Fact]
    public async Task Vincular_cadastro_de_cliente_derruba_a_senha_e_as_sessoes_antigas()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var u = Local("ana@gmail.com"); db.UserProfiles.Add(u); await db.SaveChangesAsync();
        var r = await GoogleSignIn.ResolveAsync(db, Id(), default);
        Assert.True(r.PasswordDisabled);
        Assert.Equal(u.Id, r.User!.Id);
        Assert.False(PasswordHasher.Verify("SenhaDoCadastro1", u.PasswordHash));
        Assert.Equal(1, u.TokenVersion);
        Assert.Equal("google", u.AuthProvider);
    }

    [Fact]
    public async Task Admin_vincula_sem_perder_a_senha()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var u = Local("dono@gmail.com", "admin"); db.UserProfiles.Add(u); await db.SaveChangesAsync();
        var r = await GoogleSignIn.ResolveAsync(db, Id("dono@gmail.com"), default);
        Assert.False(r.PasswordDisabled);
        Assert.True(PasswordHasher.Verify("SenhaDoCadastro1", u.PasswordHash));
        Assert.Equal("local", u.AuthProvider);
        Assert.Equal("sub-1", u.GoogleSub);
    }

    [Fact]
    public async Task Nao_vincula_email_que_o_Google_nao_controla_nem_nao_verificado()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var u = Local("ana@empresa.com.br"); db.UserProfiles.Add(u); await db.SaveChangesAsync();
        Assert.Null((await GoogleSignIn.ResolveAsync(db, Id("ana@empresa.com.br"), default)).User);
        Assert.Null((await GoogleSignIn.ResolveAsync(db, Id(verified: false), default)).User);
        Assert.Null(u.GoogleSub);
        // com Google Workspace (hd) o vinculo e permitido
        Assert.NotNull((await GoogleSignIn.ResolveAsync(db, Id("ana@empresa.com.br", hd: "empresa.com.br"), default)).User);
    }

    [Fact]
    public async Task Token_inventado_e_recusado()
        => Assert.Null(await new GoogleTokenVerifier().VerifyAsync("isso.nao.vale", "x.apps.googleusercontent.com", default));
}
