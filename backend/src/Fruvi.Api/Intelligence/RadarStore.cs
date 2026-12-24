using System.Text.Json;
using Fruvi.Algorithms.Intelligence;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Intelligence;

/// <summary>Guarda o que a pessoa decidiu. A oportunidade some enquanto a decisão valer e os dados forem os mesmos.</summary>
public static class RadarStore
{
    public static readonly string[] Actions = ["refuse", "postpone", "ignore", "done", "reopen"];

    public static async Task<Dictionary<string, RadarDecision>> LatestAsync(FruviDbContext db)
    {
        var now = DateTime.UtcNow;
        var live = await db.RadarDecisions.AsNoTracking().Where(x => x.UntilUtc > now).OrderBy(x => x.Id).ToListAsync();
        return live.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Last());
    }

    public static bool Hides(RadarDecision? x, Opportunity o) => x is not null && x.Action != "reopen" && (x.Action == "postponed" || x.Fingerprint == o.Fingerprint);

    public static async Task<List<Opportunity>> OpenAsync(IntelligenceData d)
    {
        var decided = await LatestAsync(d.Db);
        return (await d.RadarAsync()).Where(o => !Hides(decided.GetValueOrDefault(o.Key), o)).ToList();
    }

    public sealed record Decision(string? Key, string? Fingerprint, string? Action, string? Reason, int? Days);

    public static async Task<(string? Error, bool Conflict, RadarDecision? Saved)> DecideAsync(IntelligenceData d, Decision req, CancellationToken ct)
    {
        if (!Actions.Contains(req.Action)) return ("Ação desconhecida.", false, null);
        var reason = Redact.Text(req.Reason?.Trim());
        if (reason.Length > 300) reason = reason[..300];
        if (req.Action is "refuse" or "ignore" && reason.Length < 3) return ("Diga o motivo.", false, null);
        if (req.Days is < 1 or > 90) return ("Entre 1 e 90 dias.", false, null);
        if ((await d.RadarAsync()).FirstOrDefault(o => o.Key == req.Key) is not { } o) return ("Essa oportunidade não existe mais. Recarregue.", true, null);
        if (o.Fingerprint != req.Fingerprint) return ("Os dados mudaram depois que você abriu. Recarregue.", true, null);
        var saved = new RadarDecision
        {
            Key = o.Key, Fingerprint = o.Fingerprint, Reason = reason, PolicyVersion = d.Pricing.Policy.Version, By = d.Db.Actor,
            Action = req.Action switch { "refuse" => "refused", "postpone" => "postponed", "ignore" => "ignored", "done" => "done", _ => "reopen" },
            UntilUtc = DateTime.UtcNow.AddDays(req.Days ?? (req.Action == "postpone" ? 7 : 30)),
            DetailJson = JsonSerializer.Serialize(new { o.Title, o.Product, o.Diagnosis, o.Evidence, o.Current, o.Simulated, o.MonthlyImpact, o.Confidence, o.Priority }, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
        d.Db.RadarDecisions.Add(saved);
        await d.Db.SaveChangesAsync(ct);
        return (null, false, saved);
    }
}
