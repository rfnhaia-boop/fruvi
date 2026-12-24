using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Tests;

/// <summary>
/// Laboratório comercial: enche um banco descartável com 90 dias inventados, sempre iguais (semente fixa).
/// Só roda com FRUVI_LAB apontando para o banco; nas outras execuções não faz nada. Nenhum número aqui é real.
/// Quem confere as respostas é scripts/test-inteligencia.py, que refaz a conta em Python lendo o banco cru.
/// </summary>
public class Phase04ILab
{
    [Fact]
    public async Task Seed()
    {
        var target = Environment.GetEnvironmentVariable("FRUVI_LAB");
        if (string.IsNullOrEmpty(target)) return;
        var orderCount = int.TryParse(Environment.GetEnvironmentVariable("FRUVI_LAB_ORDERS"), out var wanted) ? wanted : 10_000;
        FruviDbContext Open()
        {
            FruviDbContext context = target.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
                ? new SqliteFruviDbContext(new DbContextOptionsBuilder<SqliteFruviDbContext>().UseSqlite($"Data Source={target};Pooling=False").Options)
                : new PostgresFruviDbContext(new DbContextOptionsBuilder<PostgresFruviDbContext>().UseNpgsql(target).Options);
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            return context;
        }
        // trava: só banco de laboratório, vazio de pedidos
        Assert.True(target.Contains("lab", StringComparison.OrdinalIgnoreCase), "O banco precisa ter 'lab' no nome.");

        var rnd = new Random(20261223);
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now.AddHours(-3));
        await using var db = Open();
        if (await db.Orders.AnyAsync(o => o.Id.StartsWith("lab-"))) return;
        var products = await db.Products.OrderBy(p => p.Id).ToListAsync();

        // política completa: assim toda conta tem resposta
        var policy = await db.CommercialPolicies.FirstOrDefaultAsync();
        if (policy is null) db.Add(policy = new CommercialPolicy());
        else db.Update(policy);
        (policy.PixFeePct, policy.CardFeePct, policy.CashFeePct, policy.InstallmentFeePct) = (1m, 4m, 1.5m, 0m);
        (policy.TaxPct, policy.PackagingPerOrder, policy.LogisticsPerOrder, policy.OtherCostPerUnit, policy.MinContributionMarginPct) = (6m, 1.20m, 5m, 0.05m, 15m);

        var suppliers = Enumerable.Range(1, 5).Select(i => new Supplier { Name = $"Fornecedor Teste {i}", DefaultDiscountPct = 10m, DeliveryCost = i == 5 ? null : 0m, MinOrder = 100m * i }).ToList();
        db.Suppliers.AddRange(suppliers);
        await db.SaveChangesAsync();

        // custo e preço inventados: nada do cadastro de verdade entra
        var lists = new Dictionary<string, decimal>();
        var home = new Dictionary<string, int>();
        for (var i = 0; i < products.Count; i++)
        {
            var p = products[i];
            lists[p.Id] = Math.Round(2m + (decimal)rnd.NextDouble() * 18m, 2);
            home[p.Id] = i % 5;
            p.Active = true; p.Supplier = suppliers[i % 5].Name; p.BoxCost = null; p.TrackStock = false;
        }
        var without = products.Where((_, i) => i % 29 == 7).Select(p => p.Id).ToHashSet();
        var elastic = products.Where((p, i) => p.SaleMode == "kg" && i % 6 == 0).Select(p => p.Id).ToHashSet();
        var fresh = products.Where((_, i) => i % 31 == 3).Select(p => p.Id).ToHashSet();

