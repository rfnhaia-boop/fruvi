using System.Globalization;
using System.Text.RegularExpressions;
using Fruvi.Algorithms.Models;
using Fruvi.Domain.Entities;

namespace Fruvi.Algorithms.Services;

public interface IPricingEngine
{
    decimal CalculateRetailPrice(decimal cost, decimal markupPct);
    BulkKgTierResult EvaluateBulkKgTier(int weightKg, decimal basePricePerKg);
    CartEvaluationResult EvaluateCart(CartEvaluationRequest request);
    decimal GetCampaignPromoPct(Product product, IReadOnlyCollection<Campaign> campaigns);
    LinePriceResult ResolveLinePrice(Product product, string? variantLabel, IReadOnlyCollection<Campaign> campaigns);
}

/// <summary>
/// Centralized Pricing, Bulk-Kg Progressive Discount, and Coupon Validation Engine.
/// Mirrors and governs the exact rules displayed in the Fruvi Mobile App &amp; Desk.
/// </summary>
public sealed class FruviPricingEngine : IPricingEngine
{
    // Mesmas regras de porção do app (getProductPortions no front).
    public const int KgMin = 3;
    public const int KgMax = 30;
    private static readonly Regex KgLabelRegex = new(@"^(\d{1,2})\s*kg(\s*\(-\d{1,2}%\))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Desconto por peso: 5 kg = 5%, 10 kg = 10%, 15 kg = 15%.
    private static readonly (int MinKg, decimal DiscountPct)[] BulkTiers =
    [
        (5, 5m),
        (10, 10m),
        (15, 15m)
    ];

    /// <summary>Teto do desconto total (promoção + peso) num pedido por peso, sobre o preço cheio.
    /// Promoção maior que isso continua valendo: levar mais nunca fica mais caro por kg.</summary>
    public const decimal BulkMaxOffPct = 15m;

    /// <summary>Quanto (%) do preço cheio um item pode ceder para o cupom da sacola. Produto sem custo ou muito folgado não banca o resto; a loja usa o mesmo número.</summary>
    public const decimal CouponRoomPct = 25m;

    public static decimal BulkTierPct(int kg)
    {
        decimal pct = 0m;
        foreach (var (minKg, tierPct) in BulkTiers)
            if (kg >= minKg) pct = tierPct;
        return pct;
    }

    public decimal CalculateRetailPrice(decimal cost, decimal markupPct)
    {
        if (cost <= 0) return 0m;
        var safeMarkup = Math.Max(0m, markupPct);
        return Math.Round(cost * (1m + (safeMarkup / 100m)), 2, MidpointRounding.AwayFromZero);
    }

    public BulkKgTierResult EvaluateBulkKgTier(int weightKg, decimal basePricePerKg)
    {
        var kg = Math.Max(1, weightKg);
        var basePrice = Math.Max(0m, basePricePerKg);

        decimal activeDiscount = 0m;
        int? nextTierKg = null;
        decimal? nextTierPct = null;

        foreach (var (minKg, pct) in BulkTiers)
        {
            if (kg >= minKg)
            {
                activeDiscount = pct;
            }
            else if (nextTierKg is null)
            {
                nextTierKg = minKg;
                nextTierPct = pct;
            }
        }

        var factor = 1m - (activeDiscount / 100m);
        var finalPerKg = Math.Round(basePrice * factor, 2, MidpointRounding.AwayFromZero);
        var originalTotal = Math.Round(basePrice * kg, 2, MidpointRounding.AwayFromZero);
        var finalTotal = Math.Round(originalTotal * factor, 2, MidpointRounding.AwayFromZero);
        var savings = Math.Max(0m, originalTotal - finalTotal);

        var missingKg = nextTierKg.HasValue ? Math.Max(0, nextTierKg.Value - kg) : 0;
        var progressPct = nextTierKg.HasValue
            ? Math.Clamp((int)Math.Round((kg / (double)nextTierKg.Value) * 100.0), 0, 100)
            : 100;

        return new BulkKgTierResult(
            kg,
            basePrice,
            activeDiscount,
            finalPerKg,
            originalTotal,
            finalTotal,
            savings,
            nextTierKg,
            nextTierPct,
            missingKg,
            progressPct
        );
    }

    public decimal GetCampaignPromoPct(Product product, IReadOnlyCollection<Campaign> campaigns)
    {
        decimal best = 0m;
        foreach (var c in campaigns)
        {
            if (!c.Active || c.DiscountPct <= 0m || string.IsNullOrWhiteSpace(c.ProductIdsCsv)) continue;
            var ids = c.ProductIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (ids.Contains(product.Id, StringComparer.OrdinalIgnoreCase) && c.DiscountPct > best)
                best = c.DiscountPct;
        }
        return Math.Clamp(best, 0m, 90m);
    }

    public LinePriceResult ResolveLinePrice(Product product, string? variantLabel, IReadOnlyCollection<Campaign> campaigns)
    {
        var basePrice = Math.Max(0m, product.Price);
        var promoPct = GetCampaignPromoPct(product, campaigns);
        var effective = promoPct > 0m
            ? Math.Min(basePrice, Math.Max(0.5m, Money(basePrice * (1m - promoPct / 100m))))
            : basePrice;
        var keep = 1m - product.MaxOffPct / 100m;
        effective = Math.Max(effective, Money(basePrice * keep));

        var unit = (product.Unit ?? string.Empty).Trim();
        var rawLabel = (variantLabel ?? string.Empty).Trim();
        // Kits do app mandam "1 kg · Pronta hoje": a parte depois do "·" é o ponto de maturação (info p/ separação).
        var dot = rawLabel.IndexOf('·');
        var portion = (dot >= 0 ? rawLabel[..dot] : rawLabel).Trim();
        var suffix = dot >= 0 ? rawLabel[dot..].Trim() : string.Empty;
        if (portion.Length == 0) portion = unit;

        // Caixa fechada do fornecedor (custo da caixa + margem do produto)
        if (portion.Equals("Caixa fechada", StringComparison.OrdinalIgnoreCase) && product.BoxCost is > 0m)
        {
            var boxPrice = Math.Max(Product.LowestPrice(product.BoxCost.Value), CalculateRetailPrice(product.BoxCost.Value, product.MarkupPct));
            return new LinePriceResult(boxPrice, basePrice, 0m, 1m, rawLabel, true, boxPrice);
        }

        var mult = ResolvePortionMultiplier(product, unit, portion, out var recognized);
        if (!recognized) { portion = unit; mult = 1m; }
        var label = suffix.Length > 0 ? $"{portion} {suffix}" : portion;
        // só o produto cobrado por 1 kg tem pedido por peso; "4 kg" de um produto de 2 kg são duas unidades
        var byWeight = recognized && unit.Equals("1 kg", StringComparison.OrdinalIgnoreCase);
        var nominal = NominalQty(portion, mult, byWeight);
        var bulkPct = byWeight && nominal >= KgMin && KgLabelRegex.IsMatch(portion) ? BulkTierPct((int)nominal) : 0m;
        if (byWeight && nominal >= KgMin && KgLabelRegex.IsMatch(portion))
        {
            // pedido por peso: promoção + desconto por peso param no teto (ou na promoção, se ela for maior)
            var bulkCap = Math.Min(product.MaxOffPct, Math.Max(BulkMaxOffPct, promoPct));
            keep = 1m - bulkCap / 100m;
        }
        var floor = Money(basePrice * nominal * keep);
        var unitPrice = Math.Max(Money(effective * mult), floor);
        floor = Math.Min(unitPrice, Math.Max(floor, Money(basePrice * nominal * (1m - CouponRoomPct / 100m))));
        // item abaixo da margem mínima: o piso dele passa do preço e come a folga do cupom no resto da sacola
        if (product.HoldPct > 0) floor += Money(basePrice * nominal * product.HoldPct / 100m);
        return new LinePriceResult(unitPrice, basePrice, promoPct, mult, label, recognized, floor, bulkPct);
    }

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    // Quantidade "cheia" da porção, sem o desconto embutido no multiplicador (20 kg valem 20, "2 kg" vale 2).
    private static decimal NominalQty(string portion, decimal mult, bool byWeight)
    {
        var m = KgLabelRegex.Match(portion);
        if (byWeight && m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kg) && kg >= KgMin)
            return kg;
        return mult == 1.9m ? 2m : mult;
    }

