using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Payments;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Pricing;

/// <summary>
/// Simula uma promoção com o MESMO motor que cobra no checkout (porção, peso, campanha, cupom, piso)
/// e o mesmo motor de resultado do financeiro. Não grava nada.
/// </summary>
public static class PromotionSimulator
{
    public sealed record Item(string? ProductId, string? Label, int Quantity = 1);
    public sealed record Request(List<Item>? Items, decimal? Percent = null, decimal? Amount = null, string? CouponCode = null,
        string? CampaignId = null, bool FreeShipping = false, bool IncludeOrderCosts = false);

    public sealed record Line(string ProductId, string Name, string Label, int Quantity, decimal OriginalPrice, decimal Price, decimal? Cost, decimal? MinimumTotal, bool BelowMinimum);
    public sealed record Money(decimal Goods, decimal Delivery, decimal? Cost, decimal? Fees, decimal? Taxes, decimal? Contribution, decimal? MarginPct);
    public sealed record Result(IReadOnlyList<Line> Lines, Money Before, Money After, decimal Discount, decimal DiscountPct,
        decimal? MaxSupportableDiscountPct, decimal? ExtraQuantityPct, IReadOnlyList<string> Notes, IReadOnlyList<string> Missing);

    public static async Task<(Result? Result, string? Error)> RunAsync(FruviDbContext db, IPricingEngine engine, Request req, CancellationToken ct)
    {
        if (req.Items is not { Count: > 0 and <= 30 }) return (null, "Escolha de 1 a 30 produtos.");
        if (req.Percent is < 0 or > 90) return (null, "Desconto entre 0% e 90%.");
        if (req.Amount is < 0 or > 100_000) return (null, "Valor de desconto inválido.");
        if (req.Amount is > 0 && !string.IsNullOrWhiteSpace(req.CouponCode)) return (null, "Use o desconto em reais ou o cupom: o checkout aplica um só.");

        var context = await PricingContext.LoadAsync(db, ct);
        var config = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();
        // o mesmo piso que o pedido aplica quando a trava de margem está ligada
        await ContributionFloors.ApplyAsync(db, context.Products, ct);
        var byId = context.Products.ToDictionary(p => p.Id);
        var items = new List<(Product Product, string Label, int Quantity)>();
        foreach (var i in req.Items)
        {
            if (i.ProductId is null || !byId.TryGetValue(i.ProductId, out var product)) return (null, "Produto não encontrado.");
            items.Add((product, i.Label ?? product.Unit, Math.Clamp(i.Quantity, 1, 100)));
        }

        var campaigns = context.Campaigns.ToList();
        if (!string.IsNullOrWhiteSpace(req.CampaignId))
        {
            var one = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == req.CampaignId, ct);
            if (one is null) return (null, "Campanha não encontrada.");
            one.Active = true;
            campaigns = [one];
        }
        if (req.Percent is > 0)
            campaigns.Add(new Campaign { Id = "simulacao", Active = true, DiscountPct = req.Percent.Value, ProductIdsCsv = string.Join(",", items.Select(i => i.Product.Id)) });

        var coupons = await db.Coupons.AsNoTracking().Where(c => c.UserId == null && (c.ExpiresAtUtc == null || c.ExpiresAtUtc > DateTime.UtcNow)).ToListAsync(ct);
        var code = req.CouponCode;
        if (req.Amount is > 0)
        {
            code = "SIMULACAO";
            coupons.Add(new Coupon { Code = code, Type = "fixed", Value = req.Amount.Value, Active = true });
        }

        var notes = new List<string>();
        var lines = new List<(Line Line, decimal Units, CartItemInput Cart, decimal Lowest)>();
        // uma campanha enorme esbarra no teto do próprio checkout: é o máximo que ele desconta
        var ceiling = new[] { new Campaign { Id = "teto", Active = true, DiscountPct = 90m, ProductIdsCsv = string.Join(",", items.Select(i => i.Product.Id)) } };
        foreach (var (product, label, quantity) in items)
        {
            var priced = engine.ResolveLinePrice(product, label, campaigns);
            var box = CostUnits.IsBox(priced.Label) && product.BoxCost is > 0;
            var units = box ? 1m : CostUnits.PerPortion(product.SaleMode, product.Unit, priced.Label).Units;
            var unitCost = box ? product.BoxCost : product.Cost > 0 ? product.Cost : (decimal?)null;
            var original = box ? priced.UnitPrice : PricingGuard.Cents(product.Price * units);
            var rule = context.RuleFor(product);
            var minimum = box
                ? PricingGuard.Minimum(product.BoxCost, context.Variable, context.Policy.FloorMarkupPct, rule.MinContributionPct).Price
                : context.MinimumFor(product, rule).Price * units;
            var line = new Line(product.Id, product.Name, priced.Label, quantity, original * quantity, priced.UnitPrice * quantity,
                unitCost * (box ? 1m : units) * quantity, minimum * quantity, false);
            var lowest = engine.ResolveLinePrice(product, label, ceiling).UnitPrice * quantity;
            lines.Add((line, units * quantity, new CartItemInput(product.Id, quantity, priced.UnitPrice, priced.Label, priced.FloorPrice, product.Category, priced.PromoPct > 0, priced.BulkPct > 0), lowest));
        }

