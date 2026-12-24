using System.Text;
using System.Text.Json;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Money;
using Fruvi.Api.Orders;
using Fruvi.Api.Payments;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SkiaSharp;

namespace Fruvi.Tests;

/// <summary>Fase 04G: tabela do fornecedor (motivos, nomes aprendidos e leitura da foto). Com FRUVI_TEST_POSTGRES definido, roda no PostgreSQL.</summary>
public sealed class Phase04GSupplierTests : IDisposable
{
    private static readonly string? Postgres = Environment.GetEnvironmentVariable("FRUVI_TEST_POSTGRES");
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"fruvi-f04gs-{Guid.NewGuid():N}.db");
    private readonly string _database = $"f04gs_{Guid.NewGuid():N}";

    private FruviDbContext New()
    {
        if (Postgres is null)
            return new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={_file}").Options);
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

    private async Task<FruviDbContext> Fresh(params Product[] products)
    {
        await using (var setup = New())
        {
            await TestDb.PrepareAsync(setup);
            setup.Products.AddRange(products.Length > 0 ? products : [Banana()]);
            setup.Suppliers.Add(new Supplier { Name = "Fornecedor Teste", BoxLocation = "Box 000", DefaultDiscountPct = 10 });
            await setup.SaveChangesAsync();
        }
        return Actor();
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
    private static Product Banana() => new() { Id = "banana-nanica", Name = "Banana Nanica", Unit = "1 kg", SaleMode = "kg", Cost = 4m, Price = 10m, ImgKey = "banana", Stock = 100 };
    private static Product P(string id, string name, string unit = "1 kg", string mode = "kg") => new() { Id = id, Name = name, Unit = unit, SaleMode = mode, Cost = 4m, Price = 10m, ImgKey = "x", Stock = 100 };

    private static async Task<(PriceList List, List<PriceListService.Row> Rows)> Import(FruviDbContext db, string text, int? confidence = null)
    {
        var supplier = await db.Suppliers.AsNoTracking().FirstAsync();
        var lines = TableText.FromText(text).Select(l => l with { Confidence = confidence }).ToList();
        var list = await PriceListService.CreateAsync(db, new(supplier.Id, DateOnly.FromDateTime(DateTime.UtcNow), null, "partial", ""), "text", "",
            Encoding.UTF8.GetBytes(text + Guid.NewGuid()), "text/plain", lines, "", default);
        return (list, await PriceListService.EvaluateAsync(db, list, default));
    }
    private static PriceListService.LineChange Change(PriceList list, string? product = null, decimal? price = null, decimal? content = null, decimal? boxContent = null,
        string? name = null, decimal? factor = null, bool skipBox = false) => new(list.Version, product, price, null, content, null, null, boxContent, null, null, Name: name, Factor: factor, SkipBox: skipBox);
    private static async Task<List<PriceListService.Row>> Fix(FruviDbContext db, PriceList list, int line, PriceListService.LineChange change)
    {
        await PriceListService.ChangeLineAsync(db, list.Id, line, change, default);
        await db.Entry(list).ReloadAsync();
        return await PriceListService.EvaluateAsync(db, list, default);
    }

    [Fact]
    public async Task Cada_pendencia_tem_um_motivo_e_a_conta_fecha()
    {
        await using var db = await Fresh(Banana(), P("cebola-cx3", "Cebola Nacional CX 3"), P("cenoura", "Cenoura Extra"), P("couve", "Couve-manteiga", "Maço", "un"), P("limao", "Limão Tahiti"), P("tomate", "Tomate Molho"), P("ovo", "Alho Poró", "Maço", "un"));
        var (_, rows) = await Import(db, "Banana nanica;kg;4,80\nCebola nacional cx 4;kg;9,00\nCenoura boa;kg;7,00\nCouve mantega;und;5,00\nLimao siciliano;kg;6,00\nPitaya;kg;20,00\nTomate molho;kg;16,00;310,00\nAlho poro;kg;35,00\nGengibre;kg;");
        string Why(string name) => rows.Single(r => r.Line.Name.StartsWith(name)).Reason;
        Assert.Equal("", Why("Banana"));
        Assert.Equal("size", Why("Cebola"));
        Assert.Equal("variety", Why("Cenoura"));
        Assert.Equal("unlinked", Why("Couve"));
        Assert.Equal("variety", Why("Limao"));
        Assert.Equal("new", Why("Pitaya"));
        Assert.Equal("package", Why("Tomate"));
        Assert.Equal("unit", Why("Alho"));
        Assert.Equal("no_price", Why("Gengibre"));
        Assert.Equal(rows.Count(r => r.Reason != ""), JsonSerializer.SerializeToElement(PendingReason.Count(rows)).EnumerateArray().Sum(x => x.GetProperty("count").GetInt32()));
    }

    [Fact]
    public async Task Nome_confirmado_vale_na_proxima_tabela_com_todos_os_dados_guardados()
    {
        await using var db = await Fresh(Banana(), P("couve", "Couve-manteiga", "Maço", "un"));
        var (list, rows) = await Import(db, "COUVE MANTEGA G;und;5,00");
        Assert.Null(rows[0].Product);
        await Fix(db, list, rows[0].Line.Id, Change(list, "couve", factor: 1m));
        var item = await db.SupplierItems.AsNoTracking().SingleAsync();
        Assert.Equal(("COUVE MANTEGA G", "couve", "un", "g", 1m, 1, "equipe: teste"), (item.OriginalName, item.ProductId, item.Unit, item.Size, item.Factor, item.Version, item.ConfirmedBy));
        foreach (var other in new[] { "Couve mantega G;und;6,00", "COUVE MANTEGA G UND;und;6,10", "couve - mantega g;un;6,20" })
            Assert.Equal(("couve", "confirmed"), ((await Import(db, other)).Rows[0] is var r ? r.Line.ProductId : "", r.Line.Match));
        Assert.Equal(1, (await db.SupplierItems.AsNoTracking().SingleAsync()).Version);
    }

    [Fact]
    public async Task Mudou_unidade_ou_embalagem_pede_nova_confirmacao()
    {
        await using var db = await Fresh(P("kiwi", "Kiwi Bandeja 500 g", "500 g", "un"), P("acelga", "Acelga", "Unidade", "un"));
        var (list, rows) = await Import(db, "KIWI VERDE BDJ;500 GR;15,00\nACELGA FRESCA;und;7,00");
        await Fix(db, list, rows[0].Line.Id, Change(list, "kiwi"));
        await Fix(db, list, rows[1].Line.Id, Change(list, "acelga"));
        var again = (await Import(db, "KIWI VERDE BDJ;300 GR;11,00\nACELGA FRESCA;kg;7,00")).Rows;
        Assert.All(again, r => Assert.Equal(("changed", "", false), (r.Line.Match, r.Line.ProductId, r.Approvable)));
        Assert.Equal(new[] { "package", "unit" }, again.Select(r => r.Reason));
        Assert.All((await Import(db, "KIWI VERDE BDJ;500 GR;15,50\nACELGA FRESCA;und;7,10")).Rows, r => Assert.Equal("confirmed", r.Line.Match));
    }

    [Fact]
    public async Task Nome_desligado_volta_a_perguntar_e_religado_volta_a_valer()
    {
        await using var db = await Fresh(Banana(), P("couve", "Couve-manteiga", "Maço", "un"));
        var (list, rows) = await Import(db, "COUVE MANTEGA;und;5,00");
        await Fix(db, list, rows[0].Line.Id, Change(list, "couve"));
        var item = await db.SupplierItems.SingleAsync();
        item.Disabled = true;
        await db.SaveChangesAsync();
        Assert.Equal("", (await Import(db, "COUVE MANTEGA;und;5,10")).Rows[0].Line.ProductId);
        Assert.Contains(await db.AuditEntries.AsNoTracking().ToListAsync(), a => a.Entity == nameof(SupplierItem) && (a.After ?? "").Contains("Disabled", StringComparison.OrdinalIgnoreCase));
        item.Disabled = false;
        await db.SaveChangesAsync();
        Assert.Equal("couve", (await Import(db, "COUVE MANTEGA;und;5,20")).Rows[0].Line.ProductId);
    }

    [Fact]
    public async Task Codigo_reaproveitado_com_outro_nome_nao_liga_sozinho()
    {
        await using var db = await Fresh(Banana(), P("couve", "Couve-manteiga", "Maço", "un"));
        var (list, rows) = await Import(db, "codigo;produto;unidade;preco\n77;COUVE MANTEGA;und;5,00");
        await Fix(db, list, rows[0].Line.Id, Change(list, "couve"));
        Assert.Equal("couve", (await Import(db, "codigo;produto;unidade;preco\n77;COUVE MANTEGA;und;5,00")).Rows[0].Line.ProductId);
        var other = (await Import(db, "codigo;produto;unidade;preco\n77;MELANCIA BABY;und;9,00")).Rows[0].Line;
        Assert.Equal(("", "changed"), (other.ProductId, other.Match));
    }

    [Theory]
    [InlineData("UMAO M", true)]        // LI lido como U
    [InlineData("LARANJA PERA RIO S KG", false)] // peso ilegível nunca é adivinhado aqui
    [InlineData("COUVE MANTEIQA", true)]
    [InlineData("MACA FUJA", false)]    // pode ser FUJI ou FUBA: ambíguo não liga
    [InlineData("CEBOLA CX 5", false)]  // número diferente é outro calibre
    [InlineData("LIMAO G", false)]
    public async Task Letra_trocada_na_foto_so_liga_quando_sobra_um_nome(string read, bool links)
    {
        await using var db = await Fresh(P("a", "Produto A"), P("b", "Produto B"), P("c", "Produto C"), P("d", "Produto D"), P("e", "Produto E"), P("f", "Produto F"));
        var (list, rows) = await Import(db, "LIMAO M;kg;5,00\nLARANJA PERA RIO 5 KG;kg;14,00\nCOUVE MANTEIGA;kg;5,00\nMACA FUJI;kg;5,00\nMACA FUBA;kg;5,00\nCEBOLA CX 3;kg;5,00");
        for (var i = 0; i < rows.Count; i++) await Fix(db, list, rows[i].Line.Id, Change(list, "abcdef"[i].ToString()));
        Assert.Equal(links, (await Import(db, read + ";kg;5,00", 85)).Rows[0].Line.Match == "similar");
        // em texto digitado não existe letra mal lida: nada de aproximação
        Assert.NotEqual("similar", (await Import(db, read + ";kg;5,00")).Rows[0].Line.Match);
    }

    [Fact]
    public async Task Leitura_borrada_so_vira_nome_aprendido_se_a_pessoa_escrever_o_certo()
    {
        await using var db = await Fresh(Banana(), P("jilo", "Jiló"));
        var (list, rows) = await Import(db, "HLO;kg;15,00", 30);
        await Fix(db, list, rows[0].Line.Id, Change(list, "jilo"));
        Assert.Empty(await db.SupplierItems.AsNoTracking().ToListAsync());
        await Fix(db, list, rows[0].Line.Id, Change(list, "jilo", name: "JILO GRAUDO"));
        Assert.Equal("JILO GRAUDO", (await db.SupplierItems.AsNoTracking().SingleAsync()).OriginalName);
    }

    [Fact]
    public async Task Tamanho_da_caixa_e_fator_ficam_lembrados_ate_a_caixa_mudar()
    {
        await using var db = await Fresh(Banana(), P("cheiro", "Cheiro-verde", "Maço", "un"), P("tomate", "Tomate Molho"));
        var (list, rows) = await Import(db, "Banana nanica;kg;5,00;90,00\nCheiro verde industrial;maço;56,00\nTomate molho;kg;16,00;310,00");
        await Fix(db, list, rows[0].Line.Id, Change(list, boxContent: 20m));
        var industrial = (await Fix(db, list, rows[1].Line.Id, Change(list, "cheiro", factor: 8m))).Single(r => r.Line.ProductId == "cheiro");
        Assert.Equal((7m, 6.3m), (industrial.ListPrice, industrial.NetCost));
        await PriceListService.SkipBoxAsync(db, list.Id, list.Version, default);

        var next = (await Import(db, "Banana nanica;kg;5,20;92,00\nCheiro verde industrial;maço;64,00\nTomate molho;kg;17,00;320,00")).Rows;
        Assert.All(next, r => Assert.True(r.Approvable, r.Line.Name + " " + r.Reason));
        Assert.Equal((20m, 8m, null), (next[0].BoxContent, next[1].ListPrice, next[2].BoxContent));
        // caixa pela metade do preço com o quilo igual: a caixa mudou de tamanho, pergunta de novo
        Assert.Equal("package", (await Import(db, "Banana nanica;kg;5,20;45,00")).Rows[0].Reason);
    }

    [Fact]
    public async Task Valor_em_duvida_nao_e_aprovado_ate_alguem_confirmar()
    {
        await using var db = await Fresh();
        var supplier = await db.Suppliers.AsNoTracking().FirstAsync();
        var read = new ReadLine("Banana nanica ; KG ; 5,00", "Banana nanica", "kg", 5m, BoxPrice: 90m, BoxContent: 20m, Doubt: "price:5,00|53,00;boxPrice:90,00|30,00", Confidence: 90);
        var list = await PriceListService.CreateAsync(db, new(supplier.Id, DateOnly.FromDateTime(DateTime.UtcNow), null, "partial", ""), "image", "", [1], "image/png", [read], "", default);
        var row = (await PriceListService.EvaluateAsync(db, list, default))[0];
        Assert.Equal(("misread", false, false), (row.Reason, row.Approvable, row.AutoSelect));
        await Assert.ThrowsAnyAsync<Exception>(() => PriceListService.ApproveAsync(db, list.Id, list.Version, [row.Line.Id], "x", default));
        await db.Entry(list).ReloadAsync();
        row = (await Fix(db, list, row.Line.Id, Change(list, price: 5m)))[0];
        Assert.Equal("misread", row.Reason); // a caixa continua em dúvida
        row = (await Fix(db, list, row.Line.Id, new(list.Version, null, null, null, null, null, 90m, null, null, null)))[0];
        Assert.True(row.Approvable);
    }

    // ---------- foto ----------

    private static readonly int[] Edges = [0, 860, 1220, 1520, 2000];
    /// <summary>Tabela desenhada: grade preta e, no lugar de cada texto, alguns blocos escuros.</summary>
    private static byte[] Sheet(int rows, bool[,] filled, float turn = 0, bool shadow = false)
    {
        using var photo = new SKBitmap(2000, rows * 60, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(photo))
        {
            canvas.Clear(SKColors.White);
            canvas.RotateDegrees(turn, 1000, rows * 30);
            using var black = new SKPaint { Color = SKColors.Black, StrokeWidth = 4 };
            for (var r = 0; r <= rows; r++) canvas.DrawLine(0, r * 60, 2000, r * 60, black);
            foreach (var x in Edges[1..^1]) canvas.DrawLine(x, 0, x, rows * 60, black);
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < 4; c++)
                    if (filled[r, c]) for (var i = 0; i < c + 2; i++) canvas.DrawRect(Edges[c] + 30 + i * 30, r * 60 + 18, 12, 26, black);
            if (shadow)
            {
                using var gray = new SKPaint { Shader = SKShader.CreateLinearGradient(new(0, 0), new(2000, 0), [new(0, 0, 0, 0), new(0, 0, 0, 120)], SKShaderTileMode.Clamp) };
                canvas.DrawRect(0, 0, 2000, rows * 60, gray);
            }
        }
        using var png = photo.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Leitor de mentira: devolve o texto combinado para cada célula, conforme a coluna e o jeito de ler.</summary>
    private static PhotoTable.Ocr Reader(string[][] table, Func<int, int, bool, int, string?> misread) => (png, options, _) =>
    {
        using var strip = SKBitmap.Decode(png);
        var digits = options.Any(o => o.Contains("whitelist"));
        // cada coluna tem um número de blocos: 2, 3, 4 ou 5; contar os blocos diz qual é
        var seen = new int[8];
        for (var y = 0; y < strip.Height; y++)
        {
            var (now, dark) = (0, false);
            for (var x = 0; x < strip.Width; x++)
            {
                var ink = x > strip.Width * 0.06 && x < strip.Width * 0.94 && strip.GetPixel(x, y).Red < 110;
                if (ink && !dark) now++;
                dark = ink;
            }
            if (now is >= 2 and <= 5) seen[now]++;
        }
        var bars = Array.IndexOf(seen, seen.Max()); // o mais comum; restinho de risco nas bordas não conta
        var column = Math.Clamp(bars - 2, 0, 3);
        var best = (Column: column, Zoom: new[] { 0.5, 0.6, 0.7, 0.75, 1, 1.4 }.MinBy(z => Math.Abs(strip.Width / z - (Edges[column + 1] - Edges[column] + 80))));
        var count = (int)Math.Round((strip.Height / best.Zoom - 34) / 92);
        var text = new StringBuilder("cabecalho\n");
        for (var r = 0; r < count; r++)
        {
            var cell = misread(r, best.Column, digits, count) ?? (count == table.Length ? table[r][best.Column] : "");
            if (cell.Length > 0) text.Append(FormattableString.Invariant($"5\t1\t1\t1\t{r}\t1\t{50 * best.Zoom:0}\t{(34 + r * 92 + 20) * best.Zoom:0}\t80\t{20 * best.Zoom:0}\t92\t{cell}\n"));
        }
        return Task.FromResult<string?>(text.ToString());
    };

    private static readonly string[][] Table =
    [
        ["PRODUTO", "QUANTIDADE", "VALOR", "CAIXA"], ["LARANJA S KG", "UND", "R$4,50", "R$90,00"], ["JILO", "KG", "R$15,00", ""], ["OVOS", "300VOS", "R$18,00", ""], ["LIMAO", "UNO", "R$5,00", "R$70,00"], ["ACELGA", "UND", "R$7,00", ""]
    ];
    private static bool[,] Ink()
    {
        var ink = new bool[Table.Length, 4];
        for (var r = 0; r < Table.Length; r++) for (var c = 0; c < 4; c++) ink[r, c] = Table[r][c].Length > 0;
        return ink;
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(1.5f, false)]
    [InlineData(-2f, true)]
    public async Task Foto_torta_ou_com_sombra_tem_cada_preco_na_sua_linha(float turn, bool shadow)
    {
        var lines = await PhotoTable.ReadAsync(Sheet(Table.Length, Ink(), turn, shadow), 1, Reader(Table, (_, _, _, _) => null), default);
        Assert.Equal(new (string, string, decimal?, decimal?)[] { ("LARANJA 5 KG", "un", 4.5m, 90m), ("JILO", "kg", 15m, null), ("OVOS", "conjunto", 18m, null), ("LIMAO", "un", 5m, 70m), ("ACELGA", "un", 7m, null) },
            lines!.Select(l => (l.Name, l.Unit, l.Price, l.BoxPrice)));
        Assert.All(lines!, l => Assert.Equal("", l.Doubt));
        Assert.Equal(30m, lines![2].Content);
        Assert.Equal(turn == 0 ? 0 : -turn, PhotoTable.Prepare(Sheet(Table.Length, Ink(), turn, shadow))!.Angle, 0.3);
    }

    [Fact]
    public async Task Leituras_que_nao_batem_ficam_em_duvida_e_linha_ilegivel_nao_some()
    {
        var lines = await PhotoTable.ReadAsync(Sheet(Table.Length, Ink()), 1, Reader(Table, (r, c, digits, count) => count != Table.Length ? (c == 2 ? digits ? "R$3,00" : "R$53,00" : null) : (r, c) switch
        {
            (4, 2) => digits ? "R$3,00" : "R$5,00", // uma leitura diz 5, outra diz 3
            (4, 3) => "570,00",                       // o cifrão virou número
            (2, 0) => "",                             // nome não lido
            (5, 2) => "",                             // preço que não saiu
            _ => null
        }), default);
        Assert.Equal(5, lines!.Count);
        Assert.Equal("Nome não lido", lines[1].Name);
        Assert.StartsWith("price:", lines[3].Doubt);
        Assert.Contains("boxPrice:", lines[3].Doubt);
        Assert.NotEqual(570m, lines[3].BoxPrice);
        Assert.StartsWith("price:", lines[4].Doubt);
        Assert.Equal("", lines[0].Doubt);
    }

    [Fact]
    public async Task Recorte_mostra_so_a_linha_e_nao_mexe_na_foto()
    {
        var photo = Sheet(Table.Length, Ink());
        var lines = await PhotoTable.ReadAsync(photo, 1, Reader(Table, (_, _, _, _) => null), default);
        using var cut = SKBitmap.Decode(PhotoTable.Crop(photo, lines![0].Box));
        Assert.InRange(cut.Height / (double)cut.Width, 0.03, 0.06);
        Assert.Null(PhotoTable.Crop(photo, "lixo"));
        Assert.Null(PhotoTable.Crop([1, 2, 3], lines[0].Box));
        Assert.Null(PhotoTable.Prepare([1, 2, 3]));
    }
}
