using Fruvi.Api.Emails;
using Xunit;

namespace Fruvi.Tests;

public class PasswordEmailTests
{
    [Fact]
    public void Tem_o_link_o_nome_e_a_foto_do_topo()
    {
        var m = EmailTemplates.PasswordReset("https://x.dev", null, "Ana Souza", "ana@x.dev", "https://x.dev/#reset=abc123");
        Assert.Contains("href=\"https://x.dev/#reset=abc123\"", m.Html);
        Assert.Contains("https://x.dev/email/senha.jpg", m.Html);
        Assert.Contains("https://x.dev/#reset=abc123", m.Text);
        Assert.StartsWith("Ana, ", m.Subject);
    }

    [Fact]
    public void Nome_com_link_nao_entra_no_email()
    {
        var m = EmailTemplates.PasswordReset("https://x.dev", null, "<a>golpe.com", "a@x.dev", "https://x.dev/#reset=abc123");
        Assert.DoesNotContain("golpe", m.Html + m.Subject + m.Text);
    }
}