        // os mesmos limites de uso do checkout: cupom esgotado, ou que ainda não começou, não desconta nada
        var now = DateTime.UtcNow;
        var chosen = code == "SIMULACAO" ? null : coupons.FirstOrDefault(c => c.Code.Equals(code?.Trim(), StringComparison.OrdinalIgnoreCase));
        var blocked = chosen is null ? null : await CouponUsage.BlockAsync(db, chosen, "", now, ct);
        var eval = engine.EvaluateCart(new CartEvaluationRequest(lines.Select(l => l.Cart).ToList(), code, config, coupons, null, blocked));
        var applied = eval.CouponValid ? coupons.FirstOrDefault(c => c.Code.Equals(eval.AppliedCouponCode, StringComparison.OrdinalIgnoreCase)) : null;
        if (chosen is not null && blocked is null)
        {
            if (chosen.MaxPerCustomer is { } each) notes.Add(each == 1 ? "Cada cliente usa este cupom uma vez." : $"Cada cliente usa este cupom até {each} vezes.");
            if (chosen.FirstOrderOnly) notes.Add("Vale só na primeira compra do cliente.");
            if (await CouponUsage.RemainingAsync(db, chosen, now, ct) is { } left)
                notes.Add($"Ainda {(left == 1 ? "resta 1 uso" : $"restam {left} usos")}: numa sacola como esta, até R$ {(eval.CouponDiscount * left).ToString("0.00", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} de desconto no total.");
        }
        if (!string.IsNullOrWhiteSpace(code) && eval.CouponMessage is { } message && code != "SIMULACAO") notes.Add(message);

        var subtotal = lines.Sum(l => l.Line.Price);
        var cartDiscount = eval.AutoDiscount + eval.CouponDiscount;
        var goods = subtotal - cartDiscount;
        var originalGoods = lines.Sum(l => l.Line.OriginalPrice);
        // o desconto da sacola é repartido como no pedido: cupom só nos itens em que ele vale
        var shares = DiscountShares.Split(lines.Select(l => l.Line.Price).ToList(), eval.AutoDiscount, eval.CouponDiscount, applied is null ? null : i => FruviPricingEngine.Eligible(applied, lines[i].Cart));
        var final = lines.Select((l, i) =>
        {
            var price = PricingGuard.Cents(l.Line.Price - shares[i]);
            return l.Line with { Price = price, BelowMinimum = l.Line.MinimumTotal is { } m && price < m - 0.005m };
        }).ToList();

        var minOrder = config.MinOrderForFreeShipping > 0 ? config.MinOrderForFreeShipping : 150m;
        var delivery = req.IncludeOrderCosts && !req.FreeShipping && !eval.FreeShipping ? eval.DeliveryFee : 0m;
        var originalDelivery = req.IncludeOrderCosts && originalGoods < minOrder ? config.StandardDeliveryFee : 0m;

