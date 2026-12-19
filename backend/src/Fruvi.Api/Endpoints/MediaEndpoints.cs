using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Storage;

namespace Fruvi.Api.Endpoints;

public static class MediaEndpoints
{
    private const long MaxImageBytes = 8 * 1024 * 1024; // 8 MB hard limit
    public sealed record Base64ImageUploadRequest(string? Key, string FileName, string DataUrl, string? Group, string? Label);

    private static string? DetectSafeImageContentType(ReadOnlySpan<byte> header)
    {
        if (header.Length < 12) return null;
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            return "image/png";
        // JPEG: FF D8 FF
        if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return "image/jpeg";
        // WebP: RIFF .... WEBP
        if (header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F'
            && header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
            return "image/webp";
        return null;
    }

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/media").WithTags("Media");
        var admin = app.MapGroup("/api/media").WithTags("Media").RequireAuthorization("AdminOnly");

        group.MapGet("/", async (IMediaStorageService storage, CancellationToken ct) =>
            Results.Ok(await storage.ListAssetsAsync(ct)));

        group.MapGet("/{key}", async (string key, HttpResponse response, IMediaStorageService storage, CancellationToken ct) =>
        {
            var opened = await storage.OpenImageAsync(key, ct);
            if (opened is null) return Results.NotFound();
            response.Headers.CacheControl = "public, max-age=86400";
            return Results.Stream(opened.Value.Stream, opened.Value.ContentType);
        });

        // Multipart file upload with strict size & binary magic-byte validation (blocks SVG/HTML/EXE XSS uploads)
        admin.MapPost("/upload", async (HttpRequest request, IMediaStorageService storage, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "Envie multipart/form-data com o campo 'file'." });
            var form = await request.ReadFormAsync(ct);
            var file = form.Files["file"] ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "Arquivo de imagem obrigatório." });
            if (file.Length > MaxImageBytes) return Results.BadRequest(new { error = "Imagem excede o limite de 8 MB." });

            await using var rawStream = file.OpenReadStream();
            using var ms = new MemoryStream((int)Math.Min(file.Length, MaxImageBytes));
            await rawStream.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var verifiedType = DetectSafeImageContentType(bytes);
            if (verifiedType is null)
                return Results.BadRequest(new { error = "Formato não permitido. Envie apenas PNG, JPEG ou WebP válidos." });

            var key = form["key"].FirstOrDefault() ?? $"up_{Guid.NewGuid():N}"[..12];
            var imgGroup = form["group"].FirstOrDefault() ?? "frutas";
            var label = form["label"].FirstOrDefault() ?? Path.GetFileNameWithoutExtension(file.FileName);

            ms.Position = 0;
            var asset = await storage.SaveImageAsync(key, file.FileName, verifiedType, ms, imgGroup, label, ct);
            return Results.Ok(new { asset, url = $"/api/media/{asset.Key}" });
        }).RequirePermission(Permissions.MediaEdit).DisableAntiforgery();

        // Data-URL upload with strict size & binary magic-byte validation
        admin.MapPost("/upload-base64", async (Base64ImageUploadRequest req, IMediaStorageService storage, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.DataUrl)) return Results.BadRequest(new { error = "DataUrl obrigatório." });
            var comma = req.DataUrl.IndexOf(',');
            var b64 = comma > 0 ? req.DataUrl[(comma + 1)..] : req.DataUrl;
            if (b64.Length > MaxImageBytes * 4 / 3 + 64)
                return Results.BadRequest(new { error = "Imagem excede o limite de 8 MB." });

            byte[] bytes;
            try { bytes = Convert.FromBase64String(b64); }
            catch { return Results.BadRequest(new { error = "Base64 inválido." }); }

            if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                return Results.BadRequest(new { error = "Tamanho de imagem inválido (máx. 8 MB)." });

            var verifiedType = DetectSafeImageContentType(bytes);
            if (verifiedType is null)
                return Results.BadRequest(new { error = "Conteúdo inválido. Apenas imagens PNG, JPEG ou WebP reais são aceitas." });

            var key = string.IsNullOrWhiteSpace(req.Key) ? $"up_{Guid.NewGuid():N}"[..12] : req.Key;
            await using var ms = new MemoryStream(bytes);
            var asset = await storage.SaveImageAsync(key, req.FileName, verifiedType, ms, req.Group ?? "frutas", req.Label, ct);
            return Results.Ok(new { asset, url = $"/api/media/{asset.Key}" });
        }).RequirePermission(Permissions.MediaEdit);

        return app;
    }
}
