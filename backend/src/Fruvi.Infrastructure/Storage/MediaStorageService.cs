using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Storage;

public interface IMediaStorageService
{
    Task<MediaAsset> SaveImageAsync(string key, string fileName, string contentType, Stream content, string group = "frutas", string? label = null, CancellationToken ct = default);
    Task<(Stream Stream, string ContentType)?> OpenImageAsync(string key, CancellationToken ct = default);
    Task<IReadOnlyList<MediaAsset>> ListAssetsAsync(CancellationToken ct = default);
    /// <summary>Versão reduzida de uma imagem enviada; nulo se não foi gerada.</summary>
    Task<(Stream Stream, string ContentType)?> OpenVariantAsync(string key, int width, CancellationToken ct = default);
    Task SaveVariantAsync(string key, int width, byte[] webp, CancellationToken ct = default);
    /// <summary>Guarda o arquivo como chegou. Fica numa pasta que nenhuma rota serve.</summary>
    Task SaveOriginalAsync(string key, string extension, byte[] bytes, CancellationToken ct = default);
}

/// <summary>
/// Persists uploaded product/banner images on disk (mapped to a Docker volume in production)
/// and tracks metadata in the database.
/// </summary>
public sealed class MediaStorageService(FruviDbContext db, string mediaRootPath) : IMediaStorageService
{
    public async Task<MediaAsset> SaveImageAsync(
        string key,
        string fileName,
        string contentType,
        Stream content,
        string group = "frutas",
        string? label = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(mediaRootPath);
        var safeKey = string.Concat(key.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_'));
        if (string.IsNullOrWhiteSpace(safeKey)) safeKey = $"img_{Guid.NewGuid():N}"[..14];

        var ext = contentType switch
        {
            "image/webp" => ".webp",
            "image/jpeg" => ".jpg",
            _ => ".png"
        };
        var storedFileName = $"{safeKey}{ext}";
        var rootFull = Path.GetFullPath(mediaRootPath);
        var fullPath = Path.GetFullPath(Path.Combine(rootFull, storedFileName));
        if (!fullPath.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Caminho de arquivo inválido.");

        await using (var fs = File.Create(fullPath))
        {
            await content.CopyToAsync(fs, ct);
        }

        var size = new FileInfo(fullPath).Length;
        var asset = await db.MediaAssets.FirstOrDefaultAsync(m => m.Key == safeKey, ct);
        if (asset is null)
        {
            asset = new MediaAsset { Key = safeKey };
            db.MediaAssets.Add(asset);
        }

        asset.FileName = storedFileName;
        asset.ContentType = string.IsNullOrWhiteSpace(contentType) ? "image/png" : contentType;
        asset.Group = group;
        asset.Label = string.IsNullOrWhiteSpace(label) ? safeKey : label;
        asset.SizeBytes = size;
        asset.UploadedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        return asset;
    }

    public async Task<(Stream Stream, string ContentType)?> OpenImageAsync(string key, CancellationToken ct = default)
    {
        var asset = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(m => m.Key == key, ct);
        if (asset is null) return null;

        var rootFull = Path.GetFullPath(mediaRootPath);
        var fullPath = Path.GetFullPath(Path.Combine(rootFull, Path.GetFileName(asset.FileName)));
        if (!fullPath.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            return null;

        return (File.OpenRead(fullPath), asset.ContentType);
    }

    private static string Safe(string key) => string.Concat(key.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_'));

    public Task<(Stream Stream, string ContentType)?> OpenVariantAsync(string key, int width, CancellationToken ct = default)
    {
        var path = Path.Combine(Path.GetFullPath(mediaRootPath), $"{Safe(key)}.w{width}.webp");
        (Stream, string)? found = Safe(key).Length > 0 && File.Exists(path) ? (File.OpenRead(path), "image/webp") : null;
        return Task.FromResult(found);
    }

    public Task SaveVariantAsync(string key, int width, byte[] webp, CancellationToken ct = default)
    {
        Directory.CreateDirectory(mediaRootPath);
        return File.WriteAllBytesAsync(Path.Combine(Path.GetFullPath(mediaRootPath), $"{Safe(key)}.w{width}.webp"), webp, ct);
    }

    public Task SaveOriginalAsync(string key, string extension, byte[] bytes, CancellationToken ct = default)
    {
        var folder = Path.Combine(Path.GetFullPath(mediaRootPath), "originals");
        Directory.CreateDirectory(folder);
        return File.WriteAllBytesAsync(Path.Combine(folder, $"{Safe(key)}.{Safe(extension)}"), bytes, ct);
    }

    public async Task<IReadOnlyList<MediaAsset>> ListAssetsAsync(CancellationToken ct = default)
        => await db.MediaAssets.AsNoTracking().OrderByDescending(m => m.UploadedAtUtc).ToListAsync(ct);
}
