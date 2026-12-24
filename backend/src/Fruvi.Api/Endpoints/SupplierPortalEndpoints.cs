using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Api.Orders;
using Fruvi.Api.Push;
using Fruvi.Api.Suppliers;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Central do fornecedor (/api/fornecedor, só para a conta dele) e o acompanhamento da Fruvi (/api/team/fornecedor).</summary>
public static class SupplierPortalEndpoints
{
    public sealed record LoteRequest(List<string>? Pedidos);
    public sealed record MarcarRequest(List<int>? Itens, bool Separado = true);
    public sealed record FaltaRequest(int Item, string? Motivo, int? Tem = null);
    public sealed record ProximaRequest(string? Pedido);
    public sealed record EntregarRequest(string? Pedido, bool Vizinho = false, string? Onde = null);
    public sealed record AparelhoRequest(string? Endpoint, string? P256dh, string? Auth);
    public sealed record DecisaoRequest(string? Acao);
    public sealed record AcessoRequest(string? Email);
    public sealed record AcertoRequest(string? Ate);

    private static SupplierUser Eu(HttpContext ctx) => (SupplierUser)ctx.Items["fornecedor"]!;

    private static IResult Recusa(SupplierPortal.Problema p) => p.Code switch
    {
        "not_found" => Results.NotFound(p),
        "empty" or "too_many" or "reason" or "neighbor_where" => Results.BadRequest(p),
        _ => Results.Conflict(p)
    };

