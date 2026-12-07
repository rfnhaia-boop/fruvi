using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

/// <summary>Regra unica de "primeira compra", usada pelo cupom e pelas promocoes.</summary>
public static class FirstPurchase
{
    /// <summary>Quantas compras a pessoa ja fez. Pedido recusado ou com pagamento vencido nao conta.</summary>
    public static Task<int> PriorAsync(FruviDbContext db, string userId, CancellationToken ct)
        => db.Orders.CountAsync(o => o.UserId == userId && o.RejectedAtUtc == null && o.PaymentStatus != "expired", ct);

    /// <summary>Tira as promocoes de primeira compra de quem ja comprou.</summary>
    public static List<Campaign> For(IEnumerable<Campaign> campaigns, int priorPurchases)
        => priorPurchases > 0 ? campaigns.Where(c => !c.FirstOrderOnly).ToList() : campaigns.ToList();
}
