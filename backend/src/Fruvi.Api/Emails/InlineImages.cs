using System.Text.RegularExpressions;

namespace Fruvi.Api.Emails;

public sealed record InlineImage(string ContentId, string Path, string MediaType);

/// <summary>
/// Troca as fotos que o e-mail buscaria no site por fotos que viajam dentro da própria mensagem ("cid:").
/// Assim elas aparecem mesmo quando o programa de e-mail bloqueia imagens de fora.
/// Só vale para arquivos de wwwroot/email; o resto continua como está.
/// </summary>
public static class InlineImages
{
    public static (string Html, IReadOnlyList<InlineImage> Images) Embed(string html, string? baseUrl, string webRoot)
    {
        var found = new Dictionary<string, InlineImage>();
        var prefix = baseUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(prefix)) return (html, []);

        // sem ponto no meio do nome: não há como subir de pasta
        var pattern = "src=\"" + Regex.Escape(prefix) + @"/email/([A-Za-z0-9_/\-]+)\.(jpg|png)""";
        var result = Regex.Replace(html, pattern, m =>
        {
            var relative = $"{m.Groups[1].Value}.{m.Groups[2].Value}";
            if (!found.TryGetValue(relative, out var image))
            {
                var path = Path.Combine(webRoot, "email", relative);
                if (!File.Exists(path)) return m.Value;
                image = new InlineImage($"img{found.Count}@fruvi", path, m.Groups[2].Value == "png" ? "image/png" : "image/jpeg");
                found[relative] = image;
            }
            return $"src=\"cid:{image.ContentId}\"";
        });
        return (result, found.Values.ToList());
    }
}
