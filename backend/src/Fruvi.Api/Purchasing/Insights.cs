using System.Text.Json;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Purchasing;

/// <summary>Alteração parcial do cadastro: ausente fica, null limpa. Só os campos desta lista.</summary>
public static class SupplierPatch
{
    public static string? Apply(Supplier s, JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return "Envie os campos.";
        foreach (var p in body.EnumerateObject())
        {
            var v = p.Value;
            var empty = v.ValueKind == JsonValueKind.Null;
            string Text(int max = 120) => empty ? "" : v.ValueKind == JsonValueKind.String ? (v.GetString()!.Trim() is var t && t.Length > max ? t[..max] : v.GetString()!.Trim()) : throw new FormatException();
            decimal? Money() => empty ? null : v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) && d is >= 0 and < 10_000_000 ? d : throw new FormatException();
            try
            {
                switch (p.Name)
                {
                    case "name": s.Name = Text(); break;
                    case "legalName": s.LegalName = Text(); break;
                    case "cnpj": s.Cnpj = Text(20); break;
                    case "code": s.Code = Text(30); break;
                    case "contactName": s.ContactName = Text(); break;
                    case "phone": s.Phone = Text(30); break;
                    case "whatsApp": s.WhatsApp = Text(30); break;
                    case "email": s.Email = Text(); break;
                    case "address": s.Address = Text(200); break;
                    case "boxLocation": s.BoxLocation = Text(60); break;
                    case "serviceDays": s.ServiceDays = Text(80); break;
                    case "orderCutoff": s.OrderCutoff = Text(20); break;
                    case "paymentTerms": s.PaymentTerms = Text(); break;
                    case "notes": s.Notes = Text(1000); break;
                    case "separationBy": s.SeparationBy = Text(10) is "" or "supplier" or "fruvi" ? Text(10) : throw new FormatException(); break;
                    case "deliveryBy": s.DeliveryBy = Text(10) is "" or "supplier" or "fruvi" ? Text(10) : throw new FormatException(); break;
                    case "minOrder": s.MinOrder = Money(); break;
                    case "deliveryCost": s.DeliveryCost = Money(); break;
                    case "separationCost": s.SeparationCost = Money(); break;
                    case "leadTimeDays": s.LeadTimeDays = empty ? null : v.TryGetInt32(out var n) && n is >= 0 and <= 365 ? n : throw new FormatException(); break;
                    case "defaultDiscountPct": s.DefaultDiscountPct = empty ? 0 : Money() is <= 100 and { } pct ? pct : throw new FormatException(); break;
                    case "active": s.Active = v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new FormatException(); break;
                    case "version" or "reason": break;
                    default: return $"Campo desconhecido: {p.Name}.";
                }
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException) { return $"Valor inválido em {p.Name}."; }
        }
        return null;
    }
}

/// <summary>O que aprovar uma tabela causa. Só leitura: pedidos e preços não mudam.</summary>
public static class Impact
{
    public static async Task<object> ForAsync(FruviDbContext db, PriceList list, List<PriceListService.Row> rows, CancellationToken ct)
    {
        var policy = await PriceListService.PolicyAsync(db, ct);
        var changed = rows.Where(r => r.Approvable && r.Product is not null && r.NetCost is not null).ToList();
        var ids = changed.Select(r => r.Product!.Id).ToHashSet();
        var now = DateTime.UtcNow;
        var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Active).ToListAsync(ct);
        var coupons = await db.Coupons.AsNoTracking().Where(c => c.Active && c.UserId == null && (c.ExpiresAtUtc == null || c.ExpiresAtUtc > now)).ToListAsync(ct);
        var couponPct = coupons.Where(c => c.Type == "pct").Select(c => c.Value <= 1 ? c.Value * 100 : c.Value).DefaultIfEmpty(0).Max();
        var sold = await db.OrderLineItems.AsNoTracking().Where(i => ids.Contains(i.ProductId)).GroupBy(i => i.ProductId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        var loss = changed.Where(r => r.CurrentPrice < r.NetCost).ToList();
        var below = changed.Where(r => r.CurrentPrice >= r.NetCost && r.CurrentPrice < PurchasingMath.Floor(r.NetCost!.Value, policy)).ToList();
        object Item(PriceListService.Row r, decimal price) => new { r.Product!.Name, cost = r.NetCost, price = PurchasingMath.R2(price) };
        var campaignRisk = new List<object>();
        foreach (var c in campaigns)
        {
            var inCampaign = c.ProductIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            foreach (var r in changed.Where(r => inCampaign.Contains(r.Product!.Id) && r.CurrentPrice is not null))
            {
                var price = r.CurrentPrice!.Value * (1 - c.DiscountPct / 100m);
                if (price < PurchasingMath.Floor(r.NetCost!.Value, policy)) campaignRisk.Add(new { campaign = c.Title, r.Product!.Name, cost = r.NetCost, price = PurchasingMath.R2(price) });
            }
        }
        var bulk = changed.Where(r => r.Product!.SaleMode == "kg" && r.CurrentPrice is not null && r.CurrentPrice * (1 - FruviBulkMax / 100m) < PurchasingMath.Floor(r.NetCost!.Value, policy));
        return new
        {
            up = changed.Count(r => r.Direction == "up"),
            down = changed.Count(r => r.Direction == "down"),
            loss = loss.Select(r => Item(r, r.CurrentPrice!.Value)),
            belowFloor = below.Select(r => Item(r, r.CurrentPrice!.Value)),
            campaigns = campaignRisk,
            coupons = couponPct <= 0 ? [] : changed.Where(r => r.CurrentPrice * (1 - couponPct / 100m) < r.NetCost).Select(r => Item(r, r.CurrentPrice!.Value * (1 - couponPct / 100m))).ToList(),
            couponPct,
            bulk = bulk.Select(r => Item(r, r.CurrentPrice!.Value * (1 - FruviBulkMax / 100m))),
            soldBefore = sold.Sum(s => s.Count),
            notCalculated = new[] { "Cestas e receitas: a composição fica só dentro do app, então não entram nesta conta. A aba Cestas do painel já mostra o custo novo." }
        };
    }

