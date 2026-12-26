using Fruvi.Api.Push;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;

namespace Fruvi.Tests;

public class PushTests
{
    private sealed class FakePush : IPushSender
    {
        public List<(string Device, PushMessage Message)> Sent { get; } = [];
        public PushResult Answer { get; set; } = PushResult.Sent;
        public Task<PushResult> SendAsync(PushDevice device, PushMessage message, CancellationToken ct)
        {
            Sent.Add((device.Id, message));
            return Task.FromResult(Answer);
        }
    }

    // sexta-feira, 11h de Brasília
    private static readonly DateTime Friday = new(2026, 12, 11, 14, 0, 0, DateTimeKind.Utc);

    private static (PushWorker worker, FakePush push, FruviDbContext db) Setup()
    {
        // com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL
        var serviceList = new ServiceCollection();
        if (Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES") is { Length: > 0 } postgres)
        {
            var target = new Npgsql.NpgsqlConnectionStringBuilder(postgres) { Database = $"push_{Guid.NewGuid():N}" }.ToString();
            serviceList.AddDbContext<FruviDbContext, PostgresFruviDbContext>(o => o.UseNpgsql(target));
        }
        else
        {
            var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
            serviceList.AddDbContext<FruviDbContext>(o => o.UseSqlite(conn));
        }
        var services = serviceList.BuildServiceProvider();
        var db = services.CreateScope().ServiceProvider.GetRequiredService<FruviDbContext>();
        db.Database.EnsureCreated();
        db.UserProfiles.Add(new UserProfile { Id = "u1", Name = "Ana Souza", Email = "ana@teste.fruvi.dev" });
        db.UserProfiles.Add(new UserProfile { Id = "adm", Name = "Equipe", Email = "equipe@teste.fruvi.dev", Role = "admin" });
        db.StaffMembers.Add(new StaffMember { UserId = "adm", Role = "administrator", PermissionsCsv = string.Join(",", Fruvi.Domain.Security.Permissions.Roles["administrator"]) });
        db.SaveChanges();
        var push = new FakePush();
        var worker = new PushWorker(services.GetRequiredService<IServiceScopeFactory>(), push, new ConfigurationBuilder().Build(), NullLogger<PushWorker>.Instance);
        return (worker, push, db);
    }

    private static PushDevice Device(string id, string user, bool team = false, DateTime? at = null) =>
        new() { Id = id, UserId = user, Endpoint = "https://fcm.googleapis.com/fcm/send/" + id, Team = team, CreatedAtUtc = at ?? Friday.AddHours(-1) };

    private static Order Order(string id, DateTime at, OrderStage stage = OrderStage.Novo) =>
        new() { Id = id, UserId = "u1", CustomerName = "Ana Souza", Total = 82.04m, CreatedAtUtc = at, Stage = stage };

    [Fact]
    public void Cifra_igual_ao_exemplo_do_padrao()
    {
        // RFC 8291, apêndice A
        var publica = WebPushCrypto.Decode("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        var remetente = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = WebPushCrypto.Decode("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new ECPoint { X = publica[1..33], Y = publica[33..] },
        };
        var body = WebPushCrypto.Encrypt("When I grow up, I want to be a watermelon"u8.ToArray(),
            "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4", "BTBZMqHH6r4Tts7J_aSIgg",
            remetente, WebPushCrypto.Decode("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            WebPushCrypto.Encode(body));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://web.push.apple.com/QAbc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://127.0.0.1/", false)]
    [InlineData("https://fcm.googleapis.com.atacante.com/x", false)]
    [InlineData("https://fcm.googleapis.com:8443/x", false)]
    public void So_aceita_servicos_de_notificacao_conhecidos(string endpoint, bool ok) => Assert.Equal(ok, WebPushCrypto.IsPushEndpoint(endpoint));

    [Fact]
    public async Task Pedido_novo_avisa_cliente_e_equipe_uma_vez_so()
    {
        var (worker, push, db) = Setup();
        db.PushDevices.AddRange(Device("cli", "u1", at: Friday.AddDays(-3)), Device("eq", "adm", true), Device("ex-equipe", "u1", true));
        db.Orders.Add(Order("FRV-1", Friday.AddMinutes(-1)));
        await db.SaveChangesAsync();

        await worker.SendPendingAsync(Friday, default);
        await worker.SendPendingAsync(Friday.AddMinutes(1), default);

        Assert.Equal(["cli", "eq"], push.Sent.Select(s => s.Device).Order());
        var equipe = push.Sent.Single(s => s.Device == "eq").Message;
        Assert.Contains("R$ 82,04", equipe.Title);
        Assert.Equal("/#pedido=FRV-1", push.Sent.Single(s => s.Device == "cli").Message.Url);
    }

    [Fact]
    public async Task Mensagem_de_cliente_avisa_so_a_equipe_uma_vez()
    {
        var (worker, push, db) = Setup();
        db.PushDevices.AddRange(Device("eq", "adm", true), Device("cli", "u1", at: Friday.AddDays(-3)));
        db.Conversations.Add(new Conversation { Id = "c1", UserId = "u1", CustomerName = "Ana Souza" });
        db.ChatMessages.Add(new ChatMessage { ConversationId = "c1", From = "client", Text = "Cadê meu pedido?", CreatedAtUtc = Friday.AddMinutes(-2) });
        db.ChatMessages.Add(new ChatMessage { ConversationId = "c1", From = "agent", Text = "Já vai", CreatedAtUtc = Friday.AddMinutes(-1) });
        await db.SaveChangesAsync();

        await worker.SendPendingAsync(Friday, default);
        await worker.SendPendingAsync(Friday.AddMinutes(1), default);

        var aviso = Assert.Single(push.Sent, s => s.Message.Title.Contains("Mensagem"));
        Assert.Equal("eq", aviso.Device);
        Assert.Equal("Cadê meu pedido?", aviso.Message.Body);
    }

    [Fact]
    public async Task Quem_acabou_de_ligar_os_avisos_recebe_as_boas_vindas_uma_vez()
    {
        var (worker, push, db) = Setup();
        db.PushDevices.Add(Device("cli", "u1"));
        await db.SaveChangesAsync();

        await worker.SendPendingAsync(Friday, default);
        await worker.SendPendingAsync(Friday.AddHours(1), default);

        Assert.Equal("Oi, Ana! 👋", Assert.Single(push.Sent).Message.Title);
    }

    [Fact]
    public async Task Mensagem_do_meio_do_dia_respeita_horario_intervalo_e_o_limite_da_semana()
    {
        var (worker, push, db) = Setup();
        var Friday = new DateTime(2026, 11, 13, 14, 0, 0, DateTimeKind.Utc); // semana sem data comemorativa por perto
        db.PushDevices.Add(Device("cli", "u1", at: Friday.AddDays(-30)));
        await db.SaveChangesAsync();

        Assert.Equal(0, await worker.SendPromosAsync(Friday.AddHours(2), default)); // 13h: fora do horário
        Assert.Equal(1, await worker.SendPromosAsync(Friday, default));
        Assert.StartsWith("Sextou", push.Sent[0].Message.Title);
        Assert.Equal(0, await worker.SendPromosAsync(Friday.AddHours(6), default)); // mesmo dia
        Assert.Equal(0, await worker.SendPromosAsync(Friday.AddDays(1), default));  // dia seguinte

        for (var d = 2; d <= 6; d++) await worker.SendPromosAsync(Friday.AddDays(d), default);
        Assert.Equal(3, push.Sent.Count); // sexta + 2 na semana
    }

    [Fact]
    public async Task Sem_mensagem_para_quem_desligou_ou_tem_pedido_recente()
    {
        var (worker, push, db) = Setup();
        var device = Device("cli", "u1", at: Friday.AddDays(-30));
        device.Promos = false;
        db.PushDevices.Add(device);
        await db.SaveChangesAsync();
        Assert.Equal(0, await worker.SendPromosAsync(Friday, default));

        device.Promos = true;
        db.Orders.Add(Order("FRV-2", Friday.AddDays(-1), OrderStage.Entregue));
        await db.SaveChangesAsync();
        Assert.Equal(0, await worker.SendPromosAsync(Friday, default));
        Assert.Empty(push.Sent);
    }

    /// <summary>Um dia às 11h (ou outra hora) de Brasília, já em UTC.</summary>
    private static DateTime Br(int day, int hour = 11, int month = 12, int year = 2026) => new(year, month, day, hour + 3, 0, 0, DateTimeKind.Utc);

    private static async Task<(PushWorker worker, FakePush push, FruviDbContext db)> StoreAsync(DateTime since, int capacity = 20)
    {
        var (worker, push, db) = Setup();
        db.DeliveryCalendars.RemoveRange(db.DeliveryCalendars); db.DeliverySlots.RemoveRange(db.DeliverySlots);
        await db.SaveChangesAsync();
        db.DeliveryCalendars.Add(new DeliveryCalendar());
        db.DeliverySlots.Add(new DeliverySlot { Id = "manha", Label = "07h–09h", Name = "Manhã", StartHour = 7, Capacity = capacity, Active = true });
        db.PushDevices.Add(Device("cli", "u1", at: since));
        await db.SaveChangesAsync();
        return (worker, push, db);
    }

    [Fact]
    public async Task Ano_novo_avisa_dois_dias_antes_e_na_vespera_sem_passar_de_tres_na_semana()
    {
        var (worker, push, _) = await StoreAsync(Br(1, month: 11));
        var days = new List<(int Day, string Title)>();
        for (var d = 24; d <= 31; d++)
            foreach (var h in new[] { 9, 11, 17 })
            {
                var before = push.Sent.Count;
                await worker.SendPromosAsync(Br(d, h), default);
                days.AddRange(push.Sent.Skip(before).Select(s => (d, s.Message.Title)));
            }

        Assert.Equal([(29, "O Ano Novo tá chegando 🥂"), (30, "Última chamada para a virada 🍇")], days.Where(d => d.Day is 28 or 29 or 30));
        Assert.Contains(push.Sent, s => s.Message.Body == "Faça a feira da virada. Dá para receber até quinta, 31/12.");
        for (var d = 24; d <= 31; d++) Assert.True(days.Count(x => x.Day > d - 7 && x.Day <= d) <= 3, string.Join(" | ", days));
    }

    [Theory]
    [InlineData("comprou")]
    [InlineData("fechado")]
    [InlineData("lotado")]
    [InlineData("desligou")]
    public async Task Ano_novo_nao_incomoda_quem_ja_pediu_nem_oferece_dia_que_nao_da(string caso)
    {
        var (worker, push, db) = await StoreAsync(Br(1, month: 11), caso == "lotado" ? 1 : 20);
        if (caso == "comprou") db.Orders.Add(Order("FRV-9", Br(26)));
        if (caso == "lotado") { var o = Order("FRV-8", Br(20)); o.UserId = "outro"; o.DeliveryDate = "2026-12-31"; o.DeliverySlotId = "manha"; db.Orders.Add(o); }
        if (caso == "desligou") (await db.PushDevices.SingleAsync()).Promos = false;
        if (caso == "fechado") db.DeliveryExceptions.Add(new DeliveryException { Date = "2026-12-31", Kind = "closed", Name = "Folga" });
        await db.SaveChangesAsync();

        await worker.SendPromosAsync(Br(29), default);

        // com a loja fechada no dia 31, o último dia vira 30: o aviso do dia 29 já é a última chamada
        if (caso == "fechado") Assert.Equal("Última chamada para a virada 🍇", Assert.Single(push.Sent).Message.Title);
        else Assert.Empty(push.Sent);
    }

    [Theory]
    [InlineData(2027, 3, 28)]
    [InlineData(2028, 4, 16)]
    [InlineData(2030, 4, 21)]
    public void Pascoa_no_dia_certo(int y, int m, int d) => Assert.Equal(new DateTime(y, m, d), Fruvi.Api.Push.Seasons.Easter(y));

    [Fact]
    public void Datas_do_ano_avisam_antes_do_ultimo_dia_de_entrega()
    {
        var plan = new Fruvi.Api.Orders.DeliveryPlan(new DeliveryCalendar(), [], [new DeliverySlot { Id = "manha", Label = "07h–09h", StartHour = 7, Capacity = 20, Active = true }]);
        var waves = Seasons.Between(plan, new(2027, 1, 1), new(2027, 12, 31)).Select(w => $"{w.Season.Name} {w.Deadline.AddDays(w.Last ? -1 : -2):dd/MM}");
        Assert.Equal(["Ano Novo 29/12", "Ano Novo 30/12", "Páscoa 25/03", "Páscoa 26/03", "Dia das Mães 06/05", "Dia das Mães 07/05",
            "Dia dos Pais 05/08", "Dia dos Pais 06/08", "Natal 22/12", "Natal 23/12"], waves);
    }

    [Fact]
    public async Task Cupom_acabando_e_uma_semana_da_entrega_entram_no_lugar_da_mensagem_comum()
    {
        var now = Br(13, month: 11);
        var (worker, push, db) = await StoreAsync(Br(1, month: 10));
        db.Coupons.Add(new Coupon { Code = "VALE10AAA", UserId = "u1", Label = "10% OFF", Type = "pct", Value = 0.10m, MinOrder = 250, Conditions = "Pedidos a partir de R$ 250", Expires = "Até 14/11", ExpiresAtUtc = now.AddHours(30), CreatedAtUtc = now.AddDays(-6) });
        var o = Order("FRV-7", now.AddDays(-7), OrderStage.Entregue); o.DeliveredAtUtc = now.AddDays(-4);
        db.Orders.Add(o);
        await db.SaveChangesAsync();

        await worker.SendPromosAsync(now, default);
        await worker.SendPromosAsync(now.AddDays(3), default); // segunda: sete dias da entrega
        Assert.Equal(["Seu cupom está acabando ⏰", "E a fruteira, como tá? 🍊"], push.Sent.Select(s => s.Message.Title));
        Assert.Equal("10% OFF · Pedidos a partir de R$ 250. Até 14/11.", push.Sent[0].Message.Body);
        Assert.Equal("/#repetir=FRV-7", push.Sent[1].Message.Url);
        await worker.SendPromosAsync(now.AddDays(5), default);
        Assert.DoesNotContain(push.Sent.Skip(2), s => s.Message.Title.Contains("fruteira, como"));
    }

    [Fact]
    public async Task Pix_parado_cancelamento_e_vespera_avisam_uma_vez()
    {
        var (worker, push, db) = Setup();
        db.PushDevices.Add(Device("cli", "u1", at: Friday.AddDays(-3)));
        var pix = Order("FRV-PIX", Friday); pix.PaymentStatus = "pending"; pix.PaymentMethod = "pix"; pix.PaymentExpiresAtUtc = Friday.AddMinutes(30);
        var venceu = Order("FRV-VENCEU", Friday.AddHours(-1), OrderStage.Recusado); venceu.PaymentStatus = "expired"; venceu.RejectedAtUtc = Friday;
        var recusado = Order("FRV-NAO", Friday.AddHours(-1), OrderStage.Recusado); recusado.RejectedAtUtc = Friday; recusado.RejectReason = "Faltou produto.";
        db.Orders.AddRange(pix, venceu, recusado);
        await db.SaveChangesAsync();

        await worker.SendPendingAsync(Friday.AddMinutes(5), default);
        Assert.Equal("Faltou produto. Toque para ver.", Assert.Single(push.Sent).Message.Body);
        await worker.SendPendingAsync(Friday.AddMinutes(11), default);
        await worker.SendPendingAsync(Friday.AddMinutes(12), default);
        Assert.Equal(2, push.Sent.Count);
        Assert.Equal("Guardamos o pedido até 11:30. Toque para pagar.", push.Sent[1].Message.Body);

        push.Sent.Clear();
        var amanha = Order("FRV-AMANHA", Friday.AddHours(-20)); amanha.DeliveryDate = "2026-12-12"; amanha.DeliveryWindow = "Sábado, 12 Dez · 07h–09h";
        var agora = Order("FRV-AGORA", Friday.AddHours(6)); agora.DeliveryDate = "2026-12-12";
        db.Orders.AddRange(amanha, agora);
        await db.SaveChangesAsync();
        foreach (var h in new[] { 6, 7, 8, 9 }) await worker.SendPendingAsync(Friday.AddHours(h), default); // 17h às 20h
        var vespera = Assert.Single(push.Sent, s => s.Message.Title.StartsWith("Amanhã"));
        Assert.Equal("Suas frutas chegam no horário 07h–09h.", vespera.Message.Body);
        Assert.Equal("/#pedido=FRV-AMANHA", vespera.Message.Url);
    }

    [Fact]
    public async Task Resposta_da_equipe_e_troca_de_item_avisam_o_cliente_certo()
    {
        var (worker, push, db) = Setup();
        db.UserProfiles.Add(new UserProfile { Id = "u2", Name = "Bia", Email = "bia@teste.fruvi.dev" });
        db.PushDevices.AddRange(Device("cli", "u1", at: Friday.AddDays(-3)), Device("outra", "u2", at: Friday.AddDays(-3)), Device("eq", "adm", true));
        db.Conversations.Add(new Conversation { Id = "c1", UserId = "u1", CustomerName = "Ana Souza" });
        db.ChatMessages.Add(new ChatMessage { ConversationId = "c1", From = "agent", Text = "Oi, Ana!", CreatedAtUtc = Friday.AddMinutes(-2) });
        db.ChatMessages.Add(new ChatMessage { ConversationId = "c1", From = "agent", Text = "Já saiu daqui.", CreatedAtUtc = Friday.AddMinutes(-1) });
        db.Orders.Add(Order("FRV-T", Friday.AddDays(-2), OrderStage.Separacao));
        db.OrderChanges.Add(new OrderChange { OrderId = "FRV-T", FromName = "Manga Palmer", Name = "Manga Tommy", CreatedAtUtc = Friday.AddMinutes(-5) });
        db.OrderChanges.Add(new OrderChange { OrderId = "FRV-T", FromName = "Alface", Name = "Rúcula", Status = "applied", CreatedAtUtc = Friday.AddMinutes(-5) });
        await db.SaveChangesAsync();

        await worker.SendPendingAsync(Friday, default);
        await worker.SendPendingAsync(Friday.AddMinutes(1), default);

        Assert.Equal(2, push.Sent.Count);
        Assert.All(push.Sent, s => Assert.Equal("cli", s.Device));
        Assert.Contains(push.Sent, s => s.Message is { Title: "A Fruvi respondeu 💬", Body: "Já saiu daqui.", Url: "/#conversa" });
        Assert.Contains(push.Sent, s => s.Message is { Body: "Manga Palmer por Manga Tommy? Toque para responder.", Url: "/#pedido=FRV-T" });
    }

    [Fact]
    public async Task Aparelho_que_nao_existe_mais_e_apagado()
    {
        var (worker, push, db) = Setup();
        push.Answer = PushResult.Gone;
        db.PushDevices.Add(Device("cli", "u1"));
        await db.SaveChangesAsync();

        await worker.SendPendingAsync(Friday, default);

        db.ChangeTracker.Clear();
        Assert.Empty(await db.PushDevices.ToListAsync());
    }
}
