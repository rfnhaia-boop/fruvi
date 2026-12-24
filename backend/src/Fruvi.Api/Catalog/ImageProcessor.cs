using SkiaSharp;

namespace Fruvi.Api.Catalog;

/// <summary>
/// Prepara a versão pública de uma foto: endireita pela orientação da câmera, limita o tamanho e regrava
/// em WebP — o que deixa para trás localização, data e qualquer outro dado escondido no arquivo.
/// </summary>
public static class ImageProcessor
{
    public const int MaxSide = 2000, LowResolutionSide = 600;
    private const long MaxPixels = 40_000_000;
    public static readonly int[] Widths = [240, 600, 1200];

    public sealed record Processed(byte[] Main, IReadOnlyDictionary<int, byte[]> Variants, int Width, int Height, string Dhash);

    /// <summary>Nulo = o conteúdo não é uma imagem que dá para abrir (ou é grande demais para abrir com segurança).</summary>
    public static Processed? Process(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || (long)codec.Info.Width * codec.Info.Height is <= 0 or > MaxPixels) return null;
        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null) return null;
        using var upright = Upright(decoded, codec.EncodedOrigin);

        using var main = Fit(upright, MaxSide);
        var variants = new Dictionary<int, byte[]>();
        foreach (var width in Widths.Where(w => w < Math.Max(main.Width, main.Height)))
        {
            using var small = Fit(main, width);
            variants[width] = Webp(small, 82);
        }
        return new Processed(Webp(main, 86), variants, upright.Width, upright.Height, Dhash(main));
    }

    private static byte[] Webp(SKBitmap bitmap, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, quality);
        return encoded.ToArray();
    }

    /// <summary>Cabe num quadrado de lado "side", sem distorcer, cortar nem ampliar.</summary>
    private static SKBitmap Fit(SKBitmap source, int side)
    {
        var scale = Math.Min(1f, side / (float)Math.Max(source.Width, source.Height));
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale)), source.ColorType, source.AlphaType);
        return source.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell));
    }

    internal static SKBitmap Upright(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return source.Copy();
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var target = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(target);
        float w = source.Width, h = source.Height;
        var m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        canvas.SetMatrix(m);
        canvas.DrawBitmap(source, 0, 0);
        return target;
    }

    /// <summary>Impressão visual de 64 bits: fotos iguais salvas de jeitos diferentes dão quase o mesmo número.</summary>
    private static string Dhash(SKBitmap source)
    {
        using var small = source.Resize(new SKImageInfo(9, 8, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        ulong bits = 0;
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
                bits = (bits << 1) | (Light(small.GetPixel(x, y)) > Light(small.GetPixel(x + 1, y)) ? 1UL : 0UL);
        return bits.ToString("x16");
        static int Light(SKColor c) => c.Red * 299 + c.Green * 587 + c.Blue * 114;
    }
}
