using Fruvi.Algorithms.Catalog;
using Fruvi.Api.Money;
using Fruvi.Api.Orders;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Fruvi.Api.Catalog;

/// <summary>Fileiras da página inicial da loja: "Mais vendidos" só com venda de verdade; sem venda suficiente, a escolha da equipe com outro nome.</summary>
public static class Shelves
{
    public const string BestTitle = "Mais vendidos", EditorialTitle = "Seleção da Fruvi";

    // a mesma escolha que já estava fixa na loja; vale até alguém mudar no painel
    private const string FirstEditorial = "banana-prata,tomate-italiano,laranja-pera,batata-comum,cebola-nacional-cx-3,alface-crespa,maca-gala,cenoura,limao,alho-extra-tipo-7";
    private const string FirstPremium = "morango-organico,kiwi-verde,uva-vitoria,ameixa-rubi-mel,manga-palmer,uva-thompson,pera-park,tangerina-murcote";

    public sealed record Best(bool Real, int Orders, IReadOnlyList<BestSellers.Row> Rows);

    public static async Task<Storefront> SettingsAsync(FruviDbContext db, CancellationToken ct) =>
        await db.Storefronts.AsNoTracking().FirstOrDefaultAsync(ct) ?? new Storefront { EditorialIdsCsv = FirstEditorial, PremiumIdsCsv = FirstPremium };

    private static string[] Ids(string csv) => csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();

    /// <summary>Ranking do período. "Real" só quando há pedidos e produtos suficientes para o nome "Mais vendidos" ser verdade.</summary>
    public static async Task<Best> RankAsync(FruviDbContext db, Storefront s, DateTime nowUtc, CancellationToken ct)
    {
        var sold = await SoldQuantities.LightAsync(db, nowUtc.AddDays(-s.BestDays), ct);
        // caixa fechada é compra de atacado: não diz o que as pessoas mais levam para casa
        var rows = BestSellers.Rank(sold.Where(l => l.Measure != "caixa").Select(l => new BestSellers.Sold(l.OrderId, l.ProductId, l.Measure, l.Quantity)), s.BestRank);
        var orders = sold.Where(l => l.Quantity > 0).Select(l => l.OrderId).Distinct().Count();
        return new(orders >= s.BestMinOrders && rows.Count >= 4, orders, rows);
    }