        var missing = new List<string>();
        var allUnits = lines.Sum(l => l.Units);
        var allCosts = final.All(l => l.Cost is not null);
        Money Account(decimal goodsValue, decimal deliveryValue)
        {
            var v = context.Variable;
            var total = goodsValue + deliveryValue;
            var cost = allCosts ? final.Sum(l => l.Cost!.Value) : (decimal?)null;
            var packaging = req.IncludeOrderCosts ? context.Policy.PackagingPerOrder : goodsValue * v.PackagingPct / 100m;
            var logistics = req.IncludeOrderCosts ? context.Policy.LogisticsPerOrder : goodsValue * v.LogisticsPct / 100m;
            var r = new ProfitabilityEngine().Evaluate(new OrderEconomics
            {
                Lines = [new EconomicLine(1, "", "", goodsValue, 0m, cost, true, 1m)],
                Total = total, DeliveryFee = deliveryValue, FeePct = v.FeePct, TaxPct = v.TaxPct,
                PackagingEstimate = packaging, LogisticsEstimate = logistics, OtherCostPerUnit = v.OtherPerUnit * allUnits
            });
            var absent = r.Missing.Concat(cost is null ? ["custo da mercadoria"] : []).Distinct().ToList();
            missing.AddRange(absent);
            var contribution = absent.Count == 0 ? r.Contribution.Value : null;
            return new Money(PricingGuard.Cents(goodsValue), deliveryValue, cost is { } c ? PricingGuard.Cents(c) : null, r.PaymentFee.Value, r.Taxes.Value,
                contribution, contribution is { } k && total > 0 ? PricingGuard.Cents(k * 100m / total) : null);
        }

        var before = Account(originalGoods, originalDelivery);
        var after = Account(goods, delivery);
        var discount = PricingGuard.Cents(originalGoods - goods);
        var appliedPct = originalGoods > 0 ? PricingGuard.Cents(discount * 100m / originalGoods) : 0m;
        if (req.Percent is > 0 && appliedPct + 0.5m < req.Percent) notes.Add("O desconto foi limitado pelo piso do checkout: a loja não cobra menos que isso.");
        if (req.Amount is > 0 && eval.CouponDiscount < req.Amount) notes.Add($"Dos R$ {req.Amount:0.00}, o checkout aplica R$ {eval.CouponDiscount:0.00}.");
        if (final.Any(l => l.BelowMinimum)) notes.Add("Há item abaixo do mínimo protegido.");
        if (after.Contribution is < 0) notes.Add("Esta promoção dá prejuízo.");
        // o máximo sustentável é o menor entre o que o checkout desconta e o que o mínimo protegido aguenta
        var lowestPossible = final.All(l => l.MinimumTotal is not null)
            ? lines.Sum(l => Math.Max(l.Lowest, l.Line.MinimumTotal!.Value)) : (decimal?)null;

        return (new Result(final, before, after, discount, appliedPct,
            lowestPossible is { } lp && originalGoods > 0 ? Math.Max(0m, PricingGuard.Cents((originalGoods - lp) * 100m / originalGoods)) : null,
            PricingGuard.ExtraQuantityPct(before.Contribution, after.Contribution), notes, missing.Distinct().ToList()), null);
    }

    public sealed record Portion(string Label, decimal Price, decimal? Cost, decimal? Contribution, decimal? MarginPct, decimal? PriceWithBestCoupon, decimal? MarginWithCouponPct, string? Coupon, bool BelowMinimum);

    /// <summary>Todas as porções do produto como a loja cobra hoje, com o melhor cupom aberto por cima.</summary>
    public static async Task<IReadOnlyList<Portion>?> PortionsAsync(FruviDbContext db, IPricingEngine engine, string productId, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null) return null;
        var labels = product.SaleMode == "kg" && product.Unit.Trim() == "1 kg"
            ? new List<string>(product.SmallPortionsG().Where(g => g < 500).Select(g => $"{g}g")) { "500g", "1 kg", "2 kg", "3 kg", "5 kg", "10 kg", "15 kg" }
            : [product.Unit];
        if (product.BoxCost is > 0) labels.Add("Caixa fechada");
        var codes = await db.Coupons.AsNoTracking().Where(c => c.UserId == null && c.Active && c.Type != "shipping" && (c.ExpiresAtUtc == null || c.ExpiresAtUtc > DateTime.UtcNow)).Select(c => c.Code).ToListAsync(ct);
        var list = new List<Portion>();
        foreach (var label in labels)
        {
            var (plain, error) = await RunAsync(db, engine, new Request([new Item(productId, label)]), ct);
            if (plain is null) continue;
            (Result Result, string Code)? best = null;
            foreach (var code in codes)
            {
                var (with, _) = await RunAsync(db, engine, new Request([new Item(productId, label)], CouponCode: code), ct);
                if (with is not null && with.After.Goods < (best?.Result.After.Goods ?? plain.After.Goods)) best = (with, code);
            }
            var line = plain.Lines[0];
            list.Add(new Portion(label, line.Price, line.Cost, plain.After.Contribution, plain.After.MarginPct,
                best?.Result.After.Goods, best?.Result.After.MarginPct, best?.Code, line.BelowMinimum || (best?.Result.Lines[0].BelowMinimum ?? false)));
        }
        return list;
    }
}
