using Fruvi.Api.Catalog;
using Fruvi.Api.Team;
using Fruvi.Domain.Security;
using Fruvi.Api.Payments;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Auth;
using Fruvi.Api.Hubs;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Endpoints;

public static class CouponEndpoints
{
    public sealed record UpsertCouponRequest(
        string? OrigCode,
        string Code,
        string Type,
        decimal Value,
        decimal MinOrder,
        string Description,
        string Conditions,
        string Expires,
        bool Active = true,
        bool? FirstOrderOnly = null,
        string? Reason = null,
        CouponRules? Rules = null,
        // quem salva um valor fixo sem pedido mínimo confirma que viu o efeito
        bool ConfirmNoMinimum = false
    );

    /// <summary>Limites e alcance. Quem não manda este bloco (tela antiga) não muda nada do que já estava.</summary>
    /// <param name="StartsAt">Data e hora de Brasília, "2026-12-24T08:00". Vazio = já vale.</param>
    /// <param name="EndsAt">Idem, para o encerramento. Vazio = segue a data escrita em Validade.</param>
    public sealed record CouponRules(int? MaxUses, int? MaxPerCustomer, int? MaxPerPeriod, string? Period, decimal? MaxDiscount, string? StartsAt, string? EndsAt,
        string[]? Categories, string[]? ProductIds, string[]? ExcludedIds, bool ExcludePromo, bool ExcludeBulk, string? ReturnRule);

