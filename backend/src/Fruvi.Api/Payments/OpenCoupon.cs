using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Api.Pricing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

/// <summary>
/// Cupom de valor fixo sem pedido mínimo: numa compra pequena o desconto pode levar quase tudo.
/// Os que já existem continuam valendo; criar, mudar ou ligar um assim pede confirmação de quem viu a conta.
/// </summary>
public static class OpenCoupon
{
    public static bool Is(Coupon c) => c.Type == "fixed" && c.MinOrder <= 0m;

    public sealed record Example(string Product, string Label, decimal Price, decimal Discount, decimal Pays);
    /// <param name="Free">Produtos que, comprados sozinhos, saem de graça.</param>
    /// <param name="Unprotected">Produtos sem custo cadastrado: sem custo a margem é desconhecida; o cupom leva no máximo 25% do preço.</param>
    public sealed record Impact(int Products, int Free, int Unprotected, decimal SuggestedMinimum, IReadOnlyList<Example> Examples);

    public static async Task<Impact> ImpactAsync(FruviDbContext db, IPricingEngine engine, Coupon coupon, CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().Where(p => p.Active).ToListAsync(ct);
        await ContributionFloors.ApplyAsync(db, products, ct); // a trava de margem, se ligada, segura aqui como no pedido
        var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active && !c.FirstOrderOnly).ToListAsync(ct);
        var config = await db.AppConfigSettings.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct) ?? new AppConfigSetting();
        var probe = new Coupon { Code = coupon.Code, Type = "fixed", Value = coupon.Value, Active = true, MaxDiscount = coupon.MaxDiscount, CategoriesCsv = coupon.CategoriesCsv, ProductIdsCsv = coupon.ProductIdsCsv,
            ExcludedIdsCsv = coupon.ExcludedIdsCsv, ExcludePromo = coupon.ExcludePromo, ExcludeBulk = coupon.ExcludeBulk };
        var rows = products.Select(p =>
        {
            var line = engine.ResolveLinePrice(p, p.Unit, campaigns);
            var eval = engine.EvaluateCart(new CartEvaluationRequest([new CartItemInput(p.Id, 1, line.UnitPrice, line.Label, line.FloorPrice, p.Category, line.PromoPct > 0, line.BulkPct > 0)], probe.Code, config, [probe], null));
            return (Product: p, line.Label, Price: line.UnitPrice, Discount: eval.CouponDiscount, Pays: line.UnitPrice - eval.AutoDiscount - eval.CouponDiscount);
        }).Where(r => r.Discount > 0m).ToList();
        return new(rows.Count, rows.Count(r => r.Pays <= 0.01m), rows.Count(r => r.Product.Cost <= 0m),
            // com o mínimo em quatro vezes o valor, o cupom nunca passa de 25% do pedido
            Math.Ceiling(coupon.Value * 4m / 5m) * 5m,
            rows.OrderBy(r => r.Price <= 0m ? 1m : r.Pays / r.Price).ThenBy(r => r.Product.Name, StringComparer.Ordinal).Take(3).Select(r => new Example(r.Product.Name, r.Label, r.Price, r.Discount, r.Pays)).ToList());
    }
}
