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
        var conn = new SqliteConnection("DataSource=:memory:"); conn.Open();
        var services = new ServiceCollection().AddDbContext<FruviDbContext>(o => o.UseSqlite(conn)).BuildServiceProvider();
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
