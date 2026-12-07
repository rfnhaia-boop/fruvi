using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Infrastructure.Storage;

public interface IMediaStorageService
{
    Task<MediaAsset> SaveImageAsync(string key, string fileName, string contentType, Stream content, string group = "frutas", string? label = null, CancellationToken ct = default);
    Task<(Stream Stream, string ContentType)?> OpenImageAsync(string key, CancellationToken ct = default);
    Task<IReadOnlyList<MediaAsset>> ListAssetsAsync(CancellationToken ct = default);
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

    public async Task<IReadOnlyList<MediaAsset>> ListAssetsAsync(CancellationToken ct = default)
        => await db.MediaAssets.AsNoTracking().OrderByDescending(m => m.UploadedAtUtc).ToListAsync(ct);
}
