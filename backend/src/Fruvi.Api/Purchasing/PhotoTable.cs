using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Api.Catalog;
using SkiaSharp;

namespace Fruvi.Api.Purchasing;

/// <summary>
/// Lê a foto de uma tabela célula por célula: endireita, tira a sombra, acha as linhas e colunas da grade e lê cada coluna separada.
/// Assim um preço nunca escorrega para a linha de cima. Preço é lido duas vezes, de jeitos diferentes; se não combina, fica marcado para a pessoa conferir.
/// Nada é completado por palpite nem com a tabela anterior.
/// </summary>
public static partial class PhotoTable
{
    private const int Width = 2000, MaxWidth = 2600, Dark = 170;
    private const long MaxPixels = 40_000_000;

    /// <summary>Roda o leitor em uma imagem PNG com as opções dadas e devolve a saída TSV (ou nulo se não há leitor).</summary>
    public delegate Task<string?> Ocr(byte[] png, string[] options, CancellationToken ct);

    /// <summary>Imagem em tons de cinza, já de pé, reta e com fundo branco.</summary>
    public sealed record Sheet(byte[] Pixels, int W, int H, double Angle, double Bend = 0)
    {
        /// <summary>Inclinação naquela altura da foto: tirada de lado, o alto e o pé inclinam diferente.</summary>
        public double At(double y) => Angle + Bend * (y / H - 0.5);
    }
    private sealed record Word(double X, double Y, double W, double H, double Conf, string Text, string Line);
    private sealed record Band(int From, int To) { public int Size => To - From; }

    // ---------- preparo ----------