        // 30 tabelas em 90 dias. O fornecedor 2 sobe muito no último mês; o 1 cai na última tabela.
        var costOn = products.ToDictionary(p => p.Id, _ => new List<(DateOnly Day, decimal Cost, decimal List)>());
        for (var n = 0; n < 30; n++)
        {
            var day = today.AddDays(-89 + n * 3);
            var s = n % 5;
            var table = new PriceList { SupplierId = suppliers[s].Id, TableDate = day, Status = "approved", Scope = "full", Source = "text", CreatedBy = "lab", DecidedBy = "lab", DecidedAtUtc = now.AddDays(n * 3 - 89), Hash = $"lab-{n}" };
            db.PriceLists.Add(table);
            await db.SaveChangesAsync();
            var number = 0;
            foreach (var p in products)
            {
                var own = home[p.Id] == s;
                // de vez em quando outro fornecedor cota o mesmo produto, mais barato ou mais caro
                var quote = !own && (home[p.Id] + 1) % 5 == s && rnd.Next(3) == 0;
                if (!own && !quote || fresh.Contains(p.Id) && day < today.AddDays(-10) || without.Contains(p.Id)) continue;
                var before = costOn[p.Id].LastOrDefault();
                decimal list;
                if (own)
                {
                    var move = s == 1 && day > today.AddDays(-30) ? 1.12m : s == 0 && n >= 25 ? 0.93m : 1m + ((decimal)rnd.NextDouble() - 0.5m) * 0.06m;
                    lists[p.Id] = Math.Max(0.5m, Math.Round(lists[p.Id] * move, 2));
                    list = lists[p.Id];
                }
                else list = Math.Max(0.5m, Math.Round(lists[p.Id] * (0.85m + (decimal)rnd.NextDouble() * 0.3m), 2));
                var cost = Math.Round(list * 0.9m, 4);
                db.PriceListLines.Add(new PriceListLine
                {
                    PriceListId = table.Id, Number = ++number, RawText = p.Name, Name = p.Name, Unit = p.SaleMode == "kg" ? "kg" : "un", Price = list, DiscountPct = 10m, ProductId = p.Id, Match = "confirmed",
                    Status = own ? "approved" : "kept", AppliedCost = own ? cost : null, PreviousCost = own && before.Cost > 0m ? before.Cost : null, AppliedAtUtc = own ? now : null
                });
                if (!own) continue;
                costOn[p.Id].Add((day, cost, list));
                db.ProductCostHistory.Add(new ProductCostHistory { ProductId = p.Id, SupplierId = suppliers[s].Id, Kind = "approved", ListPrice = list, DiscountPct = 10m, Cost = cost, PriceListId = table.Id, Date = day, AtUtc = now.AddDays(n * 3 - 89), By = "lab" });
            }
            await db.SaveChangesAsync();
        }

        // preço de venda por dia; os "elásticos" mudam toda semana
        var priceOn = new Dictionary<string, decimal[]>();
        foreach (var p in products)
        {
            var baseList = costOn[p.Id].Count > 0 ? costOn[p.Id][0].List : lists[p.Id];
            var start = Math.Round(baseList * (1.15m + (decimal)rnd.NextDouble() * 0.45m), 2);
            var days = new decimal[90];
            var price = start;
            for (var d = 0; d < 90; d++)
            {
                if (elastic.Contains(p.Id) && d % 7 == 0 && d > 0)
                {
                    var next = Math.Round(start * (0.85m + rnd.Next(7) * 0.05m), 2);
                    if (next != price)
                        db.PriceHistory.Add(new PriceHistoryEntry { ProductId = p.Id, PreviousPrice = price, NewPrice = next, AtUtc = today.AddDays(d - 89).ToDateTime(new TimeOnly(4, 0), DateTimeKind.Utc), By = "lab", Reason = "teste" });
                    price = next;
                }
                days[d] = price;
            }
            priceOn[p.Id] = days;
            p.Price = price;
            p.Cost = costOn[p.Id].Count > 0 ? costOn[p.Id][^1].Cost : 0m;
            db.Update(p);
        }
        await db.SaveChangesAsync();