    private static (DateTime? Utc, bool Ok) Local(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, true);
        return DateTime.TryParseExact(text.Trim(), ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var local)
            && local.Year is >= 2020 and <= 2100 ? (DateTime.SpecifyKind(local.AddHours(3), DateTimeKind.Utc), true) : (null, false);
    }

    /// <summary>Confere e grava as regras. Devolve o erro, se houver.</summary>
    private static async Task<string?> ApplyRulesAsync(FruviDbContext db, Coupon cp, CouponRules r, CancellationToken ct)
    {
        if (new[] { r.MaxUses, r.MaxPerCustomer, r.MaxPerPeriod }.Any(n => n is <= 0 or > 1_000_000)) return "Limite de uso precisa ser 1 ou mais (vazio = sem limite).";
        if (r.MaxPerPeriod is not null && r.Period is not ("day" or "week" or "month")) return "Escolha se o limite é por dia, semana ou mês.";
        if (r.MaxDiscount is <= 0m or > 100_000m) return "Desconto máximo inválido.";
        if (r.ReturnRule is not (null or "" or Coupon.ReturnOnRefund or Coupon.ReturnNever)) return "Regra de devolução inválida.";
        var (start, startOk) = Local(r.StartsAt);
        var (end, endOk) = Local(r.EndsAt);
        if (!startOk || !endOk) return "Data inválida.";
        if (start is not null && end is not null && end <= start) return "O encerramento precisa ser depois do início.";
        string[] Clean(string[]? list) => (list ?? []).Select(x => x.Trim()).Where(x => x.Length is > 0 and <= 80 && !x.Contains(',')).Distinct(StringComparer.OrdinalIgnoreCase).Take(300).ToArray();
        string[] only = Clean(r.ProductIds), except = Clean(r.ExcludedIds), categories = Clean(r.Categories), all = [.. only, .. except];
        var known = await db.Products.AsNoTracking().Where(p => all.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        if (all.Except(known, StringComparer.OrdinalIgnoreCase).Any()) return "Há produto que não existe mais no catálogo.";
        if (only.Intersect(except, StringComparer.OrdinalIgnoreCase).Any()) return "O mesmo produto está como incluído e excluído.";
        (cp.MaxUses, cp.MaxPerCustomer, cp.MaxPerPeriod, cp.Period) = (r.MaxUses, r.MaxPerCustomer, r.MaxPerPeriod, r.MaxPerPeriod is null ? "" : r.Period!);
        (cp.MaxDiscount, cp.StartsAtUtc) = (r.MaxDiscount, start);
        if (end is not null) cp.ExpiresAtUtc = end;
        (cp.CategoriesCsv, cp.ProductIdsCsv, cp.ExcludedIdsCsv) = (string.Join(',', categories), string.Join(',', only), string.Join(',', except));
        (cp.ExcludePromo, cp.ExcludeBulk, cp.ReturnRule) = (r.ExcludePromo, r.ExcludeBulk, r.ReturnRule ?? "");
        return null;
    }

    public sealed record EvaluateCouponRequest(
        IReadOnlyCollection<CartItemInput> Items,
        string? CouponCode
    );

    public static IEndpointRouteBuilder MapCouponEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/coupons").WithTags("Coupons");
        var admin = app.MapGroup("/api/coupons").WithTags("Coupons").RequireAuthorization("AdminOnly");

        group.MapGet("/", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
        {
            var list = await CouponRewards.AvailableAsync(db, ctx.GetFruviUserId(), DateTime.UtcNow, ct, ctx.IsFruviAdmin());
            list = list.OrderByDescending(c => c.UpdatedAtUtc).ToList();
            return ctx.IsFruviAdmin() ? Results.Ok(list) : Results.Ok(await CouponUsage.ForStoreAsync(db, list, ctx.GetFruviUserId(), DateTime.UtcNow, ct));
        });

        admin.MapGet("/usage", async (HttpContext ctx, FruviDbContext db, CancellationToken ct) =>
            Results.Ok(await CouponUsage.SummaryAsync(db, ctx.Can(Permissions.CostsView) && ctx.Can(Permissions.FinanceView), ct))).RequirePermission(Permissions.CouponsEdit);

        admin.MapPost("/", async (
            UpsertCouponRequest req,
            HttpContext ctx,
            FruviDbContext db,
            IHubContext<FruviHub> hub,
            IPricingEngine pricing,
            CancellationToken ct) =>
        {
            var cleanCode = new string((req.Code ?? string.Empty).Trim().ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
            if (cleanCode.Length is < 3 or > 24) return Results.BadRequest(new { error = "O código do cupom precisa ter de 3 a 24 letras/números." });

            var type = string.IsNullOrWhiteSpace(req.Type) ? "fixed" : req.Type.Trim().ToLowerInvariant();
            if (type is not ("fixed" or "pct" or "shipping"))
                return Results.BadRequest(new { error = "Tipo inválido. Use fixed, pct ou shipping." });

            // Normalize percentage: accept both 15 and 0.15 cleanly
            var normValue = type == "shipping"
                ? 0m
                : type == "pct"
                    // aceita 15 ou 0.15; teto de 90% para nunca zerar o pedido por engano
                    ? Math.Min(0.9m, req.Value >= 1m ? Math.Round(req.Value / 100m, 4) : Math.Max(0m, req.Value))
                    : Math.Max(0m, req.Value);

            if (ChangeReasons.Find(ChangeReasons.Coupon, ChangeReasons.Given(ctx, req.Reason)) is not { } why)
                return ChangeReasons.Missing(ChangeReasons.Coupon);
            db.ChangeReason = why;

            var label = type == "shipping"
                ? "Frete Grátis"
                : type == "pct"
                    ? $"{Math.Round(normValue * 100m)}% OFF"
                    : $"R$ {Math.Round(normValue)} OFF";

            if (!string.IsNullOrWhiteSpace(req.OrigCode) && !req.OrigCode.Equals(cleanCode, StringComparison.OrdinalIgnoreCase))
            {
                var old = await db.Coupons.FirstOrDefaultAsync(c => c.Code == req.OrigCode.ToUpperInvariant(), ct);
                if (old is not null)
                {
                    if (await db.Coupons.AnyAsync(c => c.Code == cleanCode, ct)) return Results.Conflict(new { error = $"Já existe um cupom {cleanCode}." });
                    // mudar o código não zera a contagem nem apaga as regras
                    var renamed = new Coupon { Code = cleanCode };
                    db.Entry(renamed).CurrentValues.SetValues(new Dictionary<string, object?>(db.Entry(old).CurrentValues.Properties.Where(p => p.Name != nameof(Coupon.Code)).Select(p => KeyValuePair.Create(p.Name, db.Entry(old).CurrentValues[p]))));
                    db.Coupons.Add(renamed);
                    db.Coupons.Remove(old);
                    foreach (var use in await db.CouponUses.Where(u => u.Code == old.Code).ToListAsync(ct)) use.Code = cleanCode;
                }
            }

            var cp = db.Coupons.Local.FirstOrDefault(c => c.Code == cleanCode) ?? await db.Coupons.FirstOrDefaultAsync(c => c.Code == cleanCode, ct);
            if (cp is null)
            {
                cp = new Coupon { Code = cleanCode, CreatedAtUtc = DateTime.UtcNow };
                db.Coupons.Add(cp);
            }

            var before = (cp.Type, cp.Value, cp.MinOrder, cp.NoMinimumOk);
            cp.Label = label;
            cp.Type = type;
            cp.Value = normValue;
            cp.MinOrder = Math.Max(0m, req.MinOrder);
            cp.Description = string.IsNullOrWhiteSpace(req.Description) ? "Desconto especial Fruvi" : req.Description.Trim();
            cp.Conditions = string.IsNullOrWhiteSpace(req.Conditions)
                ? (cp.MinOrder > 0 ? $"Pedidos acima de R$ {Math.Round(cp.MinOrder)} · Válido em toda a feira" : "Sem valor mínimo · Entrega das 08h às 13h")
                : req.Conditions.Trim();
            cp.Expires = string.IsNullOrWhiteSpace(req.Expires) ? "Tempo limitado" : req.Expires.Trim();
            if (cp.UserId is null) cp.ExpiresAtUtc = CouponRewards.DeadlineUtc(cp.Expires, Purchasing.PriceListService.Today);
            cp.Active = req.Active;
            if (req.FirstOrderOnly.HasValue) cp.FirstOrderOnly = req.FirstOrderOnly.Value;
            cp.UpdatedAtUtc = DateTime.UtcNow;
            if (req.Rules is { } rules && await ApplyRulesAsync(db, cp, rules, ct) is { } problem) return Results.BadRequest(new { error = problem });
            // já confirmado com o mesmo valor (ou menor) não pergunta de novo; pausado também não, porque não desconta nada
            var known = before.NoMinimumOk && before.Type == "fixed" && before.MinOrder <= 0m && cp.Value <= before.Value;
            cp.NoMinimumOk = OpenCoupon.Is(cp) && (known || req.ConfirmNoMinimum);
            if (OpenCoupon.Is(cp) && cp.Active && !cp.NoMinimumOk) return await NoMinimumAsync(db, pricing, cp, ct);

            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "coupons", code = cp.Code }, ct);
            return Results.Ok(cp);
        }).RequirePermission(Permissions.CouponsEdit);

        admin.MapPatch("/{code}/toggle", async (string code, bool? confirmNoMinimum, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, IPricingEngine pricing, CancellationToken ct) =>
        {
            var key = code.Trim().ToUpperInvariant();
            var cp = await db.Coupons.FirstOrDefaultAsync(c => c.Code == key, ct);
            if (cp is null) return Results.NotFound();
            if (ChangeReasons.Find(ChangeReasons.Coupon, ChangeReasons.Given(ctx, null)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Coupon);
            db.ChangeReason = why;
            cp.Active = !cp.Active;
            if (confirmNoMinimum == true && OpenCoupon.Is(cp)) cp.NoMinimumOk = true;
            if (cp.Active && OpenCoupon.Is(cp) && !cp.NoMinimumOk) return await NoMinimumAsync(db, pricing, cp, ct);
            cp.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "coupons", code = cp.Code, active = cp.Active }, ct);
            return Results.Ok(cp);
        }).RequirePermission(Permissions.CouponsEdit);

        admin.MapDelete("/{code}", async (string code, HttpContext ctx, FruviDbContext db, IHubContext<FruviHub> hub, CancellationToken ct) =>
        {
            var key = code.Trim().ToUpperInvariant();
            var cp = await db.Coupons.FirstOrDefaultAsync(c => c.Code == key, ct);
            if (cp is null) return Results.NotFound();
            if (ChangeReasons.Find(ChangeReasons.Coupon, ChangeReasons.Given(ctx, null)) is not { } why) return ChangeReasons.Missing(ChangeReasons.Coupon);
            db.ChangeReason = why;
            db.Coupons.Remove(cp);
            await db.SaveChangesAsync(ct);
            await hub.PublicChangedAsync(new { area = "coupons", deleted = key }, ct);
            return Results.NoContent();
        }).RequirePermission(Permissions.CouponsEdit);

        group.MapPost("/evaluate", async (
            HttpContext ctx,
            EvaluateCouponRequest req,
            FruviDbContext db,
            IPricingEngine pricing,
            CancellationToken ct) =>
            Results.Ok(await EvaluateWithServerPricesAsync(ctx, req, db, pricing, ct)));

        return app;
    }

    /// <summary>Nada foi salvo: devolve o que esse cupom faria numa compra pequena, para a pessoa decidir.</summary>
    private static async Task<IResult> NoMinimumAsync(FruviDbContext db, IPricingEngine pricing, Coupon cp, CancellationToken ct) =>
        Results.Conflict(new
        {
            error = "Este cupom dá desconto em reais e não tem pedido mínimo. Confira o efeito e confirme, ou coloque um mínimo.",
            code = "no_minimum", coupon = cp.Code, value = cp.Value, impact = await OpenCoupon.ImpactAsync(db, pricing, cp, ct)
        });

    /// <summary>
    /// Prévia de sacola com preços do BANCO (o preço enviado pelo app é ignorado).
    /// Usado por /api/coupons/evaluate e /api/algorithms/price-cart.
    /// </summary>
    internal static async Task<CartEvaluationResult> EvaluateWithServerPricesAsync(
        HttpContext ctx, EvaluateCouponRequest req, FruviDbContext db, IPricingEngine pricing, CancellationToken ct)
    {
        var items = (req.Items ?? []).Where(i => !string.IsNullOrWhiteSpace(i.ProductId)).Take(80).ToList();
        var ids = items.Select(i => i.ProductId.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id) && p.Active).ToListAsync(ct);
        var byId = products.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct);
        var cfg = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();
        var coupons = await CouponRewards.AvailableAsync(db, ctx.GetFruviUserId(), DateTime.UtcNow, ct);

        int? prior = null;
        var uid = ctx.GetFruviUserId();
        if (uid.Length > 0) prior = await FirstPurchase.PriorAsync(db, uid, ct);
        campaigns = FirstPurchase.For(campaigns, prior ?? 0);

        await Fruvi.Api.Pricing.ContributionFloors.ApplyAsync(db, byId.Values, ct);
        var serverItems = items
            .Where(i => byId.ContainsKey(i.ProductId.Trim()))
            .Select(i =>
            {
                var line = pricing.ResolveLinePrice(byId[i.ProductId.Trim()], i.Variant, campaigns);
                return new CartItemInput(i.ProductId.Trim(), Math.Clamp(i.Quantity, 1, 99), line.UnitPrice, line.Label, line.FloorPrice, byId[i.ProductId.Trim()].Category, line.PromoPct > 0, line.BulkPct > 0);
            })
            .ToList();

        // a prévia usa a cidade do endereço principal, como o pedido
        var home = uid.Length == 0 ? null : await db.UserAddresses.AsNoTracking().Where(a => a.UserId == uid).OrderByDescending(a => a.IsDefault).FirstOrDefaultAsync(ct);
        var rate = DeliveryCities.RateOf(DeliveryCities.Of(home));
        return pricing.EvaluateCart(new CartEvaluationRequest(serverItems, req.CouponCode, cfg, coupons, prior,
            await CouponUsage.BlockAsync(db, coupons, req.CouponCode, uid, DateTime.UtcNow, ct), rate.FeeExtra, rate.FreeExtra));
    }
}
