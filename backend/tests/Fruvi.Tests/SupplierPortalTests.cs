using System.Text.Json;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Money;
using Fruvi.Api.Orders;
using Fruvi.Api.Push;
using Fruvi.Api.Suppliers;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Fruvi.Tests;

/// <summary>Central do fornecedor: privacidade, vários pedidos juntos, faltas, saídas e acerto. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class SupplierPortalTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-forn-{Guid.NewGuid():N}.db");
    private readonly string _database = $"forn_{Guid.NewGuid():N}";
    private static readonly IPricingEngine Pricing = new FruviPricingEngine();
    private static int _n;
    private int _supplier;

    private DbContextOptions<T> Options<T>() where T : DbContext => Postgres is null
        ? new DbContextOptionsBuilder<T>().UseSqlite($"Data Source={_file}").Options
        : new DbContextOptionsBuilder<T>().UseNpgsql(new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString()).Options;

    private FruviDbContext New() => Postgres is null ? new SqliteFruviDbContext(Options<SqliteFruviDbContext>()) : new PostgresFruviDbContext(Options<PostgresFruviDbContext>());

    private FruviDbContext Eu(string quem = "fornecedor: teste")
    {
        var db = New();
        (db.ActorId, db.Actor) = ("forn-teste", quem);
        return db;
    }

    private async Task<FruviDbContext> Fresh(bool acesso = true)
    {
        await using var db = New();
        await TestDb.PrepareAsync(db);
        db.Products.AddRange(
            new Product { Id = "banana", Name = "Banana Prata", Unit = "1 kg", SaleMode = "kg", Cost = 4.05m, Price = 6.77m, ImgKey = "banana", Stock = 100 },
            new Product { Id = "ovos", Name = "Ovos", Unit = "30 ovos", SaleMode = "un", Cost = 15.30m, Price = 23.33m, ImgKey = "ovos", Stock = 100 });
        var s = new Supplier { Name = "Fornecedor Teste", DefaultDiscountPct = 10 };
        db.Suppliers.Add(s);
        db.UserProfiles.Add(new UserProfile { Id = "forn-teste", Name = "Fornecedor Teste", Email = "f@teste.fruvi.dev" });
        db.UserProfiles.Add(new UserProfile { Id = "c1", Name = "Marina Souza", Email = "c@teste.fruvi.dev" });
        db.UserAddresses.Add(new UserAddress { UserId = "c1", Street = "Rua Sigilosa, 120", PlaceType = "casa", Complement = "casa 3", Neighborhood = "Vila Teste" });
        await db.SaveChangesAsync();
        _supplier = s.Id;
        if (acesso)
        {
            db.SupplierUsers.Add(new SupplierUser { UserId = "forn-teste", SupplierId = s.Id });
            await db.SaveChangesAsync();
        }
        return Eu();
    }

    public void Dispose()
    {
        if (Postgres is null) { SqliteConnection.ClearAllPools(); try { File.Delete(_file); } catch (IOException) { } return; }
        using var db = New();
        NpgsqlConnection.ClearAllPools();
        db.Database.EnsureDeleted();
    }

    /// <summary>1 kg de banana (custo 4,05) + 1 bandeja de ovos (custo 15,30) = 19,35 para o fornecedor; o cliente paga 45,10 com entrega.</summary>
    private async Task<string> Vender(string metodo = "pix", string status = "paid", int dias = 0, bool cedo = false, bool vizinho = false, OrderStage etapa = OrderStage.Novo, bool soOvos = false)
    {
        await using var db = New();
        var id = $"FRV-F{Interlocked.Increment(ref _n):00000}";
        var produtos = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id);
        var agora = DateTime.UtcNow;
        var itens = produtos.Values.Where(p => !soOvos || p.Id == "ovos").OrderBy(p => p.Id)
            .Select(p => new OrderLineItem { OrderId = id, ProductId = p.Id, ProductName = p.Name, Label = p.Id == "banana" ? "1 kg" : "30 ovos", Quantity = 1, UnitPrice = p.Price }).ToList();
        var subtotal = itens.Sum(i => i.UnitPrice);
        var o = new Order
        {
            Id = id, UserId = "c1", CustomerName = "Marina Souza", Address = "Rua Sigilosa, 120 · casa 3 · Vila Teste", DeliveryPlace = "Em mãos", DeliveryWindow = "Hoje · 08h às 13h",
            DeliveryDate = DateTime.Parse(SupplierPortal.Dia(agora)).AddDays(dias).ToString("yyyy-MM-dd"), AllowEarlyDelivery = cedo, NeighborOk = vizinho,
            Subtotal = subtotal, DeliveryFee = 15m, Total = subtotal + 15m, PaymentMethod = metodo, PaymentStatus = status, PaidAtUtc = status == "paid" ? agora : null,
            PaymentProviderId = metodo == "none" ? "" : "9" + id, Stage = etapa, CreatedAtUtc = agora, LineItems = itens
        };
        db.Orders.Add(o);
        await db.SaveChangesAsync();
        await OrderCostRecorder.RecordAsync(db, o, produtos, Pricing, default);
        await db.SaveChangesAsync();
        await SupplierPortal.AssignAsync(db, id, default);
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<SupplierPortal.Hoje> Tela()
    {
        await using var db = New();
        return await SupplierPortal.HojeAsync(db, new SupplierUser { UserId = "forn-teste", SupplierId = _supplier }, DateTime.UtcNow, default);
    }

    private async Task<List<int>> Linhas(string pedido, string? produto = null)
    {
        await using var db = New();
        return await db.OrderLineItems.Where(l => l.OrderId == pedido && (produto == null || l.ProductId == produto)).Select(l => l.Id).ToListAsync();
    }

    private async Task Separar(params string[] pedidos)
    {
        await using var db = Eu();
        Assert.Null(await SupplierPortal.AceitarAsync(db, _supplier, pedidos, default));
        var itens = new List<int>();
        foreach (var p in pedidos) itens.AddRange(await Linhas(p));
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, itens, true, default));
        Assert.Null(await SupplierPortal.ConcluirAsync(db, _supplier, pedidos, default));
    }

    // ---------- quem recebe ----------

    [Fact]
    public async Task Sem_acesso_ligado_o_pedido_continua_so_com_a_equipe()
    {
        await using var db = await Fresh(acesso: false);
        await Vender();
        Assert.Empty(await db.SupplierOrders.ToListAsync());
    }

    [Fact]
    public async Task Com_dois_fornecedores_so_vai_quem_fornece_tudo()
    {
        await using var db = await Fresh();
        var outro = new Supplier { Name = "Outro" };
        db.Suppliers.Add(outro);
        await db.SaveChangesAsync();
        db.SupplierUsers.Add(new SupplierUser { UserId = "c1", SupplierId = outro.Id });
        await db.SaveChangesAsync();
        var id = await Vender();
        Assert.Empty(await db.SupplierOrders.ToListAsync()); // custo sem fornecedor definido: a equipe resolve
        var custos = await db.OrderCostEntries.Where(e => e.OrderId == id).ToListAsync();
        custos[0].SupplierId = _supplier; custos[1].SupplierId = outro.Id;
        await db.SaveChangesAsync();
        await SupplierPortal.AssignAsync(db, id, default); await db.SaveChangesAsync();
        Assert.Empty(await db.SupplierOrders.ToListAsync()); // misturado
        custos[0].SupplierId = outro.Id;
        await db.SaveChangesAsync();
        await SupplierPortal.AssignAsync(db, id, default); await db.SaveChangesAsync();
        Assert.Equal(outro.Id, (await db.SupplierOrders.SingleAsync()).SupplierId);
    }

    // ---------- privacidade ----------

    [Fact]
    public async Task Fornecedor_ve_custo_e_nunca_venda_e_o_endereco_so_na_hora_de_entregar()
    {
        await using var db = await Fresh();
        var id = await Vender(vizinho: true);
        async Task<(SupplierPortal.Pedido Pedido, string Json)> Ver() { var t = await Tela(); return (Assert.Single(t.Pedidos), JsonSerializer.Serialize(t)); }

        void SemVenda(string json)
        {
            // horário não é preço: "10:59:30.11" tem "30.1" dentro
            json = System.Text.RegularExpressions.Regex.Replace(json, @"\d{4}-\d\d-\d\dT[\d:.]+Z?", "");
            foreach (var proibido in new[] { "6.77", "23.33", "30.1", "45.1", "price", "venda", "margem", "markup", "\"pix\"", "sale" })
                Assert.DoesNotContain(proibido, json, StringComparison.OrdinalIgnoreCase);
        }

        var (novo, j0) = await Ver();
        Assert.Equal((0, 19.35m, "Marina", "Vila Teste"), (novo.Etapa, novo.Total, novo.Cliente, novo.Bairro));
        Assert.Null(novo.Endereco);
        SemVenda(j0);
        Assert.DoesNotContain("Sigilosa", j0);
        Assert.DoesNotContain("Souza", j0);

        Assert.Null(await SupplierPortal.AceitarAsync(db, _supplier, [id], default));
        Assert.DoesNotContain("Sigilosa", (await Ver()).Json);
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, await Linhas(id), true, default));
        Assert.Null(await SupplierPortal.ConcluirAsync(db, _supplier, [id], default));
        var (pronto, j2) = await Ver();
        Assert.Equal(("Marina Souza", "Rua Sigilosa, 120 · casa 3 · Vila Teste"), (pronto.Nome, pronto.Endereco));
        SemVenda(j2);

        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, [id], default));
        Assert.NotNull((await Ver()).Pedido.Endereco);
        Assert.Null(await SupplierPortal.EntregarAsync(db, _supplier, id, false, null, default));
        var (fim, j4) = await Ver();
        Assert.Equal(4, fim.Etapa);
        SemVenda(j4);
        Assert.DoesNotContain("Sigilosa", j4);
    }

    [Fact]
    public async Task Pedido_sem_pagar_nao_aparece_e_cancelado_avisa_quem_ja_estava_separando()
    {
        await using var db = await Fresh();
        await Vender(status: "pending");
        Assert.Empty((await Tela()).Pedidos);
        var (visto, naoVisto) = (await Vender(), await Vender());
        Assert.Null(await SupplierPortal.AceitarAsync(db, _supplier, [visto], default));
        foreach (var id in new[] { visto, naoVisto })
        {
            var o = await db.Orders.Include(x => x.LineItems).FirstAsync(x => x.Id == id);
            await Reservations.CancelAsync(db, o, "cliente desistiu", default);
            await db.SaveChangesAsync();
        }
        var tela = await Tela();
        Assert.Empty(tela.Pedidos);
        Assert.Equal(visto, Assert.Single(tela.Cancelados).Id);
        db.ChangeTracker.Clear();
        Assert.Equal("wrong_stage", (await SupplierPortal.ConcluirAsync(db, _supplier, [visto], default))?.Code);
    }

    [Fact]
    public async Task Um_fornecedor_nao_mexe_no_pedido_do_outro()
    {
        await using var db = await Fresh();
        var id = await Vender();
        Assert.Equal("not_found", (await SupplierPortal.AceitarAsync(db, _supplier + 1, [id], default))?.Code);
        Assert.Equal("not_found", (await SupplierPortal.MarcarAsync(db, _supplier + 1, await Linhas(id), true, default))?.Code);
        Assert.Equal("not_found", (await SupplierPortal.AvisarFaltaAsync(db, _supplier + 1, (await Linhas(id))[0], "Acabou", default))?.Code);
        Assert.Equal("not_found", (await SupplierPortal.EntregarAsync(db, _supplier + 1, id, false, null, default))?.Code);
        Assert.Equal(OrderStage.Novo, (await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id)).Stage);
    }

    // ---------- vários pedidos ----------

    [Fact]
    public async Task Aceita_separa_e_sai_com_varios_pedidos_de_uma_vez()
    {
        await using var db = await Fresh();
        var ids = new List<string>();
        for (var i = 0; i < 15; i++) ids.Add(await Vender());
        // um já foi aceito pela equipe: os outros seguem
        await using (var equipe = New()) { var o = await equipe.Orders.FirstAsync(x => x.Id == ids[0]); (o.Stage, o.AcceptedAtUtc) = (OrderStage.Agendado, DateTime.UtcNow); await equipe.SaveChangesAsync(); }
        Assert.Null(await SupplierPortal.AceitarAsync(db, _supplier, ids, default));
        Assert.All((await Tela()).Pedidos, p => Assert.Equal(1, p.Etapa));
        Assert.Equal("wrong_stage", (await SupplierPortal.AceitarAsync(db, _supplier, ids, default))?.Code);

        // por produto: a banana dos 15 num toque
        var bananas = new List<int>();
        foreach (var id in ids) bananas.AddRange(await Linhas(id, "banana"));
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, bananas, true, default));
        Assert.All((await Tela()).Pedidos, p => Assert.Single(p.Itens, i => i.Ok));
        Assert.Equal("incomplete", (await SupplierPortal.ConcluirAsync(db, _supplier, ids, default))?.Code);

        var todos = new List<int>();
        foreach (var id in ids) todos.AddRange(await Linhas(id));
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, todos, true, default));
        // falta um item em um pedido: nenhum dos 15 é fechado pela metade
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, [todos[^1]], false, default));
        Assert.Equal("incomplete", (await SupplierPortal.ConcluirAsync(db, _supplier, ids, default))?.Code);
        Assert.All((await Tela()).Pedidos, p => Assert.Equal(1, p.Etapa));
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, [todos[^1]], true, default));
        Assert.Null(await SupplierPortal.ConcluirAsync(db, _supplier, ids, default));

        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, [ids[2], ids[0], ids[1]], default));
        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, ids.Skip(3).ToList(), default));
        var tela = await Tela();
        Assert.Equal([1, 2], tela.Saidas.Select(s => s.Numero));
        Assert.Equal([ids[2], ids[0], ids[1]], tela.Saidas[0].Pedidos); // na ordem escolhida
        Assert.Equal(12, tela.Saidas[1].Pedidos.Count);
        Assert.Single(tela.Pedidos.Where(p => p.Saida == tela.Saidas[1].Id).Select(p => p.Horas[3]).Distinct());
        Assert.Equal(15 * 19.35m, tela.TotalDoDia);
    }

    [Fact]
    public async Task Saida_com_pedido_de_outro_dia_nao_leva_nenhum()
    {
        await using var db = await Fresh();
        var (hoje, amanha, topa) = (await Vender(), await Vender(dias: 1), await Vender(dias: 1, cedo: true));
        await Separar(hoje, amanha, topa);
        var p = await SupplierPortal.SairAsync(db, _supplier, [hoje, amanha], default);
        Assert.Equal("early_not_allowed", p?.Code);
        Assert.All((await Tela()).Pedidos, x => Assert.Equal(2, x.Etapa));
        Assert.Empty(await db.SupplierTrips.AsNoTracking().ToListAsync());
        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, [hoje, topa], default));
        Assert.False((await Tela()).Pedidos.Single(x => x.Id == amanha).PodeSair);
    }

    [Fact]
    public async Task Dois_toques_em_sair_criam_uma_saida_so()
    {
        await using var db = await Fresh();
        var ids = new[] { await Vender(), await Vender() };
        await Separar(ids);
        await using var a = Eu();
        await using var b = Eu();
        var r = await Task.WhenAll(Task.Run(() => SupplierPortal.SairAsync(a, _supplier, ids, default)), Task.Run(() => SupplierPortal.SairAsync(b, _supplier, ids, default)));
        Assert.Single(r, x => x is null);
        Assert.Equal("wrong_stage", r.Single(x => x is not null)!.Code);
        Assert.Equal(1, await db.SupplierTrips.CountAsync());
    }

    [Fact]
    public async Task Muda_a_proxima_parada_e_respeita_o_vizinho()
    {
        await using var db = await Fresh();
        var ids = new[] { await Vender(), await Vender(vizinho: true), await Vender() };
        await Separar(ids);
        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, ids, default));
        var saida = (await Tela()).Saidas[0].Id;
        Assert.Null(await SupplierPortal.EntregarAsync(db, _supplier, ids[0], false, null, default));
        db.ChangeTracker.Clear();
        Assert.Null(await SupplierPortal.ProximaAsync(db, _supplier, saida, ids[2], default));
        Assert.Equal([ids[0], ids[2], ids[1]], (await Tela()).Saidas[0].Pedidos);
        db.ChangeTracker.Clear();
        Assert.Equal("wrong_stage", (await SupplierPortal.ProximaAsync(db, _supplier, saida, ids[0], default))?.Code);
        Assert.Equal("neighbor_not_allowed", (await SupplierPortal.EntregarAsync(db, _supplier, ids[2], true, "casa 9", default))?.Code);
        Assert.Equal("neighbor_where", (await SupplierPortal.EntregarAsync(db, _supplier, ids[1], true, " ", default))?.Code);
        Assert.Null(await SupplierPortal.EntregarAsync(db, _supplier, ids[1], true, "casa 9", default));
        Assert.Equal("casa 9", (await Tela()).Pedidos.Single(p => p.Id == ids[1]).VizinhoOnde);
        Assert.Equal("wrong_stage", (await SupplierPortal.EntregarAsync(db, _supplier, ids[1], false, null, default))?.Code);
    }

    // ---------- falta ----------

    private async Task<(int Item, int Falta)> Faltou(FruviDbContext db, string id)
    {
        Assert.Null(await SupplierPortal.AceitarAsync(db, _supplier, [id], default));
        var item = (await Linhas(id, "ovos")).Single();
        Assert.Null(await SupplierPortal.AvisarFaltaAsync(db, _supplier, item, "Acabou", default));
        return (item, await db.SupplierShortages.Where(f => f.OrderLineItemId == item).Select(f => f.Id).SingleAsync());
    }

    [Fact]
    public async Task Falta_segura_o_pedido_e_tirar_devolve_ao_cliente_e_nao_paga_o_fornecedor()
    {
        await using var db = await Fresh();
        var id = await Vender();
        var (item, falta) = await Faltou(db, id);
        Assert.Equal("reason", (await SupplierPortal.AvisarFaltaAsync(db, _supplier, item, "qualquer texto", default))?.Code);
        Assert.Equal("wrong_stage", (await SupplierPortal.MarcarAsync(db, _supplier, [item], true, default))?.Code);
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, await Linhas(id, "banana"), true, default));
        Assert.Equal("incomplete", (await SupplierPortal.ConcluirAsync(db, _supplier, [id], default))?.Code);

        db.ChangeTracker.Clear();
        Assert.Null(await SupplierPortal.DecidirAsync(db, falta, true, default));
        db.ChangeTracker.Clear();
        Assert.Equal("wrong_stage", (await SupplierPortal.DecidirAsync(db, falta, true, default))?.Code);
        var lancado = Assert.Single(await db.FinancialAdjustments.AsNoTracking().ToListAsync());
        Assert.Equal(("unavailable", 23.33m, "pending"), (lancado.Kind, lancado.Amount, lancado.Status));
        var tela = Assert.Single((await Tela()).Pedidos);
        Assert.Equal(4.05m, tela.Total);
        Assert.True(tela.Itens.Single(i => i.Id == item).Fora);
        Assert.Null(await SupplierPortal.ConcluirAsync(db, _supplier, [id], default));
        // a conta da Fruvi: sem o custo do item que não foi, e o custo confirmado do produto não vira zero
        var venda = (await FinanceReader.OneAsync(db, id, default))!;
        Assert.Equal(4.05m, venda.Result.Cogs.Value);
        Assert.All(await db.OrderCostEntries.AsNoTracking().ToListAsync(), e => Assert.Null(e.ConfirmedUnitCost));
    }

    [Fact]
    public async Task Pagamento_na_entrega_desconta_o_item_quando_o_dinheiro_e_conferido()
    {
        await using var db = await Fresh();
        var id = await Vender(metodo: "none", status: "none");
        var (_, falta) = await Faltou(db, id);
        db.ChangeTracker.Clear();
        Assert.Null(await SupplierPortal.DecidirAsync(db, falta, true, default));
        Assert.Empty(await db.FinancialAdjustments.AsNoTracking().ToListAsync());
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, await Linhas(id, "banana"), true, default));
        Assert.Null(await SupplierPortal.ConcluirAsync(db, _supplier, [id], default));
        Assert.True(Assert.Single((await Tela()).Pedidos).PagaNaEntrega);
        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, [id], default));
        Assert.Null(await SupplierPortal.EntregarAsync(db, _supplier, id, false, null, default));
        db.ChangeTracker.Clear();
        Assert.True((await Adjustments.ConfirmCashAsync(db, id, default)).Ok);
        Assert.True((await Adjustments.ConfirmCashAsync(db, id, default)).Ok); // repetir não lança de novo
        var lancado = Assert.Single(await db.FinancialAdjustments.AsNoTracking().ToListAsync());
        Assert.Equal((23.33m, "settled"), (lancado.Amount, lancado.Status));
    }

    [Fact]
    public async Task Manter_achar_de_novo_ultimo_item_e_devolucao_que_nao_cabe()
    {
        await using var db = await Fresh();
        var id = await Vender();
        var (item, falta) = await Faltou(db, id);
        db.ChangeTracker.Clear();
        Assert.Null(await SupplierPortal.DecidirAsync(db, falta, false, default));
        Assert.Null(await SupplierPortal.MarcarAsync(db, _supplier, [item], true, default));
        db.ChangeTracker.Clear();
        Assert.Null(await SupplierPortal.AvisarFaltaAsync(db, _supplier, item, "Não está bom", default)); // mesma linha, volta a esperar
        Assert.Equal(1, await db.SupplierShortages.CountAsync());
        Assert.False((await Tela()).Pedidos.Single().Itens.Single(i => i.Id == item).Ok);
        Assert.Null(await SupplierPortal.DesfazerFaltaAsync(db, _supplier, item, default));
        Assert.Equal("wrong_stage", (await SupplierPortal.DesfazerFaltaAsync(db, _supplier, item, default))?.Code);

        // quase tudo já foi devolvido por outro motivo: tirar não cabe e nada muda
        db.ChangeTracker.Clear();
        Assert.Null(await SupplierPortal.AvisarFaltaAsync(db, _supplier, item, "Acabou", default));
        Assert.NotNull((await Adjustments.AddAsync(db, id, "commercial", "", 40m, "acordo com o cliente", "", default)).Adjustment);
        db.ChangeTracker.Clear();
        Assert.Equal("over_received", (await SupplierPortal.DecidirAsync(db, falta, true, default))?.Code);
        await using (var limpo = New())
        {
            Assert.Equal("open", (await limpo.SupplierShortages.SingleAsync()).Status);
            Assert.DoesNotContain(await limpo.OrderCostEntries.ToListAsync(), e => e.CostQuantity == 0);
        }

        var so = await Vender(soOvos: true);
        await using var outro = Eu();
        var (_, ultimo) = await Faltou(outro, so);
        outro.ChangeTracker.Clear();
        Assert.Equal("last_item", (await SupplierPortal.DecidirAsync(outro, ultimo, true, default))?.Code);
    }

    // ---------- acerto e avisos ----------

    [Fact]
    public async Task Acerto_guarda_o_valor_pago_e_nao_paga_duas_vezes()
    {
        await using var db = await Fresh();
        var ids = new[] { await Vender(), await Vender(), await Vender() };
        await Separar(ids[0], ids[1]);
        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, ids[..2], default));
        foreach (var id in ids[..2]) Assert.Null(await SupplierPortal.EntregarAsync(db, _supplier, id, false, null, default));
        var hoje = SupplierPortal.Dia(DateTime.UtcNow);
        Assert.Equal((hoje, 2, 38.70m, 0m, 38.70m), Desmonta(Assert.Single(await SupplierPortal.ReceberAsync(db, _supplier, DateTime.UtcNow, default))));
        Assert.Equal((0, 0m, 0), await SupplierPortal.AcertarAsync(db, _supplier, "2020-01-01", default));
        Assert.Equal((2, 38.70m, 0), await SupplierPortal.AcertarAsync(db, _supplier, hoje, default));
        Assert.Equal((0, 0m, 0), await SupplierPortal.AcertarAsync(db, _supplier, hoje, default));
        // corrigir um custo depois não muda o que já foi pago
        foreach (var e in await db.OrderCostEntries.ToListAsync()) e.ConfirmedUnitCost = 99m;
        await db.SaveChangesAsync();
        Assert.Equal((hoje, 2, 38.70m, 38.70m, 0m), Desmonta(Assert.Single(await SupplierPortal.ReceberAsync(db, _supplier, DateTime.UtcNow, default))));
        static (string, int, decimal, decimal, decimal) Desmonta(SupplierPortal.DiaReceber d) => (d.Dia, d.Pedidos, d.Valor, d.Pago, d.Aberto);
    }

    [Fact]
    public async Task Pedido_com_custo_a_confirmar_nao_e_fechado_por_menos_e_desconto_da_loja_nao_aparece()
    {
        await using var db = await Fresh();
        var id = await Vender();
        var ovos = await db.OrderCostEntries.FirstAsync(e => e.OrderId == id && e.ProductId == "ovos");
        ovos.ExpectedUnitCost = null;
        (await db.OrderLineItems.FirstAsync(l => l.OrderId == id && l.ProductId == "banana")).Label = "5 kg (-5%)";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var p = Assert.Single((await Tela()).Pedidos);
        Assert.Equal((4.05m, 1), (p.Total, p.SemCusto));
        Assert.Contains(p.Itens, i => i.Porcao == "5 kg");
        await Separar(id);
        Assert.Null(await SupplierPortal.SairAsync(db, _supplier, [id], default));
        Assert.Null(await SupplierPortal.EntregarAsync(db, _supplier, id, false, null, default));
        var hoje = SupplierPortal.Dia(DateTime.UtcNow);
        Assert.Equal((0, 0m, 1), await SupplierPortal.AcertarAsync(db, _supplier, hoje, default));
        Assert.Equal(1, Assert.Single(await SupplierPortal.ReceberAsync(db, _supplier, DateTime.UtcNow, default)).SemCusto);
        db.ChangeTracker.Clear();
        (await db.OrderCostEntries.FirstAsync(e => e.OrderId == id && e.ProductId == "ovos")).ConfirmedUnitCost = 15m;
        await db.SaveChangesAsync();
        Assert.Equal((1, 19.05m, 0), await SupplierPortal.AcertarAsync(db, _supplier, hoje, default));
    }

    private sealed class FakePush : IPushSender
    {
        public List<(string Device, PushMessage Message)> Sent { get; } = [];
        public Task<PushResult> SendAsync(PushDevice device, PushMessage message, CancellationToken ct) { Sent.Add((device.Id, message)); return Task.FromResult(PushResult.Sent); }
    }

    [Fact]
    public async Task Varios_pedidos_novos_viram_um_aviso_so_sem_dados_do_cliente()
    {
        await using var db = await Fresh();
        db.SupplierDevices.Add(new SupplierDevice { Id = "cel", UserId = "forn-teste", Endpoint = "https://fcm.googleapis.com/fcm/send/cel" });
        await db.SaveChangesAsync();
        await Vender(); await Vender(); await Vender(status: "pending");
        var services = new ServiceCollection().AddScoped(_ => New()).BuildServiceProvider();
        var push = new FakePush();
        var worker = new PushWorker(services.GetRequiredService<IServiceScopeFactory>(), push, new ConfigurationBuilder().Build(), NullLogger<PushWorker>.Instance);
        await worker.SendPendingAsync(DateTime.UtcNow, default);
        await worker.SendPendingAsync(DateTime.UtcNow, default);
        var (aparelho, aviso) = Assert.Single(push.Sent);
        Assert.Equal(("cel", "2 pedidos novos", "/fornecedor/"), (aparelho, aviso.Title, aviso.Url));
        Assert.DoesNotContain("Marina", aviso.Title + aviso.Body);
        // acesso desligado: não apita mais
        (await db.SupplierUsers.SingleAsync()).Active = false;
        await db.SaveChangesAsync();
        await using (var livre = New()) { var o = new SupplierOrder { OrderId = await VenderSolto(), SupplierId = _supplier }; livre.SupplierOrders.Add(o); await livre.SaveChangesAsync(); }
        await worker.SendPendingAsync(DateTime.UtcNow, default);
        Assert.Single(push.Sent);
    }

    private Task<string> VenderSolto() => Vender(); // sem ninguém ligado, o pedido não é mandado sozinho

    [Theory]
    [InlineData("2026-12-20", "2026-12-20")] // domingo já é semana nova
    [InlineData("2026-12-22", "2026-12-20")]
    [InlineData("2026-12-26", "2026-12-20")] // sábado fecha
    [InlineData("2027-01-01", "2026-12-27")] // vira o ano no meio
    public void Semana_do_fornecedor_fecha_no_sabado(string dia, string inicio) =>
        Assert.Equal(DateOnly.Parse(inicio), SupplierPortal.InicioDaSemana(DateOnly.Parse(dia)));

    [Fact]
    public void Dia_comeca_a_meia_noite_de_Brasilia()
    {
        var inicio = SupplierPortal.Inicio(new DateOnly(2026, 12, 22));
        Assert.Equal(("2026-12-22", "2026-12-21"), (SupplierPortal.Dia(inicio), SupplierPortal.Dia(inicio.AddSeconds(-1))));
    }
}
