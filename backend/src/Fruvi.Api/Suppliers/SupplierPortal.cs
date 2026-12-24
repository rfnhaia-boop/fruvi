using System.Text.RegularExpressions;
using Fruvi.Api.Endpoints;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Suppliers;

/// <summary>
/// O que o fornecedor vê e faz. Regra da casa: daqui nunca sai preço de venda, margem ou valor do pagamento,
/// e o endereço só aparece depois de separado e enquanto não foi entregue.
/// </summary>
public static class SupplierPortal
{
    public static readonly string[] Reasons = ["Acabou", "Tem menos que o pedido", "Não está bom"];
    public const int MaxBatch = 60;

    public sealed record Item(int Id, string Produto, string Nome, string Foto, string Porcao, int Quantidade, decimal? Custo,
        string Obs, bool Ok, string Falta, bool Fora, bool TrocaPedida = false, string NoLugarDe = "");

    public sealed record Pedido(string Id, string Cliente, string Bairro, int Etapa, string Data, string Janela, DateTime?[] Horas, List<Item> Itens, decimal Total, int SemCusto,
        string Obs, string? Nome, string? Endereco, string? Local, bool Vizinho, string VizinhoOnde, bool PagaNaEntrega, bool PodeSair, int? Saida);

    public sealed record Saida(int Id, int Numero, DateTime SaiuEm, List<string> Pedidos);
    public sealed record Cancelado(string Id, string Cliente, DateTime Em);
    public sealed record Hoje(string Pessoa, string Fornecedor, string Dia, List<Pedido> Pedidos, List<Saida> Saidas, List<Cancelado> Cancelados, decimal EntregueHoje, decimal TotalDoDia);
    public sealed record Problema(string Error, string Code, List<string>? Pedidos = null);

    // ---------- leitura ----------

    private static bool Valido(Order o) =>
        (o.PaymentStatus is "none" or "paid") && o.Stage != OrderStage.Recusado && o.ReleasedAtUtc is null && o.ArchivedAtUtc is null;

    public static int Etapa(OrderStage s) => s switch
    {
        OrderStage.Novo => 0,
        OrderStage.Agendado or OrderStage.Separacao => 1,
        OrderStage.Conferencia => 2,
        OrderStage.EmRota => 3,
        _ => 4
    };

    public static string Dia(DateTime utc) => OrderEndpoints.BrazilFromUtc(utc).ToString("yyyy-MM-dd");
    /// <summary>Meia-noite do dia em Brasília, em UTC (sem horário de verão desde 2019).</summary>
    public static DateTime Inicio(DateOnly dia) => DateTime.SpecifyKind(dia.ToDateTime(new TimeOnly(3, 0)), DateTimeKind.Utc);
    /// <summary>O fornecedor recebe por semana, que fecha no sábado à meia-noite: vai de domingo a sábado.</summary>
    public static DateOnly InicioDaSemana(DateOnly dia) => dia.AddDays(-(int)dia.DayOfWeek);
    public static string PrimeiroNome(string nome) => nome.Trim().Split(' ', 2)[0] is { Length: > 0 } n ? n : "Cliente";

    /// <summary>"Hoje · 08h às 13h" foi escrito no dia da compra; aqui só interessa o horário.</summary>
    public static string Janela(string texto) => texto.Contains('·') ? texto[(texto.LastIndexOf('·') + 1)..].Trim() : texto.Trim();

    /// <summary>"5 kg (-5%)" vira "5 kg": desconto da loja não é assunto do fornecedor.</summary>
    public static string Porcao(string texto) => Regex.Replace(texto, @"\s*\([^)]*%\)", "").Trim();

    public static decimal? Custo(OrderCostEntry? e) =>
        (e?.ConfirmedUnitCost ?? e?.ExpectedUnitCost) is { } unit ? Math.Round(unit * e!.CostQuantity, 2, MidpointRounding.AwayFromZero) : null;

    private static string Foto(Product? p, HashSet<string> enviadas) =>
        p is null ? "" : enviadas.Contains(p.ImgKey) && string.IsNullOrEmpty(p.CustomImageUrl) ? Catalog.ImageLibrary.UrlPrefix + Uri.EscapeDataString(p.ImgKey) : !string.IsNullOrEmpty(p.CustomImageUrl) ? p.CustomImageUrl : $"/equipe/fotos/{Uri.EscapeDataString(p.ImgKey.Length > 0 ? p.ImgKey : p.Id)}.webp";

