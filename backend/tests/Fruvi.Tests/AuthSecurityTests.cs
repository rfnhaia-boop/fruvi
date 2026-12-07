using Fruvi.Api.Auth;
using Fruvi.Infrastructure.Security;
using Xunit;

namespace Fruvi.Tests;

public class AuthSecurityTests
{
    [Fact]
    public void Hash_novo_e_v2_e_verifica()
    {
        var h = PasswordHasher.Hash("Senha123abc");
        Assert.StartsWith("v2.", h);
        Assert.True(PasswordHasher.Verify("Senha123abc", h));
        Assert.False(PasswordHasher.Verify("Senha123abd", h));
        Assert.False(PasswordHasher.NeedsRehash(h));
    }

    [Fact]
    public void Hash_v1_antigo_ainda_entra_e_pede_regravar()
    {
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var key = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2("antiga1234", salt, 100_000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        var v1 = $"v1.100000.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
        Assert.True(PasswordHasher.Verify("antiga1234", v1));
        Assert.True(PasswordHasher.NeedsRehash(v1));
        Assert.False(PasswordHasher.Verify("", v1));
    }

    [Theory]
    [InlineData(0, 0)] [InlineData(4, 0)] [InlineData(5, 5)] [InlineData(9, 5)]
    [InlineData(10, 15)] [InlineData(14, 15)] [InlineData(15, 60)] [InlineData(500, 60)]
    public void Trava_escala_com_as_falhas(int failures, int minutes)
        => Assert.Equal(TimeSpan.FromMinutes(minutes), LoginThrottle.LockFor(failures));

    [Fact]
    public void Email_inexistente_trava_igual_e_ignora_maiusculas()
    {
        var t = new LoginThrottle(); var now = DateTime.UtcNow;
        for (var i = 0; i < 4; i++) t.RegisterUnknownFailure("Alguem@Teste.com", now);
        Assert.Null(t.LockedFor("alguem@teste.com", now));
        t.RegisterUnknownFailure("alguem@teste.com", now);
        Assert.NotNull(t.LockedFor("ALGUEM@teste.com", now));
        Assert.Null(t.LockedFor("alguem@teste.com", now.AddMinutes(6)));
    }

    [Fact]
    public void Recuperar_senha_limita_3_por_hora_por_email()
    {
        var t = new LoginThrottle(); var now = DateTime.UtcNow;
        Assert.True(t.AllowReset("a@b.com", now)); Assert.True(t.AllowReset("a@b.com", now)); Assert.True(t.AllowReset("A@b.com", now));
        Assert.False(t.AllowReset("a@b.com", now));
        Assert.True(t.AllowReset("a@b.com", now.AddMinutes(61)));
        Assert.True(t.AllowReset("outro@b.com", now));
    }
}