        // 10 mercados: normais, vencidos, orgânicos, em bandeja, só promoção e atacado
        for (var m = 0; m < 10; m++)
            for (var i = 0; i < products.Count; i++)
            {
                var p = products[i];
                if (rnd.Next(100) < 35 || i % 17 == 5) continue; // alguns produtos ficam sem mercado nenhum
                var wholesale = m == 9;
                var kind = rnd.Next(100);
                var price = Math.Round(p.Price * (wholesale ? 0.65m : (i % 13 == 2 ? 0.72m : 0.85m) + (decimal)rnd.NextDouble() * (i % 13 == 2 ? 0.1m : 0.4m)), 2);
                db.MarketReferences.Add(new MarketReference
                {
                    Establishment = wholesale ? "Atacado Teste" : $"Mercado Teste {m + 1}", Region = "Teste", ProductId = p.Id, ProductName = kind < 6 ? p.Name + " orgânico" : p.Name, Classification = kind < 6 ? "organic" : "conventional",
                    Unit = p.SaleMode == "kg" ? "kg" : "un", Quantity = 1m, Packaging = kind is >= 6 and < 12 ? "tray" : "loose", Wholesale = wholesale, NormalPrice = kind is >= 12 and < 17 ? 0m : price, PromoPrice = kind is >= 12 and < 17 ? price : null,
                    CollectedOn = today.AddDays(kind is >= 17 and < 25 || i % 19 == 4 ? -40 : -rnd.Next(12)), Source = "laboratório", Confidence = kind > 60 ? "high" : "medium", Responsible = "lab"
                });
            }
        await db.SaveChangesAsync();