    /// <summary>Quanto o fornecedor recebe por cada pedido (itens em falta já fora da conta) e quantos itens ainda estão sem custo.</summary>
    public static async Task<Dictionary<string, (decimal Valor, int SemCusto)>> TotaisAsync(FruviDbContext db, IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        var custos = (await db.OrderCostEntries.AsNoTracking().Where(e => ids.Contains(e.OrderId)).ToListAsync(ct)).GroupBy(e => e.OrderLineItemId).ToDictionary(g => g.Key, g => g.First());
        var fora = (await db.SupplierShortages.AsNoTracking().Where(f => ids.Contains(f.OrderId) && f.Status == "removed").Select(f => f.OrderLineItemId).ToListAsync(ct)).ToHashSet();
        var linhas = await db.OrderLineItems.AsNoTracking().Where(l => ids.Contains(l.OrderId)).Select(l => new { l.Id, l.OrderId }).ToListAsync(ct);
        return linhas.Where(l => !fora.Contains(l.Id)).GroupBy(l => l.OrderId)
            .ToDictionary(g => g.Key, g => (g.Sum(l => Custo(custos.GetValueOrDefault(l.Id)) ?? 0m), g.Count(l => Custo(custos.GetValueOrDefault(l.Id)) is null)));
    }

    public static async Task<Hoje> HojeAsync(FruviDbContext db, SupplierUser user, DateTime now, CancellationToken ct)
    {
        var supplier = await db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == user.SupplierId, ct);
        var nome = await db.UserProfiles.AsNoTracking().Where(u => u.Id == user.UserId).Select(u => u.Name).FirstOrDefaultAsync(ct) ?? "";
        var hoje = Dia(now);
        var desde = now.AddHours(-36);
        var pares = await (from s in db.SupplierOrders.AsNoTracking()
                           join o in db.Orders.AsNoTracking() on s.OrderId equals o.Id
                           where s.SupplierId == user.SupplierId
                               && ((o.Stage >= OrderStage.Novo && o.Stage < OrderStage.Entregue) || o.DeliveredAtUtc > desde || o.RejectedAtUtc > desde)
                           select new { s, o }).ToListAsync(ct);
        var ids = pares.Select(p => p.o.Id).ToList();
        var linhas = (await db.OrderLineItems.AsNoTracking().Where(l => ids.Contains(l.OrderId)).OrderBy(l => l.Id).ToListAsync(ct)).ToLookup(l => l.OrderId);
        var custos = (await db.OrderCostEntries.AsNoTracking().Where(e => ids.Contains(e.OrderId)).ToListAsync(ct)).GroupBy(e => e.OrderLineItemId).ToDictionary(g => g.Key, g => g.First());
        var faltas = await db.SupplierShortages.AsNoTracking().Where(f => ids.Contains(f.OrderId)).ToDictionaryAsync(f => f.OrderLineItemId, ct);
        var esperando = (await db.OrderChanges.AsNoTracking().Where(c => ids.Contains(c.OrderId) && c.Status == "proposed").Select(c => c.OrderLineItemId).ToListAsync(ct)).ToHashSet();
        var produtos = linhas.SelectMany(g => g).Select(l => l.NowProductId).Distinct().ToList();
        var fichas = await db.Products.AsNoTracking().Where(p => produtos.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var chaves = fichas.Values.Select(p => p.ImgKey).ToList();
        var enviadas = (await db.MediaAssets.AsNoTracking().Where(m => chaves.Contains(m.Key)).Select(m => m.Key).ToListAsync(ct)).ToHashSet();
        var clientes = pares.Select(p => p.o.UserId).Distinct().ToList();
        var enderecos = (await db.UserAddresses.AsNoTracking().Where(a => clientes.Contains(a.UserId)).ToListAsync(ct)).ToLookup(a => a.UserId);

        var pedidos = new List<Pedido>();
        var cancelados = new List<Cancelado>();
        foreach (var (s, o) in pares.OrderBy(p => p.o.DeliveryDate).ThenBy(p => p.o.CreatedAtUtc).Select(p => (p.s, p.o)))
        {
            if (o.Stage == OrderStage.Recusado)
            {
                // só interessa se ele já estava mexendo nesse pedido
                if (o.AcceptedAtUtc is not null && o.RejectedAtUtc is { } em && Dia(em) == hoje) cancelados.Add(new(o.Id, PrimeiroNome(o.CustomerName), em));
                continue;
            }
            if (!Valido(o)) continue;
            var etapa = Etapa(o.Stage);
            if (etapa == 4 && (o.DeliveredAtUtc is null || Dia(o.DeliveredAtUtc.Value) != hoje)) continue;

            var itens = linhas[o.Id].Select(l =>
            {
                var custo = custos.GetValueOrDefault(l.Id);
                var falta = faltas.GetValueOrDefault(l.Id);
                var p = fichas.GetValueOrDefault(l.NowProductId);
                return new Item(l.Id, l.NowProductId, l.NowName, Foto(p, enviadas), Porcao(l.NowLabel.Length > 0 ? l.NowLabel : p?.Unit ?? "1 un"), l.NowQuantity,
                    Custo(custo), l.Note, l.Picked, falta?.Status == "open" ? falta.Reason : "", falta?.Status == "removed",
                    esperando.Contains(l.Id), l.ChangedProductId is not null ? l.ProductName : l.ChangedQuantity is not null ? $"Eram {l.Quantity}" : "");
            }).ToList();
            var naRua = etapa is 2 or 3;
            pedidos.Add(new(o.Id, PrimeiroNome(o.CustomerName),
                enderecos[o.UserId].FirstOrDefault(a => a.Neighborhood.Length > 0 && OrderEndpoints.DeliveryAddress(a.Street, a) == o.Address)?.Neighborhood ?? "",
                etapa, o.DeliveryDate, Janela(o.DeliveryWindow),
                [o.CreatedAtUtc, o.AcceptedAtUtc, o.SeparatedAtUtc, o.OutForDeliveryAtUtc, o.DeliveredAtUtc],
                itens, itens.Where(i => !i.Fora).Sum(i => i.Custo ?? 0m), itens.Count(i => !i.Fora && i.Custo is null),
                o.Note, naRua ? o.CustomerName : null, naRua ? o.Address : null, naRua ? o.DeliveryPlace : null,
                o.NeighborOk, o.ReceivedBy == "vizinho" ? o.ReceivedWhere : "", o.PaymentMethod == "none" && o.PaymentStatus != "paid" && etapa < 4,
                OrderEndpoints.CanLeaveNow(o), s.TripId));
        }

        var viagens = pares.Where(p => p.s.TripId is not null && pedidos.Any(x => x.Id == p.o.Id && x.Etapa >= 3)).GroupBy(p => p.s.TripId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.s.Position).Select(p => p.o.Id).ToList());
        var saidas = (await db.SupplierTrips.AsNoTracking().Where(t => viagens.Keys.Contains(t.Id)).OrderBy(t => t.StartedAtUtc).ToListAsync(ct))
            .Select(t => new Saida(t.Id, t.Number, t.StartedAtUtc, viagens[t.Id])).ToList();
        return new(PrimeiroNome(nome), supplier.Name, hoje, pedidos, saidas, cancelados,
            pedidos.Where(p => p.Etapa == 4).Sum(p => p.Total), pedidos.Where(p => p.Etapa == 4 || string.CompareOrdinal(p.Data, hoje) <= 0).Sum(p => p.Total));
    }

    public sealed record DiaReceber(string Dia, int Pedidos, decimal Valor, decimal Pago, decimal Aberto, int SemCusto);

    /// <summary>Entregas da semana atual e das seis anteriores, com o que já foi acertado. Sem nome de cliente. O que está em aberto nunca some.</summary>
    public static async Task<List<DiaReceber>> ReceberAsync(FruviDbContext db, int supplierId, DateTime now, CancellationToken ct)
    {
        var desde = Inicio(InicioDaSemana(DateOnly.Parse(Dia(now))).AddDays(-42)); // semanas inteiras, para nenhuma aparecer pela metade
        var feitos = await (from s in db.SupplierOrders.AsNoTracking()
                            join o in db.Orders.AsNoTracking() on s.OrderId equals o.Id
                            where s.SupplierId == supplierId && o.Stage == OrderStage.Entregue && o.DeliveredAtUtc != null && (o.DeliveredAtUtc >= desde || s.PaidAtUtc == null)
                            select new { s.OrderId, Em = o.DeliveredAtUtc!.Value, s.PaidAtUtc, s.PaidAmount }).ToListAsync(ct);
        var totais = await TotaisAsync(db, feitos.Select(f => f.OrderId).ToList(), ct);
        return feitos.GroupBy(f => Dia(f.Em)).OrderByDescending(g => g.Key).Select(g =>
        {
            var pago = g.Where(f => f.PaidAtUtc is not null).Sum(f => f.PaidAmount ?? 0m);
            var abertos = g.Where(f => f.PaidAtUtc is null).Select(f => totais.GetValueOrDefault(f.OrderId)).ToList();
            var aberto = abertos.Sum(t => t.Valor);
            return new DiaReceber(g.Key, g.Count(), pago + aberto, pago, aberto, abertos.Sum(t => t.SemCusto));
        }).ToList();
    }

    // ---------- quem recebe o pedido ----------

    /// <summary>
    /// Manda o pedido para a central. Só há fornecedor com acesso ligado: ele recebe. Com mais de um, vale quem
    /// fornece todos os itens; pedido misturado fica com a equipe. Quem chama salva.
    /// </summary>
    public static async Task AssignAsync(FruviDbContext db, string orderId, CancellationToken ct)
    {
        var ligados = await (from u in db.SupplierUsers.AsNoTracking()
                             join s in db.Suppliers.AsNoTracking() on u.SupplierId equals s.Id
                             where u.Active && s.Active
                             select s.Id).Distinct().ToListAsync(ct);
        if (ligados.Count == 0 || await db.SupplierOrders.AnyAsync(s => s.OrderId == orderId, ct)) return;
        var escolhido = ligados[0];
        if (ligados.Count > 1)
        {
            var donos = await db.OrderCostEntries.AsNoTracking().Where(e => e.OrderId == orderId).Select(e => e.SupplierId).Distinct().ToListAsync(ct);
            if (donos.Count != 1 || !ligados.Contains(donos[0])) return;
            escolhido = donos[0];
        }
        db.SupplierOrders.Add(new SupplierOrder { OrderId = orderId, SupplierId = escolhido });
    }

    // ---------- ações do fornecedor ----------

    /// <summary>Uma ação por vez no fornecedor e em cada pedido; os pedidos são lidos de novo já com a trava.</summary>
    private static Task<Problema?> ComPedidosAsync(FruviDbContext db, int supplierId, IEnumerable<string>? pedidos, Func<List<Order>, Task<Problema?>> trabalho, CancellationToken ct)
    {
        var ids = (pedidos ?? []).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return Task.FromResult<Problema?>(new("Escolha pelo menos um pedido.", "empty"));
        if (ids.Count > MaxBatch) return Task.FromResult<Problema?>(new($"São no máximo {MaxBatch} pedidos por vez.", "too_many"));
        return OrderTransaction.RunAsync(db, $"supplier:{supplierId}", async () =>
        {
            foreach (var id in ids) await OrderTransaction.RunAsync(db, OrderTransaction.For(id), () => Task.FromResult(true), ct);
            var meus = await db.SupplierOrders.AsNoTracking().Where(s => s.SupplierId == supplierId && ids.Contains(s.OrderId)).Select(s => s.OrderId).ToListAsync(ct);
            if (meus.Count != ids.Count) return new Problema("Pedido não encontrado.", "not_found");
            var achados = await db.Orders.Include(o => o.LineItems).Where(o => ids.Contains(o.Id)).ToListAsync(ct);
            return await trabalho(achados.OrderBy(o => ids.IndexOf(o.Id)).ToList());
        }, ct);
    }

    private static List<string> Nomes(IEnumerable<Order> l) => l.Select(o => PrimeiroNome(o.CustomerName)).ToList();

    /// <summary>Aceita os que ainda são novos; quem já foi aceito ou cancelado nesse meio-tempo não atrapalha os outros.</summary>
    public static Task<Problema?> AceitarAsync(FruviDbContext db, int supplierId, IEnumerable<string>? pedidos, CancellationToken ct) =>
        ComPedidosAsync(db, supplierId, pedidos, async lista =>
        {
            var novos = lista.Where(o => Valido(o) && o.Stage == OrderStage.Novo).ToList();
            if (novos.Count == 0) return new("Esses pedidos já foram tratados.", "wrong_stage");
            var agora = DateTime.UtcNow;
            foreach (var o in novos) { o.Stage = OrderStage.Agendado; o.AcceptedAtUtc = agora; }
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    /// <summary>Marca itens de um ou de vários pedidos ao mesmo tempo (é o "separar por produto").</summary>
    public static async Task<Problema?> MarcarAsync(FruviDbContext db, int supplierId, IReadOnlyCollection<int>? itens, bool separado, CancellationToken ct)
    {
        var linhas = (itens ?? []).Distinct().Take(MaxBatch * 80).ToHashSet();
        if (linhas.Count == 0) return new("Escolha pelo menos um item.", "empty");
        var pedidos = await db.OrderLineItems.AsNoTracking().Where(l => linhas.Contains(l.Id)).Select(l => l.OrderId).Distinct().ToListAsync(ct);
        return await ComPedidosAsync(db, supplierId, pedidos, async lista =>
        {
            var parados = await db.SupplierShortages.AsNoTracking().Where(f => linhas.Contains(f.OrderLineItemId) && f.Status != "kept").Select(f => f.OrderLineItemId).ToListAsync(ct);
            var mudou = 0;
            foreach (var o in lista.Where(o => Valido(o) && o.Stage is OrderStage.Agendado or OrderStage.Separacao))
                foreach (var l in o.LineItems.Where(l => linhas.Contains(l.Id) && !parados.Contains(l.Id)))
                {
                    l.Picked = separado;
                    o.Stage = OrderStage.Separacao;
                    mudou++;
                }
            if (mudou == 0) return new("Esse item não está mais em separação.", "wrong_stage");
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
    }

    /// <summary>Fecha a separação. Item que a Fruvi tirou não conta; item em falta sem decisão segura o pedido.</summary>
    public static Task<Problema?> ConcluirAsync(FruviDbContext db, int supplierId, IEnumerable<string>? pedidos, CancellationToken ct) =>
        ComPedidosAsync(db, supplierId, pedidos, async lista =>
        {
            var fora = lista.Where(o => !Valido(o) || o.Stage is not (OrderStage.Agendado or OrderStage.Separacao)).ToList();
            if (fora.Count > 0) return new("Tem pedido que não está mais em separação.", "wrong_stage", Nomes(fora));
            var ids = lista.Select(o => o.Id).ToList();
            var tirados = await db.SupplierShortages.AsNoTracking().Where(f => ids.Contains(f.OrderId) && f.Status == "removed").Select(f => f.OrderLineItemId).ToListAsync(ct);
            var incompletos = lista.Where(o => o.LineItems.Any(l => !l.Picked && !tirados.Contains(l.Id))).ToList();
            if (incompletos.Count > 0) return new("Ainda faltam itens para separar.", "incomplete", Nomes(incompletos));
            var agora = DateTime.UtcNow;
            foreach (var o in lista) { o.Stage = OrderStage.Conferencia; o.SeparatedAtUtc = agora; }
            await OrderChanges.DropPendingAsync(db, ids, ct);
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    /// <summary>Uma saída com todos os pedidos escolhidos: ou saem todos, ou não sai nenhum.</summary>
    public static Task<Problema?> SairAsync(FruviDbContext db, int supplierId, IReadOnlyCollection<string>? pedidos, CancellationToken ct) =>
        ComPedidosAsync(db, supplierId, pedidos, async lista =>
        {
            var fora = lista.Where(o => !Valido(o) || o.Stage != OrderStage.Conferencia).ToList();
            if (fora.Count > 0) return new("Tem pedido que não está pronto para sair.", "wrong_stage", Nomes(fora));
            var cedo = lista.Where(o => !OrderEndpoints.CanLeaveNow(o)).ToList();
            if (cedo.Count > 0) return new("Tem pedido marcado para outro dia.", "early_not_allowed", Nomes(cedo));

            var agora = DateTime.UtcNow;
            var dia = Dia(agora);
            var numero = (await db.SupplierTrips.Where(t => t.SupplierId == supplierId && t.Day == dia).MaxAsync(t => (int?)t.Number, ct) ?? 0) + 1;
            var saida = new SupplierTrip { SupplierId = supplierId, Day = dia, Number = numero, StartedAtUtc = agora, StartedBy = db.Actor };
            db.SupplierTrips.Add(saida);
            await db.SaveChangesAsync(ct);

            var ordem = pedidos!.Distinct().ToList();
            var ids = lista.Select(o => o.Id).ToList();
            foreach (var s in await db.SupplierOrders.Where(s => ids.Contains(s.OrderId)).ToListAsync(ct))
            {
                s.TripId = saida.Id;
                s.Position = ordem.IndexOf(s.OrderId) + 1;
            }
            foreach (var o in lista)
            {
                OrderEndpoints.MarkDispatched(o);
                o.OutForDeliveryAtUtc = agora; // a saída tem um horário só
            }
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    /// <summary>Põe uma parada na frente das outras que faltam. As já entregues não mudam de lugar.</summary>
    public static Task<Problema?> ProximaAsync(FruviDbContext db, int supplierId, int saida, string? pedido, CancellationToken ct) =>
        OrderTransaction.RunAsync<Problema?>(db, $"supplier:{supplierId}", async () =>
        {
            var paradas = await db.SupplierOrders.Where(s => s.SupplierId == supplierId && s.TripId == saida).OrderBy(s => s.Position).ToListAsync(ct);
            var ids = paradas.Select(p => p.OrderId).ToList();
            var naRua = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id) && o.Stage == OrderStage.EmRota).Select(o => o.Id).ToListAsync(ct);
            var escolhida = paradas.FirstOrDefault(p => p.OrderId == pedido && naRua.Contains(p.OrderId));
            if (escolhida is null) return new("Essa parada não está mais na rota.", "wrong_stage");
            var ordem = paradas.Where(p => !naRua.Contains(p.OrderId)).Append(escolhida).Concat(paradas.Where(p => naRua.Contains(p.OrderId) && p != escolhida)).ToList();
            for (var i = 0; i < ordem.Count; i++) ordem[i].Position = i + 1;
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    public static Task<Problema?> EntregarAsync(FruviDbContext db, int supplierId, string? pedido, bool vizinho, string? onde, CancellationToken ct) =>
        ComPedidosAsync(db, supplierId, [pedido ?? ""], async lista =>
        {
            var o = lista[0];
            if (!Valido(o) || o.Stage != OrderStage.EmRota) return new("Esse pedido não está mais em entrega.", "wrong_stage");
            if (vizinho && OrderEndpoints.SetNeighbor(o, onde) is { } erro) return new(erro.Error, erro.Code);
            OrderEndpoints.MarkDelivered(o);
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);

    // ---------- item em falta ----------

    public static async Task<Problema?> AvisarFaltaAsync(FruviDbContext db, int supplierId, int item, string? motivo, CancellationToken ct, int? tem = null)
    {
        if (motivo is null || !Reasons.Contains(motivo)) return new("Escolha o que houve com o item.", "reason");
        var pedido = await db.OrderLineItems.AsNoTracking().Where(l => l.Id == item).Select(l => l.OrderId).FirstOrDefaultAsync(ct);
        return await ComPedidosAsync(db, supplierId, [pedido ?? ""], async lista =>
        {
            var o = lista[0];
            if (!Valido(o) || o.Stage is not (OrderStage.Agendado or OrderStage.Separacao)) return new("Esse pedido não está mais em separação.", "wrong_stage");
            return await RegistrarFaltaAsync(db, o, o.LineItems.First(l => l.Id == item), motivo, tem, ct);
        }, ct);
    }

    /// <summary>O mesmo aviso serve para o fornecedor e para a equipe. Chamar dentro da trava do pedido, já conferido.</summary>
    public static async Task<Problema?> RegistrarFaltaAsync(FruviDbContext db, Order o, OrderLineItem linha, string? motivo, int? tem, CancellationToken ct)
    {
        if (motivo is null || !Reasons.Contains(motivo)) return new("Escolha o que houve com o item.", "reason");
        if (motivo != Reasons[1]) tem = null;
        if (tem is { } n && (n < 1 || n >= linha.NowQuantity)) return new("Informe quantas dá para mandar, menos que o pedido.", "reason");
        var falta = await db.SupplierShortages.FirstOrDefaultAsync(f => f.OrderLineItemId == linha.Id, ct);
        if (falta?.Status == "removed") return new("Esse item já saiu do pedido.", "wrong_stage");
        var receita = await db.OrderCostEntries.AsNoTracking().Where(e => e.OrderLineItemId == linha.Id).Select(e => (decimal?)e.NetRevenue).FirstOrDefaultAsync(ct);
        // o que já voltou ao cliente numa troca ou diminuição deste item não é devolvido outra vez
        var jaVoltou = await OrderChanges.ReturnedAsync(db, linha.Id, ct);
        if (falta is null) db.SupplierShortages.Add(falta = new SupplierShortage { OrderId = o.Id, OrderLineItemId = linha.Id });
        falta.Reason = motivo;
        falta.Status = "open";
        falta.AvailableQuantity = tem;
        falta.Refund = Math.Max(0m, (receita ?? linha.UnitPrice * linha.Quantity) - jaVoltou);
        falta.CreatedAtUtc = DateTime.UtcNow;
        falta.CreatedBy = db.Actor;
        falta.DecidedAtUtc = null;
        falta.DecidedBy = "";
        linha.Picked = false;
        o.Stage = OrderStage.Separacao;
        // acabou no fornecedor, mas a loja continua vendendo: a equipe confere (nada some sozinho)
        if (motivo == Reasons[0])
            await Catalog.Supply.OpenCheckAsync(db, linha.NowProductId, "supplier_out", null, null, $"Avisado no pedido {o.Id}.", ct);
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Achou o item antes de a Fruvi decidir.</summary>
    public static async Task<Problema?> DesfazerFaltaAsync(FruviDbContext db, int supplierId, int item, CancellationToken ct)
    {
        var pedido = await db.OrderLineItems.AsNoTracking().Where(l => l.Id == item).Select(l => l.OrderId).FirstOrDefaultAsync(ct);
        return await ComPedidosAsync(db, supplierId, [pedido ?? ""], async _ =>
        {
            var falta = await db.SupplierShortages.FirstOrDefaultAsync(f => f.OrderLineItemId == item, ct);
            if (falta is not { Status: "open" }) return new("A Fruvi já decidiu sobre esse item.", "wrong_stage");
            if (await OrderChanges.PendingAsync(db, item, ct)) return new("A Fruvi já ofereceu outro produto ao cliente. Fale com a equipe.", "waiting");
            falta.Status = "kept";
            falta.DecidedAtUtc = DateTime.UtcNow;
            falta.DecidedBy = db.Actor;
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
    }

    /// <summary>
    /// A Fruvi decide. Tirar: o fornecedor não recebe pelo item e o valor pago vira devolução pendente (nada é
    /// estornado sozinho). Pagamento na entrega ainda não recebido: vira desconto quando o dinheiro for conferido.
    /// </summary>
    public static async Task<Problema?> DecidirAsync(FruviDbContext db, int faltaId, bool tirar, CancellationToken ct)
    {
        var alvo = await db.SupplierShortages.AsNoTracking().FirstOrDefaultAsync(f => f.Id == faltaId, ct);
        if (alvo is null) return new("Aviso não encontrado.", "not_found");
        try
        {
        return await OrderTransaction.RunAsync<Problema?>(db, OrderTransaction.For(alvo.OrderId), async () =>
        {
            var falta = await db.SupplierShortages.FirstAsync(f => f.Id == faltaId, ct);
            await db.Entry(falta).ReloadAsync(ct);
            if (falta.Status != "open") return new("Esse aviso já foi resolvido.", "wrong_stage");
            var o = await db.Orders.Include(x => x.LineItems).FirstAsync(x => x.Id == falta.OrderId, ct);
            await db.Entry(o).ReloadAsync(ct);
            if (o.Stage is OrderStage.Recusado or OrderStage.EmRota or OrderStage.Entregue) return new("Esse pedido não está mais em separação.", "wrong_stage");
            if (tirar)
            {
                var fora = await db.SupplierShortages.AsNoTracking().Where(f => f.OrderId == o.Id && f.Status == "removed").Select(f => f.OrderLineItemId).ToListAsync(ct);
                if (o.LineItems.All(l => l.Id == falta.OrderLineItemId || fora.Contains(l.Id)))
                    return new("É o último item do pedido. Cancele o pedido em vez de tirar.", "last_item");
                if (await OrderChanges.PendingAsync(db, falta.OrderLineItemId, ct)) return new("Tem uma troca esperando a resposta do cliente. Retire a proposta antes.", "waiting");
                falta.Status = "removed";
                var linha = o.LineItems.First(l => l.Id == falta.OrderLineItemId);
                (linha.StockMilli, linha.LimitMilli) = (0, 0); // não existia: não volta para a contagem se o pedido cair depois
                if (await db.OrderCostEntries.FirstOrDefaultAsync(e => e.OrderLineItemId == falta.OrderLineItemId, ct) is { } custo)
                {
                    custo.CostQuantity = 0m; // não foi fornecido: não entra no custo nem no que o fornecedor recebe
                    custo.Version++;
                }
            }
            else
            {
                if (await OrderChanges.PendingAsync(db, falta.OrderLineItemId, ct)) return new("Tem uma troca esperando a resposta do cliente. Retire a proposta antes.", "waiting");
                falta.Status = "kept";
            }
            falta.DecidedAtUtc = DateTime.UtcNow;
            falta.DecidedBy = db.Actor;
            db.ChangeReason = tirar ? "item em falta no fornecedor" : "item mantido no pedido";
            await db.SaveChangesAsync(ct);
            if (tirar && o.PaymentStatus == "paid")
            {
                if (await DevolverAsync(db, o, "pending", ct) is { } erro) throw new NaoCoube(erro);
            }
            return null;
        }, ct);
        }
        catch (NaoCoube ex) { return new(ex.Message, "over_received"); } // desfaz tudo: o item continua esperando decisão
    }

    private sealed class NaoCoube(string message) : Exception(message);

    /// <summary>
    /// Lança o valor dos itens tirados que ainda não têm lançamento. "pending" = falta devolver;
    /// "settled" = nem chegou a ser cobrado (pagamento na entrega). Chamar dentro da trava do pedido.
    /// </summary>
    public static async Task<string?> DevolverAsync(FruviDbContext db, Order order, string status, CancellationToken ct)
    {
        foreach (var falta in await db.SupplierShortages.Where(f => f.OrderId == order.Id && f.Status == "removed" && f.AdjustmentId == null && f.Refund > 0).ToListAsync(ct))
        {
            var produto = await db.OrderLineItems.AsNoTracking().Where(l => l.Id == falta.OrderLineItemId).Select(l => new { l.ProductId, l.ProductName }).FirstAsync(ct);
            var r = await Adjustments.AddAsync(db, order.Id, "unavailable", produto.ProductId, falta.Refund, $"{produto.ProductName} em falta no fornecedor.", $"falta-item-{falta.OrderLineItemId:00000000}", ct);
            if (r.Adjustment is null) return r.Error;
            falta.AdjustmentId = r.Adjustment.Id;
            if (status == "settled" && r.Adjustment.Status == "pending")
            {
                var lancado = await db.FinancialAdjustments.FirstAsync(a => a.Id == r.Adjustment.Id, ct);
                lancado.Status = "settled";
                lancado.ClosedAtUtc = DateTime.UtcNow;
                lancado.ClosedBy = db.Actor;
                lancado.ClosingNote = "Não foi cobrado na entrega.";
            }
            await db.SaveChangesAsync(ct);
        }
        // troca ou diminuição que ficou mais barata para o cliente
        foreach (var troca in await db.OrderChanges.Where(c => c.OrderId == order.Id && c.Status == "applied" && c.AdjustmentId == null && c.Refund > 0).ToListAsync(ct))
        {
            var original = await db.OrderLineItems.AsNoTracking().Where(l => l.Id == troca.OrderLineItemId).Select(l => l.ProductId).FirstAsync(ct);
            var nota = troca.Kind == "reduce" ? $"{troca.FromName}: foram {troca.Quantity} de {troca.FromQuantity}." : $"{troca.FromName} trocado por {troca.Name}.";
            var r = await Adjustments.AddAsync(db, order.Id, "substitution", original, troca.Refund, nota, $"troca-item-{troca.Id:00000000}", ct);
            if (r.Adjustment is null) return r.Error;
            troca.AdjustmentId = r.Adjustment.Id;
            troca.Version++;
            if (status == "settled" && r.Adjustment.Status == "pending")
            {
                var lancado = await db.FinancialAdjustments.FirstAsync(a => a.Id == r.Adjustment.Id, ct);
                (lancado.Status, lancado.ClosedAtUtc, lancado.ClosedBy, lancado.ClosingNote) = ("settled", DateTime.UtcNow, db.Actor, "Não foi cobrado na entrega.");
            }
            await db.SaveChangesAsync(ct);
        }
        return null;
    }

    // ---------- acerto ----------

    /// <summary>
    /// Marca como pago tudo que foi entregue até o dia informado. Só registra: nenhum dinheiro é movido.
    /// Pedido com item sem custo confirmado fica em aberto, para não ser fechado por menos.
    /// </summary>
    public static Task<(int Pedidos, decimal Valor, int SemCusto)> AcertarAsync(FruviDbContext db, int supplierId, string ate, CancellationToken ct) =>
        OrderTransaction.RunAsync(db, $"supplier:{supplierId}", async () =>
        {
            var abertos = await (from s in db.SupplierOrders
                                 join o in db.Orders on s.OrderId equals o.Id
                                 where s.SupplierId == supplierId && s.PaidAtUtc == null && o.Stage == OrderStage.Entregue && o.DeliveredAtUtc != null
                                 select new { s, Em = o.DeliveredAtUtc!.Value }).ToListAsync(ct);
            var lista = abertos.Where(a => string.CompareOrdinal(Dia(a.Em), ate) <= 0).Select(a => a.s).ToList();
            var totais = await TotaisAsync(db, lista.Select(s => s.OrderId).ToList(), ct);
            var certos = lista.Where(s => totais.GetValueOrDefault(s.OrderId).SemCusto == 0).ToList();
            foreach (var s in certos)
            {
                s.PaidAtUtc = DateTime.UtcNow;
                s.PaidAmount = totais.GetValueOrDefault(s.OrderId).Valor;
                s.PaidBy = db.Actor;
            }
            await db.SaveChangesAsync(ct);
            return (certos.Count, certos.Sum(s => s.PaidAmount ?? 0m), lista.Count - certos.Count);
        }, ct);
}
