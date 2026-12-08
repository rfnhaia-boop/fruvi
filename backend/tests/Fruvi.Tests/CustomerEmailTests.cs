using Fruvi.Api.Auth;
using Fruvi.Api.Emails;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Fruvi.Tests;

public class CustomerEmailTests
{
    private sealed class FakeMail : IEmailSender
    {
        public List<(string To, string Subject, string Html)> Sent { get; } = [];
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public Task<bool> SendAsync(string to, string subject, string textBody, CancellationToken ct, string? htmlBody = null)
        {
            Calls++;
            if (!Fail) Sent.Add((to, subject, htmlBody ?? ""));
            return Task.FromResult(!Fail);
        }
    }

    private sealed class Env : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "t";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Test";
    }

    private static (CustomerEmailWorker worker, FakeMail mail, FruviDbContext db, SqliteConnection conn) Setup()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var services = new ServiceCollection().AddDbContext<FruviDbContext>(o => o.UseSqlite(conn)).BuildServiceProvider();
        var db = services.CreateScope().ServiceProvider.GetRequiredService<FruviDbContext>();
        db.Database.EnsureCreated();
        db.UserProfiles.Add(new UserProfile { Id = "u1", Name = "Ana Souza", Email = "ana@teste.fruvi.dev" });
        db.SaveChanges();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["App:PublicBaseUrl"] = "https://loja.teste" }).Build();
        var mail = new FakeMail();
        var worker = new CustomerEmailWorker(services.GetRequiredService<IServiceScopeFactory>(), mail, config, new Env(), NullLogger<CustomerEmailWorker>.Instance);
        return (worker, mail, db, conn);
    }

    private static Order Paid(string id = "FRV-1", DateTime? paidAt = null) => new()
    {
        Id = id, UserId = "u1", CustomerName = "Ana Souza", Total = 50m, PaymentMethod = "pix", PaymentStatus = "paid",
        PaidAtUtc = paidAt ?? DateTime.UtcNow, Stage = OrderStage.Novo, DeliveryDate = "2026-12-09", DeliveryWindow = "Amanhã · 08h às 13h",
        LineItems = [new OrderLineItem { OrderId = id, ProductId = "limao", ProductName = "Limão", Quantity = 2, UnitPrice = 25m }]
    };

    [Fact]
    public async Task Manda_confirmacao_uma_vez_so_e_depois_os_avisos_de_rota_e_entrega()
    {
        var (worker, mail, db, conn) = Setup(); using var _ = conn;
        db.Orders.Add(Paid()); await db.SaveChangesAsync();

        Assert.Equal(1, await worker.SendPendingAsync(default));
        Assert.Equal(0, await worker.SendPendingAsync(default));
        Assert.Equal("Ana, seu pedido está garantido 🍓", mail.Sent[0].Subject);
        Assert.Contains("Quarta, 09/12", mail.Sent[0].Html);
        Assert.Contains("R$ 50,00", mail.Sent[0].Html);
        Assert.Contains("https://loja.teste/#pedido=FRV-1", mail.Sent[0].Html); // o botao abre aquele pedido

        var o = await db.Orders.FirstAsync(); o.Stage = OrderStage.EmRota; o.OutForDeliveryAtUtc = DateTime.UtcNow; await db.SaveChangesAsync();
        Assert.Equal(1, await worker.SendPendingAsync(default));
        o.Stage = OrderStage.Entregue; o.DeliveredAtUtc = DateTime.UtcNow; await db.SaveChangesAsync();
        Assert.Equal(1, await worker.SendPendingAsync(default));
        Assert.Equal(3, mail.Sent.Count);
    }

    [Fact]
    public async Task Pedido_em_dinheiro_recebe_o_email_na_hora_e_nao_diz_que_foi_pago()
    {
        var (worker, mail, db, conn) = Setup(); using var _ = conn;
        var cash = Paid("FRV-D"); cash.PaymentStatus = "none"; cash.PaidAtUtc = null; cash.AcceptedAtUtc = null; cash.CreatedAtUtc = DateTime.UtcNow;
        db.Orders.Add(cash); await db.SaveChangesAsync();

        Assert.Equal(1, await worker.SendPendingAsync(default));
        Assert.Contains(">Recebido<", mail.Sent[0].Html);
        Assert.DoesNotContain(">Pago<", mail.Sent[0].Html);
        cash.AcceptedAtUtc = DateTime.UtcNow; await db.SaveChangesAsync();
        Assert.Equal(0, await worker.SendPendingAsync(default)); // aceitar nao repete o e-mail
    }

    [Fact]
    public void Boas_vindas_leva_cada_cesta_montada_para_o_app()
    {
        var html = EmailTemplates.Welcome("https://loja.teste", null, "Ana").Html;
        foreach (var id in new[] { "feira-casa", "familia-ceasa", "reserva-exoticas" })
            Assert.Contains($"https://loja.teste/#cesta={id}", html);
    }

    [Fact]
    public async Task Pedido_nao_pago_ou_antigo_nao_gera_email()
    {
        var (worker, mail, db, conn) = Setup(); using var _ = conn;
        var pending = Paid("FRV-P"); pending.PaymentStatus = "pending"; pending.PaidAtUtc = null;
        db.Orders.AddRange(pending, Paid("FRV-VELHO", DateTime.UtcNow.AddDays(-3)));
        await db.SaveChangesAsync();

        Assert.Equal(0, await worker.SendPendingAsync(default));
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task Quem_desligou_o_aviso_de_entrega_nao_recebe_rota_mas_recebe_a_confirmacao()
    {
        var (worker, mail, db, conn) = Setup(); using var _ = conn;
        (await db.UserProfiles.FirstAsync()).NotifyDelivery = false;
        var o = Paid(); o.Stage = OrderStage.EmRota; o.OutForDeliveryAtUtc = DateTime.UtcNow;
        db.Orders.Add(o); await db.SaveChangesAsync();

        Assert.Equal(1, await worker.SendPendingAsync(default));
        Assert.Contains("garantido", mail.Sent.Single().Subject);
    }

    [Fact]
    public async Task Falha_de_envio_tenta_no_maximo_tres_vezes()
    {
        var (worker, mail, db, conn) = Setup(); using var _ = conn;
        mail.Fail = true;
        db.EmailLogs.Add(CustomerEmailWorker.Row(CustomerEmailWorker.Welcome, "u1")); await db.SaveChangesAsync();

        for (var i = 0; i < 6; i++) await worker.SendPendingAsync(default);
        Assert.Equal(3, mail.Calls);
    }

    [Theory]
    [InlineData("Ana Souza", "Ana")]
    [InlineData("José", "José")]
    [InlineData("www.golpe.com ganhe", "")]
    [InlineData("<script>", "")]
    [InlineData("", "")]
    public void So_o_primeiro_nome_com_letras_entra_no_email(string name, string expected)
        => Assert.Equal(expected, EmailTemplates.FirstName(name));

    [Fact]
    public void Texto_do_cliente_nao_vira_html()
    {
        var o = Paid(); o.DeliveryPlace = "<img src=x onerror=alert(1)>";
        var html = EmailTemplates.Confirmed("https://loja.teste", null, o, []).Html;
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("&lt;img src=x", html);
    }
}
