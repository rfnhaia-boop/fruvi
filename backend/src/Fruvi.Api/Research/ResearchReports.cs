using System.Text.Json;
using Fruvi.Algorithms.Pricing;
using Fruvi.Api.Pricing;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Research;

/// <summary>Só leitura: resultado de uma pesquisa, cobertura do catálogo e caminho de volta até a fonte.</summary>
public static class ResearchReports
{
    private static object View(ResearchFinding f) => new
    {
        f.Id, f.ItemId, f.ImportId, f.Establishment, f.Region, f.ProductName, f.Variety, f.Classification, f.Unit, f.Quantity, f.Packaging, f.Wholesale, f.NormalPrice, f.PromoPrice, f.ConditionType,
        f.PromoCondition, f.CollectedOn, f.ValidUntil, f.SourceUrl, f.SourceType, f.Evidence, f.DeclaredConfidence, f.PricePerUnit, f.Quality, f.Grade,
        parts = JsonSerializer.Deserialize<JsonElement>(f.QualityJson), flags = ResearchSelection.Split(f.Flags, ','), f.Status, f.Problem, f.DecidedBy, f.DecidedAtUtc, f.DecisionNote,
        corrections = JsonSerializer.Deserialize<JsonElement>(f.CorrectionsJson), original = Original(f.OriginalJson), f.MarketReferenceId, f.Version
    };
    private static JsonElement Original(string json) { try { return JsonSerializer.Deserialize<JsonElement>(json); } catch (JsonException) { return JsonSerializer.SerializeToElement(new { }); } }

    public static async Task<object?> DetailAsync(FruviDbContext db, string id, bool canCosts, CancellationToken ct)
    {
        var r = await db.ResearchRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return null;
        var items = await db.ResearchItems.AsNoTracking().Where(i => i.RequestId == id).OrderBy(i => i.Id).ToListAsync(ct);
        var findings = await db.ResearchFindings.AsNoTracking().Where(f => f.RequestId == id).OrderBy(f => f.Id).ToListAsync(ct);
        var imports = await db.ResearchImports.AsNoTracking().Where(i => i.RequestId == id).OrderBy(i => i.Id)
            .Select(i => new { i.Id, i.ResultId, i.DeclaredOrigin, i.CompletedAtUtc, i.SentBy, i.ReceivedAtUtc, i.Status, i.Attempts, i.Error, i.NotesJson, i.ProcessedAtUtc, i.Sha256 }).ToListAsync(ct);
        var today = PriceListService.Today;
        var context = await PricingContext.LoadAsync(db, ct);
        var rows = context.Products.Where(p => items.Any(i => i.ProductId == p.Id)).ToDictionary(p => p.Id, context.Analyze);

        var view = items.Select(i =>
        {
            var row = rows.GetValueOrDefault(i.ProductId);
            var mine = findings.Where(f => f.ItemId == i.ItemId).ToList();
            var valid = mine.Where(f => ResearchQuality.Usable(f, r.MaxAgeDays, today)).ToList();
            return new
            {
                i.ItemId, i.ProductId, i.Name, i.SaleUnit, i.Variety, i.Classification, i.Status, i.Reason, price = row?.Price, image = row?.Image, imgKey = row?.ImgKey,
                stores = ResearchQuality.Stores(valid, r.City).Distinct().Count(),
                accepted = mine.Count(f => f.Status == "accepted"), waiting = mine.Count(f => f.Status == "pending"),
                median = row?.Market.Median, differencePct = row?.Market.DifferencePct, position = mine.Any(f => f.Status == "accepted") ? row?.Market.Position : null,
                raise = canCosts && row?.Advice.Action == "raise", review = mine.Any(f => f.Status == "pending" && f.Flags.Length > 0 || f.Status == "invalid")
            };
        }).ToList();
        var good = findings.Where(f => f.Status is "pending" or "accepted").ToList();
        return new
        {
            request = r, items = view, findings = findings.Select(View),
            imports = imports.Select(i => new { i.Id, i.ResultId, i.DeclaredOrigin, i.CompletedAtUtc, i.SentBy, i.ReceivedAtUtc, i.Status, i.Attempts, i.Error, i.ProcessedAtUtc, i.Sha256, notes = JsonSerializer.Deserialize<JsonElement>(i.NotesJson) }),
            summary = new
            {
                requested = items.Count, found = items.Count(i => i.Status == "found"), notFound = items.Count(i => i.Status == "not_found"), blocked = items.Count(i => i.Status == "blocked"),
                ambiguous = items.Count(i => i.Status == "ambiguous"), incomplete = items.Count(i => i.Status == "pending"), withPrice = view.Count(v => v.accepted > 0),
                withoutResult = view.Count(v => v.accepted == 0 && v.waiting == 0),
                validSources = good.Count, stores = ResearchQuality.Stores(good, r.City).Distinct().Count(), rejectedSources = findings.Count(f => f.Status is "rejected" or "invalid"),
                waiting = findings.Count(f => f.Status == "pending"), accepted = findings.Count(f => f.Status == "accepted"),
                below = view.Count(v => v.position == "below"), above = view.Count(v => v.position == "above"), competitive = view.Count(v => v.position == "aligned"),
                raise = canCosts ? view.Count(v => v.raise && v.accepted > 0) : (int?)null, review = view.Count(v => v.review)
            }
        };
    }

