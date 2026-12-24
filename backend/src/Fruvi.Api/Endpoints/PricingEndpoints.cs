using System.Globalization;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Hubs;
using Microsoft.AspNetCore.SignalR;
using Fruvi.Api.Pricing;
using Fruvi.Api.Purchasing;
using Fruvi.Api.Team;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Security;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

/// <summary>Central de precificação. Tudo interno: exige equipe, pricing.view e costs.view.</summary>
public static class PricingEndpoints
{
    public sealed record SimulateRequest(string? ProductId, decimal? Price, decimal? Cost, decimal? FeePct, decimal? TaxPct, decimal? MinMarginPct);
    public sealed record RuleRequest(int? Id, string? Scope, string? ScopeKey, string? Strategy, decimal? SurchargePct, decimal? MinContributionMarginPct, DateOnly? ValidFrom, DateOnly? ValidTo);
    public sealed record MarketRequest(int? Id, string? Establishment, string? Region, string? ProductId, string? ProductName, string? Variety, string? Classification,
        string? Unit, decimal? Quantity, string? Packaging, bool Wholesale, decimal? NormalPrice, decimal? PromoPrice, string? PromoCondition,
        DateOnly? CollectedOn, DateOnly? ValidUntil, string? Source, string? Evidence, string? Confidence);
    public sealed record ImportRequest(string? Csv);
    public sealed record SettingsRequest(int? Version, string? HealthBands, int? MarketValidityDays, string? PriceRounding, bool? EnforceContributionFloor);
    public sealed record BatchRequest(List<int>? Ids, string? Action, string? Note);

    private static IResult Bad(string error, string? code = null) => Results.BadRequest(new { error, code });

