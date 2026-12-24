using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Fruvi.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Catalog;

/// <summary>
/// Acervo de fotos: as que vêm com o app (manifesto gerado dos arquivos) e as enviadas pela equipe,
/// com a conferência de cada uma e o histórico de troca.
/// </summary>
public static class ImageLibrary
{
    public sealed record AppImage(string Key, string Kind, string Path, int Width, int Height, long Bytes, string Sha256, string Dhash, string? Broken = null);
    public sealed record Expected(string Label, string[] ProductIds, string[] Keep, string Note);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly IReadOnlyDictionary<string, AppImage> App = Embedded<List<AppImage>>("images-manifest.json").ToDictionary(i => i.Key);
    public static readonly IReadOnlyList<Expected> Awaited = Embedded<List<Expected>>("imagens-esperadas.json");

    /// <summary>As fotos esperadas que ainda não chegaram: some da lista quando existe uma foto enviada com o mesmo nome e não reprovada.</summary>
    public static IEnumerable<Expected> StillAwaited(IEnumerable<Entry> images)
    {
        var received = images.Where(i => i.Origin == "upload" && i.Status != "rejected").Select(i => i.Label.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Awaited.Where(a => !received.Contains(a.Label));
    }

    private static T Embedded<T>(string name) where T : new()
    {
        var assembly = typeof(ImageLibrary).Assembly;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(name, StringComparison.OrdinalIgnoreCase));
        if (resource is null) return new T();
        using var stream = assembly.GetManifestResourceStream(resource)!;
        return JsonSerializer.Deserialize<T>(stream, Json) ?? new T();
    }

    public sealed record Entry(string Key, string Origin, string Url, string Label, int Width, int Height, long Bytes, string Status, string RejectReason,
        bool? AiGenerated, bool Broken, bool LowResolution, string Sha256, string Dhash, int Version, string CreatedBy, DateTime? CreatedAtUtc,
        string DecidedBy, DateTime? DecidedAtUtc);

    public const string UrlPrefix = "/api/media/";

    /// <summary>A chave da foto que o produto mostra hoje.</summary>
    public static string KeyOf(Product p) =>
        p.CustomImageUrl is { } url && url.StartsWith(UrlPrefix, StringComparison.Ordinal) ? url[UrlPrefix.Length..] : p.ImgKey;

