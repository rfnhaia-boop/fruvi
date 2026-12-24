using System.Globalization;
using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Purchasing;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Money;

/// <summary>Consultas prontas do financeiro. Determinísticas: sem IA, sem adivinhar o que falta.</summary>
public static class FinanceQueries
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    private static string Money(decimal? v) => v is null ? "não calculado" : v.Value.ToString("C", Br);
    private static decimal Cents(decimal v) => ProfitabilityEngine.Cents(v);

    /// <summary>Soma um campo de vários pedidos sem transformar desconhecido em zero.</summary>
    private static Amount Sum(IReadOnlyList<Sale> sales, Func<OrderResult, Amount> pick, int allSales)
    {
        // sem venda nenhuma é zero de verdade; com venda e nenhum custo conhecido, é desconhecido
        if (sales.Count == 0) return allSales == 0 ? Amount.Sure(0m) : Amount.Unknown;
        var values = sales.Select(s => pick(s.Result)).ToList();
        if (values.All(a => a.Value is null)) return Amount.Unknown;
        // se ficou venda de fora (sem custo), o total nunca aparece como confirmado nem só estimado
        var status = sales.Count < allSales || values.Any(a => a.Value is null) ? Certainty.Partial : values.Select(a => a.Status).Aggregate(ProfitabilityEngine.Worst);
        return new Amount(Cents(values.Sum(a => a.Value ?? 0m)), status);
    }

    public sealed record Statement(
        Amount Gross, Amount Discounts, Amount Returns, Amount Taxes, Amount NetRevenue, Amount Cogs, Amount GrossResult,
        Amount PaymentFees, Amount Packaging, Amount Logistics, Amount OtherVariable, Amount Contribution,
        Amount CancelledLosses, Amount FixedExpenses, Amount OperatingResult);

    private static object SaleRow(Sale s) => new
    {
        id = s.Order.Id, day = s.Day, customer = s.Order.CustomerName, total = s.Order.Total, method = s.Order.PaymentMethod,
        contribution = s.Result.Contribution, grossResult = s.Result.GrossResult, missing = s.Result.Missing
    };

    public static async Task<List<object>> OrdersAsync(FruviDbContext db, FinanceRanges.Range range, string basis, CancellationToken ct) =>
        (await FinanceReader.LoadAsync(db, range, basis, ct)).OrderByDescending(s => s.Day).ThenByDescending(s => s.Order.CreatedAtUtc).Take(500).Select(SaleRow).ToList();

    /// <summary>
    /// A conta da primeira página: vendeu, pagou e ficou. O que ficou só usa venda com custo; o que falta aparece à parte.
    /// Antes de taxas, impostos e despesas.
    /// </summary>
    private static object Simple(IReadOnlyList<Sale> sales)
    {
        static decimal Net(Sale s) => s.Order.Total - (s.Result.Returns.Value ?? 0m);
        var known = sales.Where(s => s.CostKnown).ToList();
        var paid = known.Sum(s => s.Result.Cogs.Value ?? 0m);
        return new
        {
            sold = Cents(sales.Sum(Net)), orders = sales.Count,
            paid = known.Count == 0 && sales.Count > 0 ? (decimal?)null : Cents(paid),
            kept = known.Count == 0 && sales.Count > 0 ? (decimal?)null : Cents(known.Sum(Net) - paid),
            pendingOrders = sales.Count - known.Count, pendingValue = Cents(sales.Where(s => !s.CostKnown).Sum(Net))
        };
    }

    /// <summary>O resultado por grau de certeza: o que está fechado não se mistura com o que ainda é conta aproximada.</summary>
    private static object Trust(IEnumerable<Sale> sales)
    {
        var list = sales.ToList();
        return new { orders = list.Count, revenue = Cents(list.Sum(s => s.Order.Total)), contribution = Cents(list.Sum(s => s.Result.Contribution.Value ?? 0m)) };
    }

    public static async Task<object> OverviewAsync(FruviDbContext db, FinanceRanges.Range range, string basis, CancellationToken ct)
    {
        var sales = await FinanceReader.LoadAsync(db, range, basis, ct);
        var covered = sales.Where(s => s.CostKnown).ToList();
        var revenue = sales.Sum(s => s.Order.Total);
        var coveredRevenue = covered.Sum(s => s.Order.Total);
        var expenses = await ExpenseTotals.LoadAsync(db, range, FinanceRanges.Day(DateTime.UtcNow), ct);
        var fixedExpenses = expenses.Prorated;
        var losses = await FinanceReader.LossesAsync(db, range, ct);
        var lost = FinanceReader.TotalLoss(losses);
        var contribution = Sum(covered, r => r.Contribution, sales.Count);
        var expenseAmount = new Amount(fixedExpenses, !expenses.Any ? Certainty.Partial : Certainty.Confirmed);
        var operating = contribution.Value is null ? Amount.Unknown
            : new Amount(Cents(contribution.Value.Value - lost.Value!.Value - fixedExpenses),
                new[] { covered.Count < sales.Count ? Certainty.Partial : contribution.Status, lost.Status, expenseAmount.Status }.Aggregate(ProfitabilityEngine.Worst));

        var statement = new Statement(
            Sum(covered, r => r.GrossRevenue, sales.Count), Sum(covered, r => r.Discounts, sales.Count), Sum(covered, r => r.Returns, sales.Count), Sum(covered, r => r.Taxes, sales.Count),
            Sum(covered, r => r.NetRevenue, sales.Count), Sum(covered, r => r.Cogs, sales.Count), Sum(covered, r => r.GrossResult, sales.Count), Sum(covered, r => r.PaymentFee, sales.Count),
            Sum(covered, r => r.Packaging, sales.Count), Sum(covered, r => r.Logistics, sales.Count), Sum(covered, r => r.OtherVariable, sales.Count), contribution, lost, expenseAmount, operating);

        var products = covered.SelectMany(s => s.Result.Lines).GroupBy(l => (l.ProductId, l.Name))
            .Select(g => new
            {
                productId = g.Key.ProductId, name = g.Key.Name, revenue = Cents(g.Sum(l => l.Revenue)),
                contribution = Cents(g.Sum(l => l.Contribution ?? 0m)), partial = g.Any(l => l.Status == Certainty.Partial)
            }).ToList();

        var missing = sales.SelectMany(s => s.Result.Missing).GroupBy(m => m).Select(g => new { what = g.Key, orders = g.Count() }).OrderByDescending(x => x.orders).ToList();
        var fees = sales.Where(s => s.Order.PaymentMethod is "pix" or "card").ToList();

        return new
        {
            range = new { range.From, range.To, range.Label, basis },
            revenue = Cents(revenue), orders = sales.Count,
            averageTicket = sales.Count > 0 ? Cents(revenue / sales.Count) : (decimal?)null,
            statement,
            simple = Simple(sales),
            expenses = new { expenses.FullMonths, expenses.Prorated, expenses.Paid, expenses.Planned, expenses.Overdue, expenses.InOrders },
            cancelled = new { orders = losses.Count, waitingFee = losses.Count(l => l.Fee.Value is null), items = losses.Take(50) },
            // gráfico e mais vendidos do painel: as mesmas vendas dos cartões, no horário de São Paulo
            curve = sales.GroupBy(s => (s.Day, FinanceRanges.Local(FinanceReader.SaleDate(s.Order, basis)!.Value).Hour)).OrderBy(g => g.Key)
                .Select(g => new { day = g.Key.Day, hour = g.Key.Hour, total = Cents(g.Sum(s => s.Order.Total)) }),
            sold = sales.SelectMany(s => s.Order.LineItems).GroupBy(i => i.NowProductId).Select(g => new { productId = g.Key, units = g.Sum(i => i.NowQuantity) })
                .OrderByDescending(x => x.units).ThenBy(x => x.productId, StringComparer.Ordinal).Take(5),
            coverage = new
            {
                orders = covered.Count, total = sales.Count,
                revenuePct = revenue > 0 ? Math.Round(coveredRevenue / revenue * 100m, 1) : (decimal?)null,
                pendingCost = sales.Count - covered.Count, missing,
                revenueTotal = Cents(revenue), revenueKnown = Cents(coveredRevenue), revenueUnknown = Cents(revenue - coveredRevenue),
                confirmed = Trust(covered.Where(s => s.Result.Contribution.Status == Certainty.Confirmed)),
                estimated = Trust(covered.Where(s => s.Result.Contribution.Status == Certainty.Estimated)),
                partial = Trust(covered.Where(s => s.Result.Contribution.Status == Certainty.Partial))
            },
            gatewayFees = new
            {
                confirmed = Cents(fees.Where(s => s.Input.ConfirmedFee is not null).Sum(s => s.Input.ConfirmedFee!.Value)),
                confirmedOrders = fees.Count(s => s.Input.ConfirmedFee is not null),
                estimated = Cents(fees.Where(s => s.Input.ConfirmedFee is null).Sum(s => s.Result.PaymentFee.Value ?? 0m)),
                estimatedOrders = fees.Count(s => s.Input.ConfirmedFee is null && s.Result.PaymentFee.Value is not null),
                unknownOrders = fees.Count(s => s.Result.PaymentFee.Value is null)
            },
            returnsProjected = Cents(sales.Sum(s => s.ReturnsProjected)),
            lossOrders = covered.Where(s => s.Result.Contribution.Value < 0).OrderBy(s => s.Result.Contribution.Value).Take(50).Select(SaleRow).ToList(),
            pendingCostOrders = sales.Where(s => !s.CostKnown).OrderByDescending(s => s.Day).Take(50).Select(SaleRow).ToList(),
            topProducts = products.Where(p => p.contribution > 0).OrderByDescending(p => p.contribution).Take(10),
            losingProducts = products.Where(p => p.contribution < 0).OrderBy(p => p.contribution).Take(10),
            cash = await CashAsync(db, range, ct)
        };
    }

    /// <summary>Dinheiro que entrou e saiu (caixa), separado do resultado (competência).</summary>
    public static async Task<object> CashAsync(FruviDbContext db, FinanceRanges.Range range, CancellationToken ct)
    {
        var from = range.From.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-1);
        var paid = await db.Orders.AsNoTracking().Where(o => o.PaidAtUtc != null && o.PaidAtUtc >= from).Select(o => new { o.Total, At = o.PaidAtUtc!.Value }).ToListAsync(ct);
        var cash = await db.PaymentLogs.AsNoTracking().Where(l => l.Event == "cash_received" && l.AtUtc >= from).Select(l => new { l.Amount, l.AtUtc }).ToListAsync(ct);
        var back = await MoneyBack.LoadAsync(db, ct);
        var expenses = await ExpenseTotals.LoadAsync(db, range, FinanceRanges.Day(DateTime.UtcNow), ct);
        // entregue e pago na porta: só entra no caixa quando alguém confirma; até lá precisa aparecer em algum lugar
        var toConfirm = await db.Orders.AsNoTracking()
            .Where(o => o.PaymentMethod == "none" && o.Stage == OrderStage.Entregue && o.PaymentStatus == "none"
                && !db.PaymentLogs.Any(l => l.OrderId == o.Id && l.Event == "cash_received"))
            .Select(o => o.Total).ToListAsync(ct);
        var toReceive = await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.ReleaseStatus != "released").Select(r => new { r.NetAmount, r.GrossAmount, r.RefundedAmount }).ToListAsync(ct);

        var received = paid.Where(x => range.Contains(FinanceRanges.Day(x.At))).Sum(x => x.Total) + cash.Where(x => range.Contains(FinanceRanges.Day(x.AtUtc))).Sum(x => x.Amount)
            + back.ExtraReceived.Where(x => range.Contains(FinanceRanges.Day(x.AtUtc))).Sum(x => x.Amount);
        var returned = back.Returned.Where(x => range.Contains(FinanceRanges.Day(x.AtUtc))).Sum(x => x.Amount);
        return new
        {
            received = Cents(received), returned = Cents(returned), expensesPaid = expenses.Paid, expensesPlanned = expenses.Planned,
            // saldo do período antes de taxas e compras: não é o saldo do banco
            balance = Cents(received - returned - expenses.Paid),
            toReceive = new
            {
                net = Cents(toReceive.Where(x => x.NetAmount is not null).Sum(x => Math.Max(0m, x.NetAmount!.Value - x.RefundedAmount))),
                withoutNet = toReceive.Count(x => x.NetAmount is null),
                grossWithoutNet = Cents(toReceive.Where(x => x.NetAmount is null).Sum(x => x.GrossAmount))
            },
            toReturn = Cents(back.Owed), refundsToCheck = back.Reviews,
            cashToConfirm = new { orders = toConfirm.Count, amount = Cents(toConfirm.Sum()) }
        };
    }

    public static async Task<object> OrderAsync(FruviDbContext db, Sale s, CancellationToken ct)
    {
        var byLine = s.Entries.ToDictionary(e => e.OrderLineItemId);
        var results = s.Result.Lines.ToDictionary(l => l.LineId);
        var suppliers = await db.Suppliers.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return new
        {
            id = s.Order.Id, sale = FinanceReader.IsSale(s.Order), undone = FinanceReader.Undone(s.Order), day = s.Day, total = s.Order.Total, method = s.Order.PaymentMethod,
            paymentStatus = s.Order.PaymentStatus, deliveryFee = s.Order.DeliveryFee, createdAt = s.Order.CreatedAtUtc,
            paidAt = s.Order.PaidAtUtc, deliveredAt = s.Order.DeliveredAtUtc,
            settledAt = s.Payment?.SettledAtUtc, releaseExpectedAt = s.Payment?.ReleaseExpectedAtUtc,
            result = s.Result, returnsProjected = s.ReturnsProjected, feeRecovered = s.FeeRecoveredLater,
            refund = s.Refund is not { Entries.Count: > 0 } && s.Refund is not { PendingIds.Count: > 0 } ? null : new
            {
                total = s.Refund.Result.Total, possible = s.Refund.Result.Possible, review = s.Refund.Result.Review, matched = s.Refund.Result.Matched,
                pendingMatch = s.Refund.PendingIds.Count > 0, decision = s.Refund.Decision, s.Refund.Entries
            },
            confirmed = new { s.Snapshot?.TaxConfirmed, s.Snapshot?.PackagingConfirmed, s.Snapshot?.LogisticsConfirmed, s.Snapshot?.OtherConfirmed },
            items = s.Order.LineItems.OrderBy(l => l.Id).Select(l =>
            {
                var e = byLine.GetValueOrDefault(l.Id);
                var r = results.GetValueOrDefault(l.Id);
                return new
                {
                    lineId = l.Id, l.ProductId, l.ProductName, l.Label, l.Quantity, l.UnitPrice,
                    listPrice = e?.ListPrice, discount = e?.DiscountAmount, revenue = r?.Revenue, cost = r?.Cost, contribution = r?.Contribution,
                    status = r?.Status ?? Certainty.Pending,
                    costQuantity = e?.CostQuantity, weightKg = e?.WeightKg,
                    expectedUnitCost = e?.ExpectedUnitCost, confirmedUnitCost = e?.ConfirmedUnitCost, source = e?.CostSource ?? "unknown",
                    supplier = e is { SupplierId: > 0 } ? suppliers.GetValueOrDefault(e.SupplierId) : null,
                    priceListId = e is { PriceListId: > 0 } ? e.PriceListId : (int?)null, policyVersion = e?.PolicyVersion,
                    e?.ConfirmedBy, e?.ConfirmNote
                };
            })
        };
    }

    public sealed record ProductRow(
        string ProductId, string Name, bool Active, decimal? Cost, decimal? LastConfirmedCost, decimal? VariationPct, decimal Price,
        decimal? MarkupPct, decimal? GrossMarginPct, decimal? UnitContribution, string UnitContributionStatus,
        decimal Revenue, decimal Contribution, int Orders, bool PendingCost, decimal? MaxDiscountPct,
        string UnitContributionBasis, IReadOnlyList<PaymentModes.Mode> Modes);

    /// <summary>
    /// Taxa que de fato aconteceu nos últimos 90 dias. Online só entra com a tarifa confirmada pelo provedor (ou por alguém);
    /// dinheiro entra com a taxa que valia no dia da venda.
    /// </summary>
    public static PaymentModes.History FeeHistory(IEnumerable<Sale> sales, DateOnly today)
    {
        var real = sales.Where(s => s.Day >= today.AddDays(-90) && s.Order.Total > 0 && s.Order.PaymentStatus != "refunded")
            .Select(s => (Mode: s.Order.PaymentMethod == "card" && s.Input.Installments > 1 ? "card_installments" : s.Order.PaymentMethod == "none" ? "cash" : s.Order.PaymentMethod, s.Order.Total,
                Fee: s.Order.PaymentMethod == "none" ? s.Input.FeePct is { } pct ? s.Order.Total * pct / 100m : null : s.Input.ConfirmedFee))
            .Where(x => x.Fee is not null).ToList();
        static decimal Pct(IEnumerable<(string Mode, decimal Total, decimal? Fee)> list) => Math.Round(list.Sum(x => x.Fee!.Value) / list.Sum(x => x.Total) * 100m, 2, MidpointRounding.AwayFromZero);
        return new(real.Count > 0 ? Pct(real) : null, real.Count, real.GroupBy(x => x.Mode).ToDictionary(g => g.Key, g => (Pct(g), g.Count())));
    }

    /// <summary>Taxas da política (previsão) ao lado das que aconteceram (histórico), sem misturar as duas.</summary>
    public static async Task<object> ModesAsync(FruviDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var policy = await PriceListService.PolicyAsync(db, ct);
        var history = FeeHistory(await FinanceReader.LoadAsync(db, null, "sale", ct), FinanceRanges.Day(nowUtc));
        var rates = RatesOf(policy);
        object Row(string key, string label, decimal? planned, bool offered) => new
        {
            key, label, planned, offered, real = history.ByMode.TryGetValue(key, out var h) ? h.Pct : (decimal?)null, orders = h.Orders
        };
        return new
        {
            minSample = PaymentModes.MinSample, weighted = history.WeightedPct, orders = history.Orders, enough = history.Orders >= PaymentModes.MinSample,
            modes = new[]
            {
                Row("pix", "Pix", rates.Pix, true), Row("card", "Cartão à vista", rates.Card, true),
                Row("card_installments", "Cartão em 2x", rates.Card is { } c && rates.PerInstallment is { } p ? c + p : null, false), Row("cash", "Dinheiro", rates.Cash, true)
            }
        };
    }

    private static PaymentModes.Rates RatesOf(CommercialPolicy p) =>
        new(p.PixFeePct ?? p.PaymentFeePct, p.CardFeePct ?? p.PaymentFeePct, p.InstallmentFeePct, p.CashFeePct, p.TaxPct, p.OtherCostPerUnit);

    /// <summary>Visão por produto: custo vigente, último confirmado, margens e o que já deu de resultado.</summary>
    public static async Task<List<ProductRow>> ProductsAsync(FruviDbContext db, CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().ToListAsync(ct);
        var policy = await PriceListService.PolicyAsync(db, ct);
        var sales = await FinanceReader.LoadAsync(db, null, "sale", ct);
        var history = (await db.ProductCostHistory.AsNoTracking().Where(h => h.Kind != "purchase").OrderBy(h => h.Id).ToListAsync(ct)).ToLookup(h => h.ProductId);
        var confirmed = (await db.OrderCostEntries.AsNoTracking().Where(e => e.ConfirmedUnitCost != null).ToListAsync(ct))
            .GroupBy(e => e.ProductId).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.ConfirmedAtUtc).First().ConfirmedUnitCost);
        var lines = sales.SelectMany(s => s.Result.Lines.Select(l => (s.Order.Id, Line: l))).ToLookup(x => x.Line.ProductId);
        var rates = RatesOf(policy);
        var fees = FeeHistory(sales, FinanceRanges.Day(DateTime.UtcNow));

        return products.Select(p =>
        {
            var cost = p.Cost > 0 ? p.Cost : (decimal?)null;
            var past = history[p.Id].ToList();
            var variation = past.Count > 1 && past[^2].Cost > 0 ? Cents((past[^1].Cost - past[^2].Cost) / past[^2].Cost * 100m) : (decimal?)null;
            var unit = PaymentModes.Build(p.Price, cost, rates, fees);
            var sold = lines[p.Id].ToList();
            var maxOff = cost is null ? (decimal?)null : Math.Min(p.MaxOffPct, policy.MaxDiscountPct ?? 100m);
            return new ProductRow(p.Id, p.Name, p.Active, cost, confirmed.GetValueOrDefault(p.Id), variation, p.Price,
                cost is > 0 ? Cents((p.Price - cost.Value) / cost.Value * 100m) : null,
                cost is not null && p.Price > 0 ? Cents((p.Price - cost.Value) / p.Price * 100m) : null,
                unit.Headline, unit.Status,
                Cents(sold.Where(x => x.Line.Cost is not null).Sum(x => x.Line.Revenue)),
                Cents(sold.Sum(x => x.Line.Contribution ?? 0m)),
                sold.Select(x => x.Id).Distinct().Count(), sold.Any(x => x.Line.Cost is null), maxOff,
                unit.Basis, unit.Modes);
        }).OrderByDescending(x => x.Contribution).ThenBy(x => x.Name).ToList();
    }

    /// <summary>Quanto a margem mensal mudaria com os custos desta tabela, mantendo o que se vendeu nos últimos 30 dias.</summary>
    public static async Task<object?> ImpactAsync(FruviDbContext db, int priceListId, DateTime nowUtc, CancellationToken ct)
    {
        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == priceListId, ct);
        if (list is null) return null;
        var today = FinanceRanges.Day(nowUtc);
        var sample = new FinanceRanges.Range(today.AddDays(-29), today, "Últimos 30 dias");
        var sales = await FinanceReader.LoadAsync(db, sample, "sale", ct);
        var units = sales.SelectMany(s => s.Entries).Where(e => !CostUnits.IsBox(e.CommercialUnit))
            .GroupBy(e => e.ProductId).ToDictionary(g => g.Key, g => g.Sum(e => e.CostQuantity));
        var items = (await PriceListService.EvaluateAsync(db, list, ct))
            .Where(r => r.Product is not null && r.NetCost is > 0 && r.Line.Status is "pending" or "review" or "approved")
            .Select(r => new { r, before = r.Line.Status == "approved" ? r.PreviousCost : r.Product!.Cost })
            .Where(x => x.before is > 0 && x.before != x.r.NetCost)
            .Select(x =>
            {
                var sold = units.GetValueOrDefault(x.r.Product!.Id);
                return new
                {
                    productId = x.r.Product.Id, name = x.r.Product.Name, before = x.before!.Value, after = x.r.NetCost!.Value,
                    units30d = sold, monthly = Cents((x.before.Value - x.r.NetCost.Value) * sold)
                };
            }).OrderBy(x => x.monthly).ToList();
        return new { sample = new { sample.From, sample.To, orders = sales.Count }, monthly = Cents(items.Sum(x => x.monthly)), items };
    }

    public static async Task<object> BreakevenAsync(FruviDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var today = FinanceRanges.Day(nowUtc);
        var month = new FinanceRanges.Range(new DateOnly(today.Year, today.Month, 1), today, "Este mês");
        var sample = new FinanceRanges.Range(today.AddDays(-29), today, "Últimos 30 dias");
        var policy = await PriceListService.PolicyAsync(db, ct);
        // o ponto de equilíbrio é do mês inteiro: usa o valor cheio, não a parte até hoje
        var fixedMonthly = (await ExpenseTotals.LoadAsync(db, month, today, ct)).FullMonths;
        var lost = FinanceReader.TotalLoss(await FinanceReader.LossesAsync(db, month, ct)).Value ?? 0m;
        var recent = (await FinanceReader.LoadAsync(db, sample, "sale", ct)).Where(s => s.CostKnown).ToList();
        var thisMonth = (await FinanceReader.LoadAsync(db, month, "sale", ct)).Where(s => s.CostKnown).OrderBy(s => s.Day).ToList();
        var toDate = Cents(thisMonth.Sum(s => s.Result.Contribution.Value ?? 0m) - lost);
        var projection = Breakeven.Project(fixedMonthly, recent.Sum(s => s.Result.Contribution.Value ?? 0m), recent.Sum(s => s.Order.Total),
            recent.Count, policy.OperatingDaysPerMonth, toDate);
        var running = 0m;
        var evolution = thisMonth.GroupBy(s => s.Day).OrderBy(g => g.Key)
            .Select(g => new { day = g.Key, contribution = running += Cents(g.Sum(s => s.Result.Contribution.Value ?? 0m)) }).ToList();
        return new
        {
            fixedMonthly, contributionMonthToDate = toDate, cancelledLosses = lost, projection, operatingDays = policy.OperatingDaysPerMonth,
            sample = new { sample.From, sample.To, orders = recent.Count, partial = recent.Count(s => s.Result.Contribution.Status == Certainty.Partial) },
            evolution
        };
    }

    public sealed record Answer(string Question, string Text, string Status);

    /// <summary>As perguntas do dono, respondidas pelos mesmos números das telas.</summary>
    public static async Task<List<Answer>> AnswersAsync(FruviDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var today = FinanceRanges.Day(nowUtc);
        var day = new FinanceRanges.Range(today, today, "Hoje");
        var month = new FinanceRanges.Range(new DateOnly(today.Year, today.Month, 1), today, "Este mês");
        var todaySales = await FinanceReader.LoadAsync(db, day, "sale", ct);
        var monthSales = await FinanceReader.LoadAsync(db, month, "sale", ct);
        var covered = monthSales.Where(s => s.CostKnown).ToList();
        var todayCovered = todaySales.Where(s => s.CostKnown).ToList();
        var expenses = await ExpenseTotals.LoadAsync(db, month, today, ct);
        var lost = FinanceReader.TotalLoss(await FinanceReader.LossesAsync(db, month, ct));
        var lostToday = FinanceReader.TotalLoss(await FinanceReader.LossesAsync(db, day, ct));
        var products = await ProductsAsync(db, ct);
        var policy = await PriceListService.PolicyAsync(db, ct);
        var contribution = Sum(covered, r => r.Contribution, monthSales.Count);
        var todayContribution = Sum(todayCovered, r => r.Contribution, todaySales.Count);
        var netMonth = Sum(covered, r => r.NetRevenue, monthSales.Count);

        var lines = covered.SelectMany(s => s.Result.Lines).GroupBy(l => l.Name)
            .Select(g => (Name: g.Key, Value: g.Sum(l => l.Contribution ?? 0m))).OrderByDescending(x => x.Value).ToList();
        var history = (await db.ProductCostHistory.AsNoTracking().Where(h => h.Kind != "purchase").OrderBy(h => h.Id).ToListAsync(ct)).ToLookup(h => h.ProductId);
        var increases = products.Where(p => p.VariationPct > 0 && history[p.ProductId].Last().Date >= today.AddDays(-30))
            .OrderByDescending(p => p.VariationPct).Take(5).ToList();
        var quotes = await Insights.QuotesAsync(db, null, ct);
        var cheapest = quotes.GroupBy(q => q.ProductId).Where(g => g.Select(q => q.SupplierId).Distinct().Count() > 1)
            .Select(g => g.OrderBy(q => q.NetCost).First().Supplier).GroupBy(s => s).OrderByDescending(g => g.Count()).FirstOrDefault();
        var cash = await db.PaymentFinancialRecords.AsNoTracking().Where(r => r.ReleaseStatus != "released").Select(r => new { r.NetAmount, r.RefundedAmount }).ToListAsync(ct);
        var toReturn = await MoneyBack.LoadAsync(db, ct);
        var breakeven = Breakeven.Project(expenses.FullMonths,
            covered.Sum(s => s.Result.Contribution.Value ?? 0m), covered.Sum(s => s.Order.Total), covered.Count, policy.OperatingDaysPerMonth, (contribution.Value ?? 0m) - (lost.Value ?? 0m));
        var confirmedFees = monthSales.Where(s => s.Input.ConfirmedFee is not null).Sum(s => s.Input.ConfirmedFee!.Value);
        var variable = covered.Sum(s => (s.Result.Cogs.Value ?? 0m) + (s.Result.PaymentFee.Value ?? 0m) + (s.Result.Packaging.Value ?? 0m)
            + (s.Result.Logistics.Value ?? 0m) + (s.Result.OtherVariable.Value ?? 0m) + (s.Result.Taxes.Value ?? 0m));
        var discounts = products.Where(p => p.Active && p.MaxDiscountPct is not null).ToList();

        string Pending(int count) => count > 0 ? $" ({count} pedido(s) sem custo ficaram de fora)" : "";
        Answer A(string q, string text, string status) => new(q, text, status);

        return
        [
            A("Quanto sobrou hoje?", $"Margem de contribuição de hoje: {Money(todayContribution.Value)}{Pending(todaySales.Count - todayCovered.Count)}. Antes das despesas fixas.{(lostToday.Value > 0 ? $" Pedidos cancelados custaram {Money(lostToday.Value)} a mais." : "")}", todayContribution.Status),
            A("Quanto faturamos?", $"Hoje {Money(todaySales.Sum(s => s.Order.Total))}; no mês {Money(monthSales.Sum(s => s.Order.Total))}.", Certainty.Confirmed),
            A("Quanto gastamos?", $"No mês: {(covered.Count == 0 && monthSales.Count > 0 ? "custo das vendas ainda não registrado" : Money(Cents(variable)) + " em mercadoria e custos dos pedidos")}, mais {Money(expenses.Prorated)} em despesas fixas até hoje (o mês cheio é {Money(expenses.FullMonths)}){(lost.Value > 0 ? $" e {Money(lost.Value)} em pedidos cancelados" : "")}.{Pending(monthSales.Count - covered.Count)}", !expenses.Any || lost.Status == Certainty.Partial || covered.Count < monthSales.Count ? Certainty.Partial : Certainty.Estimated),
            A("Quanto pagamos ao Mercado Pago?", $"Confirmado no mês: {Money(Cents(confirmedFees))}. {monthSales.Count(s => s.Order.PaymentMethod != "none" && s.Input.ConfirmedFee is null)} pedido(s) online ainda sem confirmação.", monthSales.Any(s => s.Order.PaymentMethod != "none" && s.Input.ConfirmedFee is null) ? Certainty.Partial : Certainty.Confirmed),
            A("Qual produto deu mais resultado?", lines.Count > 0 && lines[0].Value > 0 ? $"{lines[0].Name}: {Money(Cents(lines[0].Value))} no mês." : "Ainda sem venda com custo conhecido no mês.", lines.Count > 0 ? contribution.Status : Certainty.Pending),
            A("Qual produto está dando prejuízo?", lines.Count > 0 && lines[^1].Value < 0 ? $"{lines[^1].Name}: {Money(Cents(lines[^1].Value))} no mês." : products.FirstOrDefault(p => p.Active && p.UnitContribution < 0) is { } loser ? $"No preço atual, {loser.Name} perde {Money(-loser.UnitContribution)} por unidade{(loser.UnitContributionBasis == "conservative" ? " na forma de pagamento mais cara" : "")}." : "Nenhum com prejuízo nos dados conhecidos.", lines.Count > 0 ? contribution.Status : Certainty.Partial),
            A("Quanto aumentou o custo?", increases.Count > 0 ? string.Join("; ", increases.Select(p => $"{p.Name} +{p.VariationPct!.Value.ToString("0.##", Br)}%")) + " (30 dias)." : "Nenhum aumento registrado nos últimos 30 dias.", Certainty.Confirmed),
            A("Quanto podemos dar de desconto?", discounts.Count == 0 ? "Sem custos cadastrados." : $"Deixando pelo menos {Product.MinSaleMarginPct.ToString("0", Br)}% de cada venda: {discounts.Count(p => p.MaxDiscountPct == 0)} produto(s) não aceitam desconto e a mediana é {discounts.Select(p => p.MaxDiscountPct!.Value).Order().ElementAt(discounts.Count / 2).ToString("0", Br)}%.", Certainty.Estimated),
            A("Quanto temos a receber?", $"{Money(Cents(cash.Sum(x => Math.Max(0m, (x.NetAmount ?? 0m) - x.RefundedAmount))))} líquidos conhecidos{(cash.Any(x => x.NetAmount is null) ? $"; {cash.Count(x => x.NetAmount is null)} cobrança(s) sem líquido informado" : "")}.", cash.Any(x => x.NetAmount is null) ? Certainty.Partial : Certainty.Confirmed),
            A("Quanto temos a devolver?", $"{Money(Cents(toReturn.Owed))} entre ajustes, cancelados e cobranças em dobro.{(toReturn.Reviews > 0 ? $" {toReturn.Reviews} pedido(s) com devolução para conferir." : "")}", toReturn.Reviews > 0 ? Certainty.Partial : Certainty.Confirmed),
            A("Quanto perdemos com pedidos cancelados?", $"{Money(lost.Value)} no mês em tarifas que não voltaram e gastos confirmados.{(lost.Status == Certainty.Partial ? " Há tarifa ainda sem confirmação." : "")}", lost.Status),
            A("Quanto já pagamos de despesas?", $"No mês saíram {Money(expenses.Paid)} do caixa e {Money(expenses.Planned)} ainda vencem até hoje sem pagamento.", expenses.Any ? Certainty.Confirmed : Certainty.Partial),
            A("Qual fornecedor é mais competitivo?", cheapest is null ? "É preciso cotação de pelo menos dois fornecedores para o mesmo produto." : $"{cheapest.Key} tem o menor custo em {cheapest.Count()} produto(s) (sem considerar entrega).", cheapest is null ? Certainty.Pending : Certainty.Partial),
            A("Qual nosso ponto de equilíbrio?", breakeven.RequiredRevenue is { } required ? $"{Money(required)} de faturamento por mês." : breakeven.Reason ?? "Não calculado.", breakeven.RequiredRevenue is null ? Certainty.Pending : Certainty.Estimated),
            A("Quantos pedidos precisamos vender por dia?", breakeven.OrdersPerDay is { } n ? $"{n} por dia ({breakeven.OrdersPerMonth} no mês)." : breakeven.OrdersPerMonth is { } m ? $"{m} no mês. {breakeven.Reason}" : breakeven.Reason ?? "Não calculado.", breakeven.OrdersPerMonth is null ? Certainty.Pending : Certainty.Estimated),
            A("Qual nossa margem efetiva?", contribution.Value is { } c && netMonth.Value is > 0 ? $"{Cents(c / netMonth.Value.Value * 100m).ToString("0.##", Br)}% de contribuição sobre a receita líquida do mês.{(policy.MinContributionMarginPct is { } min ? $" O mínimo definido é {min.ToString("0.##", Br)}%{(c / netMonth.Value.Value * 100m < min ? ": está abaixo" : "")}." : "")}" : "Sem dados suficientes no mês.", contribution.Value is null ? Certainty.Pending : contribution.Status)
        ];
    }
}
