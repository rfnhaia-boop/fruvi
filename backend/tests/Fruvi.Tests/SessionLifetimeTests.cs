using Fruvi.Api.Auth;
using Fruvi.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
using Xunit;

namespace Fruvi.Tests;

public class SessionLifetimeTests
{
    [Theory]
    [InlineData("customer", 30)]
    [InlineData("admin", 7)]
    public void Cliente_fica_30_dias_e_equipe_7(string role, int days)
    {
        var jwt = new JwtTokenService(new ConfigurationBuilder().Build(), new HostingEnvironment { EnvironmentName = "Development" });
        var token = jwt.GenerateToken(new UserProfile { Id = "u1", Email = "a@teste.com", Name = "A", Role = role }, out var exp);
        Assert.NotNull(jwt.ValidateToken(token));
        Assert.InRange((exp - DateTime.UtcNow).TotalDays, days - 0.01, days + 0.01);
    }
}
