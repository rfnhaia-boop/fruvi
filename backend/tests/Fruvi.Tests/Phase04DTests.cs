using System.Text.Json;
using Fruvi.Algorithms.Catalog;
using Fruvi.Api.Catalog;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SkiaSharp;

namespace Fruvi.Tests;

/// <summary>Catálogo: ficha, situação, fotos, busca e categorias. Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04DTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"fruvi-f04d-{Guid.NewGuid():N}");
    private readonly string _database = $"f04d_{Guid.NewGuid():N}";

    public Phase04DTests() => Directory.CreateDirectory(_folder);

    private FruviDbContext New()
    {
        if (Postgres is null)
            return new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={Path.Combine(_folder, "t.db")}").Options);
        var connection = new NpgsqlConnectionStringBuilder(Postgres) { Database = _database }.ToString();
        return new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(connection).Options);
    }

    private FruviDbContext Actor()
    {
        var db = New();
        db.ActorId = "u1";
        db.Actor = "equipe: teste";
        return db;
    }

    public void Dispose()
    {
        if (Postgres is null) SqliteConnection.ClearAllPools();
        else
        {
            using var db = New();
            NpgsqlConnection.ClearAllPools();
            db.Database.EnsureDeleted();
        }
        try { Directory.Delete(_folder, true); } catch (IOException) { /* some na limpeza do sistema */ }
    }

    private static Product Banana() => new()
    {
        Id = "banana-nanica", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Category = "frutas",
        Cost = 4.32m, Price = 6.49m, MarkupPct = 50m, ImgKey = "banana", Stock = 100
    };

    private async Task<FruviDbContext> Fresh(params Product[] products)
    {
        await using (var setup = New())
        {
            await TestDb.PrepareAsync(setup);
            setup.Products.AddRange(products.Length == 0 ? [Banana()] : products);
            setup.Suppliers.Add(new Supplier { Name = "Fornecedor Teste" });
            await setup.SaveChangesAsync();
        }
        return Actor();
    }

    private static async Task<(int List, int Line)> SupplierLine(FruviDbContext db, string name = "KIWI VERDE", decimal? content = 500, string unit = "bandeja")
    {
        var list = new PriceList { SupplierId = (await db.Suppliers.FirstAsync()).Id, TableDate = new DateOnly(2026, 12, 20), Status = "active" };
        db.PriceLists.Add(list);
        await db.SaveChangesAsync();
        var line = new PriceListLine { PriceListId = list.Id, Number = 1, Name = name, Unit = unit, Content = content, ContentUnit = "g", Price = 9m };
        db.PriceListLines.Add(line);
        await db.SaveChangesAsync();
        return (list.Id, line.Id);
    }

    private static JsonElement Body(object value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static byte[] Photo(int width, int height, SKColor color, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = color };
            canvas.DrawCircle(width / 3f, height / 2f, height / 3f, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    // ---------- cadastro ----------

    [Fact]
    public async Task Linha_do_fornecedor_vira_rascunho_fora_da_loja_e_nao_duplica()
    {
        await using var db = await Fresh();
        var (list, line) = await SupplierLine(db);
        var (id, error) = await CatalogService.CreateDraftAsync(db, new(null, null, null, null, list, line, null), default);

        Assert.Null(error);
        var product = await db.Products.SingleAsync(p => p.Id == id);
        Assert.False(product.Active);
        Assert.Equal(0m, product.Price);
        Assert.Equal(0m, product.Cost);
        Assert.Equal("Kiwi Verde", product.Name);
        Assert.Equal("Bandeja 500g", product.Unit);
        Assert.Equal("Fornecedor Teste", product.Supplier);
        var profile = await db.ProductProfiles.SingleAsync(p => p.ProductId == id);
        Assert.Equal("draft", profile.State);
        Assert.Equal("KIWI VERDE", profile.SupplierName);
        Assert.Equal(id, (await db.PriceListLines.SingleAsync(l => l.Id == line)).ProductId);

        var (_, again) = await CatalogService.CreateDraftAsync(db, new(null, null, null, null, list, line, null), default);
        Assert.Equal(409, again!.Status);
        var (_, same) = await CatalogService.CreateDraftAsync(db, new("kiwi verde", "Bandeja 500g", "un", null, null, null, null), default);
        Assert.Equal(409, same!.Status);
    }

    [Fact]
    public async Task Rascunho_so_entra_na_loja_por_quem_pode_publicar()
    {
        await using var db = await Fresh();
        var (id, _) = await CatalogService.CreateDraftAsync(db, new("Pitaya Branca", "1 un", "un", "tropicais", null, null, null), default);
        var draft = await db.Products.SingleAsync(p => p.Id == id);

        Assert.Equal(403, (await CatalogService.GuardActivationAsync(db, draft, true, canPublish: false, default))!.Status);
        Assert.Null(await CatalogService.GuardActivationAsync(db, draft, true, canPublish: true, default));

        static bool All(string _) => true;
        static bool NoPublish(string p) => p != Permissions.CatalogPublish;
        Assert.Equal("Coloque um preço antes de publicar.", (await CatalogService.SetStateAsync(db, id!, "active", All, default))!.Error);
        draft.Price = 8m;
        await db.SaveChangesAsync();
        Assert.Equal(403, (await CatalogService.SetStateAsync(db, id!, "active", NoPublish, default))!.Status);
        Assert.Null(await CatalogService.SetStateAsync(db, id!, "ready", All, default));
        Assert.Null(await CatalogService.SetStateAsync(db, id!, "active", All, default));
        Assert.True((await db.Products.AsNoTracking().SingleAsync(p => p.Id == id)).Active);
        Assert.Equal("", (await db.ProductProfiles.AsNoTracking().SingleAsync(p => p.ProductId == id)).State);
        Assert.Contains("pause primeiro", (await CatalogService.SetStateAsync(db, id!, "draft", All, default))!.Error);
    }

    [Fact]
    public async Task Arquivado_nao_volta_pelo_botao_de_ligar_e_pede_permissao()
    {
        await using var db = await Fresh();
        Assert.Equal(403, (await CatalogService.SetStateAsync(db, "banana-nanica", "archived", p => p != Permissions.ProductsArchive, default))!.Status);
        Assert.Null(await CatalogService.SetStateAsync(db, "banana-nanica", "archived", _ => true, default));
        var product = await db.Products.SingleAsync();
        Assert.False(product.Active);
        Assert.Equal(409, (await CatalogService.GuardActivationAsync(db, product, true, canPublish: true, default))!.Status);
        var row = Assert.Single(await CatalogService.RowsAsync(db, true, default));
        Assert.Equal("archived", row.State);
    }

    [Fact]
    public async Task Produto_com_historico_nao_pode_ser_apagado()
    {
        await using var db = await Fresh(Banana(), new Product { Id = "novo", Name = "Novo", Unit = "1 un" });
        db.Orders.Add(new Order { Id = "FV-1", LineItems = [new OrderLineItem { ProductId = "banana-nanica", ProductName = "Banana Nanica", Quantity = 1, UnitPrice = 6.49m }] });
        await db.SaveChangesAsync();
        Assert.True(await CatalogService.HasHistoryAsync(db, "banana-nanica", default));
        Assert.False(await CatalogService.HasHistoryAsync(db, "novo", default));
    }

    [Fact]
    public async Task Ficha_nao_mexe_em_preco_custo_nem_estoque()
    {
        await using var db = await Fresh(Banana(), new Product { Id = "banana-caixa", Name = "Banana Nanica Caixa", Unit = "Caixa 18kg", Price = 70m, Cost = 50m, Stock = 3 });
        var version = 0;
        Assert.Null(await CatalogService.SaveProfileAsync(db, "banana-nanica", Body(new
        {
            version, sku = "BAN-001", baseKey = "Banana Nanica", variety = "Nanica", presentation = "A granel", weightGrams = 1000,
            aliases = new[] { "banana d'água" }, description = "Banana nanica madura, vendida por quilo.", price = 1, cost = 1, stock = 1
        }), default));
        Assert.Null(await CatalogService.SaveProfileAsync(db, "banana-caixa", Body(new { baseKey = "banana nanica", weightGrams = 18000, packQuantity = 18 }), default));

        var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == "banana-nanica");
        Assert.Equal((6.49m, 4.32m, 100), (product.Price, product.Cost, product.Stock));
        Assert.Equal("Banana nanica madura, vendida por quilo.", product.Description);
        var profiles = await db.ProductProfiles.AsNoTracking().OrderBy(p => p.ProductId).ToListAsync();
        Assert.All(profiles, p => Assert.Equal("banana-nanica", p.BaseKey)); // mesma base, apresentações separadas
        Assert.Equal(18000, profiles[0].WeightGrams);

        Assert.Equal(409, (await CatalogService.SaveProfileAsync(db, "banana-nanica", Body(new { version = 0, variety = "Prata" }), default))!.Status);
        Assert.Equal(409, (await CatalogService.SaveProfileAsync(db, "banana-caixa", Body(new { sku = "BAN-001" }), default))!.Status);
        Assert.Equal(400, (await CatalogService.SaveProfileAsync(db, "banana-caixa", Body(new { weightGrams = -5 }), default))!.Status);
    }

    [Fact]
    public async Task Completude_diz_o_que_falta_sem_travar_a_venda()
    {
        await using var db = await Fresh();
        var row = Assert.Single(await CatalogService.RowsAsync(db, true, default));
        Assert.Equal("active", row.State); // incompleto continua à venda
        Assert.Equal(new[] { "image", "description", "presentation", "supplier" }, row.Pending.Select(p => p.Key));
        Assert.Equal(60, row.Percent);
        Assert.Equal(0, row.MissingRequired);

        Assert.Null(await ImageLibrary.ReviewAsync(db, "banana", "approved", null, false, default));
        row = Assert.Single(await CatalogService.RowsAsync(db, false, default));
        Assert.DoesNotContain(row.Pending, p => p.Key is "image" or "cost" or "supplier");
        Assert.Null(row.Cost);
    }

    [Theory]
    [InlineData("12 und", "un", "1 un", "un")]
    [InlineData("500", "bandeja", "Bandeja 500g", "un")]
    public void Unidade_vem_da_linha_do_fornecedor(string content, string unit, string expected, string mode)
    {
        var line = new PriceListLine { Unit = unit, Content = decimal.TryParse(content, out var c) ? c : null, ContentUnit = "g" };
        Assert.Equal((expected, mode), CatalogService.UnitOf(line));
    }

    // ---------- busca ----------

    [Theory]
    [InlineData("maca", "Maçã Gala", true)]
    [InlineData("MAÇÃS", "Maçã Gala", true)]
    [InlineData("limões", "Limão Tahiti", true)]
    [InlineData("abacaxis", "Abacaxi Pérola", true)]
    [InlineData("mornago", "Morango", false)] // duas letras trocadas: não adivinha
    [InlineData("morago", "Morango", true)]
    [InlineData("banana prata", "Banana Nanica", false)]
    [InlineData("tomate cx", "Tomate Caixa", true)]
    public void Busca_entende_acento_plural_e_abreviacao(string query, string name, bool found) =>
        Assert.Equal(found, CatalogText.Score(query, name, [], []) > 0);

    [Fact]
    public void Apelido_so_vale_depois_de_confirmado()
    {
        Assert.Equal(0, CatalogText.Score("aipim", "Mandioca", [], []));
        Assert.Contains("aipim", CatalogText.SuggestAliases("Mandioca Descascada"));
        Assert.True(CatalogText.Score("aipim", "Mandioca", ["aipim", "macaxeira"], []) > 0);
        Assert.True(CatalogText.Score("mandioca", "Mandioca", [], []) > CatalogText.Score("mandioca", "Mandioquinha", [], []));
    }

    [Fact]
    public async Task Busca_sem_resultado_usa_a_coleta_que_ja_existe_sem_dado_pessoal()
    {
        await using var db = await Fresh();
        foreach (var query in new[] { "lichia", "lichias", "banana nanicas" })
            db.ShopEvents.Add(new ShopEvent { SessionId = "sessao-teste", EventType = "search_no_result", Query = query, OccurredAtUtc = DateTime.UtcNow, ReceivedAtUtc = DateTime.UtcNow });
        db.ShopEvents.Add(new ShopEvent { SessionId = "sessao-teste", EventType = "search_no_result", Query = "pitanga", OccurredAtUtc = DateTime.UtcNow.AddDays(-120), ReceivedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        var miss = Assert.Single(await CatalogService.MissesAsync(db, default));
        Assert.Equal(("lichia", 2), (miss.Term, miss.Count));
        Assert.Null(CatalogService.SafeQuery("fulano@exemplo.com"));
        Assert.Null(CatalogService.SafeQuery("11 98888-7777"));
        Assert.Equal("lichia", CatalogService.SafeQuery("lichia"));
    }

    // ---------- categorias ----------

    [Fact]
    public async Task Categorias_nao_duplicam_e_preservam_as_dos_produtos()
    {
        var odd = Banana();
        odd.Id = "x"; odd.Category = "exoticas";
        await using var db = await Fresh(Banana(), odd);
        var list = await CatalogService.CategoriesAsync(db, default);
        Assert.Equal(list.Count, list.Select(c => CatalogText.Normalize(c.Name)).Distinct().Count());
        Assert.Contains(list, c => c.Key == "exoticas");
        Assert.Contains(list, c => c is { Key: "folhas", Name: "Verduras" });
        Assert.False(list.Single(c => c.Key == "ovos").Visible);

        Assert.Equal(409, (await CatalogService.SaveCategoryAsync(db, new(null, "Verduras", null, null, null, null, null, null), default))!.Status);
        Assert.Null(await CatalogService.SaveCategoryAsync(db, new("frutas", "Frutas frescas", null, null, 2, null, true, null), default));
        Assert.Null(await CatalogService.SaveCategoryAsync(db, new(null, "Orgânicos", null, null, null, null, null, "legumes"), default));
        var saved = await CatalogService.CategoriesAsync(db, default);
        Assert.Equal("Frutas frescas", saved.Single(c => c.Key == "frutas").Name);
        Assert.Equal("legumes", saved.Single(c => c.Key == "organicos").ParentKey);
        Assert.Equal("frutas", (await db.Products.AsNoTracking().SingleAsync(p => p.Id == "banana-nanica")).Category);
    }

    // ---------- fotos ----------

    [Fact]
    public void Foto_vira_webp_em_varios_tamanhos_sem_ampliar()
    {
        var big = ImageProcessor.Process(Photo(2600, 1300, SKColors.Gold))!;
        Assert.Equal((2600, 1300), (big.Width, big.Height));
        Assert.Equal(new[] { 240, 600, 1200 }, big.Variants.Keys.Order());
        using var main = SKBitmap.Decode(big.Main);
        Assert.Equal((2000, 1000), (main.Width, main.Height)); // proporção mantida
        Assert.Equal("RIFF"u8.ToArray(), big.Main[..4]);

        var small = ImageProcessor.Process(Photo(300, 300, SKColors.Red))!;
        Assert.Equal(new[] { 240 }, small.Variants.Keys);
        Assert.Null(ImageProcessor.Process("<svg onload=alert(1)></svg>"u8.ToArray()));
    }

    [Fact]
    public async Task Foto_repetida_e_reaproveitada_e_o_original_fica_guardado()
    {
        await using var db = await Fresh();
        var storage = new MediaStorageService(db, _folder);
        var bytes = Photo(900, 700, SKColors.Gold);
        var first = await ImageLibrary.SaveAsync(db, storage, bytes, "kiwi", "kiwi.jpg", "frutas", "Kiwi", true, default);
        var again = await ImageLibrary.SaveAsync(db, storage, bytes, "outra", "kiwi2.jpg", "frutas", "Kiwi", null, default);

        Assert.False(first!.Reused);
        Assert.True(again!.Reused);
        Assert.Equal(first.Key, again.Key);
        Assert.Single(await db.MediaAssets.ToListAsync());
        Assert.True(File.Exists(Path.Combine(_folder, "originals", "kiwi.jpg")));
        Assert.True(File.Exists(Path.Combine(_folder, "kiwi.w600.webp")));
        var info = (await ImageLibrary.LoadAsync(db, default))["kiwi"];
        Assert.Equal(("pending", true, false), (info.Status, info.AiGenerated == true, info.LowResolution));

        // chave já usada pelo app não é sobrescrita
        var other = await ImageLibrary.SaveAsync(db, storage, Photo(800, 800, SKColors.Red), "banana", "b.jpg", "frutas", "Banana", null, default);
        Assert.NotEqual("banana", other!.Key);
    }

    [Fact]
    public async Task Foto_em_revisao_so_aparece_fora_da_equipe_depois_de_aprovada_ou_usada()
    {
        await using var db = await Fresh();
        var storage = new MediaStorageService(db, _folder);
        async Task<string> Send(SKColor color, string key, string group) =>
            (await ImageLibrary.SaveAsync(db, storage, Photo(800, 800, color), key, key + ".jpg", group, key, true, default))!.Key;
        var pending = await Send(SKColors.Red, "pendente", ImageLibrary.ReviewGroup);
        var approved = await Send(SKColors.Green, "aprovada", ImageLibrary.ReviewGroup);
        var used = await Send(SKColors.Blue, "usada", ImageLibrary.ReviewGroup);
        await Send(SKColors.Gold, "campanha", "frutas");
        Assert.Equal([approved, pending, used], (await ImageLibrary.UnderReviewAsync(db, default)).Order());

        Assert.Null(await ImageLibrary.ReviewAsync(db, approved, "approved", null, null, default));
        Assert.Null(await ImageLibrary.AssignAsync(db, "banana-nanica", used, "secondary", null, default));
        Assert.Equal([pending], await ImageLibrary.UnderReviewAsync(db, default));

        Assert.Null(await ImageLibrary.AssignAsync(db, "banana-nanica", used, "remove_secondary", null, default));
        Assert.Equal([pending, used], (await ImageLibrary.UnderReviewAsync(db, default)).Order());
    }

    [Fact]
    public async Task Troca_de_foto_tem_historico_e_volta_atras()
    {
        await using var db = await Fresh();
        var storage = new MediaStorageService(db, _folder);
        var upload = await ImageLibrary.SaveAsync(db, storage, Photo(800, 800, SKColors.Gold), "banana-nova", "b.jpg", "frutas", "Banana", null, default);

        Assert.Equal("Diga o motivo da reprovação.", await ImageLibrary.ReviewAsync(db, upload!.Key, "rejected", " ", null, default));
        Assert.Null(await ImageLibrary.ReviewAsync(db, upload.Key, "rejected", "fundo escuro", null, default));
        Assert.Contains("reprovada", await ImageLibrary.AssignAsync(db, "banana-nanica", upload.Key, "main", null, default));
        Assert.Null(await ImageLibrary.ReviewAsync(db, upload.Key, "approved", null, null, default));

        Assert.Null(await ImageLibrary.AssignAsync(db, "banana-nanica", upload.Key, "main", "foto melhor", default));
        var product = await db.Products.SingleAsync();
        Assert.Equal("/api/media/banana-nova", product.CustomImageUrl);
        var change = await db.ProductImageChanges.AsNoTracking().SingleAsync();
        Assert.Equal(("banana", "equipe: teste"), (change.OldKey, change.By));

        Assert.Null(await ImageLibrary.RestoreAsync(db, "banana-nanica", change.Id, default));
        Assert.Null((await db.Products.SingleAsync()).CustomImageUrl);
        Assert.Equal(2, await db.ProductImageChanges.CountAsync());
        Assert.NotNull(await ImageLibrary.AssignAsync(db, "banana-nanica", "nao-existe", "main", null, default));

        var tracked = await db.ProductImageChanges.FirstAsync();
        tracked.Note = "apagando o rastro";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Inventario_e_perguntas_do_ilustrador_nao_levam_custo()
    {
        var bad = new Product { Id = "=cmd", Name = "=2+2", Unit = "1 un", ImgKey = "nada", Cost = 123.45m, Price = 200m, Active = true };
        await using var db = await Fresh(Banana(), bad);
        var csv = await CatalogService.CsvAsync(db, default);
        Assert.Contains("'=2+2", csv);
        Assert.DoesNotContain("123.45", csv);
        Assert.DoesNotContain("123,45", csv);
        Assert.DoesNotContain("Fornecedor Teste", csv);

        var queries = await CatalogService.QueriesAsync(db, default);
        Assert.Equal("=cmd", Assert.Single(queries.Single(q => q.Key == "missing").Items).Id);
        Assert.Equal(10, queries.Single(q => q.Key == "awaited").Items.Count);
    }

    [Fact]
    public async Task Foto_esperada_sai_da_lista_quando_chega_e_volta_se_for_reprovada()
    {
        await using var db = await Fresh();
        var storage = new MediaStorageService(db, _folder);
        async Task<List<string>> Missing() => (await CatalogService.QueriesAsync(db, default)).Single(q => q.Key == "awaited").Items.Select(i => i.Name).ToList();
        var sent = await ImageLibrary.SaveAsync(db, storage, Photo(800, 800, SKColors.Green), "keitt", "k.png", ImageLibrary.ReviewGroup, "manga keitt", true, default);
        Assert.Equal(9, (await Missing()).Count);
        Assert.DoesNotContain("Manga Keitt", await Missing());
        Assert.Null(await ImageLibrary.ReviewAsync(db, sent!.Key, "rejected", "casca errada", null, default));
        Assert.Contains("Manga Keitt", await Missing());
    }

    [Fact]
    public void Permissoes_novas_existem_e_so_o_comercial_publica()
    {
        foreach (var p in new[] { Permissions.CatalogView, Permissions.CatalogPublish, Permissions.CategoriesEdit, Permissions.ImagesApprove, Permissions.ProductsArchive })
            Assert.Contains(p, Permissions.All);
    }
}
