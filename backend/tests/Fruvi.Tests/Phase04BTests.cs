using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Npgsql;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Fruvi.Tests;

/// <summary>Fornecedores, tabelas e custos. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04BTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04b-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04b_{Guid.NewGuid():N}";
    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Purchasing:Tesseract"] = "programa-que-nao-existe", ["Purchasing:PdfToImage"] = "programa-que-nao-existe" }).Build();

    private FruviDbContext New(params IInterceptor[] interceptors)
    {
        if (Postgres is null)
            return new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").AddInterceptors(interceptors).Options);
        var connection = new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString();
        return new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(connection).AddInterceptors(interceptors).Options);
    }

    private async Task<FruviDbContext> Fresh(params Product[] products)
    {
        var db = New();
        await TestDb.PrepareAsync(db);
        db.Products.AddRange(products);
        db.Suppliers.Add(new Supplier { Name = "Fornecedor Teste", BoxLocation = "Box 000", DefaultDiscountPct = 10, DeliveryCost = 0, SeparationCost = 0 });
        await db.SaveChangesAsync();
        db.ActorId = "u1";
        db.Actor = "equipe: teste";
        return db;
    }

    public void Dispose()
    {
        if (Postgres is null)
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(_file); } catch (IOException) { /* some na limpeza do sistema */ }
        }
        else
        {
            using var db = New();
            NpgsqlConnection.ClearAllPools();
            db.Database.EnsureDeleted();
        }
    }

    private static Product P(string id, string name, string unit = "1 kg", decimal cost = 4.05m, decimal price = 6.08m, string saleMode = "kg") =>
        new() { Id = id, Name = name, Unit = unit, SaleMode = saleMode, Cost = cost, Price = price, ImgKey = "banana" };

    private static Product[] Catalog96() =>
    [
        P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"),
        .. Enumerable.Range(1, 94).Select(i => P($"item-{i}", $"Produto Ficticio {i}"))
    ];

    private static async Task<PriceList> Import(FruviDbContext db, string text, int daysAgo = 0, string scope = "partial")
    {
        var supplier = await db.Suppliers.FirstAsync();
        return await PriceListService.CreateAsync(db, new(supplier.Id, PriceListService.Today.AddDays(-daysAgo), null, scope, null), "text", "",
            Encoding.UTF8.GetBytes(text), "text/plain", TableText.FromText(text), "Texto colado.", default);
    }

    private static Task<PriceListService.Approval> Approve(FruviDbContext db, PriceList list, List<int>? lines = null) =>
        PriceListService.ApproveAsync(db, list.Id, list.Version, lines, "teste", default);

    private static Task<List<PriceListService.Row>> Rows(FruviDbContext db, PriceList list) => PriceListService.EvaluateAsync(db, list, default);

    // ---------- cenário de aceite ----------

    [Fact]
    public async Task Tabela_de_96_e_atualizacao_de_dois_mudam_so_os_dois()
    {
        await using var db = await Fresh(Catalog96());
        db.Orders.Add(new Order { Id = "PED-1", UserId = "c1", CustomerName = "Cliente Ficticio", Total = 12.16m, LineItems = [new() { OrderId = "PED-1", ProductId = "banana-nanica", ProductName = "Banana Nanica", Quantity = 2, UnitPrice = 6.08m }] });
        await db.SaveChangesAsync();
        var full = await Import(db, string.Join('\n', Catalog96().Select(p => $"{p.Name};kg;4,50")), daysAgo: 3, scope: "full");
        Assert.Equal(96, (await Rows(db, full)).Count(r => r.AutoSelect));
        Assert.Equal(96, (await Approve(db, full)).Applied);
        var before = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => (p.Cost, p.Price, p.Stock));

        var partial = await Import(db, "Banana nanica;kg;4,80\nManga Palmer;kg;4,20");
        var rows = await Rows(db, partial);
        var banana = rows.Single(r => r.Product!.Id == "banana-nanica");
        var manga = rows.Single(r => r.Product!.Id == "manga-palmer");
        Assert.Equal((4.50m, 4.80m, 4.32m, 6.48m, "up"), (banana.PreviousList, banana.ListPrice, banana.NetCost, banana.SuggestedPrice, banana.Direction));
        Assert.Equal((4.50m, 4.20m, 3.78m, 5.67m, "down"), (manga.PreviousList, manga.ListPrice, manga.NetCost, manga.SuggestedPrice, manga.Direction));
        Assert.Equal(2, (await Approve(db, partial)).Applied);

        var after = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => (p.Cost, p.Price, p.Stock));
        Assert.Equal(4.32m, after["banana-nanica"].Cost);
        Assert.Equal(3.78m, after["manga-palmer"].Cost);
        Assert.All(after, p => Assert.Equal((before[p.Key].Price, before[p.Key].Stock), (p.Value.Price, p.Value.Stock)));
        Assert.Equal(94, after.Count(p => p.Value.Cost == before[p.Key].Cost));
        var order = await db.Orders.AsNoTracking().Include(o => o.LineItems).SingleAsync();
        Assert.Equal((12.16m, 6.08m), (order.Total, order.LineItems.Single().UnitPrice));
        Assert.Equal(98, await db.ProductCostHistory.CountAsync(h => h.Kind == "approved"));
        Assert.Equal(0, await db.ProductCostHistory.CountAsync(h => h.Kind == "manual"));
    }

    // ---------- repetição, concorrência, ordem, falha ----------

    [Fact]
    public async Task Arquivo_repetido_aprovacao_repetida_e_versao_velha_nao_aplicam_de_novo()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"));
        var list = await Import(db, "Banana nanica;kg;4,80\nManga Palmer;kg;4,20");
        await Assert.ThrowsAsync<PriceListService.Conflict>(() => Import(db, "Banana nanica;kg;4,80\r\nManga Palmer;kg;4,20\r\n"));
        // igual em outra data é aceito, com aviso
        var other = await Import(db, "Banana nanica;kg;4,80\nManga Palmer;kg;4,20", daysAgo: 7);
        Assert.StartsWith("Atenção", other.ReadNote);
        var ids = (await Rows(db, list)).Select(r => r.Line.Id).ToList();
        var seen = list.Version;
        await Approve(db, list, [ids[0]]);
        var again = await Approve(db, list, [ids[0]]);
        Assert.True(again.AlreadyDone);
        Assert.Equal(1, await db.ProductCostHistory.CountAsync());
        // a segunda linha com a versão que a pessoa viu antes: avisa o conflito
        await Assert.ThrowsAsync<PriceListService.Conflict>(() => PriceListService.ApproveAsync(db, list.Id, seen, [ids[1]], "teste", default));
        Assert.Equal(4.05m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == "manga-palmer")).Cost);
    }

    [Fact]
    public async Task Duas_aprovacoes_ao_mesmo_tempo_aplicam_uma_vez_so()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"));
        var list = await Import(db, "Banana nanica;kg;4,80");
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var other = New();
            try { return (await PriceListService.ApproveAsync(other, list.Id, list.Version, null, "teste", default)).Applied; }
            catch (Exception ex) when (ex is PriceListService.Conflict or PriceListService.Invalid) { return 0; }
        }));
        Assert.Equal(1, results.Sum());
        Assert.Equal(1, await db.ProductCostHistory.CountAsync());
    }

    [Fact]
    public async Task Tabela_antiga_nao_passa_por_cima_da_recente()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"));
        await Approve(db, await Import(db, "Banana nanica;kg;5,00"));
        var old = await Import(db, "Banana nanica;kg;4,00", daysAgo: 7);
        var row = (await Rows(db, old)).Single();
        Assert.Contains("stale", row.Flags);
        await Assert.ThrowsAsync<PriceListService.Invalid>(() => Approve(db, old, [row.Line.Id]));
        Assert.Equal(4.50m, (await db.Products.AsNoTracking().SingleAsync()).Cost);
    }

    private sealed class FailOnSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default) =>
            throw new InvalidOperationException("falha simulada");
    }

    [Fact]
    public async Task Falha_no_meio_da_aprovacao_nao_grava_nada()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"));
        var list = await Import(db, "Banana nanica;kg;4,80\nManga Palmer;kg;4,20");
        await using (var broken = New(new FailOnSave()))
            await Assert.ThrowsAnyAsync<Exception>(() => PriceListService.ApproveAsync(broken, list.Id, list.Version, null, "teste", default));
        Assert.All(await db.Products.AsNoTracking().ToListAsync(), p => Assert.Equal(4.05m, p.Cost));
        Assert.Equal(0, await db.ProductCostHistory.CountAsync());
        Assert.Equal("draft", (await db.PriceLists.AsNoTracking().SingleAsync()).Status);
    }

    // ---------- associação e unidades ----------

    [Fact]
    public async Task Nomes_parecidos_nao_sao_ligados_sozinhos()
    {
        await using var db = await Fresh(P("manga-keitt", "Manga Keitt"), P("banana-prata", "Banana Prata"), P("alho-7", "Alho Extra Tipo 7"),
            P("cebola-4", "Cebola Nacional Cx 4"), P("melancia-9", "Melancia 9-10 kg", "1 un", saleMode: "un"), P("batata-rosada", "Batata-doce Rosada"));
        var list = await Import(db, "Manga Palmer;kg;4,00\nBanana nanica;kg;3,00\nAlho tipo 6;kg;18,00\nCebola Nacional Cx 3;kg;3,00\nMelancia 7-8 kg;un;9,00\nBatata-doce branca;kg;2,00");
        var rows = await Rows(db, list);
        Assert.All(rows, r => Assert.Null(r.Product));
        Assert.All(rows, r => Assert.False(r.Approvable));
    }

    [Theory]
    [InlineData("BANANA NANICA")]
    [InlineData("Banana Nanica Kg")]
    [InlineData("Banana Nanica - KG")]
    [InlineData("banana  nanica")]
    public void Grafias_da_mesma_banana_viram_o_mesmo_nome(string text) => Assert.Equal("banana nanica", TableText.NameKey(text));

    [Theory]
    [InlineData("4,80", 4.80)]
    [InlineData("4.80", 4.80)]
    [InlineData("R$ 1.234,56", 1234.56)]
    [InlineData("abc", null)]
    public void Virgula_e_ponto(string text, double? expected) => Assert.Equal((decimal?)expected, TableText.Number(text));

    [Fact]
    public async Task Acento_e_texto_solto_sao_lidos()
    {
        await using var db = await Fresh(P("limao", "Limão Taiti"), P("maca", "Maçã Gala"));
        var rows = await Rows(db, await Import(db, "Bom dia! Segue a tabela\n- LIMAO TAITI kg R$ 3,50\n- Maça gala - 7,20 kg"));
        Assert.Equal(["limao", "maca"], rows.Select(r => r.Product?.Id));
        Assert.Equal([3.50m, 7.20m], rows.Select(r => r.ListPrice!.Value));
    }

    [Fact]
    public async Task Produto_duas_vezes_na_tabela_fica_para_revisar()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"));
        var rows = await Rows(db, await Import(db, "Banana nanica;kg;4,80\nBANANA NANICA - KG;kg;4,90"));
        Assert.All(rows, r => Assert.Contains("duplicate", r.Flags));
        Assert.All(rows, r => Assert.False(r.AutoSelect));
    }

    [Fact]
    public async Task Caixa_sem_peso_nao_converte_e_o_peso_confirmado_e_aprendido()
    {
        await using var db = await Fresh(P("tomate", "Tomate"));
        var first = await Import(db, "Tomate;cx;60,00", daysAgo: 2);
        var row = (await Rows(db, first)).Single();
        Assert.Contains("box_without_content", row.Flags);
        Assert.Null(row.NetCost);
        await Assert.ThrowsAsync<PriceListService.Invalid>(() => Approve(db, first, [row.Line.Id]));

        await PriceListService.ChangeLineAsync(db, first.Id, row.Line.Id, new(first.Version, null, null, null, 20m, "kg", null, null, null, null), default);
        var fixedRow = (await Rows(db, first)).Single();
        Assert.Equal((3.00m, 2.70m, 54.00m, 20m), (fixedRow.ListPrice, fixedRow.NetCost, fixedRow.BoxNet, fixedRow.BoxContent));
        var link = await db.SupplierItems.AsNoTracking().SingleAsync();
        Assert.Equal((20m, "kg", "equipe: teste"), (link.Content, link.ContentUnit, link.ConfirmedBy));
        // na próxima tabela a conversão já é conhecida
        var next = (await Rows(db, await Import(db, "Tomate;cx;66,00"))).Single();
        Assert.Equal(("confirmed", 2.97m), (next.Line.Match, next.NetCost));
    }

    [Fact]
    public async Task Em_linha_de_caixa_dizer_quanto_vem_ja_converte()
    {
        await using var db = await Fresh(P("tomate", "Tomate"));
        var list = await Import(db, "Tomate;cx;60,00");
        var line = (await Rows(db, list)).Single().Line.Id;
        await PriceListService.ChangeLineAsync(db, list.Id, line, new(list.Version, null, null, null, null, null, null, 20m, null, null), default);
        Assert.Equal(2.70m, (await Rows(db, list)).Single().NetCost);
    }

    [Fact]
    public void Conversoes_de_medida()
    {
        var porKg = TableText.ProductPackaging("1 kg", "kg");
        var bandeja = TableText.ProductPackaging("Bandeja 500g", "un");
        var maco = TableText.ProductPackaging("Maço", "un");
        Assert.Equal(12m, TableText.Convert(0.012m, "g", null, "", porKg).Price);
        Assert.Equal(5m, TableText.Convert(10m, "kg", null, "", bandeja).Price);
        Assert.Equal(16m, TableText.Convert(8m, "bandeja", 500m, "g", porKg).Price);
        Assert.Equal("unit_mismatch", TableText.Convert(8m, "bandeja", 300m, "g", bandeja).Problem);
        Assert.Equal("box_without_content", TableText.Convert(8m, "bandeja", null, "", porKg).Problem);
        Assert.Equal("unit_mismatch", TableText.Convert(8m, "kg", null, "", maco).Problem);
        Assert.Equal(("saco", 4m), (TableText.ProductPackaging("Saco 4 kg", "un").Unit, TableText.ProductPackaging("Saco 4 kg", "un").Content!.Value));
    }

    // ---------- custo, política, caixa ----------

    [Fact]
    public async Task Desconto_entra_uma_vez_e_o_da_linha_ou_do_periodo_vale_mais()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"));
        var supplier = await db.Suppliers.FirstAsync();
        db.SupplierTerms.Add(new SupplierTerm { SupplierId = supplier.Id, ValidFrom = PriceListService.Today.AddDays(-1), DiscountPct = 20 });
        await db.SaveChangesAsync();
        var rows = await Rows(db, await Import(db, "produto;unidade;preco;desconto\nBanana nanica;kg;10,00;\nManga Palmer;kg;10,00;5%"));
        Assert.Equal([8.00m, 9.50m], rows.Select(r => r.NetCost!.Value));
        var old = await Rows(db, await Import(db, "Banana nanica;kg;10,00", daysAgo: 5));
        Assert.Equal(9.00m, old.Single().NetCost);
    }

    [Fact]
    public async Task Desconto_especial_so_vale_para_as_proximas_quando_a_pessoa_pede()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"));
        var first = await Import(db, "Banana nanica;kg;10,00\nManga Palmer;kg;10,00", daysAgo: 2);
        var lines = (await Rows(db, first)).Select(r => r.Line.Id).ToList();
        var version = await PriceListService.ChangeLineAsync(db, first.Id, lines[0], new(first.Version, null, null, null, null, null, null, null, 25m, null, true), default);
        await PriceListService.ChangeLineAsync(db, first.Id, lines[1], new(version, null, null, null, null, null, null, null, 25m, null), default);
        Assert.Equal([7.50m, 7.50m], (await Rows(db, first)).Select(r => r.NetCost!.Value));
        var next = await Rows(db, await Import(db, "Banana nanica;kg;10,00\nManga Palmer;kg;10,00"));
        Assert.Equal([7.50m, 9.00m], next.Select(r => r.NetCost!.Value));
    }

    [Fact]
    public void Venda_sugerida_e_sobre_a_tabela_e_nao_sobre_o_custo()
    {
        var r = PurchasingMath.Profit(PurchasingMath.SuggestedSale(100m, 35m), PurchasingMath.Net(100m, 10m), new CommercialPolicy());
        Assert.Equal((45m, 50m, 33.33m, true), (r.Profit, r.MarkupPct, r.MarginPct, r.ContributionPartial));
    }

    [Fact]
    public void Laranja_por_caixa_ou_avulsa()
    {
        var loose = PurchasingMath.Net(2.75m, 10m);
        var box = PurchasingMath.Net(50m, 10m);
        var nineteen = PurchasingMath.Box(19m, loose, box, 20m);
        Assert.Equal((2.475m, 45.00m, 2.25m, 0.225m, 9.09m), (nineteen.LooseUnitCost, nineteen.BoxOnlyCost, nineteen.BoxUnitCost, nineteen.SavingPerUnit, nineteen.SavingPct));
        Assert.Equal((47.025m, 45.00m, 2.025m, 1m, true), (nineteen.LooseOnlyCost, nineteen.Total, nineteen.Saving, nineteen.Excess, nineteen.RecommendBox));
        var ten = PurchasingMath.Box(10m, loose, box, 20m);
        Assert.Equal((24.75m, 45.00m, false, 24.75m), (ten.LooseOnlyCost, ten.BoxOnlyCost, ten.RecommendBox, ten.Total));
        // uma caixa e o resto avulso
        var mix = PurchasingMath.Box(23m, loose, box, 20m);
        Assert.Equal((1, 3m, 52.425m), (mix.Boxes, mix.LooseQty, mix.Total));
        // se a sobra for toda aproveitada, a caixa passa a valer
        Assert.True(PurchasingMath.Box(10m, loose, box, 20m, 100m).RecommendBox);
    }

    [Fact]
    public void Politica_nao_perde_campo_omitido_e_null_remove_so_o_opcional()
    {
        var policy = new CommercialPolicy { SurchargeOnListPct = 40, PaymentFeePct = 2.5m, OtherCostPerUnit = 0.3m };
        Assert.Null(PurchasingMath.Patch(policy, JsonDocument.Parse("""{"version":1,"floorMarkupPct":30}""").RootElement));
        Assert.NotNull(PurchasingMath.Patch(new CommercialPolicy(), JsonDocument.Parse("""{"floorMarkupPct":24}""").RootElement)); // furaria a trava de 20%
        Assert.Equal((40m, 30m, 2.5m, 0.3m), (policy.SurchargeOnListPct, policy.FloorMarkupPct, policy.PaymentFeePct, policy.OtherCostPerUnit));
        Assert.Null(PurchasingMath.Patch(policy, JsonDocument.Parse("""{"paymentFeePct":null}""").RootElement));
        Assert.Equal((null, 0.3m), (policy.PaymentFeePct, policy.OtherCostPerUnit));
        Assert.NotNull(PurchasingMath.Patch(policy, JsonDocument.Parse("""{"surchargeOnListPct":null}""").RootElement));
        Assert.NotNull(PurchasingMath.Patch(policy, JsonDocument.Parse("""{"inventado":1}""").RootElement));
        Assert.Equal(40m, policy.SurchargeOnListPct);
    }

    [Fact]
    public void Fornecedor_editado_em_parte_mantem_o_resto()
    {
        var supplier = new Supplier { Name = "A", Phone = "11 0000-0000", DeliveryCost = 5, DefaultDiscountPct = 10 };
        Assert.Null(SupplierPatch.Apply(supplier, JsonDocument.Parse("""{"version":1,"notes":"ok","deliveryCost":null}""").RootElement));
        Assert.Equal(("11 0000-0000", 10m, null, "ok"), (supplier.Phone, supplier.DefaultDiscountPct, supplier.DeliveryCost, supplier.Notes));
        Assert.NotNull(SupplierPatch.Apply(supplier, JsonDocument.Parse("""{"defaultDiscountPct":101}""").RootElement));
    }

    // ---------- histórico, reversão, custo desconhecido ----------

    [Fact]
    public async Task Custo_mudado_a_mao_entra_no_historico_e_ele_nao_se_altera()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica", cost: 0));
        var product = await db.Products.SingleAsync();
        product.Cost = 3.3333m;
        db.ChangeReason = "Custo mudou";
        await db.SaveChangesAsync();
        var entry = await db.ProductCostHistory.SingleAsync();
        Assert.Equal(("manual", 3.3333m, "Custo mudou"), (entry.Kind, entry.Cost, entry.Reason));
        entry.Cost = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Desfazer_volta_o_custo_como_nova_versao_e_respeita_quem_mudou_depois()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"));
        var list = await Import(db, "Banana nanica;kg;4,80\nManga Palmer;kg;4,20");
        var approved = await Approve(db, list);
        var manga = await db.Products.SingleAsync(p => p.Id == "manga-palmer");
        manga.Cost = 3.50m;
        await db.SaveChangesAsync();
        var (reverted, skipped, _) = await PriceListService.RevertAsync(db, list.Id, approved.Version, "tabela errada", default);
        Assert.Equal((1, "Manga Palmer"), (reverted, skipped.Single()));
        Assert.Equal(4.05m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == "banana-nanica")).Cost);
        Assert.Equal(3.50m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == "manga-palmer")).Cost);
        Assert.Equal(4, await db.ProductCostHistory.CountAsync()); // 2 aprovados, 1 manual, 1 reversão
    }

    [Fact]
    public async Task Sem_associacao_nada_e_aplicado_e_tabela_completa_aponta_ausentes_sem_desativar()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"), P("manga-palmer", "Manga Palmer"));
        await Approve(db, await Import(db, "Banana nanica;kg;4,50\nManga Palmer;kg;4,50", daysAgo: 2));
        var list = await Import(db, "Banana nanica;kg;4,80\nPitaya;kg;20,00", scope: "full");
        var rows = await Rows(db, list);
        Assert.Contains("new", rows.Single(r => r.Line.Name == "Pitaya").Flags);
        Assert.Single(await PriceListService.MissingAsync(db, list, default));
        Assert.Equal(1, (await Approve(db, list)).Applied);
        Assert.True((await db.Products.AsNoTracking().SingleAsync(p => p.Id == "manga-palmer")).Active);
        Assert.Equal("partial", (await db.PriceLists.AsNoTracking().SingleAsync(l => l.Id == list.Id)).Status);
    }

    [Fact]
    public async Task Variacao_grande_so_e_aprovada_se_escolhida()
    {
        await using var db = await Fresh(P("banana-nanica", "Banana Nanica"));
        var list = await Import(db, "Banana nanica;kg;48,00");
        var row = (await Rows(db, list)).Single();
        Assert.Contains("suspicious", row.Flags);
        Assert.False(row.AutoSelect);
        await Assert.ThrowsAsync<PriceListService.Invalid>(() => Approve(db, list));
        Assert.Equal(1, (await Approve(db, list, [row.Line.Id])).Applied);
    }

    // ---------- arquivos ----------

    private static byte[] Xlsx(bool macro = false)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Add(string name, string content) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(content); }
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Add("xl/workbook.xml", $"<workbook xmlns=\"{ns}\"/>");
            Add("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>Produto</t></si><si><t>Unidade</t></si><si><t>Preço</t></si><si><t>Banana Nanica</t></si><si><t>kg</t></si></sst>");
            Add("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ns}\"><sheetData><row><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\"><v>2</v></c></row>"
                + "<row><c r=\"A2\" t=\"s\"><v>3</v></c><c r=\"B2\" t=\"s\"><v>4</v></c><c r=\"C2\"><f>2+2.8</f><v>4.8</v></c></row></sheetData></worksheet>");
            if (macro) Add("xl/vbaProject.bin", "x");
        }
        return stream.ToArray();
    }

    [Fact]
    public async Task Planilha_csv_e_pdf_de_texto_sao_lidos()
    {
        var xlsx = await FileIntake.ReadAsync("t.xlsx", Xlsx(), Config, default);
        Assert.Equal(("Banana Nanica", "kg", 4.8m), (xlsx.Lines.Single().Name, xlsx.Lines[0].Unit, xlsx.Lines[0].Price!.Value));

        var csv = await FileIntake.ReadAsync("t.csv", Encoding.UTF8.GetBytes("Produto;Unidade;Preço;Preço caixa;Peso caixa\n\"Laranja Pera\";kg;2,75;50,00;20 kg\n"), Config, default);
        Assert.Equal((2.75m, 50m, 20m), (csv.Lines.Single().Price!.Value, csv.Lines[0].BoxPrice!.Value, csv.Lines[0].BoxContent!.Value));

        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        page.AddText("Banana Nanica kg 4,80", 12, new PdfPoint(50, 700), font);
        page.AddText("Manga Palmer kg 4,20", 12, new PdfPoint(50, 680), font);
        var pdf = await FileIntake.ReadAsync("t.pdf", builder.Build(), Config, default);
        Assert.Equal([("Banana Nanica", 4.80m), ("Manga Palmer", 4.20m)], pdf.Lines.Select(l => (l.Name, l.Price!.Value)));
    }

    [Fact]
    public async Task Macro_extensao_trocada_e_imagem_sem_ocr()
    {
        await Assert.ThrowsAsync<FileIntake.Rejected>(() => FileIntake.ReadAsync("t.xlsx", Xlsx(macro: true), Config, default));
        await Assert.ThrowsAsync<FileIntake.Rejected>(() => FileIntake.ReadAsync("t.png", Encoding.UTF8.GetBytes("<html>"), Config, default));
        await Assert.ThrowsAsync<FileIntake.Rejected>(() => FileIntake.ReadAsync("t.exe", [1, 2, 3], Config, default));
        await Assert.ThrowsAsync<FileIntake.Rejected>(() => FileIntake.ReadAsync("t.csv", new byte[FileIntake.MaxBytes + 1], Config, default));
        var photo = await FileIntake.ReadAsync("t.png", [0x89, 0x50, 0x4E, 0x47, 0, 0], Config, default);
        Assert.Empty(photo.Lines);
        Assert.Contains("não tem leitor", photo.ReadNote);
    }

    // ---------- permissões ----------

    [Fact]
    public void Separacao_entrega_e_atendimento_nao_veem_custos_nem_aprovam()
    {
        string[] sensitive = [Permissions.CostsView, Permissions.CostsApprove, Permissions.SuppliersView, Permissions.PriceListsImport, Permissions.DocumentsView];
        Assert.Empty(Permissions.Roles[Permissions.Operation].Intersect(sensitive));
        Assert.Empty(Permissions.Roles[Permissions.Support].Intersect(sensitive));
        Assert.DoesNotContain(Permissions.CostsApprove, Permissions.Roles[Permissions.Finance]);
        Assert.Contains(Permissions.CostsApprove, Permissions.Roles[Permissions.Commercial]);
    }
}
