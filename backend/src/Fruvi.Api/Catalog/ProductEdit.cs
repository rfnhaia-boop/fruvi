using Fruvi.Api.Orders;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Catalog;

/// <summary>
/// Uma edição da equipe com preço, estoque e "à venda" juntos: grava tudo ou nada, na mesma fila da
/// criação de pedidos. Só o que veio preenchido muda. Quem chama confere as permissões antes.
/// </summary>
public static class ProductEdit
{
    public sealed record Change(decimal? Price = null, decimal? Cost = null, decimal? MarkupPct = null, decimal? Quantity = null, bool? Active = null, string? Reason = null)
    {
        public bool TouchesPrice => Price is not null || Cost is not null || MarkupPct is not null;
        public bool TouchesStock => Quantity is not null || Active is not null;
    }

    public static Task<Product?> ApplyAsync(FruviDbContext db, string id, Change change, string reasonLabel, IPricingEngine pricing, CancellationToken ct) =>
        OrderTransaction.RunAsync<Product?>(db, OrderTransaction.Create, async () =>
        {
            var prod = await db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (prod is null) return null;
            await db.Entry(prod).ReloadAsync(ct);
            if (change.TouchesPrice)
            {
                if (change.Cost is { } cost) prod.Cost = Math.Max(0m, cost);
                if (change.MarkupPct is { } markup) prod.MarkupPct = Math.Max(0m, markup);
                prod.Price = change.Price is > 0m ? Math.Round(change.Price.Value, 2, MidpointRounding.AwayFromZero) : pricing.CalculateRetailPrice(prod.Cost, prod.MarkupPct);
                prod.MarkupPct = Fruvi.Algorithms.Pricing.PricingGuard.StoredMarkup(prod.Price, prod.Cost, prod.MarkupPct);
            }
            if (change.Quantity is { } quantity) StockControl.Set(prod, quantity);
            if (change.Active is { } active) prod.Active = active;
            if (change.Active == true) await CatalogService.ClearStateAsync(db, id, ct);
            prod.UpdatedAtUtc = DateTime.UtcNow;
            db.ChangeReason = reasonLabel;
            await db.SaveChangesAsync(ct);
            return prod;
        }, ct);
}
