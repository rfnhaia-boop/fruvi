using Fruvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fruvi.Infrastructure.Persistence;

/// <summary>
/// Regras de venda decididas pelo fundador em 23/12/2026. Entram uma vez em cada banco (HouseRulesVersion);
/// depois disso vale o que a equipe mudar no painel. A trava de 20% é a exceção: confere em toda subida.
/// </summary>
public static class HouseRules
{
    public const int Version = 1;
    public const decimal MinOrder = 80m, CouponFrom = 150m;

    /// <summary>Quanto maior a compra, maior o cupom. Um por pedido.</summary>
    public static readonly (string Code, decimal Value, decimal From, string Label)[] Ladder =
        [("CUPOM5", 0.05m, 150m, "5% OFF"), ("CUPOM10", 0.10m, 250m, "10% OFF"), ("CUPOM15", 0.15m, 400m, "Até 15% OFF")];

    public static async Task ApplyAsync(FruviDbContext db, ILogger? log, CancellationToken ct)
    {
        await LockPricesAsync(db, log, ct);
        var cfg = db.AppConfigSettings.Local.OrderBy(x => x.Id).FirstOrDefault() ?? await db.AppConfigSettings.OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (cfg is null || cfg.HouseRulesVersion >= Version) return;

        cfg.MinOrderValue = MinOrder;
        foreach (var policy in await db.CommercialPolicies.Where(p => p.FloorMarkupPct < Product.MinMarkupPct).ToListAsync(ct))
            policy.FloorMarkupPct = Product.MinMarkupPct;

        await db.Coupons.LoadAsync(ct);
        // cupom aberto já existente entra na regra; o que a pessoa ganhou antes vale como foi prometido a ela
        foreach (var c in db.Coupons.Local.Where(c => c.UserId is null && c.MinOrder < CouponFrom).ToList())
        {
            // a partir de R$ 150 a entrega já é grátis: abaixo disso o cupom só entregava o frete
            if (c.Type == "shipping") { c.Active = false; continue; }
            c.MinOrder = CouponFrom;
            c.Conditions = c.FirstOrderOnly ? "Primeira compra a partir de R$ 150" : "Pedidos a partir de R$ 150";
            if (c.Type == "pct" && c.Value >= 0.15m && !c.Label.StartsWith("Até", StringComparison.OrdinalIgnoreCase)) c.Label = "Até " + c.Label;
            c.UpdatedAtUtc = DateTime.UtcNow;
        }
        foreach (var (code, value, from, label) in Ladder)
            if (!db.Coupons.Local.Any(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase)))
                db.Coupons.Add(new Coupon
                {
                    Code = code, Type = "pct", Value = value, MinOrder = from, Label = label, Active = true,
                    Description = "Quanto maior a compra, maior o desconto", Conditions = $"Pedidos a partir de R$ {from:0}", Expires = "Sem prazo"
                });
        cfg.HouseRulesVersion = Version;
        cfg.UpdatedAtUtc = DateTime.UtcNow;
        log?.LogInformation("Regras da casa: pedido mínimo de R$ {Min} e cupons a partir de R$ {From}.", MinOrder, CouponFrom);
    }

    /// <summary>Produto que já estava abaixo da trava sobe para o menor preço permitido, com registro no histórico.</summary>
    private static async Task LockPricesAsync(FruviDbContext db, ILogger? log, CancellationToken ct)
    {
        await db.Products.LoadAsync(ct);
        foreach (var p in db.Products.Local.Where(p => p.Price > 0m && p.Price < Product.LowestPrice(p.Cost)).ToList())
        {
            var (before, lowest) = (p.Price, Product.LowestPrice(p.Cost));
            if (db.Entry(p).State != EntityState.Added)
                db.PriceHistory.Add(new PriceHistoryEntry { ProductId = p.Id, PreviousPrice = before, NewPrice = lowest, Cost = p.Cost, By = "sistema", Reason = "Trava de 20%", Origin = "trava" });
            p.Price = lowest;
            p.MarkupPct = Math.Round((lowest / p.Cost - 1m) * 100m, 2, MidpointRounding.AwayFromZero);
            p.UpdatedAtUtc = DateTime.UtcNow;
            log?.LogInformation("Trava de 20%: {Product} subiu para o menor preço permitido.", p.Id);
        }
    }
}
