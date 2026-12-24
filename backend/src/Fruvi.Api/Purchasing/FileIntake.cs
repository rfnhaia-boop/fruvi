using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Fruvi.Algorithms.Purchasing;
using UglyToad.PdfPig;

namespace Fruvi.Api.Purchasing;

/// <summary>
/// Lê o que o fornecedor mandou. Nada é executado: planilha usa só o valor já gravado na célula,
/// macro é recusada, e tudo roda no próprio servidor (nada vai para serviço de fora).
/// </summary>
public static class FileIntake
{
    /// <summary>O arquivo viaja em texto e cresce um terço: 7 MB cabem nos 10 MB que o nginx do servidor aceita.</summary>
    public const int MaxBytes = 7 * 1024 * 1024;
    private const long MaxUnzipped = 30 * 1024 * 1024;
    private const int MaxPages = 10, MaxOcrPages = 5;

    public sealed record Intake(string Source, string ContentType, List<ReadLine> Lines, string ReadNote);

    public sealed class Rejected(string message) : Exception(message);

    public static async Task<Intake> ReadAsync(string fileName, byte[] bytes, IConfiguration config, CancellationToken ct)
    {
        if (bytes.Length == 0) throw new Rejected("Arquivo vazio.");
        if (bytes.Length > MaxBytes) throw new Rejected("Arquivo acima de 7 MB.");
        try
        {
            switch (Path.GetExtension(fileName).ToLowerInvariant())
            {
                case ".csv" or ".txt":
                    return new("csv", "text/plain", TableText.FromText(Decode(bytes)), "Texto lido direto do arquivo.");
                case ".xlsx" when Starts(bytes, "PK"u8):
                    return new("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Spreadsheet(bytes), "Planilha lida (valores gravados; fórmulas não são executadas).");
                case ".pdf" when Starts(bytes, "%PDF-"u8):
                    return await PdfAsync(bytes, config, ct);
                case ".png" when Starts(bytes, [0x89, 0x50, 0x4E, 0x47]):
                    return await ImageAsync(bytes, "image/png", config, ct);
                case ".jpg" or ".jpeg" when Starts(bytes, [0xFF, 0xD8, 0xFF]):
                    return await ImageAsync(bytes, "image/jpeg", config, ct);
                case ".webp" when Starts(bytes, "RIFF"u8) && bytes.Length > 12 && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8):
                    return await ImageAsync(bytes, "image/webp", config, ct);
                default:
                    throw new Rejected("Formato não aceito, ou o conteúdo não combina com a extensão. Use CSV, TXT, XLSX, PDF, PNG, JPG ou WebP.");
            }
        }
        catch (Exception ex) when (ex is not Rejected and not OperationCanceledException)
        {
            throw new Rejected("Não consegui abrir o arquivo. Ele pode estar corrompido ou protegido por senha.");
        }
    }

    private static bool Starts(byte[] bytes, ReadOnlySpan<byte> head) => bytes.AsSpan().StartsWith(head);

