using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Bridge;

public sealed record InboxResult(bool Ok, int Status, string Code, AgentProposal? Proposal = null);

/// <summary>
/// M3 — caixa de aprovação. O motor sugere; quem decide é uma pessoa no Desk. Aprovar = o motor revalida tudo,
/// emite uma autorização de 60 s, executa no motor e só então o preço muda aqui. Nada muda preço sem passar por isso.
/// </summary>
public sealed class AgentsInbox(AgentsBridge bridge)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private AgentsBridgeOptions O => bridge.Options;

    public static async Task Audit(FruviDbContext db, string actor, string ev, string productId, string detail)
    {
        db.BridgeAudit.Add(new BridgeAuditEntry { Actor = actor, Event = ev, ProductId = productId, Detail = detail.Length > 300 ? detail[..300] : detail });
        await db.SaveChangesAsync();
    }

    public static async Task<BridgeControl> Control(FruviDbContext db) =>
        await db.BridgeControls.FirstOrDefaultAsync() ?? db.BridgeControls.Add(new BridgeControl()).Entity;

    public async Task<bool> SetPaused(FruviDbContext db, string actor, bool paused, string? reason)
    {
        var c = await Control(db);
        c.Paused = paused; c.Reason = (reason ?? "").Trim() is { Length: > 200 } r ? r[..200] : (reason ?? "").Trim();
        c.ChangedBy = actor; c.ChangedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await Audit(db, actor, paused ? "kill_switch.on" : "kill_switch.off", "", c.Reason);
        return c.Paused;
    }

    private bool Ready(out string code)
    {
        code = bridge.Configuration() != "ready" ? "bridge_" + bridge.Configuration()
            : string.IsNullOrWhiteSpace(AgentsBridge.TokenFrom(O.ProposerTokenFile)) || string.IsNullOrWhiteSpace(AgentsBridge.TokenFrom(O.ApproverTokenFile))
              || string.IsNullOrWhiteSpace(AgentsBridge.TokenFrom(O.ExecutorTokenFile)) || string.IsNullOrWhiteSpace(O.ExecutorSubject) ? "bridge_identities_missing" : "";
        return code.Length == 0;
    }

    private async Task<(int Code, string Body)> Post(string tokenFile, string path, object payload)
    {
        using var http = bridge.NewClient(tokenFile);
        using var res = await http.PostAsync(path, new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json"));
        var body = await res.Content.ReadAsStringAsync();
        return ((int)res.StatusCode, body.Length > 4000 ? body[..4000] : body);
    }

    private static string? Err(string body)
    {
        try { using var d = JsonDocument.Parse(body); return d.RootElement.TryGetProperty("error", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null; } catch (JsonException) { return null; }
    }

    public async Task<InboxResult> Propose(FruviDbContext db, string actor, string productId, long priceCents, string? note, string source = "manual")
    {
        if ((await Control(db)).Paused) return new(false, 409, "bridge_paused");
        if (!Ready(out var code)) return new(false, 409, code);
        if (priceCents <= 0 || priceCents > 10_000_000) return new(false, 400, "price_invalid");
        var p = await db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == productId);
        var st = await db.BridgeSyncStates.FirstOrDefaultAsync(x => x.ProductId == productId);
        if (p is null) return new(false, 404, "product_not_found");
        if (st is null || st.OfferVersion <= 0 || st.Status != "ok") return new(false, 409, "product_not_synced");
        var current = BridgeMapping.Cents(p.Price);
        if (priceCents == current) return new(false, 409, "price_unchanged");
        if (await db.AgentProposals.AnyAsync(x => x.ProductId == productId && x.Status == "pending" && x.ExpiresAtUtc > DateTime.UtcNow)) return new(false, 409, "pending_exists");
        (int c, string b) r;
        try { r = await Post(O.ProposerTokenFile, $"v1/tenants/{O.Tenant}/proposals", new { productId, kind = "price", priceCents, expectedOfferVersion = st.OfferVersion }); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new(false, 502, "engine_unreachable"); }
        if (r.c != 200 && r.c != 201)
        {
            var err = Err(r.b) ?? "http_" + r.c;
            await Audit(db, actor, "proposal.refused", productId, err);
            return new(false, r.c is >= 400 and < 500 ? 409 : 502, err);
        }
        using var doc = JsonDocument.Parse(r.b);
        var id = doc.RootElement.GetProperty("id").GetString()!;
        var exp = doc.RootElement.GetProperty("expiresAt").GetDateTimeOffset().UtcDateTime;
        var prop = new AgentProposal
        {
            Id = id, ProductId = productId, Source = source, CurrentPriceCents = current, ProposedPriceCents = priceCents,
            CostCents = BridgeMapping.Cents(p.Cost), Note = (note ?? "").Trim() is { Length: > 200 } n ? n[..200] : (note ?? "").Trim(),
            ExpiresAtUtc = exp, CreatedBy = actor
        };
        db.AgentProposals.Add(prop);
        await db.SaveChangesAsync();
        await Audit(db, actor, "proposal.created", productId, $"{current / 100m:0.00} → {priceCents / 100m:0.00}");
        return new(true, 200, "ok", prop);
    }

    public async Task<InboxResult> Approve(FruviDbContext db, string actor, string id)
    {
        var prop = await db.AgentProposals.FirstOrDefaultAsync(x => x.Id == id);
        if (prop is null) return new(false, 404, "not_found");
        if (prop.Status != "pending") return new(false, 409, "not_pending", prop);
        if ((await Control(db)).Paused) return new(false, 409, "bridge_paused", prop);
        if (!Ready(out var code)) return new(false, 409, code, prop);

        async Task<InboxResult> Fail(string status, string detail, int http = 409)
        {
            prop.Status = status; prop.Detail = detail; prop.DecidedBy = actor; prop.DecidedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
            await Audit(db, actor, "proposal." + status, prop.ProductId, detail);
            return new(false, http, detail, prop);
        }
        if (prop.ExpiresAtUtc <= DateTime.UtcNow) return await Fail("expired", "proposal_expired");
        var product = await db.Products.FirstOrDefaultAsync(x => x.Id == prop.ProductId);
        if (product is null) return await Fail("failed", "product_not_found", 404);
        // O preço mudou aqui depois da proposta (ou o custo): o que a pessoa viu não vale mais.
        if (BridgeMapping.Cents(product.Price) != prop.CurrentPriceCents || BridgeMapping.Cents(product.Cost) != prop.CostCents) return await Fail("stale", "price_or_cost_changed");
        // trava de 20%: vale também para o que o agente propõe
        if (prop.ProposedPriceCents / 100m < Product.LowestPrice(product.Cost)) return await Fail("failed", "below_20_percent");

        try
        {
            var a = await Post(O.ApproverTokenFile, $"v1/tenants/{O.Tenant}/proposals/{prop.Id}/approve", new { executorSubject = O.ExecutorSubject });
            if (a.Item1 != 200 && a.Item1 != 201) return await Fail("failed", Err(a.Item2) ?? "approve_http_" + a.Item1);
            using var g = JsonDocument.Parse(a.Item2);
            var grantId = g.RootElement.GetProperty("id").GetString();
            await Audit(db, actor, "grant.approved", prop.ProductId, "autorização de 60 s");
            var x = await Post(O.ExecutorTokenFile, $"v1/tenants/{O.Tenant}/grants/{grantId}/execute", new { });
            if (x.Item1 != 200) return await Fail("failed", Err(x.Item2) ?? "execute_http_" + x.Item1);
            using var rc = JsonDocument.Parse(x.Item2);
            var newVersion = rc.RootElement.GetProperty("offerVersion").GetInt64();

            db.ChangeReason = "Proposta de preço aprovada";
            product.Price = prop.ProposedPriceCents / 100m;
            if (product.Cost > 0) product.MarkupPct = Math.Round((product.Price / product.Cost - 1m) * 100m, 2, MidpointRounding.AwayFromZero);
            var st = await db.BridgeSyncStates.FirstOrDefaultAsync(s => s.ProductId == prop.ProductId);
            if (st is not null) st.OfferVersion = newVersion;
            prop.Status = "applied"; prop.DecidedBy = actor; prop.DecidedAtUtc = DateTime.UtcNow; prop.Detail = "";
            await db.SaveChangesAsync();
            await Audit(db, actor, "price.applied", prop.ProductId, $"{prop.CurrentPriceCents / 100m:0.00} → {prop.ProposedPriceCents / 100m:0.00}");
            return new(true, 200, "ok", prop);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return await Fail("failed", "engine_unreachable", 502);
        }
    }

    public async Task<InboxResult> Reject(FruviDbContext db, string actor, string id)
    {
        var prop = await db.AgentProposals.FirstOrDefaultAsync(x => x.Id == id);
        if (prop is null) return new(false, 404, "not_found");
        if (prop.Status != "pending") return new(false, 409, "not_pending", prop);
        prop.Status = "rejected"; prop.DecidedBy = actor; prop.DecidedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await Audit(db, actor, "proposal.rejected", prop.ProductId, "");
        return new(true, 200, "ok", prop);
    }
}