    private static decimal ResolvePortionMultiplier(Product product, string unit, string portion, out bool recognized)
    {
        recognized = true;
        bool Is(string s) => portion.Equals(s, StringComparison.OrdinalIgnoreCase);
        var sale = string.IsNullOrWhiteSpace(product.SaleMode)
            ? (unit.Contains("kg", StringComparison.OrdinalIgnoreCase) ? "kg" : "un")
            : product.SaleMode.Trim().ToLowerInvariant();

        if (sale != "kg")
        {
            if (Is(unit)) return 1m;
            recognized = false;
            return 1m;
        }

        if (unit.Equals("1 kg", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var grams in product.SmallPortionsG())
                if (Is($"{grams}g")) return grams / 1000m;
            if (Is("500g")) return 0.55m;
            if (Is("1 kg")) return 1m;
            if (Is("2 kg")) return 1.9m;
            var m = KgLabelRegex.Match(portion);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kg)
                && kg is >= KgMin and <= KgMax)
            {
                var pct = BulkTierPct(kg);
                return kg * (1m - pct / 100m);
            }
        }
        else if (unit.Equals("2 kg", StringComparison.OrdinalIgnoreCase))
        {
            if (Is("1 kg")) return 0.55m;
            if (Is("2 kg")) return 1m;
            if (Is("4 kg")) return 1.9m;
        }
        else
        {
            if (Is(unit)) return 1m;
            var family = unit.Equals("1 un", StringComparison.OrdinalIgnoreCase) ? "2 un" : $"2× {unit}";
            if (Is(family)) return 1.9m;
        }

        recognized = false;
        return 1m;
    }

    /// <summary>O cupom vale para esta linha? Lista de categorias e de produtos somam; excluído sempre fica de fora.</summary>
    public static bool Eligible(Coupon c, CartItemInput item)
    {
        bool In(string csv, string? value) => value is not null && Coupon.List(csv).Contains(value, StringComparer.OrdinalIgnoreCase);
        if (In(c.ExcludedIdsCsv, item.ProductId) || c.ExcludePromo && item.OnPromo || c.ExcludeBulk && item.OnBulk) return false;
        return c.CategoriesCsv.Length == 0 && c.ProductIdsCsv.Length == 0 || In(c.CategoriesCsv, item.Category) || In(c.ProductIdsCsv, item.ProductId);
    }

    public CartEvaluationResult EvaluateCart(CartEvaluationRequest request)
    {
        var itemCount = request.Items.Sum(i => Math.Max(0, i.Quantity));
        var subtotal = Money(request.Items.Sum(i => Math.Max(0, i.Quantity) * Math.Max(0m, i.UnitPrice)));

        var minOrder = request.AppConfig.MinOrderForFreeShipping > 0 ? request.AppConfig.MinOrderForFreeShipping : 150m;
        minOrder += Math.Max(0m, request.FreeShippingExtra);
        var metaUnlocked = subtotal >= minOrder;
        var missing = Math.Max(0m, Money(minOrder - subtotal));
        var progressPct = Math.Clamp((int)Math.Round((subtotal / minOrder) * 100m), 0, 100);

        var autoRate = Math.Max(0m, request.AppConfig.AutoDiscountPct) / 100m;
        // Todos os descontos juntos nunca passam do que a sacola tem acima do piso (custo + margem mínima).
        var room = Math.Max(0m, Money(request.Items.Sum(i => Math.Max(0, i.Quantity) * (i.UnitPrice - i.FloorPrice))));
        var autoDiscount = metaUnlocked ? Math.Min(room, Money(subtotal * autoRate)) : 0m;

        string? appliedCode = null;
        bool couponValid = false;
        string? couponMsg = null;
        decimal couponDiscount = 0m;
        bool couponFreeShipping = false;

        if (!string.IsNullOrWhiteSpace(request.CouponCode))
        {
            var code = request.CouponCode.Trim().ToUpperInvariant();
            var cp = request.AvailableCoupons.FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (cp is null)
            {
                couponMsg = "Cupom não encontrado.";
            }
            else if (!cp.Active)
            {
                couponMsg = "Este cupom está pausado no momento.";
            }
            else if (request.CouponBlock is { } block)
            {
                couponMsg = block;
            }
            else if (cp.FirstOrderOnly && request.CustomerPriorOrders is > 0)
            {
                couponMsg = "Este cupom é válido apenas na primeira compra.";
            }
            else if (cp.MinOrder > 0 && subtotal < cp.MinOrder)
            {
                var diff = Money(cp.MinOrder - subtotal);
                couponMsg = $"Faltam R$ {diff:0.00} para atingir o mínimo de R$ {cp.MinOrder:0.00} deste cupom.";
            }
            else if (!request.Items.Any(i => i.Quantity > 0 && Eligible(cp, i)))
            {
                couponMsg = cp.ExcludePromo || cp.ExcludeBulk ? "Este cupom não vale para itens que já estão com desconto." : "Este cupom não vale para os itens da sacola.";
            }
            else
            {
                appliedCode = cp.Code;
                couponValid = true;
                var afterAuto = Math.Max(0m, subtotal - autoDiscount);
                var limit = room - autoDiscount;
                var chosen = request.Items.Where(i => i.Quantity > 0 && Eligible(cp, i)).ToList();
                if (chosen.Count < request.Items.Count(i => i.Quantity > 0) && subtotal > 0)
                {
                    // vale só para parte da sacola: o desconto automático já dado é repartido por igual
                    var part = Money(chosen.Sum(i => i.Quantity * Math.Max(0m, i.UnitPrice)));
                    afterAuto = Math.Max(0m, Money(part - autoDiscount * part / subtotal));
                    limit = Math.Min(limit, Math.Max(0m, Money(chosen.Sum(i => i.Quantity * (i.UnitPrice - i.FloorPrice)))));
                }
                if (cp.Type.Equals("fixed", StringComparison.OrdinalIgnoreCase))
                {
                    couponDiscount = Math.Min(afterAuto, cp.Value);
                    couponMsg = $"Cupom {cp.Code} aplicado (-R$ {couponDiscount:0.00}).";
                }
                else if (cp.Type.Equals("pct", StringComparison.OrdinalIgnoreCase))
                {
                    couponDiscount = Money(afterAuto * Math.Clamp(cp.Value, 0m, 0.9m));
                    couponMsg = $"Cupom {cp.Code} aplicado ({Math.Round(cp.Value * 100)}% OFF).";
                }
                else if (cp.Type.Equals("shipping", StringComparison.OrdinalIgnoreCase))
                {
                    couponFreeShipping = true;
                    couponMsg = $"Cupom {cp.Code} aplicado (Frete Grátis).";
                }

                if (cp.MaxDiscount is { } ceiling && couponDiscount > ceiling)
                {
                    couponDiscount = Math.Max(0m, ceiling);
                    couponMsg = $"Cupom {cp.Code} aplicado (-R$ {couponDiscount:0.00}, o máximo deste cupom).";
                }
                if (couponDiscount > limit)
                {
                    couponDiscount = limit;
                    couponMsg = limit > 0
                        ? $"Cupom {cp.Code} aplicado (-R$ {limit:0.00}, o máximo para estes itens)."
                        : "Os itens da sacola já estão no menor preço: este cupom não muda o valor.";
                }
            }
        }

        var freeShipping = itemCount == 0 || metaUnlocked || couponFreeShipping;
        var deliveryFee = freeShipping ? 0m : Math.Max(0m, request.AppConfig.StandardDeliveryFee) + Math.Max(0m, request.DeliveryFeeExtra);
        var finalTotal = Math.Max(0m, Money(subtotal - autoDiscount - couponDiscount + deliveryFee));

        return new CartEvaluationResult(
            itemCount,
            subtotal,
            minOrder,
            missing,
            progressPct,
            metaUnlocked,
            autoDiscount,
            appliedCode,
            couponValid,
            couponMsg,
            couponDiscount,
            freeShipping,
            deliveryFee,
            finalTotal
        );
    }
}
