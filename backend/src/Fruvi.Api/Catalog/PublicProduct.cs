using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;

namespace Fruvi.Api.Catalog;

/// <summary>O produto como o cliente recebe: só o que serve para escolher e comprar. Custo, margem, fornecedor, estoque exato e folga real de desconto ficam no servidor.</summary>
public static class PublicProduct
{
    public static object View(Product p, int discountCap, string? searchTerms = null) => new
    {
        p.Id, p.Category, p.Name, p.ImgKey, p.CustomImageUrl, p.Unit, p.SaleMode, MinPortionG = p.MinPortionG > 0 ? p.MinPortionG : (int?)null, p.Price, p.Badge, p.Note,
        Active = p.Active && !Supply.Out(p, DateTime.UtcNow), // acabou: some da loja
        Consult = p.Active && Supply.StateOf(p, DateTime.UtcNow) == Supply.Consult ? true : (bool?)null, // aparece, mas só compra depois de a equipe confirmar
        Stock = Supply.Out(p, DateTime.UtcNow) ? 0 : 1, // 1 = tem, 0 = acabou; o número é só da equipe
        p.Description, p.IsSeasonalPeak, p.RefPrice,
        MaxOffPct = Math.Min(p.MaxOffPct, discountCap),
        HoldPct = p.HoldPct > 0 ? p.HoldPct : (int?)null, // quanto o item segura do cupom; só vai quando existe
        p.UpdatedAtUtc,
        SearchTerms = string.IsNullOrEmpty(searchTerms) ? null : searchTerms
    };

    /// <summary>
    /// O maior desconto que as promoções de hoje conseguem dar em cada produto (peso ou campanha, mais cupom, mais desconto automático).
    /// A loja só precisa saber a trava até aqui: acima disso o preço na tela seria o mesmo, e a folga verdadeira entregaria a margem.
    /// </summary>
    /// <param name="price">Preço do produto; sem ele, cupom fixo sem pedido mínimo conta como capaz de levar tudo.</param>
    public delegate int Cap(string id, decimal price = 0m);

    /// <summary>A trava do produto, contando que a menor compra dele pode ser menor que meio quilo.</summary>
    public static int For(this Cap cap, Product p) => cap(p.Id, p.SmallPortionsG().FirstOrDefault() is > 0 and var g ? p.Price * g / 500m : p.Price);

    public static Cap DiscountCaps(IEnumerable<Campaign> campaigns, IEnumerable<Coupon> coupons, decimal autoDiscountPct)
    {
        static decimal Share(decimal pct) => Math.Clamp(pct, 0m, 100m) / 100m;
        var active = coupons.Where(c => c.Active).ToList();
        var coupon = active.Select(c => c.Type switch
        {
            "pct" => Math.Clamp(c.Value, 0m, 1m), // o cupom guarda 15% como 0,15
            // valor fixo: pesa mais no menor pedido em que ele vale
            "fixed" when c.MinOrder > 0m => Math.Min(1m, c.Value / c.MinOrder),
            _ => 0m
        }).DefaultIfEmpty(0m).Max();
        // sem pedido mínimo, a menor compra possível é meia porção do próprio produto
        var open = active.Where(c => c.Type == "fixed" && c.MinOrder <= 0m).Select(c => Math.Min(c.Value, c.MaxDiscount ?? c.Value)).DefaultIfEmpty(0m).Max();
        var byProduct = campaigns.Where(c => c.Active && c.DiscountPct > 0m)
            .SelectMany(c => c.ProductIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(id => (id, c.DiscountPct)))
            .GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.Max(x => x.DiscountPct));
        return (id, price) =>
        {
            var best = open <= 0m ? coupon : Math.Max(coupon, price > 0m ? Math.Min(1m, open / (price * 0.5m)) : 1m);
            var after = (1m - best) * (1m - Share(autoDiscountPct));
            // com cupom ou desconto automático, a loja soma a folga da sacola: precisa saber até o que cada item pode ceder
            var least = after < 1m ? FruviPricingEngine.CouponRoomPct : 0m;
            var promo = Share(Math.Max(FruviPricingEngine.BulkMaxOffPct, byProduct.GetValueOrDefault(id)));
            // um ponto de sobra cobre o arredondamento de centavos
            return (int)Math.Max(least, Math.Min(100m, Math.Ceiling((1m - (1m - promo) * after) * 100m) + 1m));
        };
    }
}
