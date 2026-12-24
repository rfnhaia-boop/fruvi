using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Money;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Payments;

/// <summary>O que o cliente precisa saber de um cupom. Limites, contagem e regras internas ficam no servidor.</summary>
public sealed record CouponView(string Code, string Label, string Type, decimal Value, decimal MinOrder, decimal? MaxDiscount, string Description, string Conditions,
    string Expires, DateTime? ExpiresAtUtc, bool Active, bool FirstOrderOnly, string[] Categories, string[] ProductIds, string[] ExcludedIds, bool ExcludePromo, bool ExcludeBulk)
{
    public static CouponView Of(Coupon c) => new(c.Code, c.Label, c.Type, c.Value, c.MinOrder, c.MaxDiscount, c.Description, c.Conditions, c.Expires, c.ExpiresAtUtc, c.Active, c.FirstOrderOnly,
        Coupon.List(c.CategoriesCsv), Coupon.List(c.ProductIdsCsv), Coupon.List(c.ExcludedIdsCsv), c.ExcludePromo, c.ExcludeBulk);
}

/// <summary>Limites de uso. Na criação do pedido roda dentro da trava única, então dois pedidos juntos não passam do limite.</summary>
public static class CouponUsage
{
    public static bool HasRules(Coupon c) => c.StartsAtUtc is not null || c.MaxUses is not null || c.MaxPerCustomer is not null || c.MaxPerPeriod is not null;

    /// <summary>Começo do dia, da semana (segunda) ou do mês, no horário de Brasília.</summary>
    public static DateTime PeriodStart(string period, DateTime nowUtc)
    {
        var day = FinanceRanges.Day(nowUtc);
        day = period switch { "week" => day.AddDays(-((int)day.DayOfWeek + 6) % 7), "month" => new DateOnly(day.Year, day.Month, 1), _ => day };
        return DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(3, 0)), DateTimeKind.Utc);
    }

    /// <summary>Motivo pelo qual o cupom não pode ser usado agora, ou nulo.</summary>
    public static async Task<string?> BlockAsync(FruviDbContext db, Coupon coupon, string userId, DateTime now, CancellationToken ct)
    {
        if (coupon.StartsAtUtc is { } start && start > now) return $"Este cupom começa a valer em {FinanceRanges.Local(start):dd/MM 'às' HH:mm}.";
        if (!HasRules(coupon)) return null;
        // código apagado e criado de novo é outro cupom: os usos antigos não contam
        var uses = db.CouponUses.AsNoTracking().Where(u => u.Code == coupon.Code && u.Counts && u.ReservedAtUtc >= coupon.CreatedAtUtc);
        if (coupon.MaxUses is { } max && await uses.CountAsync(ct) >= max) return "Este cupom já foi todo usado.";
        if (coupon.MaxPerPeriod is { } periodMax)
        {
            var since = PeriodStart(coupon.Period, now);
            if (await uses.CountAsync(u => u.ReservedAtUtc >= since, ct) >= periodMax)
                return coupon.Period switch { "week" => "Este cupom acabou por esta semana.", "month" => "Este cupom acabou por este mês.", _ => "Este cupom acabou por hoje." };
        }
        if (userId.Length > 0 && coupon.MaxPerCustomer is { } mine && await uses.CountAsync(u => u.UserId == userId, ct) >= mine)
            return mine == 1 ? "Você já usou este cupom." : $"Você já usou este cupom {mine} vezes.";
        return null;
    }

    /// <summary>Quantas vezes ainda dá para usar agora, pelo limite total e pelo do período. Nulo = sem limite.</summary>
    public static async Task<int?> RemainingAsync(FruviDbContext db, Coupon coupon, DateTime now, CancellationToken ct)
    {
        var uses = db.CouponUses.AsNoTracking().Where(u => u.Code == coupon.Code && u.Counts && u.ReservedAtUtc >= coupon.CreatedAtUtc);
        int? left = coupon.MaxUses is { } max ? max - await uses.CountAsync(ct) : null;
        if (coupon.MaxPerPeriod is { } periodMax)
        {
            var since = PeriodStart(coupon.Period, now);
            left = Math.Min(left ?? int.MaxValue, periodMax - await uses.CountAsync(u => u.ReservedAtUtc >= since, ct));
        }
        return left is { } n ? Math.Max(0, n) : null;
    }

    /// <summary>Bloqueio do código que a pessoa digitou.</summary>
    public static async Task<string?> BlockAsync(FruviDbContext db, IEnumerable<Coupon> coupons, string? code, string userId, DateTime now, CancellationToken ct) =>
        coupons.FirstOrDefault(c => c.Code.Equals(code?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } coupon ? await BlockAsync(db, coupon, userId, now, ct) : null;

    /// <summary>Carteira do cliente: só o que está ativo e dá para usar agora.</summary>
    public static async Task<List<CouponView>> ForStoreAsync(FruviDbContext db, IEnumerable<Coupon> coupons, string userId, DateTime now, CancellationToken ct)
    {
        var list = new List<CouponView>();
        foreach (var c in coupons.Where(c => c.Active))
            if (await BlockAsync(db, c, userId, now, ct) is null) list.Add(CouponView.Of(c));
        return list;
    }

    /// <param name="Remaining">Quantos ainda podem ser usados; nulo = sem limite.</param>
    /// <param name="Contribution">Soma da margem dos pedidos com custo conhecido. Não diz que o cupom causou essas vendas.</param>
    public sealed record Summary(string Code, int Consumed, int Reserved, int Released, int Cancelled, int? Remaining, int Customers, decimal Revenue, decimal Discount,
        decimal? Contribution, int ContributionOrders);

    public static async Task<List<Summary>> SummaryAsync(FruviDbContext db, bool seesCosts, CancellationToken ct)
    {
        var coupons = await db.Coupons.AsNoTracking().ToListAsync(ct);
        var uses = await db.CouponUses.AsNoTracking().ToListAsync(ct);
        var ids = uses.Where(u => u.State == "consumed").Select(u => u.OrderId).ToList();
        var totals = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id)).Select(o => new { o.Id, o.Total }).ToDictionaryAsync(o => o.Id, o => o.Total, ct);
        var margins = !seesCosts || ids.Count == 0 ? [] : (await FinanceReader.LoadAsync(db, null, "sale", ct)).Where(s => s.CostKnown && s.Result.Contribution.Value is not null && totals.ContainsKey(s.Order.Id))
            .ToDictionary(s => s.Order.Id, s => s.Result.Contribution.Value!.Value);
        var byCode = uses.ToLookup(u => u.Code, StringComparer.OrdinalIgnoreCase);
        return coupons.Select(c =>
        {
            var mine = byCode[c.Code].Where(u => u.ReservedAtUtc >= c.CreatedAtUtc).ToList();
            var consumed = mine.Where(u => u.State == "consumed").ToList();
            var known = consumed.Where(u => margins.ContainsKey(u.OrderId)).ToList();
            return new Summary(c.Code, consumed.Count, mine.Count(u => u.State == "reserved"), mine.Count(u => u.State == "released"), mine.Count(u => u.State == "cancelled"),
                c.MaxUses is { } max ? Math.Max(0, max - mine.Count(u => u.Counts)) : null,
                consumed.Select(u => u.UserId).Distinct().Count(), consumed.Sum(u => totals.GetValueOrDefault(u.OrderId)), consumed.Sum(u => u.Discount),
                seesCosts && known.Count > 0 ? ProfitabilityEngine.Cents(known.Sum(u => margins[u.OrderId])) : null, known.Count);
        }).ToList();
    }
}