    public static IEndpointRouteBuilder MapSupplierPortalEndpoints(this IEndpointRouteBuilder app)
    {
        var f = app.MapGroup("/api/fornecedor").WithTags("Fornecedor").RequireAuthorization("Customer");
        // o acesso é lido do banco a cada chamada: desligar vale na hora
        f.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var db = http.RequestServices.GetRequiredService<FruviDbContext>();
            var uid = http.GetFruviUserId();
            var user = await db.SupplierUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == uid && u.Active, http.RequestAborted);
            if (user is null || !await db.Suppliers.AnyAsync(s => s.Id == user.SupplierId && s.Active, http.RequestAborted))
                return Results.Json(new { error = "Esta conta não tem acesso de fornecedor.", code = "not_supplier" }, statusCode: 403);
            http.Items["fornecedor"] = user;
            db.Actor = "fornecedor: " + (http.User.Identity?.Name ?? "");
            db.ActorId = uid;
            http.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        f.MapGet("/hoje", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) => Results.Ok(await SupplierPortal.HojeAsync(db, Eu(ctx), DateTime.UtcNow, ct)));

        f.MapGet("/receber", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var dias = await SupplierPortal.ReceberAsync(db, Eu(ctx).SupplierId, DateTime.UtcNow, ct);
            return Results.Ok(new { aberto = dias.Sum(d => d.Aberto), dias });
        });

        f.MapPost("/aceitar", (LoteRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            Agir(ctx, db, hub, r.Pedidos, SupplierPortal.AceitarAsync(db, Eu(ctx).SupplierId, r.Pedidos, ct), ct));

        f.MapPost("/marcar", async (MarcarRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            await Agir(ctx, db, hub, await PedidosDe(db, r.Itens, ct), SupplierPortal.MarcarAsync(db, Eu(ctx).SupplierId, r.Itens, r.Separado, ct), ct));

        f.MapPost("/concluir", (LoteRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            Agir(ctx, db, hub, r.Pedidos, SupplierPortal.ConcluirAsync(db, Eu(ctx).SupplierId, r.Pedidos, ct), ct));

        f.MapPost("/sair", (LoteRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            Agir(ctx, db, hub, r.Pedidos, SupplierPortal.SairAsync(db, Eu(ctx).SupplierId, r.Pedidos, ct), ct));

        f.MapPost("/saidas/{id:int}/proxima", (int id, ProximaRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            Agir(ctx, db, hub, [], SupplierPortal.ProximaAsync(db, Eu(ctx).SupplierId, id, r.Pedido, ct), ct));

        f.MapPost("/entregar", (EntregarRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            Agir(ctx, db, hub, [r.Pedido ?? ""], SupplierPortal.EntregarAsync(db, Eu(ctx).SupplierId, r.Pedido, r.Vizinho, r.Onde, ct), ct));

        f.MapPost("/faltas", async (FaltaRequest r, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            await Agir(ctx, db, hub, await PedidosDe(db, [r.Item], ct), SupplierPortal.AvisarFaltaAsync(db, Eu(ctx).SupplierId, r.Item, r.Motivo, ct, r.Tem), ct));

        f.MapDelete("/faltas/{item:int}", async (int item, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
            await Agir(ctx, db, hub, await PedidosDe(db, [item], ct), SupplierPortal.DesfazerFaltaAsync(db, Eu(ctx).SupplierId, item, ct), ct));

        f.MapPost("/avisos", async (AparelhoRequest r, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var (endpoint, p256dh, auth) = (r.Endpoint ?? "", r.P256dh ?? "", r.Auth ?? "");
            if (!WebPushCrypto.IsPushEndpoint(endpoint) || p256dh.Length > 120 || auth.Length > 40 || !WebPushCrypto.IsValidSubscription(p256dh, auth))
                return Results.BadRequest(new { error = "Este aparelho não conseguiu ativar os avisos." });
            var id = AparelhoId(endpoint);
            var aparelho = await db.SupplierDevices.FirstOrDefaultAsync(d => d.Id == id, ct);
            if (aparelho is null)
            {
                var meus = await db.SupplierDevices.Where(d => d.UserId == Eu(ctx).UserId).OrderBy(d => d.CreatedAtUtc).ToListAsync(ct);
                if (meus.Count >= 5) db.SupplierDevices.Remove(meus[0]);
                db.SupplierDevices.Add(aparelho = new SupplierDevice { Id = id, Endpoint = endpoint });
            }
            (aparelho.UserId, aparelho.P256dh, aparelho.Auth) = (Eu(ctx).UserId, p256dh, auth);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ligado = true });
        });

        f.MapPost("/avisos/desligar", async (AparelhoRequest r, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var id = AparelhoId(r.Endpoint ?? "");
            var uid = Eu(ctx).UserId;
            await db.SupplierDevices.Where(d => d.Id == id && d.UserId == uid).ExecuteDeleteAsync(ct);
            return Results.Ok(new { ligado = false });
        });

        // ---------- lado da Fruvi ----------

        // sem "dia": o que está em andamento e o entregue hoje; com "dia": o que foi entregue naquele dia
        app.MapGet("/api/team/fornecedor", async (string? dia, HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            DateOnly passado = default;
            if (dia is not null && !DateOnly.TryParseExact(dia, "yyyy-MM-dd", out passado)) return Results.BadRequest(new { error = "Dia inválido." });
            var custos = ctx.Can(Permissions.CostsView) || ctx.Can(Permissions.FinanceView);
            var hoje = SupplierPortal.Dia(DateTime.UtcNow);
            var (de, ate) = dia is null ? (SupplierPortal.Inicio(DateOnly.Parse(hoje)), DateTime.UtcNow.AddDays(1)) : (SupplierPortal.Inicio(passado), SupplierPortal.Inicio(passado.AddDays(1)));
            var pares = await (from s in db.SupplierOrders.AsNoTracking()
                               join o in db.Orders.AsNoTracking().Include(o => o.LineItems) on s.OrderId equals o.Id
                               where o.ReleasedAtUtc == null && o.ArchivedAtUtc == null && o.Stage != OrderStage.Recusado
                                   && (o.Stage == OrderStage.Entregue ? o.DeliveredAtUtc >= de && o.DeliveredAtUtc < ate : dia == null)
                               select new { s, o }).ToListAsync(ct);
            var ids = pares.Select(p => p.o.Id).ToList();
            var totais = custos ? await SupplierPortal.TotaisAsync(db, ids, ct) : [];
            // falta e troca valem também para pedido que não passa pelo aplicativo do fornecedor
            var comMudanca = dia is not null ? ids : ids.Union(await db.Orders.AsNoTracking()
                .Where(o => (o.Stage == OrderStage.Agendado || o.Stage == OrderStage.Separacao || o.Stage == OrderStage.Conferencia || o.Stage == OrderStage.EmRota) && o.ReleasedAtUtc == null && o.ArchivedAtUtc == null
                    && (db.SupplierShortages.Any(x => x.OrderId == o.Id) || db.OrderChanges.Any(c => c.OrderId == o.Id)))
                .Select(o => o.Id).ToListAsync(ct)).ToList();
            var faltas = await (from x in db.SupplierShortages.AsNoTracking()
                                join l in db.OrderLineItems.AsNoTracking() on x.OrderLineItemId equals l.Id
                                where comMudanca.Contains(x.OrderId)
                                select new { x.Id, pedido = x.OrderId, item = l.Id, nome = l.ChangedName ?? l.ProductName, qtd = l.ChangedQuantity ?? l.Quantity, tem = x.AvailableQuantity, motivo = x.Reason, situacao = x.Status, valor = x.Refund }).ToListAsync(ct);
            var viagens = pares.Where(p => p.s.TripId != null && p.o.Stage >= OrderStage.EmRota).GroupBy(p => p.s.TripId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderBy(p => p.s.Position).Select(p => p.o.Id).ToList());
            var saidas = (await db.SupplierTrips.AsNoTracking().Where(t => viagens.Keys.Contains(t.Id)).OrderBy(t => t.StartedAtUtc).ToListAsync(ct))
                .Select(t => new { t.Id, numero = t.Number, saiuEm = t.StartedAtUtc, pedidos = viagens[t.Id] });
            var fornecedores = await db.Suppliers.AsNoTracking().Where(s => s.Active).OrderBy(s => s.Name)
                .Select(s => new { s.Id, nome = s.Name, acesso = db.SupplierUsers.Any(u => u.SupplierId == s.Id && u.Active) }).ToListAsync(ct);
            // dias anteriores que têm entrega, para a equipe escolher
            var antes = SupplierPortal.Inicio(DateOnly.Parse(hoje));
            var desde = antes.AddDays(-60);
            var dias = dia is not null ? [] : (await (from s in db.SupplierOrders.AsNoTracking()
                                                      join o in db.Orders.AsNoTracking() on s.OrderId equals o.Id
                                                      where o.Stage == OrderStage.Entregue && o.ReleasedAtUtc == null && o.ArchivedAtUtc == null && o.DeliveredAtUtc >= desde && o.DeliveredAtUtc < antes
                                                      select o.DeliveredAtUtc!.Value).ToListAsync(ct))
                .GroupBy(SupplierPortal.Dia).OrderByDescending(g => g.Key).Select(g => new { dia = g.Key, pedidos = g.Count() }).ToList();
            var trocas = (await db.OrderChanges.AsNoTracking().Where(c => comMudanca.Contains(c.OrderId)).OrderBy(c => c.Id).ToListAsync(ct)).Select(c => OrderChanges.ForTeam(c, custos, ctx.Can(Permissions.OrdersView)));
            return Results.Ok(new
            {
                trocas, dias, ordens = dia is null ? null : pares.Select(p => p.o), // dia antigo pode já não estar na lista geral da equipe
                ligado = fornecedores.Any(s => s.acesso), fornecedores, custos,
                pode = new { decidir = ctx.Can(Permissions.OrdersCancel), receber = ctx.Can(Permissions.FinanceView), acertar = ctx.Can(Permissions.FinanceManage), acesso = ctx.Can(Permissions.TeamManage) },
                pedidos = pares.Select(p => new { id = p.o.Id, fornecedor = p.s.SupplierId, custo = custos ? totais.GetValueOrDefault(p.o.Id).Valor : (decimal?)null, semCusto = custos ? totais.GetValueOrDefault(p.o.Id).SemCusto : 0 }),
                saidas, faltas
            });
        }).WithTags("Fornecedor").RequirePermission(Permissions.OrdersView).RequireAuthorization("AdminOnly");

        app.MapPost("/api/team/faltas/{id:int}", async (int id, DecisaoRequest r, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (r.Acao is not ("tirar" or "manter")) return Results.BadRequest(new { error = "Escolha tirar ou manter o item." });
            if (await SupplierPortal.DecidirAsync(db, id, r.Acao == "tirar", ct) is { } problema) return Recusa(problema);
            var dono = await (from x in db.SupplierShortages.AsNoTracking() join o in db.Orders.AsNoTracking() on x.OrderId equals o.Id where x.Id == id select new { o.Id, o.UserId }).FirstAsync(ct);
            await hub.PrivateChangedAsync(dono.UserId, new { area = "orders", id = dono.Id }, ct);
            return Results.NoContent();
        }).WithTags("Fornecedor").RequirePermission(Permissions.OrdersCancel).RequireAuthorization("AdminOnly");

        // dinheiro: a soma por dia e o registro de que foi acertado (nada é transferido)
        app.MapGet("/api/team/fornecedor/{supplierId:int}/receber", async (int supplierId, FruviDbContext db, CancellationToken ct) =>
        {
            var dias = await SupplierPortal.ReceberAsync(db, supplierId, DateTime.UtcNow, ct);
            return Results.Ok(new { aberto = dias.Sum(d => d.Aberto), dias });
        }).WithTags("Fornecedor").RequirePermission(Permissions.FinanceView).RequireAuthorization("AdminOnly");

        app.MapPost("/api/team/fornecedor/{supplierId:int}/acertar", async (int supplierId, AcertoRequest r, FruviDbContext db, CancellationToken ct) =>
        {
            if (!DateOnly.TryParseExact(r.Ate, "yyyy-MM-dd", out _)) return Results.BadRequest(new { error = "Informe até qual dia foi pago." });
            db.ChangeReason = "acerto com o fornecedor até " + r.Ate;
            var (pedidos, valor, semCusto) = await SupplierPortal.AcertarAsync(db, supplierId, r.Ate!, ct);
            return Results.Ok(new { pedidos, valor, semCusto });
        }).WithTags("Fornecedor").RequirePermission(Permissions.FinanceManage).RequireAuthorization("AdminOnly");

        // acesso: a pessoa cria a conta na loja e a Fruvi libera pelo e-mail
        var acesso = app.MapGroup("/api/purchasing/suppliers/{supplierId:int}/access").WithTags("Fornecedor").RequireAuthorization("AdminOnly").RequirePermission(Permissions.TeamManage);

        acesso.MapGet("/", async (int supplierId, FruviDbContext db, CancellationToken ct) => Results.Ok(await (
            from s in db.SupplierUsers.AsNoTracking()
            join u in db.UserProfiles.AsNoTracking() on s.UserId equals u.Id
            where s.SupplierId == supplierId && s.Active
            orderby u.Name
            select new { userId = u.Id, name = u.Name, email = u.Email, s.UpdatedAtUtc, s.UpdatedBy }).ToListAsync(ct)));

        acesso.MapPost("/", async (int supplierId, AcessoRequest r, FruviDbContext db, CancellationToken ct) =>
        {
            if (!await db.Suppliers.AnyAsync(s => s.Id == supplierId && s.Active, ct)) return Results.NotFound(new { error = "Fornecedor não encontrado ou inativo." });
            var email = (r.Email ?? "").Trim().ToLowerInvariant();
            var user = email.Length == 0 ? null : await db.UserProfiles.AsNoTracking().FirstOrDefaultAsync(u => u.Email.ToLower() == email, ct);
            if (user is null) return Results.NotFound(new { error = "Não existe conta com esse e-mail. Peça para a pessoa criar a conta na loja primeiro." });
            if (user.Role == "admin") return Results.Conflict(new { error = "Essa conta é da equipe da Fruvi. O fornecedor precisa de uma conta só dele." });
            var membro = await db.SupplierUsers.FirstOrDefaultAsync(s => s.UserId == user.Id, ct);
            if (membro is { Active: true } && membro.SupplierId != supplierId) return Results.Conflict(new { error = "Essa conta já é de outro fornecedor." });
            if (membro is null) db.SupplierUsers.Add(membro = new SupplierUser { UserId = user.Id });
            (membro.SupplierId, membro.Active, membro.UpdatedAtUtc, membro.UpdatedBy) = (supplierId, true, DateTime.UtcNow, db.Actor);
            db.ChangeReason = "acesso do fornecedor liberado";
            await db.SaveChangesAsync(ct);

            // o que já estava na fila e ainda não foi separado entra na central
            var abertos = await db.Orders.AsNoTracking().Where(o => o.Stage >= OrderStage.Novo && o.Stage < OrderStage.Conferencia && o.ReleasedAtUtc == null && o.ArchivedAtUtc == null
                && !db.SupplierOrders.Any(s => s.OrderId == o.Id)).Select(o => o.Id).ToListAsync(ct);
            foreach (var id in abertos) await SupplierPortal.AssignAsync(db, id, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { userId = user.Id, name = user.Name, email = user.Email });
        });

        acesso.MapDelete("/{userId}", async (int supplierId, string userId, FruviDbContext db, CancellationToken ct) =>
        {
            var membro = await db.SupplierUsers.FirstOrDefaultAsync(s => s.UserId == userId && s.SupplierId == supplierId, ct);
            if (membro is null) return Results.NotFound();
            (membro.Active, membro.UpdatedAtUtc, membro.UpdatedBy) = (false, DateTime.UtcNow, db.Actor);
            db.ChangeReason = "acesso do fornecedor desligado";
            db.SupplierDevices.RemoveRange(await db.SupplierDevices.Where(d => d.UserId == userId).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        return app;
    }

    private static string AparelhoId(string endpoint) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("fornecedor|" + endpoint))).ToLowerInvariant();

    private static Task<List<string>> PedidosDe(FruviDbContext db, List<int>? itens, CancellationToken ct)
    {
        var ids = itens ?? [];
        return db.OrderLineItems.AsNoTracking().Where(l => ids.Contains(l.Id)).Select(l => l.OrderId).Distinct().ToListAsync(ct);
    }

    /// <summary>Faz a ação, avisa a equipe e o cliente e devolve a tela já atualizada.</summary>
    private static async Task<IResult> Agir(HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, IReadOnlyCollection<string>? pedidos, Task<SupplierPortal.Problema?> acao, CancellationToken ct)
    {
        if (await acao is { } problema) return Recusa(problema);
        db.ChangeTracker.Clear();
        var ids = pedidos ?? [];
        foreach (var o in await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id)).Select(o => new { o.Id, o.UserId, o.Stage }).ToListAsync(ct))
            await hub.PrivateChangedAsync(o.UserId, new { area = "orders", id = o.Id, stage = (int)o.Stage }, ct);
        return Results.Ok(await SupplierPortal.HojeAsync(db, Eu(ctx), DateTime.UtcNow, ct));
    }
}