    private static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().Contains((byte)0)) throw new Rejected("Isso não é um arquivo de texto.");
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    private static List<ReadLine> Spreadsheet(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count > 300 || zip.Entries.Sum(e => e.Length) > MaxUnzipped) throw new Rejected("Planilha grande demais.");
        if (zip.Entries.Any(e => e.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))) throw new Rejected("Planilha com macro não é aceita. Salve como XLSX comum.");

        XDocument? Load(string name)
        {
            if (zip.GetEntry(name) is not { } entry) return null;
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxUnzipped });
            return XDocument.Load(reader);
        }

        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = Load("xl/sharedStrings.xml")?.Root?.Elements(x + "si").Select(si => string.Concat(si.Descendants(x + "t").Select(t => t.Value))).ToList() ?? [];
        var sheetName = zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.Ordinal))
            .OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault() ?? throw new Rejected("Planilha sem abas.");
        var rows = new List<string[]>();
        foreach (var row in Load(sheetName)!.Descendants(x + "row").Take(TableText.MaxLines + 1))
        {
            var cells = new List<string>();
            foreach (var c in row.Elements(x + "c"))
            {
                var letters = new string(((string?)c.Attribute("r") ?? "").TakeWhile(char.IsLetter).ToArray());
                var column = letters.Length == 0 ? cells.Count : letters.Aggregate(0, (n, ch) => n * 26 + ch - 'A' + 1) - 1;
                if (column is < 0 or > 40) continue;
                while (cells.Count <= column) cells.Add("");
                var raw = c.Element(x + "v")?.Value ?? "";
                cells[column] = (string?)c.Attribute("t") switch
                {
                    "s" => int.TryParse(raw, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
                    "inlineStr" => string.Concat(c.Descendants(x + "t").Select(t => t.Value)),
                    "str" or "b" or "e" => raw,
                    _ => double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var d) && Math.Abs(d) < 1e12
                        ? Math.Round((decimal)d, 4).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : raw
                };
            }
            rows.Add([.. cells]);
        }
        return TableText.FromRows(rows);
    }

    private static async Task<Intake> PdfAsync(byte[] bytes, IConfiguration config, CancellationToken ct)
    {
        var text = new StringBuilder();
        using (var pdf = PdfDocument.Open(bytes))
        {
            foreach (var page in pdf.GetPages().Take(MaxPages))
                foreach (var line in page.GetWords().GroupBy(w => Math.Round(w.BoundingBox.Bottom / 4)).OrderByDescending(g => g.Key))
                {
                    var words = line.OrderBy(w => w.BoundingBox.Left).ToList();
                    for (var i = 0; i < words.Count; i++)
                    {
                        // espaço largo entre palavras = outra coluna
                        if (i > 0) text.Append(words[i].BoundingBox.Left - words[i - 1].BoundingBox.Right > 12 ? ";" : " ");
                        text.Append(words[i].Text);
                    }
                    text.Append('\n');
                }
        }
        if (text.ToString().Trim().Length > 0)
            return new("pdf", "application/pdf", TableText.FromText(text.ToString()), "Texto lido direto do PDF. Confira as linhas com o original.");

        // PDF que é só foto: transforma em imagem e usa o OCR, quando o servidor tem
        var dir = Directory.CreateTempSubdirectory("fruvi-pdf");
        try
        {
            var input = Path.Combine(dir.FullName, "in.pdf");
            await File.WriteAllBytesAsync(input, bytes, ct);
            if (await RunAsync(config["Purchasing:PdfToImage"] ?? "pdftoppm", ["-r", "200", "-png", "-l", MaxOcrPages.ToString(), input, Path.Combine(dir.FullName, "page")], ct) is null)
                return new("pdf", "application/pdf", [], "PDF sem texto e sem leitor de imagem neste servidor: o arquivo foi guardado; digite os itens olhando para ele.");
            var lines = new List<ReadLine>();
            var page = 0;
            foreach (var image in dir.GetFiles("page*.png").OrderBy(f => f.Name).ToList())
                lines.AddRange(await PhotoTable.ReadAsync(await File.ReadAllBytesAsync(image.FullName, ct), ++page, Reader(config), ct) ?? []);
            return new("pdf", "application/pdf", lines, lines.Count > 0 ? "PDF escaneado, lido por OCR: confira CADA linha com o original." : "Não consegui ler o PDF: digite os itens olhando para ele.");
        }
        finally { dir.Delete(true); }
    }

    private static async Task<Intake> ImageAsync(byte[] bytes, string contentType, IConfiguration config, CancellationToken ct)
    {
        if (await PhotoTable.ReadAsync(bytes, 1, Reader(config), ct) is not { } lines)
            return new("image", contentType, [], "Este servidor não tem leitor de imagem (OCR): a foto foi guardada; digite os itens olhando para ela.");
        var unsure = lines.Count(l => l.Doubt.Length > 0);
        return new("image", contentType, lines, lines.Count == 0 ? "O leitor não achou preços na foto: digite os itens olhando para ela."
            : $"Foto lida no próprio servidor: {lines.Count} linhas" + (unsure == lines.Count ? ". Atenção: foto pequena ou borrada, confira todos os valores ou peça uma foto melhor." : unsure > 0 ? $", {unsure} com valor em dúvida, já separadas para você conferir." : ". Confira com o original."));
    }

    // duas leituras por vez: a foto não pode ocupar o servidor inteiro da loja
    private static readonly SemaphoreSlim Readers = new(2);

    private static PhotoTable.Ocr Reader(IConfiguration config) => async (png, options, ct) =>
    {
        var file = Path.Combine(Path.GetTempPath(), $"fruvi-ocr-{Guid.NewGuid():N}.png");
        await Readers.WaitAsync(ct);
        try
        {
            await File.WriteAllBytesAsync(file, png, ct);
            return await RunAsync(config["Purchasing:Tesseract"] ?? "tesseract", [file, "stdout", .. options], ct);
        }
        finally
        {
            Readers.Release();
            File.Delete(file);
        }
    };

    /// <summary>A imagem de uma página do arquivo guardado (a própria foto, ou a página do PDF).</summary>
    public static async Task<byte[]?> PageAsync(string contentType, byte[] content, int page, IConfiguration config, CancellationToken ct)
    {
        if (contentType.StartsWith("image/", StringComparison.Ordinal)) return content;
        if (contentType != "application/pdf" || page is < 1 or > MaxOcrPages) return null;
        var dir = Directory.CreateTempSubdirectory("fruvi-pdf");
        try
        {
            var input = Path.Combine(dir.FullName, "in.pdf");
            await File.WriteAllBytesAsync(input, content, ct);
            await RunAsync(config["Purchasing:PdfToImage"] ?? "pdftoppm", ["-r", "200", "-png", "-f", $"{page}", "-l", $"{page}", input, Path.Combine(dir.FullName, "page")], ct);
            return dir.GetFiles("page*.png").FirstOrDefault() is { } image ? await File.ReadAllBytesAsync(image.FullName, ct) : null;
        }
        finally { dir.Delete(true); }
    }

    /// <summary>Saída do programa, ou nulo se ele não existe, falhou ou passou de 60 s.</summary>
    private static async Task<string?> RunAsync(string program, string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        try
        {
            using var process = Process.Start(start);
            if (process is null) return null;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(limit.Token);
                var errors = process.StandardError.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                await errors;
                return process.ExitCode == 0 ? await output : null;
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // programa não instalado
    }
}
