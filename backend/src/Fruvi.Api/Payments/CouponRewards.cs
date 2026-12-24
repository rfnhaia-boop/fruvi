using System.Security.Cryptography;
using System.Text;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

/// <summary>
/// Carteira de cupons do cliente: cada um é ganho, é só de quem ganhou, vale uma vez e nenhum passa de 15%.
/// O valor mínimo segue a regra da casa (HouseRules): 10% a partir de R$ 250, até 15% a partir de R$ 400. O código sai da pessoa + motivo, então nunca é dado duas vezes.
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
                Label = type == "shipping" ? "Frete Grátis" : $"{(value >= 0.15m ? "Até " : "")}{Math.Round(value * 100m)}% OFF",
                Description = description,
                Conditions = min > 0 ? $"Pedidos a partir de R$ {min:0}" : "Sem valor mínimo",
                Expires = $"Até {until.AddHours(-3):dd/MM}",
                ExpiresAtUtc = until, CreatedAtUtc = now, UpdatedAtUtc = now
            };
            db.Coupons.Add(coupon);
            mine.Add(coupon);
            granted.Add(coupon);
        }

        // sem cupom de frete: abaixo de R$ 150 a entrega é cobrada, acima ela já é grátis para todos
        if (delivered >= 1) Give("VALE10", "first", "pct", 0.10m, 250m, 7, "Pela sua primeira compra");

        // Parado há dez dias desde a última compra: um cupom por período. Quem nunca comprou já tem o da primeira compra.
        if (orders.Count > 0 && orders.All(o => o.Stage == OrderStage.Entregue) && orders.Max(o => o.CreatedAtUtc) is var last && now - last >= TimeSpan.FromDays(QuietDays))
            Give("VOLTA15", $"quiet|{last:yyyyMMddHHmm}", "pct", 0.15m, 400m, 7, "Saudade de você");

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

    /// <summary>
    /// Data escrita no campo "Validade" ("Até 25/12", "31/01/2027") vira prazo de verdade: vale até o fim daquele dia, no horário de Brasília.
    /// Texto sem data ("Até domingo", "Tempo limitado") continua só um selo.
    /// </summary>
    public static DateTime? DeadlineUtc(string? text, DateOnly today)
    {
        var iso = System.Text.RegularExpressions.Regex.Match(text ?? "", @"\b(\d{4})-(\d{1,2})-(\d{1,2})\b");
        var br = System.Text.RegularExpressions.Regex.Match(text ?? "", @"(?<!\d)(\d{1,2})/(\d{1,2})(?:/(\d{4}|\d{2}))?(?![\d/])");
        int year, month, day;
        if (iso.Success) (year, month, day) = (int.Parse(iso.Groups[1].Value), int.Parse(iso.Groups[2].Value), int.Parse(iso.Groups[3].Value));
        else if (br.Success)
        {
            (day, month) = (int.Parse(br.Groups[1].Value), int.Parse(br.Groups[2].Value));
            year = br.Groups[3].Success ? int.Parse(br.Groups[3].Value) + (br.Groups[3].Length == 2 ? 2000 : 0) : today.Year;
        }
        else return null;
        if (year is < 2000 or > 2100 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        var date = new DateOnly(year, month, day);
        // "até 05/01" escrito em dezembro é o janeiro que vem
        if (br.Success && !iso.Success && !br.Groups[3].Success && date < today.AddDays(-60)) date = date.AddYears(1);
        return DateTime.SpecifyKind(date.AddDays(1).ToDateTime(new TimeOnly(3, 0)), DateTimeKind.Utc);
    }

    /// <summary>Cupons que esta pessoa pode usar agora: os abertos da loja e os dela (dentro do prazo e sem uso). O painel pede também os vencidos.</summary>
    public static async Task<List<Coupon>> AvailableAsync(FruviDbContext db, string userId, DateTime now, CancellationToken ct, bool includeExpired = false)
    {
        var list = await db.Coupons.AsNoTracking()
            .Where(c => (c.UserId == null && (includeExpired || c.ExpiresAtUtc == null || c.ExpiresAtUtc > now)) || (userId != "" && c.UserId == userId))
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
