using System.Security.Cryptography;
using System.Text;
using Fruvi.Api.Hubs;
using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fruvi.Tests;

public class PaymentTests
{
    private sealed class NullProxy : IClientProxy { public Task SendCoreAsync(string m, object?[] a, CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class NullClients : IHubClients
    {
        private static readonly NullProxy P = new();
        public IClientProxy All => P;
        public IClientProxy AllExcept(IReadOnlyList<string> e) => P;
        public IClientProxy Client(string c) => P;
        public IClientProxy Clients(IReadOnlyList<string> c) => P;
        public IClientProxy Group(string g) => P;
        public IClientProxy GroupExcept(string g, IReadOnlyList<string> e) => P;
        public IClientProxy Groups(IReadOnlyList<string> g) => P;
        public IClientProxy User(string u) => P;
        public IClientProxy Users(IReadOnlyList<string> u) => P;
    }
    private sealed class NullHub : IHubContext<FruviHub>
    {
        public IHubClients Clients { get; } = new NullClients();
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private static (FruviDbContext db, SqliteConnection conn) NewDb()
    {
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var db = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        db.Database.EnsureCreated();
        return (db, conn);
    }

    private static Order PendingOrder(string id = "FRV-TEST1", decimal total = 50m, string method = "pix") => new()
    {
        Id = id, UserId = "u1", Total = total, PaymentMethod = method, PaymentStatus = "pending", Stage = OrderStage.Novo,
        PaymentProviderId = "111", PaymentExpiresAtUtc = DateTime.UtcNow.AddMinutes(30),
        LineItems = [new OrderLineItem { OrderId = id, ProductId = "limao", ProductName = "Limão", Quantity = 2, UnitPrice = 25m }]
    };

    [Fact]
    public void Webhook_assinado_do_Mercado_Pago_confere_e_adulterado_falha()
    {
        const string secret = "segredo-de-teste";
        var gw = new MercadoPagoGateway(new HttpClient(), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["MercadoPago:WebhookSecret"] = secret }).Build());
        var manifest = "id:abc123;request-id:req-1;ts:1700000000;";
        string v1;
        using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret))) v1 = Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        Assert.True(gw.VerifyWebhook("ABC123", $"ts=1700000000,v1={v1}", "req-1"));   // id alfanumerico vai em minusculas
        Assert.False(gw.VerifyWebhook("abc124", $"ts=1700000000,v1={v1}", "req-1"));   // id trocado
        Assert.False(gw.VerifyWebhook("abc123", $"ts=1700000001,v1={v1}", "req-1"));   // data trocada
        Assert.False(gw.VerifyWebhook("abc123", $"ts=1700000000,v1={v1}", "req-2"));   // request-id trocado
        Assert.False(gw.VerifyWebhook("abc123", null, "req-1"));
        Assert.False(gw.VerifyWebhook("abc123", "lixo", "req-1"));
    }

    [Fact]
    public void Webhook_sem_segredo_configurado_recusa_tudo()
    {
        var gw = new MercadoPagoGateway(new HttpClient(), new ConfigurationBuilder().Build());
        Assert.False(gw.IsConfigured);
        Assert.False(gw.VerifyWebhook("1", "ts=1,v1=aa", "r"));
    }

    private sealed class StubMp(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        public List<(string Url, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls.Add((req.RequestUri!.ToString(), req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(reply(req)) };
        }
    }

    private static MercadoPagoGateway Mp(StubMp stub, Dictionary<string, string?>? extra = null)
        => new(new HttpClient(stub), new ConfigurationBuilder().AddInMemoryCollection(extra ?? []).Build());

    private static string OrderJson(string status) => """
        {"id":"ORD01ABC","status":"STATUS","external_reference":"FRV-TEST1","total_amount":"50.00","total_paid_amount":"50.00",
         "transactions":{"payments":[{"id":"PAY01","payment_method":{"id":"pix","qr_code":"000201PIX","qr_code_base64":""}}]}}
        """.Replace("STATUS", status);

    [Fact]
    public async Task Pix_e_criado_como_Order_com_valor_em_texto()
    {
        var stub = new StubMp(_ => OrderJson("action_required"));
        var c = await Mp(stub, new() { ["MercadoPago:TestPayerFirstName"] = "APRO" }).CreatePixAsync(PendingOrder(), "a@b.com", null, DateTime.UtcNow.AddMinutes(30), default);
        Assert.Equal("ORD01ABC", c.ProviderId);
        Assert.Equal("000201PIX", c.CopyPaste);
        Assert.Null(c.QrBase64);
        var call = Assert.Single(stub.Calls);
        Assert.Equal("https://api.mercadopago.com/v1/orders", call.Url);
        Assert.Contains("\"total_amount\":\"50.00\"", call.Body);
        Assert.Contains("\"type\":\"bank_transfer\"", call.Body);
        Assert.DoesNotContain("APRO", call.Body);   // nome de teste so vale em desenvolvimento
        Assert.Contains("a@b.com", call.Body);
    }

    [Fact]
    public async Task Cancelar_Pix_chama_o_cancelamento_da_Order_no_Mercado_Pago()
    {
        var stub = new StubMp(_ => OrderJson("canceled"));
        Assert.True(await Mp(stub).CancelAsync("ORD01ABC", default));
        Assert.Equal("https://api.mercadopago.com/v1/orders/ORD01ABC/cancel", Assert.Single(stub.Calls).Url);
        Assert.False(await Mp(stub).CancelAsync("123; drop", default));   // id estranho nem sai daqui
    }

    [Fact]
    public async Task Pix_pago_depois_de_ja_pago_por_outra_cobranca_fica_marcado_para_devolver()
    {
        var (db, conn) = NewDb();
        using (conn) using (db)
        {
            var gw = new FakePaymentGateway();
            var o = PendingOrder(method: "card"); o.PaymentProviderId = "ORDFAKE1";
            db.Orders.Add(o); await db.SaveChangesAsync();
            Assert.Equal("paid", await PaymentService.ApplyAsync(db, new NullHub(), gw, o, new ProviderPayment("ORDFAKE1", "approved", o.Id, 50m, null, null), default));
            var again = new ProviderPayment("999", "approved", o.Id, 50m, null, null);
            Assert.Equal("already_paid", await PaymentService.ApplyAsync(db, new NullHub(), gw, o, again, default));
            Assert.Equal("already_paid", await PaymentService.ApplyAsync(db, new NullHub(), gw, o, again, default));   // repetir o aviso nao duplica o registro
            Assert.Equal(1, await db.PaymentLogs.CountAsync(l => l.Event == "duplicate_payment"));
        }
    }

    [Theory]
    [InlineData("action_required", "pending")]
    [InlineData("processed", "approved")]
    [InlineData("canceled", "cancelled")]
    [InlineData("failed", "rejected")]
    [InlineData("refunded", "refunded")]
    public async Task Status_da_Order_vira_status_do_pedido(string mp, string ours)
    {
        var p = await Mp(new StubMp(_ => OrderJson(mp))).GetPaymentAsync("ORD01ABC", default);
        Assert.Equal(ours, p!.Status);
        Assert.Equal(50m, p.Amount);
        Assert.Equal("FRV-TEST1", p.ExternalReference);
    }

    [Fact]
    public async Task Id_estranho_nao_vira_chamada_ao_provedor()
    {
        var stub = new StubMp(_ => "{}");
        Assert.Null(await Mp(stub).GetPaymentAsync("../users/me", default));
        Assert.Null(await Mp(stub).GetPaymentAsync("abc123", default));
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task Aprovado_paga_uma_vez_e_grava_sinais_de_compra_so_agora()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var o = PendingOrder(); db.Orders.Add(o); await db.SaveChangesAsync();
        var gw = new FakePaymentGateway(); var hub = new NullHub();
        var p = new ProviderPayment("111", "approved", o.Id, 50m, null, null);
        Assert.Equal(0, await db.ShopEvents.CountAsync());
        Assert.Equal("paid", await PaymentService.ApplyAsync(db, hub, gw, o, p, default));
        Assert.Equal("paid", o.PaymentStatus);
        Assert.Equal(1, await db.ShopEvents.CountAsync());
        Assert.Equal("already_paid", await PaymentService.ApplyAsync(db, hub, gw, o, p, default));
        Assert.Equal(1, await db.ShopEvents.CountAsync());   // repetir o webhook nao duplica
    }

    [Theory]
    [InlineData(49.98, "mismatch")]
    [InlineData(50.00, "paid")]
    [InlineData(80.00, "paid")]
    public async Task Valor_pago_menor_que_o_pedido_nao_conta(double amount, string outcome)
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var o = PendingOrder(); db.Orders.Add(o); await db.SaveChangesAsync();
        var r = await PaymentService.ApplyAsync(db, new NullHub(), new FakePaymentGateway(), o, new ProviderPayment("111", "approved", o.Id, (decimal)amount, null, null), default);
        Assert.Equal(outcome, r);
    }

    [Fact]
    public async Task Pagamento_de_outro_pedido_ou_pix_antigo_e_ignorado()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var o = PendingOrder(); db.Orders.Add(o); await db.SaveChangesAsync();
        var gw = new FakePaymentGateway(); var hub = new NullHub();
        Assert.Equal("mismatch", await PaymentService.ApplyAsync(db, hub, gw, o, new ProviderPayment("111", "approved", "FRV-OUTRO", 50m, null, null), default));
        Assert.Equal("stale", await PaymentService.ApplyAsync(db, hub, gw, o, new ProviderPayment("999", "approved", o.Id, 50m, null, null), default));
        Assert.Equal("pending", o.PaymentStatus);
    }

    [Fact]
    public async Task Pix_cancelado_recusa_o_pedido_e_cartao_recusado_continua_pendente()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var pix = PendingOrder("FRV-PIX01"); var card = PendingOrder("FRV-CARD1", method: "card"); card.PaymentProviderId = "pref-1";
        db.Orders.AddRange(pix, card); await db.SaveChangesAsync();
        Assert.Equal("expired", await PaymentService.ApplyAsync(db, new NullHub(), new FakePaymentGateway(), pix, new ProviderPayment("111", "cancelled", pix.Id, 50m, null, null), default));
        Assert.Equal(OrderStage.Recusado, pix.Stage);
        Assert.Equal("pending", await PaymentService.ApplyAsync(db, new NullHub(), new FakePaymentGateway(), card, new ProviderPayment("555", "rejected", card.Id, 50m, null, null), default));
        Assert.Equal("pending", card.PaymentStatus);
        Assert.Equal(OrderStage.Novo, card.Stage);
    }

    [Fact]
    public async Task Pago_depois_de_expirar_fica_marcado_e_nao_vira_compra()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var o = PendingOrder(); db.Orders.Add(o); await db.SaveChangesAsync();
        var hub = new NullHub(); var gw = new FakePaymentGateway();
        await PaymentService.ExpireAsync(db, hub, o, "venceu", default);
        var r = await PaymentService.ApplyAsync(db, hub, gw, o, new ProviderPayment("111", "approved", o.Id, 50m, null, null), default);
        Assert.Equal("paid_late", r);
        Assert.Contains(await db.PaymentLogs.ToListAsync(), l => l.Event == "paid_after_expiry");
        Assert.Equal(0, await db.ShopEvents.CountAsync());
    }

    [Fact]
    public async Task Cartao_pago_sem_webhook_e_achado_pelo_numero_do_pedido()
    {
        var stub = new StubMp(_ => """{"results":[{"id":2,"status":"rejected","external_reference":"FRV-TEST1","transaction_amount":50},{"id":3,"status":"approved","external_reference":"FRV-TEST1","transaction_amount":50}]}""");
        var p = await PaymentService.CheckAsync(Mp(stub), PendingOrder(method: "card"), default);
        Assert.Equal("3", p!.ProviderId);
        Assert.Equal(50m, p.Amount);
        Assert.Contains("external_reference=FRV-TEST1", Assert.Single(stub.Calls).Url);
    }

    [Fact]
    public async Task Varredor_expira_pedido_vencido_e_poupa_o_que_ainda_esta_no_prazo()
    {
        var (db, conn) = NewDb(); using var _c = conn; using var _d = db;
        var late = PendingOrder("FRV-LATE1"); late.PaymentProviderId = ""; late.PaymentExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
        var fresh = PendingOrder("FRV-FRSH1"); fresh.PaymentProviderId = "";
        db.Orders.AddRange(late, fresh); await db.SaveChangesAsync();
        var services = new ServiceCollection();
        services.AddSingleton(_ => new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options));
        services.AddSingleton<IHubContext<FruviHub>>(new NullHub());
        using var sp = services.BuildServiceProvider();
        var sweeper = new PendingPaymentSweeper(sp.GetRequiredService<IServiceScopeFactory>(), new FakePaymentGateway(), NullLogger<PendingPaymentSweeper>.Instance);
        await sweeper.SweepAsync(default);
        using var check = new FruviDbContext(new DbContextOptionsBuilder<FruviDbContext>().UseSqlite(conn).Options);
        var l = await check.Orders.FirstAsync(x => x.Id == "FRV-LATE1"); var f = await check.Orders.FirstAsync(x => x.Id == "FRV-FRSH1");
        Assert.Equal("expired", l.PaymentStatus); Assert.Equal(OrderStage.Recusado, l.Stage);
        Assert.Equal("pending", f.PaymentStatus); Assert.Equal(OrderStage.Novo, f.Stage);
    }
}