    /// <summary>O que a loja recebe: títulos e códigos, nada de quantidade vendida.</summary>
    public static async Task<object> ForStoreAsync(FruviDbContext db, IMemoryCache cache, IReadOnlyCollection<Product> products, CancellationToken ct)
    {
        var s = await SettingsAsync(db, ct);
        var ready = products.Where(p => p.Active && !Supply.Out(p, DateTime.UtcNow)).Select(p => p.Id).ToHashSet();
        string[] ids = [];
        if (s.BestMode == "auto")
        {
            // a conta das vendas muda devagar: guarda por cinco minutos, por banco e por versão da configuração
            var key = $"shelf:{db.Database.GetConnectionString()}:{s.Version}";
            var ranked = await cache.GetOrCreateAsync(key, async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                return await RankAsync(db, s, DateTime.UtcNow, ct) is { Real: true } best ? best.Rows.Select(r => r.ProductId).ToArray() : [];
            });
            ids = ranked!.Where(ready.Contains).Take(s.BestLimit).ToArray();
        }
        var real = ids.Length >= 4;
        return new
        {
            best = new { title = real ? BestTitle : EditorialTitle, real, ids = real ? ids : Ids(s.EditorialIdsCsv).Where(ready.Contains).Take(s.BestLimit).ToArray() },
            premium = new { title = "Linha premium", ids = Ids(s.PremiumIdsCsv).Where(ready.Contains).ToArray() }
        };
    }

    public sealed record Change(int Version, string? BestMode, string? BestRank, int? BestDays, int? BestMinOrders, int? BestLimit, List<string>? Editorial, List<string>? Premium);

    public static Task<(Storefront? Saved, string? Error, bool Conflict)> SaveAsync(FruviDbContext db, Change c, CancellationToken ct) =>
        OrderTransaction.RunAsync<(Storefront?, string?, bool)>(db, "storefront", async () =>
        {
            if (c.BestMode is not (null or "auto" or "editorial")) return (null, "Escolha entre pelas vendas ou escolha da equipe.", false);
            if (c.BestRank is not (null or "orders" or "kg" or "units")) return (null, "Critério inválido.", false);
            if (c.BestDays is < 7 or > 365) return (null, "O período vai de 7 a 365 dias.", false);
            if (c.BestMinOrders is < 5 or > 1000) return (null, "O mínimo vai de 5 a 1000 pedidos.", false);
            if (c.BestLimit is < 4 or > 20) return (null, "A fileira mostra de 4 a 20 produtos.", false);
            if (c.Editorial?.Count > 30 || c.Premium?.Count > 30) return (null, "Escolha até 30 produtos.", false);
            var known = (await db.Products.AsNoTracking().Select(p => p.Id).ToListAsync(ct)).ToHashSet();
            if ((c.Editorial ?? []).Concat(c.Premium ?? []).FirstOrDefault(id => !known.Contains(id)) is { } missing) return (null, $"Produto não encontrado: {missing}.", false);

            var s = await db.Storefronts.FirstOrDefaultAsync(ct);
            var current = s?.Version ?? 1;
            if (c.Version != current) return (null, "Outra pessoa mudou as vitrines. Recarregue.", true);
            if (s is null) db.Storefronts.Add(s = await SettingsAsync(db, ct));
            s.BestMode = c.BestMode ?? s.BestMode;
            s.BestRank = c.BestRank ?? s.BestRank;
            s.BestDays = c.BestDays ?? s.BestDays;
            s.BestMinOrders = c.BestMinOrders ?? s.BestMinOrders;
            s.BestLimit = c.BestLimit ?? s.BestLimit;
            if (c.Editorial is not null) s.EditorialIdsCsv = string.Join(',', c.Editorial.Distinct());
            if (c.Premium is not null) s.PremiumIdsCsv = string.Join(',', c.Premium.Distinct());
            (s.Version, s.UpdatedBy, s.UpdatedAtUtc) = (current + 1, db.Actor, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            return (s, null, false);
        }, ct);

    /// <summary>Tudo para a tela da equipe: configuração, ranking com os números e as campanhas que de fato dão desconto hoje.</summary>
    public static async Task<object> PanelAsync(FruviDbContext db, CancellationToken ct)
    {
        var s = await SettingsAsync(db, ct);
        var best = await RankAsync(db, s, DateTime.UtcNow, ct);
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        await Pricing.ContributionFloors.ApplyAsync(db, products, ct);
        var byId = products.ToDictionary(p => p.Id);
        var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.DiscountPct > 0).OrderBy(c => c.SortOrder).ToListAsync(ct);
        return new
        {
            settings = new { s.BestMode, s.BestRank, s.BestDays, s.BestMinOrders, s.BestLimit, s.Version, s.UpdatedBy, updatedAtUtc = s.UpdatedBy.Length > 0 ? s.UpdatedAtUtc : (DateTime?)null, editorial = Ids(s.EditorialIdsCsv), premium = Ids(s.PremiumIdsCsv) },
            best = new
            {
                best.Real, best.Orders,
                rows = best.Rows.Take(30).Select(r => new { r.ProductId, name = byId.GetValueOrDefault(r.ProductId)?.Name ?? "Fora do catálogo", r.Orders, r.Quantity, measure = WeightReport.Label(r.Measure), inStore = byId.GetValueOrDefault(r.ProductId) is { Active: true } p && !Supply.Out(p, DateTime.UtcNow) })
            },
            offers = campaigns.Select(c => new
            {
                c.Id, c.Title, c.Active, c.DiscountPct, c.FirstOrderOnly,
                products = Ids(c.ProductIdsCsv).Select(id => (Id: id, Product: byId.GetValueOrDefault(id))).Select(x => new
                {
                    x.Id, name = x.Product?.Name ?? x.Id,
                    // o piso de preço pode comer o desconto: aí não é oferta
                    works = x.Product is { Active: true } p && !Supply.Out(p, DateTime.UtcNow) && p.MaxOffPct > 0
                })
            }),
            products = products.Select(p => new { p.Id, p.Name, p.Unit, p.ImgKey, active = p.Active && !Supply.Out(p, DateTime.UtcNow) })
        };
    }
}