    public static IEndpointRouteBuilder MapPricingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/pricing").WithTags("Pricing").RequireAuthorization("AdminOnly")
            .RequirePermission(Permissions.PricingView).RequirePermission(Permissions.CostsView);
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Outra pessoa mexeu nisso ao mesmo tempo. Recarregue." }); }
        });

        group.MapGet("/products", async (FruviDbContext db, CancellationToken ct) =>
        {
            var context = await PricingContext.LoadAsync(db, ct);
            // só a última decisão de cada produto; a que perdeu a validade não conta como situação
            var last = (await db.PriceRecommendations.AsNoTracking().Where(r => r.Status != "invalidated")
                .Select(r => new { r.Id, r.ProductId, r.Status, r.ProposedPrice, r.AppliedPrice, r.DecidedAtUtc, r.ExpiresAtUtc }).ToListAsync(ct))
                .GroupBy(r => r.ProductId).ToDictionary(g => g.Key, g => g.MaxBy(r => r.Id)!);
            var pending = last.Values.Where(r => r.Status == "pending").Select(r => r.ProductId).ToHashSet();
            var rows = context.Products.Select(context.Analyze)
                .Select(r => pending.Contains(r.Id) ? r with { Flags = [.. r.Flags, "pending"] } : r).ToList();
            return Results.Ok(new
            {
                rows, approvals = last, policyVersion = context.Policy.Version, marketValidityDays = context.Policy.MarketValidityDays ?? MarketPriceComparison.DefaultValidityDays, costs = context.Variable, missing = context.Variable.Missing,
                averageOrderGoods = context.AverageOrderGoods is { } a ? PricingGuard.Cents(a) : (decimal?)null,
                minContributionMarginPct = context.Policy.MinContributionMarginPct, demoBands = context.Policy.HealthBands is null
            });
        });

        group.MapGet("/products/{id}", async (string id, FruviDbContext db, IPricingEngine engine, CancellationToken ct) =>
        {
            var context = await PricingContext.LoadAsync(db, ct);
            if (context.Products.FirstOrDefault(p => p.Id == id) is not { } product) return Results.NotFound(new { error = "Produto não encontrado." });
            var row = context.Analyze(product);
            var options = row.RulePrice is { } target ? target : row.Price;
            return Results.Ok(new
            {
                row,
                costs = context.Variable,
                sold30 = context.Sold30.GetValueOrDefault(id),
                campaigns = context.Campaigns.Where(c => PricingContext.InCampaign(c, id)).Select(c => new { c.Id, c.Title, c.DiscountPct }),
                rounding = PricingGuard.RoundingOptions(options, row.Cost, context.Variable, row.Minimum.Price),
                portions = await PromotionSimulator.PortionsAsync(db, engine, id, ct),
                priceHistory = await db.PriceHistory.AsNoTracking().Where(h => h.ProductId == id).OrderByDescending(h => h.Id).Take(20).ToListAsync(ct),
                costHistory = await db.ProductCostHistory.AsNoTracking().Where(h => h.ProductId == id).OrderByDescending(h => h.Id).Take(20).ToListAsync(ct),
                recommendations = await db.PriceRecommendations.AsNoTracking().Where(r => r.ProductId == id).OrderByDescending(r => r.Id).Take(10).ToListAsync(ct)
            });
        });

        // cenário da gaveta: recalcula com os valores digitados, sem gravar
        group.MapPost("/simulate", async (SimulateRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            if (req.Price is not (> 0m and <= 100_000m)) return Bad("Informe o preço.");
            if (req.Cost is < 0m || req.FeePct is < 0m or > 100m || req.TaxPct is < 0m or > 100m || req.MinMarginPct is < 0m or > 99m) return Bad("Valor fora do limite.");
            var context = await PricingContext.LoadAsync(db, ct);
            var product = context.Products.FirstOrDefault(p => p.Id == req.ProductId);
            if (product is null) return Results.NotFound(new { error = "Produto não encontrado." });
            var rule = context.RuleFor(product);
            var cost = req.Cost ?? (product.Cost > 0 ? product.Cost : null);
            var costs = context.Variable with { FeePct = req.FeePct ?? context.Variable.FeePct, TaxPct = req.TaxPct ?? context.Variable.TaxPct };
            var min = req.MinMarginPct ?? rule.MinContributionPct;
            var minimum = PricingGuard.Minimum(cost, costs, context.Policy.FloorMarkupPct, min);
            var scenario = PricingGuard.Scenario(req.Price.Value, cost, costs);
            var exact = PricingGuard.SaleMarginPct(req.Price.Value, cost, costs);
            var probe = new Product { Id = product.Id, Name = product.Name, Unit = product.Unit, SaleMode = product.SaleMode, Price = req.Price.Value };
            var market = MarketPriceComparison.Compare(probe, context.References, context.Today, context.Policy.MarketValidityDays);
            return Results.Ok(new
            {
                scenario, minimum, market,
                health = PricingGuard.Rate(exact, PricingGuard.Bands(context.Policy.HealthBands), min),
                belowMinimum = minimum.Price is { } p && req.Price < p,
                rounding = PricingGuard.RoundingOptions(req.Price.Value, cost, costs, minimum.Price)
            });
        });

        group.MapPost("/promotions/simulate", async (PromotionSimulator.Request req, FruviDbContext db, IPricingEngine engine, CancellationToken ct) =>
        {
            var (result, error) = await PromotionSimulator.RunAsync(db, engine, req, ct);
            return result is null ? Bad(error!) : Results.Ok(result);
        });

        group.MapGet("/answers", async (string? productId, decimal? margin, decimal? discount, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await PricingAnswers.AllAsync(db, productId, Math.Clamp(margin ?? 30m, 0m, 95m), Math.Clamp(discount ?? 10m, 0m, 90m), ct)));

        group.MapGet("/recommendations", async (FruviDbContext db, CancellationToken ct) =>
        {
            var open = await db.PriceRecommendations.AsNoTracking().Where(r => r.Status == "pending" || r.Status == "postponed" || r.Status == "review")
                .OrderBy(r => r.ProductName).ToListAsync(ct);
            var done = await db.PriceRecommendations.AsNoTracking().Where(r => r.Status == "applied" || r.Status == "rejected" || r.Status == "kept" || r.Status == "reverted" || r.Status == "invalidated")
                .OrderByDescending(r => r.Id).Take(20).ToListAsync(ct);
            var context = open.Count > 0 ? await PricingContext.LoadAsync(db, ct) : null;
            var now = open.Select(r => r.ProductId).Distinct()
                .Select(id => context!.Products.FirstOrDefault(p => p.Id == id)).Where(p => p is not null)
                .ToDictionary(p => p!.Id, p => context!.Analyze(p!).Fingerprint);
            return Results.Ok(new
            {
                open = open.Select(r => new { item = r, stale = r.ExpiresAtUtc < DateTime.UtcNow || now.GetValueOrDefault(r.ProductId) != r.Fingerprint }),
                done
            });
        });

        group.MapPost("/recommendations/refresh", async (FruviDbContext db, CancellationToken ct) =>
        {
            var (created, invalidated) = await Recommendations.RefreshAsync(db, ct);
            return Results.Ok(new { created, invalidated });
        }).RequirePermission(Permissions.PricingApprove);

        group.MapPost("/recommendations/{id:int}", async (int id, Recommendations.Decision req, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var outcome = await Recommendations.DecideAsync(db, id, req, ctx.Can(Permissions.PricingExceptions), ct);
            if (!outcome.Ok)
                return outcome.Code == "not_found" ? Results.NotFound(new { error = outcome.Message })
                    : Results.Conflict(new { error = outcome.Message, code = outcome.Code, minimum = outcome.Price });
            if (outcome.Code is "applied" or "reverted") await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(outcome);
        }).RequirePermission(Permissions.PricingApprove).RequirePermission(Permissions.PricesEdit);

        // em lote nunca vale exceção nem margem desconhecida: essas pedem uma a uma
        group.MapPost("/recommendations/batch", async (BatchRequest req, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            if (req.Ids is not { Count: > 0 and <= 200 }) return Bad("Escolha as sugestões.");
            if (req.Action is not ("approve" or "reject" or "keep" or "postpone" or "review")) return Bad("Ação desconhecida.");
            var results = new List<object>();
            var changed = false;
            foreach (var id in req.Ids.Distinct())
            {
                var o = await Recommendations.DecideAsync(db, id, new Recommendations.Decision(req.Action, Note: req.Note), false, ct);
                changed |= o is { Ok: true, Code: "applied" };
                results.Add(new { id, o.Ok, o.Code, o.Message });
                db.ChangeTracker.Clear();
            }
            if (changed) await hub.PublicChangedAsync(new { area = "catalog" }, ct);
            return Results.Ok(new { results });
        }).RequirePermission(Permissions.PricingApprove).RequirePermission(Permissions.PricesEdit);

        group.MapGet("/settings", async (FruviDbContext db, CancellationToken ct) =>
        {
            var policy = await PriceListService.PolicyAsync(db, ct);
            return Results.Ok(new
            {
                policy.Version, policy.HealthBands, bands = PricingGuard.Bands(policy.HealthBands), policy.MarketValidityDays,
                policy.PriceRounding, policy.EnforceContributionFloor, policy.SurchargeOnListPct, policy.FloorMarkupPct, policy.MinContributionMarginPct,
                strategies = PricingGuard.Strategies.Select(s => new { key = s.Key, label = s.Label, pct = s.Pct }),
                roundings = PricingGuard.RoundingModes,
                rules = await db.PricingRules.AsNoTracking().Where(r => r.Active).OrderBy(r => r.Scope).ThenBy(r => r.ScopeKey).ToListAsync(ct)
            });
        });

        group.MapPatch("/settings", async (SettingsRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var policy = await db.CommercialPolicies.FirstOrDefaultAsync(ct);
            if (policy is null) db.CommercialPolicies.Add(policy = new CommercialPolicy());
            if (req.Version is { } v && v != policy.Version && db.Entry(policy).State != EntityState.Added)
                return Results.Conflict(new { error = "A política mudou. Recarregue." });
            if (req.HealthBands is { Length: > 0 } bands && PricingGuard.Bands(bands) == PricingGuard.DefaultBands && bands.Replace(" ", "") != "35,28,23,20")
                return Bad("Faixas: quatro números do maior para o menor, por exemplo 35,28,23,20.");
            if (req.MarketValidityDays is < 1 or > 365) return Bad("Validade entre 1 e 365 dias.");
            if (req.PriceRounding is not null && !PricingGuard.RoundingModes.Contains(req.PriceRounding)) return Bad("Arredondamento desconhecido.");
            if (req.HealthBands is not null) policy.HealthBands = req.HealthBands.Length == 0 ? null : req.HealthBands.Replace(" ", "");
            if (req.MarketValidityDays is not null) policy.MarketValidityDays = req.MarketValidityDays;
            if (req.PriceRounding is not null) policy.PriceRounding = req.PriceRounding;
            if (req.EnforceContributionFloor is { } enforce)
            {
                if (enforce && policy.MinContributionMarginPct is null) return Bad("Defina primeiro a margem de contribuição mínima.");
                policy.EnforceContributionFloor = enforce;
            }
            policy.Version++;
            policy.UpdatedBy = db.Actor;
            policy.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { policy.Version });
        }).RequirePermission(Permissions.PricingRules);

        group.MapPost("/rules", async (RuleRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var scope = req.Scope?.Trim().ToLowerInvariant();
            if (scope is not ("campaign" or "presentation" or "product" or "supplier" or "category")) return Bad("Escolha onde a regra vale.");
            var key = req.ScopeKey?.Trim() ?? "";
            if (key.Length is 0 or > 200) return Bad("Escolha o produto, categoria, fornecedor ou campanha.");
            var strategy = PricingGuard.Strategies.FirstOrDefault(s => s.Key == req.Strategy);
            if (strategy.Key is null) return Bad("Estratégia desconhecida.");
            var surcharge = strategy.Key == "custom" ? req.SurchargePct : req.SurchargePct ?? strategy.Pct;
            if (surcharge is not (>= 0m and <= 500m)) return Bad("Acréscimo entre 0% e 500%.");
            if (req.MinContributionMarginPct is < 0m or > 95m) return Bad("Margem mínima entre 0% e 95%.");
            if (req.ValidFrom > req.ValidTo) return Bad("O período termina antes de começar.");
            var rule = req.Id is { } id ? await db.PricingRules.FirstOrDefaultAsync(r => r.Id == id, ct) : null;
            if (req.Id is not null && rule is null) return Results.NotFound(new { error = "Regra não encontrada." });
            if (rule is null) db.PricingRules.Add(rule = new PricingRule());
            (rule.Scope, rule.ScopeKey, rule.Strategy, rule.SurchargePct) = (scope, key, strategy.Key, surcharge.Value);
            (rule.MinContributionMarginPct, rule.ValidFrom, rule.ValidTo, rule.Active) = (req.MinContributionMarginPct, req.ValidFrom, req.ValidTo, true);
            (rule.UpdatedBy, rule.UpdatedAtUtc) = (db.Actor, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.Ok(rule);
        }).RequirePermission(Permissions.PricingRules);

        group.MapDelete("/rules/{id:int}", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            if (await db.PricingRules.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } rule) return Results.NotFound();
            rule.Active = false;
            (rule.UpdatedBy, rule.UpdatedAtUtc) = (db.Actor, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PricingRules);

        group.MapGet("/market", async (string? productId, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await db.MarketReferences.AsNoTracking().Where(r => r.Active && (productId == null || r.ProductId == productId))
                .OrderByDescending(r => r.CollectedOn).ThenByDescending(r => r.Id).Take(500).ToListAsync(ct)));

        group.MapPost("/market", async (MarketRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var products = (await db.Products.AsNoTracking().Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            var reference = req.Id is { } id ? await db.MarketReferences.FirstOrDefaultAsync(r => r.Id == id, ct) : new MarketReference();
            if (reference is null) return Results.NotFound(new { error = "Referência não encontrada." });
            if (Fill(reference, req, products, db.Actor) is { } error) return Bad(error);
            if (req.Id is null) db.MarketReferences.Add(reference);
            await db.SaveChangesAsync(ct);
            return Results.Ok(reference);
        }).RequirePermission(Permissions.PricingRules);

        // CSV com ";" e cabeçalho. Vale tudo ou nada.
        group.MapPost("/market/import", async (ImportRequest req, FruviDbContext db, CancellationToken ct) =>
        {
            var rows = (req.Csv ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (rows.Length is < 2 or > 501) return Bad("Envie o cabeçalho e de 1 a 500 linhas.");
            var header = rows[0].Split(';').Select(h => h.Trim().ToLowerInvariant()).ToList();
            if (new[] { "estabelecimento", "unidade", "quantidade", "preco", "data", "fonte" }.Where(h => !header.Contains(h)).ToList() is { Count: > 0 } absent)
                return Bad("Faltam colunas: " + string.Join(", ", absent) + ".");
            var products = (await db.Products.AsNoTracking().Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            var errors = new List<string>();
            var added = new List<MarketReference>();
            for (var n = 1; n < rows.Length; n++)
            {
                var cells = rows[n].Split(';');
                string? Cell(string name) => header.IndexOf(name) is var i && i >= 0 && i < cells.Length && cells[i].Trim().Length > 0 ? cells[i].Trim() : null;
                decimal? Number(string name) => Cell(name) is { } s && decimal.TryParse(s.Replace("R$", "").Replace(".", ",").Replace(",", "."), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
                DateOnly? Day(string name) => Cell(name) is { } s && DateOnly.TryParseExact(s, ["yyyy-MM-dd", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                if (Cell("validade") is not null && Day("validade") is null) errors.Add($"linha {n + 1}: validade inválida");
                var item = new MarketRequest(null, Cell("estabelecimento"), Cell("regiao"), Cell("produto_id"), Cell("produto"), Cell("variedade"), Cell("classificacao"),
                    Cell("unidade"), Number("quantidade"), Cell("embalagem"), Cell("atacado") is "sim" or "true" or "1", Number("preco"), Number("preco_promo"),
                    Cell("condicao"), Day("data"), Day("validade"), Cell("fonte"), Cell("evidencia"), Cell("confianca"));
                var reference = new MarketReference();
                if (Fill(reference, item, products, db.Actor) is { } error) errors.Add($"linha {n + 1}: {error}");
                else added.Add(reference);
            }
            if (errors.Count > 0) return Results.BadRequest(new { error = "Nada foi importado.", errors = errors.Take(20) });
            // a mesma linha (no arquivo ou já registrada) não entra de novo, nem com dois envios ao mesmo tempo
            return await Fruvi.Api.Orders.OrderTransaction.RunAsync(db, Fruvi.Api.Research.ResearchService.MarketLock, async () =>
            {
                var ids = added.Select(a => a.ProductId).Distinct().ToList();
                var known = (await db.MarketReferences.AsNoTracking().Where(m => m.Active && ids.Contains(m.ProductId)).ToListAsync(ct)).Select(MarketFingerprint.Of).ToHashSet();
                var fresh = added.Where(a => known.Add(MarketFingerprint.Of(a))).ToList();
                db.MarketReferences.AddRange(fresh);
                await db.SaveChangesAsync(ct);
                return Results.Ok(new { imported = fresh.Count, skipped = added.Count - fresh.Count });
            }, ct);
        }).RequirePermission(Permissions.PricingRules);

        group.MapDelete("/market/{id:int}", async (int id, FruviDbContext db, CancellationToken ct) =>
        {
            if (await db.MarketReferences.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } reference) return Results.NotFound();
            reference.Active = false;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.PricingRules);

        return app;
    }

    internal static string? Fill(MarketReference r, MarketRequest q, HashSet<string> products, string actor)
    {
        static string T(string? s, int max) => s?.Trim() is { } v ? v[..Math.Min(v.Length, max)] : "";
        if (T(q.Establishment, 120).Length == 0) return "diga o estabelecimento";
        var productId = T(q.ProductId, 120);
        if (productId.Length > 0 && !products.Contains(productId)) return "produto não encontrado";
        var unit = T(q.Unit, 4).ToLowerInvariant();
        if (unit is not ("kg" or "g" or "un" or "dz")) return "unidade deve ser kg, g, un ou dz";
        if (q.Quantity is not (> 0m and <= 100_000m)) return "quantidade inválida";
        var normal = q.NormalPrice ?? 0m;
        var promo = q.PromoPrice is > 0m ? q.PromoPrice : null;
        if (normal < 0m || normal > 100_000m || promo > 100_000m || normal == 0m && promo is null) return "preço inválido";
        if (q.CollectedOn is not { } collected) return "diga a data da coleta";
        if (collected > PriceListService.Today) return "data de coleta no futuro";
        if (T(q.Source, 200).Length == 0) return "diga a fonte";
        var packaging = T(q.Packaging, 10).ToLowerInvariant() switch { "tray" or "bandeja" => "tray", "pack" or "pacote" or "caixa" => "pack", "" or "loose" or "granel" or "a granel" => "loose", _ => null };
        if (packaging is null) return "embalagem deve ser granel, bandeja ou pacote";
        var classification = T(q.Classification, 20).ToLowerInvariant() switch { "organic" or "orgânico" or "organico" => "organic", "" or "conventional" or "convencional" => "conventional", _ => null };
        if (classification is null) return "classificação deve ser convencional ou orgânico";
        var confidence = T(q.Confidence, 10).ToLowerInvariant() switch { "high" or "alta" => "high", "" or "medium" or "média" or "media" => "medium", "low" or "baixa" => "low", _ => null };
        if (confidence is null) return "confiança deve ser alta, média ou baixa";

        (r.Establishment, r.Region, r.ProductId, r.ProductName, r.Variety) = (T(q.Establishment, 120), T(q.Region, 80), productId, T(q.ProductName, 120), T(q.Variety, 60));
        (r.Classification, r.Unit, r.Quantity, r.Packaging, r.Wholesale) = (classification, unit, q.Quantity.Value, packaging, q.Wholesale);
        (r.NormalPrice, r.PromoPrice, r.PromoCondition) = (normal, promo, T(q.PromoCondition, 120));
        (r.CollectedOn, r.ValidUntil, r.Source, r.Evidence, r.Confidence) = (collected, q.ValidUntil, T(q.Source, 200), T(q.Evidence, 400), confidence);
        r.Responsible = actor;
        r.Active = true;
        return null;
    }
}