    private const decimal FruviBulkMax = Fruvi.Algorithms.Services.FruviPricingEngine.BulkMaxOffPct;
}

/// <summary>Consultas prontas e calculadas (nada de IA): histórico, comparação, pendências e respostas.</summary>
public static class Insights
{
    public sealed record Quote(int SupplierId, string Supplier, string ProductId, DateOnly Date, decimal ListPrice, decimal DiscountPct, decimal NetCost,
        string Unit, decimal? BoxNet, decimal? BoxContent, bool HasLoose, int PriceListId);

    /// <summary>A última cotação de cada fornecedor. Cotação não é compra.</summary>
    public static async Task<List<Quote>> QuotesAsync(FruviDbContext db, string? productId, CancellationToken ct)
    {
        var lists = await db.PriceLists.AsNoTracking().Where(l => l.Status != "cancelled").OrderByDescending(l => l.TableDate).ThenByDescending(l => l.Id).Take(120).ToListAsync(ct);
        var wanted = new List<(PriceList List, List<PriceListService.Row> Rows)>();
        var ids = lists.Select(l => l.Id).ToList();
        var relevant = await db.PriceListLines.AsNoTracking().Where(l => ids.Contains(l.PriceListId) && l.ProductId != "" && (productId == null || l.ProductId == productId))
            .Select(l => new { l.PriceListId, l.ProductId }).ToListAsync(ct);
        var suppliers = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var seen = new HashSet<(int, string)>();
        var quotes = new List<Quote>();
        foreach (var list in lists)
        {
            var mine = relevant.Where(r => r.PriceListId == list.Id && !seen.Contains((list.SupplierId, r.ProductId))).Select(r => r.ProductId).ToHashSet();
            if (mine.Count == 0) continue;
            foreach (var row in await PriceListService.EvaluateAsync(db, list, ct))
            {
                if (row.Product is null || row.ListPrice is null || row.NetCost is null || !mine.Contains(row.Product.Id)) continue;
                if (row.Line.Status == "ignored" || row.Flags.Any(f => f is "duplicate" or "unit_mismatch" or "box_without_content")) continue;
                if (!seen.Add((list.SupplierId, row.Product.Id))) continue;
                quotes.Add(new Quote(list.SupplierId, suppliers[list.SupplierId].Name, row.Product.Id, list.TableDate, row.ListPrice.Value, row.DiscountPct,
                    row.NetCost.Value, row.Product.Unit, row.BoxNet, row.BoxContent, row.Line.Price > 0 && row.Line.Unit != "caixa", list.Id));
            }
        }
        return quotes;
    }

