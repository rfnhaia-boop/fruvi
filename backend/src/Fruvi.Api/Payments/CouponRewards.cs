using System.Security.Cryptography;
using System.Text;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

/// <summary>
/// Carteira de cupons do cliente: ninguém começa com cupom, cada um é ganho, é só de quem ganhou,
/// vale uma vez e nenhum passa de 15%. O código sai da pessoa + motivo, então nunca é dado duas vezes.
/// </summary>
public static class CouponRewards
{
    public const int QuietDays = 10;

    /// <summary>Entrega os cupons que a pessoa já mereceu e ainda não recebeu.</summary>
    public static async Task<List<Coupon>> GrantAsync(FruviDbContext db, string userId, DateTime now, CancellationToken ct)
    {
        if (userId.Length == 0 || !await db.UserProfiles.AnyAsync(u => u.Id == userId && u.Role == "customer", ct)) return [];

        var mine = await db.Coupons.Where(c => c.UserId == userId).ToListAsync(ct);
        var orders = await db.Orders.AsNoTracking()
            .Where(o => o.UserId == userId && o.RejectedAtUtc == null && o.PaymentStatus != "expired")
            .Select(o => new { o.Stage, o.CreatedAtUtc })
            .ToListAsync(ct);
        var delivered = orders.Count(o => o.Stage == OrderStage.Entregue);
        var granted = new List<Coupon>();

        void Give(string prefix, string key, string type, decimal value, decimal min, int days, string description)
        {
            var code = prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}|{key}")))[..6];
            if (mine.Any(c => c.Code == code)) return;
            var until = now.AddDays(days);
            var coupon = new Coupon
            {
                Code = code, UserId = userId, Type = type, Value = value, MinOrder = min,
                Label = type == "shipping" ? "Frete Grátis" : $"{Math.Round(value * 100m)}% OFF",
                Description = description,
                Conditions = min > 0 ? $"Pedidos acima de R$ {min:0}" : "Sem valor mínimo",
                Expires = $"Até {until.AddHours(-3):dd/MM}",
                ExpiresAtUtc = until, CreatedAtUtc = now, UpdatedAtUtc = now
            };
            db.Coupons.Add(coupon);
            mine.Add(coupon);
            granted.Add(coupon);
        }

        Give("FRETE", "welcome", "shipping", 0m, 80m, 30, "Presente de boas-vindas");
        if (delivered >= 1) Give("VALE10", "first", "pct", 0.10m, 0m, 7, "Pela sua primeira compra");
        if (delivered >= 3) Give("FRETE", "third", "shipping", 0m, 80m, 15, "Três compras com a gente");

        // Parado: conta da última compra (ou de quando entrou). Um cupom por período parado.
        var since = orders.Count > 0 ? orders.Max(o => o.CreatedAtUtc) : mine.Min(c => c.CreatedAtUtc);
        var waiting = orders.Any(o => o.Stage != OrderStage.Entregue);
        if (!waiting && now - since >= TimeSpan.FromDays(QuietDays))
            Give("VOLTA15", $"quiet|{since:yyyyMMddHHmm}", "pct", 0.15m, 0m, 7, "Saudade de você");

        if (granted.Count > 0)
        {
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // outra chamada gravou o mesmo cupom primeiro
                foreach (var coupon in granted) db.Entry(coupon).State = EntityState.Detached;
                return [];
            }
        }
        return granted;
    }

    /// <summary>Cupons que esta pessoa pode usar agora: os abertos da loja e os dela (dentro do prazo e sem uso).</summary>
    public static async Task<List<Coupon>> AvailableAsync(FruviDbContext db, string userId, DateTime now, CancellationToken ct)
    {
        var list = await db.Coupons.AsNoTracking()
            .Where(c => c.UserId == null || (userId != "" && c.UserId == userId))
            .ToListAsync(ct);
        if (userId.Length == 0) return list;

        // Pedido recusado ou com pagamento vencido devolve o cupom.
        var used = (await db.Orders.AsNoTracking()
            .Where(o => o.UserId == userId && o.AppliedCouponCode != null && o.RejectedAtUtc == null && o.PaymentStatus != "expired")
            .Select(o => o.AppliedCouponCode!)
            .ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return list.Where(c => c.UserId == null || (c.ExpiresAtUtc > now && !used.Contains(c.Code))).ToList();
    }
}