        // pedidos: poucos produtos concentram a venda; batata puxa cebola de propósito
        var popularity = products.Select((p, i) => (p, Weight: 1.0 / Math.Pow(1 + (i * 37 % products.Count), 0.9))).Where(x => !fresh.Contains(x.p.Id)).ToList();
        var never = products.Where((_, i) => i % 23 == 11).Select(p => p.Id).ToHashSet();
        popularity = popularity.Where(x => !never.Contains(x.p.Id)).ToList();
        var potato = products.First(p => p.Id.StartsWith("batata", StringComparison.Ordinal) && !never.Contains(p.Id));
        var onion = products.First(p => p.Id.StartsWith("cebola", StringComparison.Ordinal) && !never.Contains(p.Id));
        var firstPrice = priceOn.ToDictionary(x => x.Key, x => (double)x.Value[0]);
        var users = Enumerable.Range(0, 900).Select(i => $"lab-cliente-{i}").ToArray();
        var number2 = 0;
        for (var chunk = 0; chunk < orderCount; chunk += 1000)
        {
            await using var part = Open();
            var orders = new List<Order>();
            for (var k = chunk; k < Math.Min(orderCount, chunk + 1000); k++)
            {
                var d = rnd.Next(90);
                var day = today.AddDays(d - 89);
                var at = day.ToDateTime(new TimeOnly(11 + rnd.Next(10), rnd.Next(60)), DateTimeKind.Utc);
                if (at > now) at = now.AddMinutes(-rnd.Next(1, 30));
                if (DateOnly.FromDateTime(at.AddHours(-3)) != day) at = day.ToDateTime(new TimeOnly(3, 1), DateTimeKind.Utc);
                var chosen = new HashSet<Product>();
                var size = 1 + rnd.Next(6);
                while (chosen.Count < size)
                {
                    // roleta com reação ao preço: 1% mais caro, 1,5% menos escolhido
                    double Pull((Product p, double Weight) x) => elastic.Contains(x.p.Id) ? x.Weight * Math.Pow((double)priceOn[x.p.Id][d] / firstPrice[x.p.Id], -1.5) : x.Weight;
                    var spin = rnd.NextDouble() * popularity.Sum(Pull);
                    foreach (var x in popularity) if ((spin -= Pull(x)) <= 0) { chosen.Add(x.p); break; }
                }
                if (chosen.Contains(potato) && rnd.Next(100) < 55) chosen.Add(onion);
                var promo = rnd.Next(100) < 8;
                var order = new Order
                {
                    Id = $"lab-{++number2:000000}", UserId = rnd.Next(100) < 90 ? users[(int)(Math.Pow(rnd.NextDouble(), 2) * users.Length)] : "", CustomerName = "Cliente Teste", Address = "Rua Teste, 1", DeliveryDate = day.ToString("yyyy-MM-dd"), RequestKey = $"lab-{number2}",
                    Stage = rnd.Next(100) < 4 ? OrderStage.Recusado : OrderStage.Entregue, PaymentMethod = rnd.Next(100) < 70 ? "pix" : "card", PaymentStatus = "paid", PaidAtUtc = at, AcceptedAtUtc = at, CreatedAtUtc = at, DeliveredAtUtc = at.AddHours(1),
                    DeliveryFee = rnd.Next(2) == 0 ? 0m : 6.90m, AppliedCouponCode = promo ? "LAB10" : null
                };
                foreach (var p in chosen.OrderBy(p => p.Id, StringComparer.Ordinal))
                {
                    var half = p.SaleMode == "kg" && rnd.Next(3) == 0;
                    var unit = half ? Math.Round(priceOn[p.Id][d] / 2m, 2, MidpointRounding.AwayFromZero) : priceOn[p.Id][d];
                    order.LineItems.Add(new OrderLineItem { ProductId = p.Id, ProductName = p.Name, Quantity = 1 + rnd.Next(3), UnitPrice = unit, Label = half ? "500g" : p.Unit, Picked = true });
                }
                order.Subtotal = order.LineItems.Sum(l => l.UnitPrice * l.Quantity);
                order.CouponDiscount = promo ? Math.Round(order.Subtotal * 0.1m, 2, MidpointRounding.AwayFromZero) : 0m;
                order.Total = order.Subtotal - order.CouponDiscount + order.DeliveryFee;
                orders.Add(order);
            }
            part.Orders.AddRange(orders);
            await part.SaveChangesAsync();
            foreach (var o in orders)
            {
                var d = DateOnly.FromDateTime(o.CreatedAtUtc.AddHours(-3));
                var left = o.CouponDiscount;
                for (var i = 0; i < o.LineItems.Count; i++)
                {
                    var l = o.LineItems[i];
                    var p = products.First(x => x.Id == l.ProductId);
                    var full = l.UnitPrice * l.Quantity;
                    var off = i == o.LineItems.Count - 1 ? left : Math.Round(o.CouponDiscount * full / o.Subtotal, 2, MidpointRounding.AwayFromZero);
                    left -= off;
                    var kg = l.Label == "500g" ? 0.5m : 1m;
                    var known = costOn[p.Id].Where(c => c.Day <= d).Select(c => (decimal?)c.Cost).LastOrDefault() ?? costOn[p.Id].Select(c => (decimal?)c.Cost).FirstOrDefault();
                    part.OrderCostEntries.Add(new OrderCostEntry
                    {
                        OrderId = o.Id, OrderLineItemId = l.Id, ProductId = p.Id, SaleMode = p.SaleMode, CommercialUnit = l.Label, Quantity = l.Quantity, CostQuantity = kg * l.Quantity, WeightKg = p.SaleMode == "kg" ? kg * l.Quantity : null,
                        ExpectedUnitCost = known, CostSource = known is null ? "unknown" : "approved_table", ListPrice = l.UnitPrice, DiscountAmount = off, NetRevenue = full - off, PolicyVersion = 1, RecordedAtUtc = o.CreatedAtUtc
                    });
                }
                part.OrderFinancialSnapshots.Add(new OrderFinancialSnapshot { OrderId = o.Id, PolicyVersion = 1, PixFeePct = 1m, CardFeePct = 4m, CashFeePct = 1.5m, InstallmentFeePct = 0m, TaxPct = 6m, PackagingEstimate = 1.20m, LogisticsEstimate = 5m, OtherCostPerUnit = 0.05m, RecordedAtUtc = o.CreatedAtUtc });
                foreach (var l in o.LineItems) if (rnd.Next(3) == 0) part.ShopEvents.Add(new ShopEvent { SessionId = o.UserId + "s", EventType = "impression", ProductId = l.ProductId, Surface = "home", OccurredAtUtc = o.CreatedAtUtc, ReceivedAtUtc = o.CreatedAtUtc });
            }
            await part.SaveChangesAsync();
        }
        Assert.True(await db.Orders.CountAsync(o => o.Id.StartsWith("lab-")) == orderCount);
    }
}