    public static async Task<object> HistoryAsync(FruviDbContext db, string productId, CancellationToken ct)
    {
        var rows = await db.ProductCostHistory.AsNoTracking().Where(h => h.ProductId == productId).OrderBy(h => h.Id).ToListAsync(ct);
        var names = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var lists = await db.PriceLists.AsNoTracking().ToDictionaryAsync(l => l.Id, ct);
        var today = PriceListService.Today;
        // custo aprovado (ou editado) e compra efetiva são coisas diferentes
        var approved = rows.Where(h => h.Kind != "purchase").ToList();
        decimal? Average(int days) => approved.Where(h => h.Date >= today.AddDays(-days)).Select(h => h.Cost).ToList() is { Count: > 0 } c ? PurchasingMath.R4(c.Average()) : null;
        var last = approved.LastOrDefault();
        var before = approved.Count > 1 ? approved[^2] : null;
        var quoteLines = await db.PriceListLines.AsNoTracking().Where(l => l.ProductId == productId).ToListAsync(ct);
        var quotes = new List<object>();
        foreach (var line in quoteLines.OrderBy(l => l.Id))
        {
            if (!lists.TryGetValue(line.PriceListId, out var list) || list.Status == "cancelled" || line.Price is null) continue;
            quotes.Add(new { date = list.TableDate, supplier = names.GetValueOrDefault(list.SupplierId, ""), price = line.Price, unit = line.Unit, priceListId = list.Id, status = line.Status });
        }
        return new
        {
            last = last?.Cost, previous = before?.Cost,
            min = approved.Count > 0 ? approved.Min(h => h.Cost) : (decimal?)null,
            max = approved.Count > 0 ? approved.Max(h => h.Cost) : (decimal?)null,
            avg7 = Average(7), avg30 = Average(30), avg90 = Average(90),
            variationPct = last is not null && before is { Cost: > 0 } ? PurchasingMath.R2((last.Cost - before.Cost) / before.Cost * 100) : (decimal?)null,
            entries = rows.Select(h => new
            {
                h.Date, h.AtUtc, h.Kind, h.Cost, h.ListPrice, h.DiscountPct, h.By, h.Reason, supplier = names.GetValueOrDefault(h.SupplierId, ""),
                document = h.PriceListId > 0 && lists.TryGetValue(h.PriceListId, out var l) ? $"tabela nº {l.Id}" + (l.FileName.Length > 0 ? $" · {l.FileName}" : "") : ""
            }),
            quotes
        };
    }

    public static async Task<List<object>> CompareAsync(FruviDbContext db, string? productId, CancellationToken ct)
    {
        var quotes = await QuotesAsync(db, productId, ct);
        var suppliers = await db.Suppliers.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var products = await db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var result = new List<object>();
        foreach (var group in quotes.GroupBy(q => q.ProductId).OrderBy(g => products.GetValueOrDefault(g.Key)))
        {
            var offers = new List<(Quote Quote, object View, bool Complete)>();
            foreach (var q in group.Where(q => suppliers[q.SupplierId].Active).OrderBy(q => q.NetCost))
            {
                var s = suppliers[q.SupplierId];
                var terms = await PriceListService.TermsAsync(db, s, PriceListService.Today, ct);
                var age = PriceListService.Today.DayNumber - q.Date.DayNumber;
                var complete = terms.Delivery is not null && age <= 30;
                offers.Add((q, new
                {
                    q.SupplierId, q.Supplier, q.ListPrice, q.DiscountPct, q.NetCost, q.Unit, q.BoxNet, q.BoxContent, q.Date, minOrder = terms.MinOrder,
                    delivery = s.DeliveryBy, deliveryCost = terms.Delivery, separation = s.SeparationBy, separationCost = terms.Separation, terms = terms.Terms,
                    old = age > 30
                }, complete));
            }
            if (offers.Count == 0) continue;
            string? winner = null, why = null;
            if (offers.Count < 2) why = "Só um fornecedor cotou.";
            else if (offers.Any(o => !o.Complete)) why = "Falta custo de entrega informado, ou há cotação com mais de 30 dias.";
            else if (offers.Any(o => o.Quote.NetCost != offers[0].Quote.NetCost) && offers.All(o => o.Quote.SupplierId == offers[0].Quote.SupplierId || DeliveryKnownZeroOrEqual(o.Quote, offers[0].Quote)))
                winner = offers[0].Quote.Supplier;
            else why = "Preços iguais, ou a entrega muda a conta: compare pelo pedido inteiro.";
            result.Add(new { productId = group.Key, product = products.GetValueOrDefault(group.Key, group.Key), winner, why, offers = offers.Select(o => o.View) });

            bool DeliveryKnownZeroOrEqual(Quote a, Quote b)
            {
                decimal Cost(Quote q) => (suppliers[q.SupplierId].DeliveryCost ?? 0) + (suppliers[q.SupplierId].SeparationCost ?? 0);
                // só é seguro apontar vencedor se o mais barato não cobra mais pela entrega que o outro
                return Cost(b) <= Cost(a);
            }
        }
        return result;
    }