    public static async Task<object> ListAsync(FruviDbContext db, CancellationToken ct)
    {
        var requests = await db.ResearchRequests.AsNoTracking().OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.BatchNo).Take(200).ToListAsync(ct);
        var ids = requests.Select(r => r.Id).ToList();
        var items = (await db.ResearchItems.AsNoTracking().Where(i => ids.Contains(i.RequestId)).GroupBy(i => new { i.RequestId, i.Status }).Select(g => new { g.Key.RequestId, g.Key.Status, Count = g.Count() }).ToListAsync(ct)).ToLookup(x => x.RequestId);
        var findings = (await db.ResearchFindings.AsNoTracking().Where(f => ids.Contains(f.RequestId)).GroupBy(f => new { f.RequestId, f.Status }).Select(g => new { g.Key.RequestId, g.Key.Status, Count = g.Count() }).ToListAsync(ct)).ToLookup(x => x.RequestId);
        return requests.Select(r => new
        {
            r.Id, r.Title, r.Model, r.Status, r.Region, r.City, r.Priority, r.Responsible, r.BatchNo, r.BatchOf, r.GroupId, r.ParentId, r.CreatedBy, r.CreatedAtUtc, r.ExpiresAtUtc, r.ExportedAtUtc, r.FinishedAtUtc,
            products = items[r.Id].Sum(x => x.Count), answered = items[r.Id].Where(x => x.Status != "pending").Sum(x => x.Count),
            waiting = findings[r.Id].Where(x => x.Status == "pending").Sum(x => x.Count), accepted = findings[r.Id].Where(x => x.Status == "accepted").Sum(x => x.Count)
        });
    }

    public static async Task<object> CoverageAsync(FruviDbContext db, CancellationToken ct)
    {
        var settings = await ResearchService.SettingsAsync(db, ct);
        var policy = await PriceListService.PolicyAsync(db, ct);
        var days = policy.MarketValidityDays ?? MarketPriceComparison.DefaultValidityDays;
        var today = PriceListService.Today;
        var products = await db.Products.AsNoTracking().Where(p => p.Active).OrderBy(p => p.Name).ToListAsync(ct);
        var ids = products.Select(p => p.Id).ToHashSet();
        var references = (await db.MarketReferences.AsNoTracking().Where(m => m.Active).ToListAsync(ct)).Where(m => ids.Contains(m.ProductId)).ToLookup(m => m.ProductId);
        var rows = products.Select(p =>
        {
            var market = MarketPriceComparison.Compare(p, references[p.Id], today, days);
            var stores = market.Items.Where(i => i.Comparable).Select(i => ResearchQuality.StoreKey(i.Establishment, settings.City)).Distinct().Count();
            var state = stores == 0 ? market.Items.Any(i => i.Why == "vencida") ? "expired" : market.Items.Count > 0 ? "not_comparable" : "no_reference" : stores < settings.MinIndependent ? "few" : "ok";
            return new { p.Id, p.Name, p.Category, p.Unit, image = p.CustomImageUrl, p.ImgKey, stores, state, last = market.Items.Count > 0 ? market.Items.Max(i => i.CollectedOn) : (DateOnly?)null, median = market.Median };
        }).ToList();
        var all = products.SelectMany(p => references[p.Id]).ToList();
        var history = Enumerable.Range(0, 8).Reverse().Select(w =>
        {
            var day = today.AddDays(-7 * w);
            var covered = products.Count(p => references[p.Id].Any(m => MarketPriceComparison.Judge(p, m, day, days).Comparable));
            return new { day, covered, pct = Pct(covered, products.Count), collected = all.Count(m => m.CollectedOn <= day && m.CollectedOn > day.AddDays(-7)) };
        }).ToList();
        return new
        {
            total = rows.Count, recent = rows.Count(r => r.stores > 0), recentPct = Pct(rows.Count(r => r.stores > 0), rows.Count),
            noReference = rows.Count(r => r.state is "no_reference" or "not_comparable"), expired = rows.Count(r => r.state == "expired"), few = rows.Count(r => r.state == "few"), validityDays = days, settings.MinIndependent,
            lastResearch = await db.ResearchImports.AsNoTracking().Where(i => i.Status == "done").MaxAsync(i => (DateTime?)i.ReceivedAtUtc, ct), lastCollected = all.Count > 0 ? all.Max(m => m.CollectedOn) : (DateOnly?)null,
            stores = all.GroupBy(m => ResearchQuality.StoreKey(m.Establishment, settings.City)).Select(g => new { name = g.First().Establishment, prices = g.Count(), products = g.Select(m => m.ProductId).Distinct().Count(), last = g.Max(m => m.CollectedOn) })
                .OrderByDescending(s => s.products).ThenBy(s => s.name).Take(30),
            history, products = rows
        };
        static decimal Pct(int part, int of) => of == 0 ? 0m : Math.Round(part * 100m / of, 1);
    }

    /// <summary>Da sugestão de preço até a página pesquisada.</summary>
    public static async Task<object?> TraceAsync(FruviDbContext db, int recommendationId, CancellationToken ct)
    {
        var rec = await db.PriceRecommendations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recommendationId, ct);
        if (rec is null) return null;
        var ids = new List<int>();
        try
        {
            using var doc = JsonDocument.Parse(rec.DetailJson);
            if (doc.RootElement.TryGetProperty("references", out var list) && list.ValueKind == JsonValueKind.Array) ids = list.EnumerateArray().Select(x => x.GetInt32()).ToList();
        }
        catch (JsonException) { /* sugestão antiga, sem o detalhe */ }
        var references = await db.MarketReferences.AsNoTracking().Where(m => ids.Contains(m.Id)).OrderBy(m => m.Id).ToListAsync(ct);
        var findings = (await db.ResearchFindings.AsNoTracking().Where(f => f.MarketReferenceId != null && ids.Contains(f.MarketReferenceId.Value)).ToListAsync(ct)).ToLookup(f => f.MarketReferenceId);
        return new
        {
            rec.Id, rec.ProductName, known = ids.Count > 0,
            sources = references.Select(m => new
            {
                referenceId = m.Id, m.Establishment, price = m.NormalPrice, m.Quantity, m.Unit, m.CollectedOn, m.Source, m.Responsible, m.Active,
                finding = findings[m.Id].Select(f => new { f.Id, f.RequestId, f.SourceUrl, f.Evidence, f.Grade, f.Quality, f.DecidedBy, f.DecidedAtUtc }).FirstOrDefault()
            })
        };
    }
}