    public static async Task<Dictionary<string, Entry>> LoadAsync(FruviDbContext db, CancellationToken ct)
    {
        var reviews = await db.CatalogImages.AsNoTracking().ToDictionaryAsync(i => i.Key, ct);
        var uploads = await db.MediaAssets.AsNoTracking().ToListAsync(ct);
        var all = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var image in App.Values)
        {
            reviews.TryGetValue(image.Key, out var r);
            var label = r is { Label.Length: > 0 } ? r.Label : image.Key;
            all[image.Key] = Make(image.Key, "app", image.Path, label, image.Width, image.Height, image.Bytes, r, image.Broken is not null, image.Sha256, image.Dhash, null);
        }
        foreach (var asset in uploads)
        {
            reviews.TryGetValue(asset.Key, out var r);
            all[asset.Key] = Make(asset.Key, "upload", UrlPrefix + asset.Key, asset.Label, r?.Width ?? 0, r?.Height ?? 0, r?.Bytes ?? asset.SizeBytes, r, false,
                r?.Sha256 ?? "", r?.Dhash ?? "", asset.UploadedAtUtc);
        }
        return all;
    }

    private static Entry Make(string key, string origin, string url, string label, int width, int height, long bytes, CatalogImage? r, bool broken,
        string sha, string dhash, DateTime? at) =>
        new(key, origin, url, label, width, height, bytes, r?.Status ?? "pending", r?.RejectReason ?? "", r?.AiGenerated, broken,
            width > 0 && Math.Min(width, height) < ImageProcessor.LowResolutionSide, sha, dhash, r?.Version ?? 0, r?.CreatedBy ?? "", at ?? r?.CreatedAtUtc,
            r?.DecidedBy ?? "", r?.DecidedAtUtc);

    /// <summary>Grupo das fotos enviadas pela conferência do catálogo.</summary>
    public const string ReviewGroup = "revisao";

    /// <summary>Fotos que só a equipe deve conhecer: enviadas para conferência, sem aprovação e sem uso na loja.</summary>
    public static async Task<HashSet<string>> UnderReviewAsync(FruviDbContext db, CancellationToken ct)
    {
        var keys = (await db.MediaAssets.AsNoTracking().Where(m => m.Group == ReviewGroup).Select(m => m.Key).ToListAsync(ct)).ToHashSet();
        if (keys.Count == 0) return keys;
        keys.ExceptWith(await db.CatalogImages.AsNoTracking().Where(i => i.Status == "approved").Select(i => i.Key).ToListAsync(ct));
        keys.ExceptWith((await db.Products.AsNoTracking().ToListAsync(ct)).Select(KeyOf));
        keys.ExceptWith((await db.ProductProfiles.AsNoTracking().Where(p => p.SecondaryImages != "").Select(p => p.SecondaryImages).ToListAsync(ct)).SelectMany(s => s.Split(';')));
        keys.ExceptWith(await db.CatalogCategories.AsNoTracking().Select(c => c.ImageKey).ToListAsync(ct));
        return keys;
    }

    /// <summary>A mesma regra, para uma foto só: é a pergunta feita a cada imagem aberta pelo endereço.</summary>
    public static async Task<bool> IsUnderReviewAsync(FruviDbContext db, string key, CancellationToken ct)
    {
        if (!await db.MediaAssets.AnyAsync(m => m.Key == key && m.Group == ReviewGroup, ct)) return false;
        if (await db.CatalogImages.AnyAsync(i => i.Key == key && i.Status == "approved", ct)) return false;
        var url = UrlPrefix + key;
        if (await db.Products.AnyAsync(p => p.CustomImageUrl == url || (p.ImgKey == key && (p.CustomImageUrl == null || !p.CustomImageUrl.StartsWith(UrlPrefix))), ct)) return false;
        if (await db.CatalogCategories.AnyAsync(c => c.ImageKey == key, ct)) return false;
        return !(await db.ProductProfiles.AsNoTracking().Where(p => p.SecondaryImages.Contains(key)).Select(p => p.SecondaryImages).ToListAsync(ct)).Any(s => s.Split(';').Contains(key));
    }

    /// <summary>Grupos de fotos com o mesmo conteúdo ou visualmente iguais.</summary>
    public static List<List<string>> Duplicates(IReadOnlyCollection<Entry> images)
    {
        var list = images.Where(i => i.Sha256.Length > 0).OrderBy(i => i.Key, StringComparer.Ordinal).ToList();
        var hashes = list.Select(i => ulong.TryParse(i.Dhash, System.Globalization.NumberStyles.HexNumber, null, out var h) ? h : (ulong?)null).ToList();
        var used = new HashSet<int>();
        var groups = new List<List<string>>();
        for (var a = 0; a < list.Count; a++)
        {
            if (used.Contains(a)) continue;
            var group = new List<string> { list[a].Key };
            for (var b = a + 1; b < list.Count; b++)
            {
                if (used.Contains(b)) continue;
                var same = list[a].Sha256 == list[b].Sha256
                    || (hashes[a] is { } x && hashes[b] is { } y && x != 0 && BitOperations.PopCount(x ^ y) <= 1);
                if (!same) continue;
                used.Add(b);
                group.Add(list[b].Key);
            }
            if (group.Count > 1) groups.Add(group);
        }
        return groups;
    }

    public sealed record Upload(string Key, string Url, bool Reused, int Width, int Height, bool LowResolution);

    /// <summary>
    /// Guarda uma foto nova: original em pasta privada, versões leves para publicar. A mesma foto enviada
    /// de novo reaproveita a que já existe; outra foto nunca grava por cima de uma chave usada.
    /// </summary>
    public static async Task<Upload?> SaveAsync(FruviDbContext db, IMediaStorageService storage, byte[] bytes, string? requestedKey, string fileName,
        string group, string? label, bool? aiGenerated, CancellationToken ct)
    {
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var known = await db.CatalogImages.AsNoTracking().Where(i => i.Sha256 == sha && i.Origin == "upload").OrderBy(i => i.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (known is not null && await db.MediaAssets.AnyAsync(m => m.Key == known.Key, ct))
            return new(known.Key, UrlPrefix + known.Key, true, known.Width, known.Height, Math.Min(known.Width, known.Height) < ImageProcessor.LowResolutionSide);

        if (ImageProcessor.Process(bytes) is not { } image) return null;
        var key = string.Concat((requestedKey ?? "").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (key.Length is 0 or > 80) key = $"up_{Guid.NewGuid():N}"[..14];
        if (App.ContainsKey(key) || await db.MediaAssets.AnyAsync(m => m.Key == key, ct)) key = $"{key}-{sha[..8]}";

        var extension = bytes[0] == 0x89 ? "png" : bytes[0] == 0xFF ? "jpg" : "webp";
        await storage.SaveOriginalAsync(key, extension, bytes, ct);
        foreach (var (width, webp) in image.Variants) await storage.SaveVariantAsync(key, width, webp, ct);
        db.CatalogImages.Add(new CatalogImage
        {
            Key = key, Origin = "upload", AiGenerated = aiGenerated, Label = label ?? "", Sha256 = sha, Dhash = image.Dhash,
            Width = image.Width, Height = image.Height, Bytes = image.Main.Length, CreatedBy = db.Actor
        });
        using var main = new MemoryStream(image.Main);
        await storage.SaveImageAsync(key, Path.ChangeExtension(fileName, ".webp"), "image/webp", main, group, label, ct);
        return new(key, UrlPrefix + key, false, image.Width, image.Height, Math.Min(image.Width, image.Height) < ImageProcessor.LowResolutionSide);
    }

    public static async Task<string?> ReviewAsync(FruviDbContext db, string key, string status, string? reason, bool? aiGenerated, CancellationToken ct)
    {
        if (status is not ("approved" or "rejected" or "pending")) return "Situação inválida.";
        if (status == "rejected" && string.IsNullOrWhiteSpace(reason)) return "Diga o motivo da reprovação.";
        var upload = await db.MediaAssets.AsNoTracking().FirstOrDefaultAsync(m => m.Key == key, ct);
        if (upload is null && !App.ContainsKey(key)) return "Imagem não encontrada.";
        var row = await db.CatalogImages.FirstOrDefaultAsync(i => i.Key == key, ct);
        if (row is null)
        {
            App.TryGetValue(key, out var app);
            db.CatalogImages.Add(row = new CatalogImage
            {
                Key = key, Origin = upload is null ? "app" : "upload", Width = app?.Width ?? 0, Height = app?.Height ?? 0,
                Bytes = app?.Bytes ?? upload?.SizeBytes ?? 0, Sha256 = app?.Sha256 ?? "", Dhash = app?.Dhash ?? "", CreatedBy = "acervo"
            });
        }
        else row.Version++;
        row.Status = status;
        row.RejectReason = status == "rejected" ? reason!.Trim()[..Math.Min(reason.Trim().Length, 200)] : "";
        row.AiGenerated = aiGenerated ?? row.AiGenerated;
        row.DecidedBy = db.Actor;
        row.DecidedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Troca a foto principal (ou adiciona/tira uma secundária). Vale para um produto, ou seja, uma apresentação.</summary>
    public static async Task<string?> AssignAsync(FruviDbContext db, string productId, string key, string slot, string? note, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return "Produto não encontrado.";
        var upload = await db.MediaAssets.AnyAsync(m => m.Key == key, ct);
        if (!upload && !App.ContainsKey(key)) return "Imagem não encontrada.";
        if (await db.CatalogImages.AnyAsync(i => i.Key == key && i.Status == "rejected", ct)) return "Essa imagem foi reprovada. Aprove antes de usar.";

        if (slot is "secondary" or "remove_secondary")
        {
            var profile = await CatalogService.ProfileForWriteAsync(db, productId, ct);
            var keys = profile.SecondaryImages.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            keys.Remove(key);
            if (slot == "secondary") keys.Add(key);
            if (keys.Count > 8) return "No máximo 8 fotos secundárias.";
            profile.SecondaryImages = string.Join(';', keys);
            await db.SaveChangesAsync(ct);
            return null;
        }
        if (slot != "main") return "Posição inválida.";
        if (KeyOf(product) == key) return null;
        var change = new ProductImageChange
        {
            ProductId = productId, OldKey = product.ImgKey, OldUrl = product.CustomImageUrl ?? "", Note = note ?? "", By = db.Actor,
            NewKey = upload ? product.ImgKey : key, NewUrl = upload ? UrlPrefix + key : ""
        };
        product.ImgKey = change.NewKey;
        product.CustomImageUrl = change.NewUrl.Length > 0 ? change.NewUrl : null;
        product.UpdatedAtUtc = DateTime.UtcNow;
        db.ProductImageChanges.Add(change);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public static async Task<string?> RestoreAsync(FruviDbContext db, string productId, long changeId, CancellationToken ct)
    {
        var change = await db.ProductImageChanges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == changeId && c.ProductId == productId, ct);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (change is null || product is null) return "Troca não encontrada.";
        db.ProductImageChanges.Add(new ProductImageChange
        {
            ProductId = productId, OldKey = product.ImgKey, OldUrl = product.CustomImageUrl ?? "",
            NewKey = change.OldKey, NewUrl = change.OldUrl, Note = "voltou à foto anterior", By = db.Actor
        });
        product.ImgKey = change.OldKey;
        product.CustomImageUrl = change.OldUrl.Length > 0 ? change.OldUrl : null;
        product.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return null;
    }
}
