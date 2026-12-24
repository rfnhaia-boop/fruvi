using Fruvi.Api.Auth;
using Fruvi.Api.Catalog;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class MediaEndpoints
{
    private const long MaxImageBytes = 7 * 1024 * 1024; // 7 MB hard limit
    public sealed record Base64ImageUploadRequest(string? Key, string FileName, string DataUrl, string? Group, string? Label);

    internal static string? DetectSafeImageContentType(ReadOnlySpan<byte> header)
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

    private static async Task<IResult> Saved(FruviDbContext db, ImageLibrary.Upload saved, CancellationToken ct) =>
        Results.Ok(new { asset = await db.MediaAssets.AsNoTracking().FirstAsync(m => m.Key == saved.Key, ct), url = saved.Url, reused = saved.Reused });

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/media").WithTags("Media");
        var admin = app.MapGroup("/api/media").WithTags("Media").RequireAuthorization("AdminOnly");

        // lista aberta: foto em revisão (nem aprovada, nem em uso) fica de fora
        group.MapGet("/", async (FruviDbContext db, IMediaStorageService storage, CancellationToken ct) =>
        {
            var hidden = await ImageLibrary.UnderReviewAsync(db, ct);
            return Results.Ok((await storage.ListAssetsAsync(ct)).Where(a => !hidden.Contains(a.Key)));
        });

        // ?w=240|600|1200 entrega a versão leve, quando existe
        group.MapGet("/{key}", async (string key, int? w, HttpContext ctx, FruviDbContext db, IMediaStorageService storage, CancellationToken ct) =>
        {
            // foto em conferência só abre para a equipe, mesmo para quem descobriu o endereço
            var review = await ImageLibrary.IsUnderReviewAsync(db, key, ct);
            if (review)
            {
                ctx.Response.Headers.CacheControl = "private, no-store";
                if (!(ctx.IsFruviAdmin() && ctx.Can(Permissions.ProductsView))) return Results.NotFound();
            }
            var opened = w is { } width && ImageProcessor.Widths.Contains(width) ? await storage.OpenVariantAsync(key, width, ct) : null;
            opened ??= await storage.OpenImageAsync(key, ct);
            if (opened is null) return Results.NotFound();
            if (!review) ctx.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.Stream(opened.Value.Stream, opened.Value.ContentType);
        });

        // Multipart file upload with strict size & binary magic-byte validation (blocks SVG/HTML/EXE XSS uploads)
        admin.MapPost("/upload", async (HttpRequest request, FruviDbContext db, IMediaStorageService storage, CancellationToken ct) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "Envie multipart/form-data com o campo 'file'." });
            var form = await request.ReadFormAsync(ct);
            var file = form.Files["file"] ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "Arquivo de imagem obrigatório." });
            if (file.Length > MaxImageBytes) return Results.BadRequest(new { error = "Imagem excede o limite de 7 MB." });

            await using var rawStream = file.OpenReadStream();
            using var ms = new MemoryStream((int)Math.Min(file.Length, MaxImageBytes));
            await rawStream.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var verifiedType = DetectSafeImageContentType(bytes);
            if (verifiedType is null)
                return Results.BadRequest(new { error = "Formato não permitido. Envie apenas PNG, JPEG ou WebP válidos." });

            var imgGroup = form["group"].FirstOrDefault() ?? "frutas";
            var label = form["label"].FirstOrDefault() ?? Path.GetFileNameWithoutExtension(file.FileName);
            var saved = await ImageLibrary.SaveAsync(db, storage, bytes, form["key"].FirstOrDefault(), file.FileName, imgGroup, label, null, ct);
            return saved is null ? Results.BadRequest(new { error = "Não consegui abrir essa imagem." }) : await Saved(db, saved, ct);
        }).RequirePermission(Permissions.MediaEdit).DisableAntiforgery();

        // Data-URL upload with strict size & binary magic-byte validation
        admin.MapPost("/upload-base64", async (Base64ImageUploadRequest req, FruviDbContext db, IMediaStorageService storage, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.DataUrl)) return Results.BadRequest(new { error = "DataUrl obrigatório." });
            var comma = req.DataUrl.IndexOf(',');
            var b64 = comma > 0 ? req.DataUrl[(comma + 1)..] : req.DataUrl;
            if (b64.Length > MaxImageBytes * 4 / 3 + 64)
                return Results.BadRequest(new { error = "Imagem excede o limite de 7 MB." });

            byte[] bytes;
            try { bytes = Convert.FromBase64String(b64); }
            catch { return Results.BadRequest(new { error = "Base64 inválido." }); }

            if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                return Results.BadRequest(new { error = "Tamanho de imagem inválido (máx. 7 MB)." });

            var verifiedType = DetectSafeImageContentType(bytes);
            if (verifiedType is null)
                return Results.BadRequest(new { error = "Conteúdo inválido. Apenas imagens PNG, JPEG ou WebP reais são aceitas." });

            var saved = await ImageLibrary.SaveAsync(db, storage, bytes, req.Key, req.FileName, req.Group ?? "frutas", req.Label, null, ct);
            return saved is null ? Results.BadRequest(new { error = "Não consegui abrir essa imagem." }) : await Saved(db, saved, ct);
        }).RequirePermission(Permissions.MediaEdit);

        return app;
    }
}