    public static async Task<object> PendingAsync(FruviDbContext db, CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().Where(p => p.Active).OrderBy(p => p.Name).ToListAsync(ct);
        var open = await db.PriceLists.AsNoTracking().Where(l => l.Status == "draft" || l.Status == "partial").Select(l => l.Id).ToListAsync(ct);
        var lines = await db.PriceListLines.AsNoTracking().Where(l => open.Contains(l.PriceListId) && l.ProductId == "" && (l.Status == "pending" || l.Status == "review")).ToListAsync(ct);
        return new
        {
            noCost = products.Where(p => p.Cost <= 0).Select(p => new { p.Id, p.Name }),
            noSupplier = products.Where(p => p.Supplier.Length == 0).Select(p => new { p.Id, p.Name }),
            noImage = products.Where(p => p.ImgKey.Length == 0 && string.IsNullOrEmpty(p.CustomImageUrl)).Select(p => new { p.Id, p.Name }),
            unlinkedLines = lines.Select(l => new { l.PriceListId, l.Id, l.Name, l.Unit, l.Price })
        };
    }

    public static async Task<object> AnswersAsync(FruviDbContext db, CancellationToken ct)
    {
        var today = PriceListService.Today;
        var policy = await PriceListService.PolicyAsync(db, ct);
        var products = await db.Products.AsNoTracking().Where(p => p.Active).ToListAsync(ct);
        var names = products.ToDictionary(p => p.Id, p => p.Name);
        var history = await db.ProductCostHistory.AsNoTracking().Where(h => h.Kind != "purchase").OrderBy(h => h.Id).ToListAsync(ct);
        // variação do custo aprovado de hoje contra o anterior
        var changes = history.GroupBy(h => h.ProductId).Where(g => g.Count() > 1 && names.ContainsKey(g.Key)).Select(g =>
        {
            var all = g.ToList();
            return (Name: names[g.Key], Now: all[^1], Before: all[^2].Cost);
        }).Where(x => x.Before > 0 && x.Now.Cost != x.Before)
          .Select(x => new { x.Name, x.Now.Date, before = x.Before, now = x.Now.Cost, pct = PurchasingMath.R2((x.Now.Cost - x.Before) / x.Before * 100) }).ToList();

        var quotes = await QuotesAsync(db, null, ct);
        var cheapest = quotes.GroupBy(q => q.ProductId).Where(g => g.Count() > 1).Select(g => g.OrderBy(q => q.NetCost).First())
            .GroupBy(q => q.Supplier).Select(g => new { supplier = g.Key, cheapestIn = g.Count() }).OrderByDescending(x => x.cheapestIn).ToList();
        var box = quotes.Where(q => q.BoxNet is not null && q.BoxContent is > 0 && q.HasLoose && names.ContainsKey(q.ProductId) && q.BoxNet / q.BoxContent < q.NetCost)
            .Select(q => new
            {
                name = names[q.ProductId], q.Supplier, perUnitLoose = q.NetCost, perUnitBox = PurchasingMath.R4(q.BoxNet!.Value / q.BoxContent!.Value), q.BoxContent,
                savingPerBox = PurchasingMath.R4(q.BoxContent.Value * q.NetCost - q.BoxNet.Value),
                minDemand = (int)Math.Ceiling(q.BoxNet.Value / q.NetCost)
            }).OrderByDescending(x => x.savingPerBox).ToList();
        var below = products.Where(p => p.Cost > 0 && p.Price < PurchasingMath.Floor(p.Cost, policy))
            .Select(p => new { p.Name, p.Cost, p.Price, floor = PurchasingMath.Floor(p.Cost, policy) }).ToList();
        var review = products.Where(p => p.Cost > 0).Select(p =>
        {
            var quote = quotes.Where(q => q.ProductId == p.Id && q.NetCost == PurchasingMath.R4(p.Cost)).Select(q => (decimal?)q.ListPrice).FirstOrDefault();
            return new { p.Name, p.Price, suggested = quote is { } list ? PurchasingMath.SuggestedSale(list, policy.SurchargeOnListPct) : (decimal?)null };
        }).Where(x => x.suggested is not null && Math.Abs(x.suggested.Value - x.Price) >= 0.01m).ToList();

        return new
        {
            increasedToday = changes.Where(c => c.Date == today && c.pct > 0).OrderByDescending(c => c.pct),
            cheaperToday = changes.Where(c => c.Date == today && c.pct < 0).OrderBy(c => c.pct),
            biggestIncreases = changes.Where(c => c.pct > 0 && c.Date >= today.AddDays(-30)).OrderByDescending(c => c.pct).Take(10),
            competitiveSuppliers = cheapest,
            belowFloor = below,
            boxWorthIt = box,
            priceReview = review,
            notCalculated = new[]
            {
                "Estamos comprando bem? Falta comparar compra efetiva com cotação em volume suficiente.",
                "Quanto aumentou o custo da cesta? A composição das cestas fica só dentro do app, fora do alcance desta conta."
            }
        };
    }
}