    /// <summary>Foto aberta, de pé e girada pelo ângulo pedido (o mesmo da leitura), para mostrar o trecho original.</summary>
    public static SKBitmap? Open(byte[] bytes, double angle = 0)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height is <= 0 or > MaxPixels) return null;
        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null) return null;
        var upright = ImageProcessor.Upright(decoded, codec.EncodedOrigin);
        if (angle == 0) return ReferenceEquals(upright, decoded) ? decoded.Copy() : upright;
        var turned = Turn(upright, angle);
        if (!ReferenceEquals(upright, decoded)) upright.Dispose();
        return turned;
    }

    private static SKBitmap Turn(SKBitmap source, double angle)
    {
        var turned = new SKBitmap(new SKImageInfo(source.Width, source.Height, source.ColorType == SKColorType.Gray8 ? SKColorType.Gray8 : SKColorType.Rgba8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(turned);
        using var picture = SKImage.FromBitmap(source);
        canvas.Clear(SKColors.White);
        canvas.RotateDegrees((float)angle, source.Width / 2f, source.Height / 2f);
        canvas.DrawImage(picture, 0, 0, new SKSamplingOptions(SKCubicResampler.CatmullRom));
        return turned;
    }

    public static Sheet? Prepare(byte[] bytes)
    {
        using var source = Open(bytes);
        if (source is null) return null;
        var scale = source.Width < Width ? Width / (double)source.Width : source.Width > MaxWidth ? MaxWidth / (double)source.Width : 1.0;
        if ((double)source.Width * source.Height * scale * scale > MaxPixels) scale = Math.Sqrt(MaxPixels / ((double)source.Width * source.Height));
        var info = new SKImageInfo((int)Math.Round(source.Width * scale), (int)Math.Round(source.Height * scale), SKColorType.Gray8, SKAlphaType.Opaque);
        using var gray = new SKBitmap(info);
        using (var canvas = new SKCanvas(gray))
        using (var picture = SKImage.FromBitmap(source))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(picture, new SKRect(0, 0, info.Width, info.Height), scale < 1 ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKCubicResampler.CatmullRom));
        }
        var flat = Flatten(Bytes(gray), info.Width, info.Height);
        int w = info.Width, h = info.Height;
        var (angle, bend) = Slopes(flat, w, h, 0);
        if (angle != 0 || bend != 0) flat = Straighten(flat, w, h, angle, bend);
        // depois das linhas, as colunas: a mesma conta com a imagem deitada
        var side = Transpose(flat, w, h);
        var (lean, fan) = Slopes(side, h, w, -angle);
        if (lean != 0 || fan != 0) flat = Transpose(Straighten(side, h, w, lean, fan), h, w);
        return new(flat, w, h, angle, bend);
    }

    private static byte[] Transpose(byte[] p, int w, int h)
    {
        var t = new byte[p.Length];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) t[x * h + y] = p[y * w + x];
        return t;
    }

    /// <summary>Endireita desviando cada ponto para cima ou para baixo, com a inclinação daquela altura.</summary>
    private static byte[] Straighten(byte[] p, int w, int h, double angle, double bend)
    {
        var o = new byte[p.Length];
        for (var y = 0; y < h; y++)
        {
            var tan = Math.Tan((angle + bend * ((double)y / h - 0.5)) * Math.PI / 180);
            for (var x = 0; x < w; x++)
            {
                var from = y - (x - w / 2) * tan;
                var y0 = (int)Math.Floor(from);
                var part = from - y0;
                o[y * w + x] = y0 < 0 || y0 >= h - 1 ? (byte)255 : (byte)(p[y0 * w + x] * (1 - part) + p[(y0 + 1) * w + x] * part);
            }
        }
        return o;
    }

    /// <summary>Inclinação no meio da foto e quanto ela muda do alto até o pé.</summary>
    private static (double Angle, double Bend) Slopes(byte[] p, int w, int h, double around)
    {
        var whole = Skew(p, w, h, 0, h, around);
        var parts = new List<(double At, double Angle)>();
        for (var i = 0; i < 5; i++) if (Skew(p, w, h, h * i / 6, h * (i + 2) / 6, whole ?? around) is { } a) parts.Add(((i + 1) / 6.0 - 0.5, a));
        if (parts.Count < 4) return (whole ?? 0, 0);
        // a reta que melhor passa pelas cinco medidas; se elas não formam reta, vale só a inclinação geral
        double mx = parts.Average(a => a.At), my = parts.Average(a => a.Angle);
        var bend = parts.Sum(a => (a.At - mx) * (a.Angle - my)) / parts.Sum(a => (a.At - mx) * (a.At - mx));
        var middle = my - bend * mx;
        var fits = parts.All(a => Math.Abs(middle + bend * a.At - a.Angle) < 0.35);
        return fits && Math.Abs(bend) >= 0.3 ? (Math.Round(middle, 2), Math.Round(bend, 2)) : (whole ?? 0, 0);
    }

    private static byte[] Bytes(SKBitmap b)
    {
        var all = b.GetPixelSpan();
        if (b.RowBytes == b.Width) return all.ToArray();
        var packed = new byte[b.Width * b.Height];
        for (var y = 0; y < b.Height; y++) all.Slice(y * b.RowBytes, b.Width).CopyTo(packed.AsSpan(y * b.Width));
        return packed;
    }

    private static SKBitmap FromBytes(byte[] pixels, int w, int h)
    {
        var b = new SKBitmap(new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque));
        for (var y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(pixels, y * w, b.GetPixels() + y * b.RowBytes, w);
        return b;
    }

    private static byte[] Png(byte[] pixels, int w, int h)
    {
        using var image = SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque), pixels, w);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Tira sombra e fundo colorido: cada ponto é comparado com o claro que há em volta dele; depois estica o contraste.</summary>
    private static byte[] Flatten(byte[] p, int w, int h)
    {
        const int cell = 16;
        int cw = (w + cell - 1) / cell, ch = (h + cell - 1) / cell;
        var light = new float[cw * ch];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                byte max = 0;
                for (var y = cy * cell; y < Math.Min(h, (cy + 1) * cell); y += 2)
                    for (var x = cx * cell; x < Math.Min(w, (cx + 1) * cell); x += 2) max = Math.Max(max, p[y * w + x]);
                light[cy * cw + cx] = max;
            }
        // o claro da vizinhança passa por cima do texto; a média tira o degrau
        float[] Pass(float[] v, bool brightest)
        {
            var o = new float[v.Length];
            for (var y = 0; y < ch; y++)
                for (var x = 0; x < cw; x++)
                {
                    float best = 0, sum = 0; var n = 0;
                    for (var j = Math.Max(0, y - 1); j <= Math.Min(ch - 1, y + 1); j++)
                        for (var i = Math.Max(0, x - 1); i <= Math.Min(cw - 1, x + 1); i++) { best = Math.Max(best, v[j * cw + i]); sum += v[j * cw + i]; n++; }
                    o[y * cw + x] = brightest ? best : sum / n;
                }
            return o;
        }
        light = Pass(Pass(light, true), false);
        var result = new byte[p.Length];
        var histogram = new int[256];
        for (var y = 0; y < h; y++)
        {
            var fy = Math.Clamp((y - cell / 2f) / cell, 0, ch - 1);
            int y0 = (int)fy, y1 = Math.Min(ch - 1, y0 + 1); var ty = fy - y0;
            for (var x = 0; x < w; x++)
            {
                var fx = Math.Clamp((x - cell / 2f) / cell, 0, cw - 1);
                int x0 = (int)fx, x1 = Math.Min(cw - 1, x0 + 1); var tx = fx - x0;
                var white = (light[y0 * cw + x0] * (1 - tx) + light[y0 * cw + x1] * tx) * (1 - ty) + (light[y1 * cw + x0] * (1 - tx) + light[y1 * cw + x1] * tx) * ty;
                var v = (byte)Math.Min(255, p[y * w + x] * 255f / Math.Max(40f, white));
                result[y * w + x] = v;
                histogram[v]++;
            }
        }
        // o mais escuro (1%) vira preto: foto lavada fica legível
        long goal = p.LongLength / 100, seen = 0; var black = 0;
        while (black < 160 && (seen += histogram[black]) < goal) black++;
        if (black > 10) for (var i = 0; i < result.Length; i++) result[i] = (byte)Math.Clamp((result[i] - black) * 255 / (255 - black), 0, 255);
        return result;
    }

    /// <summary>Inclinação de até 8 graus: no ângulo certo as linhas de texto e da grade ficam em fileiras nítidas.</summary>
    private static double? Skew(byte[] p, int w, int h, int top0, int end, double around)
    {
        var step = Math.Max(2, w / 700);
        var points = new List<(int X, int Y)>();
        for (var y = top0; y < end; y += step) for (var x = 0; x < w; x += step) if (p[y * w + x] < Dark) points.Add((x - w / 2, y));
        if (points.Count < 200) return null;
        double Score(double degrees)
        {
            var tan = Math.Tan(degrees * Math.PI / 180);
            var rows = new int[h / step + w / step + 4];
            var shift = w / step / 2;
            foreach (var (x, y) in points)
            {
                var row = (int)Math.Round((y + x * tan) / step) + shift;
                if (row >= 0 && row < rows.Length) rows[row]++;
            }
            double sum = 0;
            for (var i = 1; i < rows.Length; i++) sum += Math.Pow(rows[i] - rows[i - 1], 2);
            return sum;
        }
        var best = 0.0; var top = Score(0) * 1.02; // só gira se melhora de verdade
        for (var a = around - 8.0; a <= around + 8.0; a += 0.5) if (Score(a) is var s && s > top) (best, top) = (a, s);
        var center = best;
        for (var a = center - 0.45; a <= center + 0.45; a += 0.05) if (Score(a) is var s && s > top) (best, top) = (a, s);
        return Math.Abs(best) < 0.1 ? 0 : Math.Round(best, 2);
    }

    // ---------- grade ----------

    /// <summary>Acha as linhas da grade e apaga da imagem. Letra nunca forma risco tão comprido.</summary>
    private static (List<int> Rows, List<int> Columns, byte[] Clean) Grid(Sheet s)
    {
        int w = s.W, h = s.H;
        var p = s.Pixels;
        List<(int A, int From, int To)> flat = [], tall = [];
        int[] across = new int[h], down = new int[w];
        void Runs(int count, int length, int minimum, Func<int, int, int> at, int[] total, List<(int, int, int)> found)
        {
            for (var a = 0; a < count; a++)
                for (int b = 0, start = -1; b <= length; b++)
                {
                    if (b < length && p[at(a, b)] < 185) { if (start < 0) start = b; continue; }
                    if (start >= 0 && b - start >= minimum)
                    {
                        total[a] += b - start;
                        found.Add((a, start, b));
                    }
                    start = -1;
                }
        }
        Runs(h, w, (int)(w * 0.09), (y, x) => y * w + x, across, flat);
        Runs(w, h, (int)(w * 0.06), (x, y) => y * w + x, down, tall);
        // com um resto de inclinação o risco passa de uma fileira para outra: soma as vizinhas
        List<int> Lines(int[] total, int length, double part)
        {
            var found = new List<int>();
            for (int i = 0, start = -1; i <= total.Length; i++)
            {
                var sum = 0;
                for (var d = -4; d <= 4 && i < total.Length; d++) if (i + d >= 0 && i + d < total.Length) sum += total[i + d];
                var line = i < total.Length && total[i] > 0 && sum >= length * part;
                if (line && start < 0) start = i;
                if (!line && start >= 0) { found.Add((start + i - 1) / 2); start = -1; }
            }
            return found;
        }
        List<int> rows = Lines(across, w, 0.5), columns = Lines(down, h, 0.5);
        // só apaga o que faz parte de um risco da grade; o resto é letra
        var clean = (byte[])p.Clone();
        foreach (var (y, from, to) in flat.Where(r => rows.Any(l => Math.Abs(l - r.A) <= 9)))
            for (var yy = Math.Max(0, y - 2); yy <= Math.Min(h - 1, y + 2); yy++) Array.Fill(clean, (byte)255, yy * w + from, to - from);
        foreach (var (x, from, to) in tall.Where(r => columns.Any(l => Math.Abs(l - r.A) <= 9)))
            for (var y = from; y < to; y++) Array.Fill(clean, (byte)255, y * w + Math.Max(0, x - 2), Math.Min(w, x + 3) - Math.Max(0, x - 2));
        // o tom claro da célula pintada vira branco
        for (var i = 0; i < clean.Length; i++) if (clean[i] > 205) clean[i] = 255;
        return (rows, columns, clean);
    }

    /// <summary>A folha já sem os riscos da grade.</summary>
    public static byte[] WithoutGrid(Sheet s) => Grid(s).Clean;

    private static List<Band> Bands(List<int> lines, int length, int minimum)
    {
        var edges = new List<int>(lines);
        if (edges.Count == 0 || edges[0] > minimum) edges.Insert(0, 0);
        if (length - edges[^1] > minimum) edges.Add(length);
        return edges.Zip(edges.Skip(1), (a, b) => new Band(a, b)).Where(b => b.Size >= minimum).ToList();
    }

    /// <summary>Se faltou um risco entre duas linhas, corta no vão sem texto; sem vão claro, deixa como está (e a linha fica em dúvida).</summary>
    private static List<Band> SplitTall(List<Band> rows, byte[] clean, int w)
    {
        var usual = rows.Select(r => r.Size).Order().ElementAt(rows.Count / 2);
        var result = new List<Band>();
        foreach (var r in rows)
        {
            var parts = (int)Math.Round(r.Size / (double)usual);
            if (parts < 2) { result.Add(r); continue; }
            var from = r.From;
            for (var i = 1; i < parts; i++)
            {
                int middle = r.From + r.Size * i / parts, reach = usual / 4, best = middle, least = int.MaxValue;
                for (var y = middle - reach; y <= middle + reach; y++)
                {
                    var ink = 0;
                    for (var x = 0; x < w; x += 2) if (clean[y * w + x] < Dark) ink++;
                    if (ink < least || ink == least && Math.Abs(y - middle) < Math.Abs(best - middle)) (best, least) = (y, ink);
                }
                if (least > w / 250) continue;
                result.Add(new(from, best));
                from = best;
            }
            result.Add(new(from, r.To));
        }
        return result;
    }

    /// <summary>Tira da coluna o resto da borda grossa: faixa escura de cima a baixo encostada no lado não é letra.</summary>
    private static Band Trim(Band c, byte[] clean, int w, List<Band> rows)
    {
        var reach = Math.Min(60, c.Size / 4);
        bool Solid(int x)
        {
            var full = 0;
            foreach (var r in rows)
            {
                int dark = 0, all = 0;
                for (var y = r.From + 4; y < r.To - 4; y += 2) { all++; if (Math.Min(clean[y * w + x], Math.Min(clean[y * w + Math.Max(0, x - 2)], clean[y * w + Math.Min(w - 1, x + 2)])) < 205) dark++; }
                if (dark >= all * 0.92) full++;
            }
            return full > rows.Count * 0.5;
        }
        int from = c.From, to = c.To;
        for (var x = c.From; x < c.From + reach; x++) if (Solid(x)) from = x + 5;
        for (var x = c.To - 1; x > c.To - reach; x--) if (Solid(x)) to = x - 5;
        return new(from, to);
    }

    // ---------- leitura ----------

    private static List<Word> Words(string tsv) => tsv.Split('\n').Skip(1).Select(l => l.TrimEnd('\r').Split('\t')).Where(c => c.Length >= 12 && c[0] == "5" && c[11].Trim().Length > 0)
        .Select(c => new Word(N(c[6]), N(c[7]), N(c[8]), N(c[9]), N(c[10]), c[11].Trim(), $"{c[2]}.{c[3]}.{c[4]}")).ToList();
    private static double N(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private sealed record Cell(string Text, double Conf);

    /// <summary>Uma coluna vira uma tira com as células bem separadas; cada palavra volta para a linha de onde saiu.</summary>
    private static async Task<Cell[]?> ColumnAsync(byte[] clean, int w, Band column, IReadOnlyList<Band> rows, double zoom, string[] options, Ocr ocr, CancellationToken ct)
    {
        const int side = 40, gap = 34;
        var tallest = rows.Max(r => r.Size);
        int width = column.Size + side * 2, step = tallest + gap, height = step * rows.Count + gap;
        var strip = new byte[width * height];
        Array.Fill(strip, (byte)255);
        for (var i = 0; i < rows.Count; i++)
            for (var y = rows[i].From + 2; y < rows[i].To - 2; y++)
                Array.Copy(clean, y * w + column.From, strip, (gap + i * step + y - rows[i].From) * width + side, column.Size);
        byte[] png;
        if (zoom == 1) png = Png(strip, width, height);
        else
        {
            using var small = FromBytes(strip, width, height);
            using var big = small.Resize(new SKImageInfo((int)(width * zoom), (int)(height * zoom), SKColorType.Gray8, SKAlphaType.Opaque), new SKSamplingOptions(SKCubicResampler.Mitchell));
            png = Png(Bytes(big), big.Width, big.Height);
        }
        if (await ocr(png, ["-l", "por", "--psm", "6", .. options, "tsv"], ct) is not { } tsv) return null;
        var cells = Enumerable.Range(0, rows.Count).Select(_ => new List<Word>()).ToArray();
        foreach (var word in Words(tsv))
        {
            var i = (int)Math.Floor(((word.Y + word.H / 2) / zoom - gap / 2.0) / step);
            if (i >= 0 && i < cells.Length) cells[i].Add(word);
        }
        return cells.Select(c => new Cell(string.Join(' ', c.OrderBy(x => x.X).Select(x => x.Text)), c.Count == 0 ? 0 : c.Min(x => x.Conf))).ToArray();
    }

    [GeneratedRegex(@"^\D{0,3}?R\s*[\$S5s8]\s*(?=\d)")] private static partial Regex Currency();
    [GeneratedRegex(@"^\d{1,3}(?:\.\d{3})+,\d{2}$|^\d{1,5}[.,]\d{2}$")] private static partial Regex Cents();

    /// <summary>Só aceita o que tem cara de dinheiro, com dois centavos. "350" sem vírgula não vira 3,50.</summary>
    private static string Money(string text, bool currency = false)
    {
        // coluna toda com "R$": um valor sem o "R$" legível pode ter engolido o cifrão ("R$ 70" virar "570"), então não conta como lido
        if (currency && !Currency().IsMatch(text.Trim().Trim('|', '[', ']', '_', '-', '\'', '"'))) return "";
        var s = Currency().Replace(text.Trim().Trim('|', '[', ']', '_', '-', '\'', '"'), "").Replace("$", "").Replace(" ", "").Replace('O', '0').Replace('o', '0').Trim('.', ',', '|');
        // sempre com vírgula nos centavos: "112.00" e "112,00" são a mesma leitura
        return Cents().IsMatch(s) ? s[..^3] + "," + s[^2..] : "";
    }

    private static readonly string[] DigitsOnly = ["-c", "tessedit_char_whitelist=0123456789,.R$ "];

    private static readonly (char Read, char Real)[] LookAlike = [('0', 'O'), ('6', 'G'), ('1', 'I'), ('5', 'S'), ('8', 'B')];

    /// <summary>A coluna de unidade tem poucas palavras possíveis: "K6" só pode ser KG, "0VOS" só pode ser OVOS.</summary>
    private static string UnitText(string text)
    {
        var s = Glued().Replace(text.Trim('|', '_', '.', ' ').ToUpperInvariant(), m => string.Concat(m.Groups[1].Value.Select(c => LookAlike.FirstOrDefault(l => l.Real == c).Read is var d && d != 0 ? d : c)) + " " + m.Groups[2].Value);
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(UnitWord));
    }

    [GeneratedRegex(@"(?<=\p{L})[!|](?=\p{L})")] private static partial Regex Bang();
    [GeneratedRegex(@"\bS(?=\s?KG\b)")] private static partial Regex FiveKg(); // "5 KG" lido como "S KG"
    // "BDJ" costuma sair "BD)" porque o J encosta na borda
    [GeneratedRegex(@"\b(?:B[DO]|80)[)\]]")] private static partial Regex BoxedJ();
    [GeneratedRegex(@"^([\dOISGB]{1,3}) ?(KG|GR|UND|UN|UNO|[O0]V[O0][S5])$")] private static partial Regex Glued();
    private static readonly string[] UnitWords = ["KG", "UND", "UN", "UNID", "UNIDADE", "MAÇO", "BDJ", "BDJ.", "BANDEJA", "PCT", "PACOTE", "SACO", "CAIXA", "DUZIA"];

    private static string UnitWord(string word)
    {
        if (word.All(char.IsDigit) || TableText.Unit(word).Length > 0) return word;
        var letters = string.Concat(word.ToUpperInvariant().Select(c => LookAlike.FirstOrDefault(l => l.Read == c).Real is var r && r != 0 ? r : c));
        if (TableText.Unit(letters).Length > 0 || letters == "OVOS") return letters;
        // uma letra trocada, e todas as palavras possíveis querem dizer a mesma unidade ("UNO" só pode ser UND ou UN)
        var near = word.Length < 3 ? [] : UnitWords.Where(u => u.Length >= 2 && TableText.Distance(u, word) == 1).ToList();
        return word is "BO)" or "BD)" or "80)" or "BDI" or "BD]" ? "BDJ" : near.Count > 0 && near.Select(TableText.Unit).Distinct().Count() == 1 ? near[0] : word;
    }

    private static string Box(int page, double angle, double from, double to, double height) =>
        string.Create(CultureInfo.InvariantCulture, $"{page};{angle:0.##};{Math.Clamp(from / height, 0, 1):0.####};{Math.Clamp(to / height, 0, 1):0.####}");

    /// <summary>Linhas lidas da foto, ou nulo quando o servidor não tem leitor.</summary>
    public static async Task<List<ReadLine>?> ReadAsync(byte[] image, int page, Ocr ocr, CancellationToken ct)
    {
        if (Prepare(image) is not { } sheet) return null;
        var (lines, columns, clean) = Grid(sheet);
        if (lines.Count >= 4 && columns.Count >= 1)
        {
            var rows = SplitTall(Bands(lines, sheet.H, 18), clean, sheet.W);
            var cols = Bands(columns, sheet.W, sheet.W / 25);
            cols = cols.Select(c => Trim(c, clean, sheet.W, rows)).ToList();
            if (cols.Count is >= 2 and <= 12 && rows.Count >= 3) return await CellsAsync(sheet, clean, rows, cols, page, ocr, ct);
        }
        return await LooseAsync(sheet, clean, page, ocr, ct);
    }

    private static async Task<List<ReadLine>?> CellsAsync(Sheet s, byte[] clean, List<Band> rows, List<Band> cols, int page, Ocr ocr, CancellationToken ct)
    {
        var read = await Task.WhenAll(cols.Select(c => ColumnAsync(clean, s.W, c, rows, 1, [], ocr, ct)));
        if (read.Any(r => r is null)) return null;
        // o papel de cada coluna sai do que está escrito nela; margem da foto e sujeira não são coluna
        var all = Enumerable.Range(0, cols.Count).ToList();
        int Filled(int c) => read[c]!.Count(x => x.Text.Any(char.IsLetterOrDigit));
        bool Priced(int c) => read[c]!.Count(x => Currency().IsMatch(x.Text)) >= Math.Max(3, Filled(c) * 0.3) || read[c]!.Count(x => x.Text.Any(char.IsDigit) && x.Text.Contains('$') || Money(x.Text).Length > 0) >= Math.Max(2, Filled(c) * 0.6);
        bool Measured(int c) => read[c]!.Count(x => UnitText(x.Text).Split(' ').Any(u => u == "OVOS" || TableText.Unit(u).Length > 0)) >= Math.Max(2, Filled(c) * 0.5);
        bool Titled(int c) => read[c]!.Take(6).Any(x => TableText.HeaderWord(x.Text).Length > 0);
        var prices = all.Where(Priced).ToList();
        var nameAt = all.Except(prices).Where(c => !Measured(c)).OrderByDescending(c => read[c]!.Sum(x => x.Text.Count(char.IsLetter))).Cast<int?>().FirstOrDefault();
        if (nameAt is not { } title || prices.Count == 0) return [];
        var unitAt = all.Except(prices).Where(Measured).OrderByDescending(Filled).Cast<int?>().FirstOrDefault();
        var used = new List<int> { title };
        if (unitAt is { } measure) used.Add(measure);
        used.AddRange(prices);
        used.AddRange(all.Except(used).Where(Titled).ToList());
        (read, cols) = ([.. used.Select(c => read[c])], [.. used.Select(c => cols[c])]);
        var table = Enumerable.Range(0, rows.Count).Select(i => read.Select(c => c![i].Text).ToArray()).ToArray();

        var money = Enumerable.Range(unitAt is null ? 1 : 2, prices.Count).ToList();
        var doubts = new Dictionary<(int Row, int Column), string>();
        await Task.WhenAll(money.Select(async c =>
        {
            var currency = read[c]!.Count(x => Currency().IsMatch(x.Text.Trim())) >= read[c]!.Count(x => Money(x.Text).Length > 0) * 0.5;
            string Value(string? text) => Money(text ?? "", currency);
            // três leituras diferentes têm que dizer o mesmo valor
            var more = await Task.WhenAll(ColumnAsync(clean, s.W, cols[c], rows, 1, DigitsOnly, ocr, ct), ColumnAsync(clean, s.W, cols[c], rows, 0.6, [], ocr, ct));
            Cell[] second = more[0] ?? new Cell[rows.Count], other = more[1] ?? new Cell[rows.Count];
            // tem tinta na célula mas nenhum texto lido: não é célula vazia, é preço que não deu para ler
            bool Inked(int r) => Ink(clean, s.W, cols[c], rows[r]);
            var differ = Enumerable.Range(0, rows.Count).Where(r => Value(read[c]![r].Text) is var a && (a.Length == 0 || a != Value(second[r]?.Text) || a != Value(other[r]?.Text)) && Inked(r) && !Title(read[c]![r].Text)).ToList();
            if (differ.Count == 0) return;
            var again = differ.Select(r => rows[r]).ToList();
            var last = await Task.WhenAll(ColumnAsync(clean, s.W, cols[c], again, 0.75, DigitsOnly, ocr, ct), ColumnAsync(clean, s.W, cols[c], again, 1.4, [], ocr, ct));
            for (var i = 0; i < differ.Count; i++)
            {
                var r = differ[i];
                string[] votes = [Value(read[c]![r].Text), Value(second[r]?.Text), Value(other[r]?.Text), Value(last[0]?[i].Text), Value(last[1]?[i].Text)];
                var ranked = votes.Where(v => v.Length > 0).GroupBy(v => v).OrderByDescending(g => g.Count()).ToList();
                var winner = ranked.Count == 1 && ranked[0].Count() >= 3 || ranked.Count > 0 && ranked[0].Count() >= 4 ? ranked[0].Key : "";
                lock (doubts)
                {
                    if (winner.Length > 0) table[r][c] = winner;
                    else
                    {
                        // sem maioria clara o valor mais lido aparece, mas marcado: só entra se a pessoa confirmar
                        table[r][c] = ranked.Count > 0 ? ranked[0].Key : "";
                        doubts[(r, c)] = string.Join('|', ranked.Select(g => g.Key));
                    }
                }
            }
        }));
        // nome lido com pouca certeza: lê de novo em outro tamanho e fica com a leitura mais segura
        var weak = Enumerable.Range(0, rows.Count).Where(r => read[0]![r].Conf < 80 && read[0]![r].Text.Length > 0).ToList();
        if (weak.Count > 0 && !money.Contains(0))
            foreach (var zoom in new[] { 0.7, 0.5 })
                if (await ColumnAsync(clean, s.W, cols[0], weak.Select(r => rows[r]).ToList(), zoom, [], ocr, ct) is { } names)
                    for (var i = 0; i < weak.Count; i++)
                        if (names[i].Conf > read[0]![weak[i]].Conf && names[i].Text.Length > 0) (read[0]![weak[i]], table[weak[i]][0]) = (names[i], names[i].Text);
        foreach (var c in money)
            for (var r = 0; r < rows.Count; r++)
                if (Money(table[r][c]) is { Length: > 0 } value) table[r][c] = value;

        // título e cabeçalho: letras parecidas não podem esconder o nome da coluna
        var head = Enumerable.Range(0, Math.Min(6, rows.Count)).Where(r => table[r].Count(t => TableText.HeaderWord(t).Length > 0) >= 2).Select(r => (int?)r).FirstOrDefault();
        if (head is { } h) table[h] = table[h].Select(t => TableText.HeaderWord(t) is { Length: > 0 } fixedName ? fixedName : t).ToArray();
        var start = head is { } first ? first + 1 : 0;
        if (unitAt is null)
        {
            // sem coluna de unidade: abre uma vazia, para o preço não cair no lugar dela
            table = [.. table.Select(t => new[] { t[0], "" }.Concat(t.Skip(1)).ToArray())];
            money = [.. money.Select(m => m + 1)];
            doubts = doubts.ToDictionary(d => (d.Key.Row, d.Key.Column + 1), d => d.Value);
        }
        if (start > 0 && TableText.HeaderWord(table[start - 1][1]).Length == 0) table[start - 1][1] = "unidade";
        for (var r = start; r < rows.Count; r++)
        {
            table[r][1] = UnitText(table[r][1]);
            // a linha existe e o nome não saiu: aparece para a pessoa, não some
            if (table[r][0].Count(char.IsLetter) == 0 && money.Any(c => table[r][c].Length > 0 || doubts.ContainsKey((r, c)))) table[r][0] = "Nome não lido";
        }
        foreach (var row in table) row[0] = FiveKg().Replace(Bang().Replace(BoxedJ().Replace(row[0], "BDJ"), "I"), "5").Trim('|', '_', '\'', '"', '.', ' ');

        var list = new List<ReadLine>();
        foreach (var line in TableText.FromRows(table))
        {
            var r = line.Row;
            // faixa só com um texto (título, aviso) não é produto
            if (table[r].Count(t => t.Length > 0) < 2) continue;
            var unsure = doubts.Where(d => d.Key.Row == r).Select(d => (money.IndexOf(d.Key.Column) == 0 ? "price:" : "boxPrice:") + d.Value);
            list.Add(line with { Doubt = string.Join(';', unsure), Confidence = (int)read[0]![r].Conf, Box = Box(page, s.At(rows[r].From), rows[r].From, rows[r].To, s.H) });
        }
        // muitas leituras que não batem = foto pequena ou borrada: aí nem os valores que bateram merecem confiança
        if (list.Count(l => l.Doubt.Length > 0) is var shaky && shaky >= 8 && shaky > list.Count * 0.15)
            for (var i = 0; i < list.Count; i++)
            {
                var known = list[i].Doubt.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (list[i].Price is { } a && !known.Any(d => d.StartsWith("price:"))) known.Add("price:" + a.ToString("0.00", PtBr));
                if (list[i].BoxPrice is { } b && !known.Any(d => d.StartsWith("boxPrice:"))) known.Add("boxPrice:" + b.ToString("0.00", PtBr));
                list[i] = list[i] with { Doubt = string.Join(';', known) };
            }
        return list;
    }

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static bool Title(string text) => text.Count(char.IsLetter) >= 4;

    private static bool Ink(byte[] clean, int w, Band column, Band row)
    {
        var ink = 0;
        for (var y = row.From + 4; y < row.To - 4; y++) for (var x = column.From + 6; x < column.To - 6; x++) if (clean[y * w + x] < 120) ink++;
        return ink > 40;
    }

    [GeneratedRegex(@"\d+[.,]\d{2}(?!\d)")] private static partial Regex Amount();

    /// <summary>Foto sem grade: lê a página inteira duas vezes (texto e só números) e compara os valores no mesmo lugar.</summary>
    private static async Task<List<ReadLine>?> LooseAsync(Sheet s, byte[] clean, int page, Ocr ocr, CancellationToken ct)
    {
        var png = Png(clean, s.W, s.H);
        var both = await Task.WhenAll(ocr(png, ["-l", "por", "--psm", "6", "tsv"], ct), ocr(png, ["-l", "por", "--psm", "6", .. DigitsOnly, "tsv"], ct));
        if (both[0] is not { } tsv) return null;
        var digits = Words(both[1] ?? "").Where(w => Amount().IsMatch(w.Text)).ToList();
        var rows = Words(tsv).GroupBy(w => w.Line).Select(g => g.OrderBy(w => w.X).ToList()).ToList();
        var texts = rows.Select(r => string.Join(' ', r.Select(w => w.Text))).ToList();
        var list = TableText.FromText(string.Join('\n', texts));
        var next = 0;
        return list.Select(line =>
        {
            var at = texts.FindIndex(next, t => t.Trim() == line.Raw);
            if (at < 0) return line;
            next = at + 1;
            var row = rows[at];
            var unsure = new List<string>();
            var n = 0;
            foreach (var word in row.Where(w => Amount().IsMatch(w.Text)))
            {
                var here = digits.Where(d => Math.Abs(d.Y + d.H / 2 - word.Y - word.H / 2) < word.H * 0.7 && d.X < word.X + word.W && d.X + d.W > word.X).Select(d => Amount().Match(d.Text).Value).FirstOrDefault() ?? "";
                var mine = Amount().Match(word.Text).Value;
                if (here != mine) unsure.Add((n == 0 ? "price:" : "boxPrice:") + mine + (here.Length > 0 ? "|" + here : ""));
                n++;
            }
            return line with { Doubt = string.Join(';', unsure), Confidence = (int)row.Where(w => w.Text.Any(char.IsLetter)).Select(w => w.Conf).DefaultIfEmpty(0).Min(), Box = Box(page, s.At(row.Min(w => w.Y)), row.Min(w => w.Y) - 8, row.Max(w => w.Y + w.H) + 8, s.H) };
        }).ToList();
    }

    /// <summary>O pedaço da foto original onde está a linha, ampliado. É só um recorte: a foto guardada não muda.</summary>
    public static byte[]? Crop(byte[] image, string box)
    {
        var parts = box.Split(';');
        if (parts.Length != 4 || Open(image, N(parts[1])) is not { } photo) return null;
        using (photo)
        {
            double from = N(parts[2]) * photo.Height, to = N(parts[3]) * photo.Height, margin = Math.Max(3, (to - from) * 0.25);
            var top = (int)Math.Max(0, from - margin); var bottom = (int)Math.Min(photo.Height, to + margin);
            if (bottom - top < 4) return null;
            var zoom = Math.Clamp(1200.0 / photo.Width, 0.3, 4);
            using var cut = new SKBitmap(new SKImageInfo((int)(photo.Width * zoom), (int)((bottom - top) * zoom), SKColorType.Rgba8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(cut))
            using (var picture = SKImage.FromBitmap(photo))
                canvas.DrawImage(picture, new SKRect(0, top, photo.Width, bottom), new SKRect(0, 0, cut.Width, cut.Height), new SKSamplingOptions(SKCubicResampler.CatmullRom));
            using var result = SKImage.FromBitmap(cut);
            using var png = result.Encode(SKEncodedImageFormat.Png, 90);
            return png.ToArray();
        }
    }
}
