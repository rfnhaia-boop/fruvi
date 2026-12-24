using System.Globalization;
using System.Text.Json;
using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Pricing;
using Fruvi.Algorithms.Profitability;
using Fruvi.Algorithms.Purchasing;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;

namespace Fruvi.Tests;

/// <summary>
/// Confere o sistema contra uma referência feita fora dele (scripts/auditoria_referencia.py, em frações exatas).
/// FRUVI_REFERENCIA aponta para um arquivo maior, com milhares de combinações.
/// </summary>
public class AuditReferenceTests
{
    private static readonly JsonElement All = Load();

    private static JsonElement Load()
    {
        var file = Environment.GetEnvironmentVariable("FRUVI_REFERENCIA");
        if (string.IsNullOrEmpty(file)) file = Path.Combine(AppContext.BaseDirectory, "Data", "auditoria-referencia.json");
        return JsonDocument.Parse(File.ReadAllText(file)).RootElement;
    }

    private static decimal D(JsonElement e, string name) => decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
    private static decimal? N(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : D(e, name);
    private static string T(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private static void Each(string group, Func<JsonElement, IEnumerable<string>> check)
    {
        var items = All.GetProperty(group).EnumerateArray().ToList();
        var bad = items.SelectMany(e => check(e).Select(m => $"{m}  <= {e}")).ToList();
        Assert.True(bad.Count == 0, $"{group}: {bad.Count} divergências em {items.Count}\n" + string.Join("\n", bad.Take(8)));
    }

    private static IEnumerable<string> Same(string what, decimal? expected, decimal? actual)
    {
        if (expected != actual) yield return $"{what}: esperado {expected}, veio {actual}";
    }

    private static PricingCosts Costs(JsonElement e) => new(D(e, "fee"), D(e, "tax"), D(e, "pack"), D(e, "log"), D(e, "other"), "teste");

    [Fact]
    public void Markup_margem_e_contribuicao() => Each("preco", e =>
    {
        var r = PricingGuard.Scenario(D(e, "price"), D(e, "cost"), Costs(e));
        return [.. Same("markup", D(e, "markup"), r.MarkupPct), .. Same("margem bruta", D(e, "gross"), r.GrossMarginPct),
            .. Same("contribuição", D(e, "contribution"), r.Contribution), .. Same("margem", D(e, "margin"), r.ContributionMarginPct)];
    });

    [Fact]
    public void Preco_minimo_protegido() => Each("minimo", e =>
    {
        var (cost, costs, min) = (D(e, "cost"), Costs(e), D(e, "min"));
        var r = PricingGuard.Minimum(cost, costs, D(e, "floor"), min);
        var bad = new List<string>(Same("piso", D(e, "commercial"), r.CommercialFloor));
        if (r.Feasible != e.GetProperty("feasible").GetBoolean()) bad.Add($"viável: {r.Feasible}");
        if (r.ContributionFloor is not { } p) return bad;
        // conta refeita aqui, sem usar a do sistema: cada cobrança em centavos
        decimal C(decimal v) => decimal.Floor(v * 100m + 0.5m) / 100m;
        decimal Margin(decimal x) => (x - cost - C(x * D(e, "fee") / 100m) - C(x * D(e, "tax") / 100m) - C(x * D(e, "pack") / 100m) - C(x * D(e, "log") / 100m) - C(D(e, "other"))) * 100m / x;
        for (var x = p; x < p + 0.10m; x += 0.01m) if (Margin(x) < min) bad.Add($"{x} não garante {min}% ({Margin(x)})");
        if (p > 0.01m && Margin(p - 0.01m) >= min) bad.Add($"{p - 0.01m} já garantia a margem");
        bad.AddRange(Same("mínimo", Math.Max(p, D(e, "commercial")), r.Price));
        return bad;
    });

    [Fact]
    public void Final_de_preco() => Each("redondo", e => Same("arredondado", D(e, "result"), PricingGuard.Round(D(e, "price"), T(e, "mode"))));

    [Fact]
    public void Compra_desconto_e_acrescimo() => Each("compra", e =>
        [.. Same("custo", Math.Round(D(e, "net"), 4, MidpointRounding.AwayFromZero), PurchasingMath.Net(D(e, "list"), D(e, "discount"))),
         .. Same("venda", D(e, "sale"), PurchasingMath.SuggestedSale(D(e, "list"), D(e, "surcharge")))]);

    [Fact]
    public void Caixa_unidade_kg_e_grama() => Each("caixa", e =>
    {
        var r = PurchasingMath.Box(D(e, "demand"), D(e, "loose"), D(e, "box"), D(e, "content"));
        decimal R4(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero);
        return [.. Same("custo por unidade", R4(D(e, "unit")), r.BoxUnitCost), .. Same("total", R4(D(e, "total")), r.Total), .. Same("economia", R4(D(e, "saving")), r.Saving),
            .. (Math.Abs(r.BoxUnitCost / 1000m - D(e, "gram")) > 0.0000001m ? new[] { "grama" } : [])];
    });

    [Fact]
    public void Preco_da_linha_com_campanha_peso_e_piso() => Each("linha", e =>
    {
        var p = new Product { Id = "x", Price = D(e, "price"), Cost = D(e, "cost"), Unit = T(e, "unit"), SaleMode = T(e, "sale") };
        var camp = D(e, "campaign");
        Campaign[] campaigns = camp > 0 ? [new Campaign { Id = "c", Active = true, DiscountPct = camp, ProductIdsCsv = "x" }] : [];
        var r = new FruviPricingEngine().ResolveLinePrice(p, T(e, "label"), campaigns);
        return [.. Same("desconto máximo", e.GetProperty("maxOff").GetInt32(), p.MaxOffPct), .. Same("preço", D(e, "result"), r.UnitPrice)];
    });

    [Fact]
    public void Sacola_cupom_piso_e_frete() => Each("sacola", e =>
    {
        var kind = T(e, "coupon");
        Coupon[] coupons = kind.Length == 0 ? [] : [new Coupon { Code = "X", Active = true, Type = kind == "min" ? "pct" : kind, Value = D(e, "value"), MinOrder = D(e, "couponMin") }];
        var r = new FruviPricingEngine().EvaluateCart(new CartEvaluationRequest(
            e.GetProperty("items").EnumerateArray().Select((i, n) => new CartItemInput("p" + n, i.GetProperty("q").GetInt32(), D(i, "p"), null, D(i, "f"))).ToList(),
            kind.Length == 0 ? null : "X", new AppConfigSetting { MinOrderForFreeShipping = D(e, "minOrder"), AutoDiscountPct = D(e, "auto"), StandardDeliveryFee = D(e, "fee") }, coupons));
        return [.. Same("subtotal", D(e, "subtotal"), r.Subtotal), .. Same("desconto", D(e, "discount"), r.AutoDiscount), .. Same("cupom", D(e, "couponDiscount"), r.CouponDiscount),
            .. Same("frete", D(e, "delivery"), r.DeliveryFee), .. Same("total", D(e, "total"), r.FinalTotal)];
    });

    [Fact]
    public void Cupom_com_categorias_exclusoes_e_teto() => Each("cupom", e =>
    {
        string List(string n) => string.Join(',', e.GetProperty(n).EnumerateArray().Select(x => x.GetString()));
        var coupon = new Coupon { Code = "X", Active = true, Type = T(e, "coupon"), Value = D(e, "value"), MaxDiscount = N(e, "max"), CategoriesCsv = List("cats"), ProductIdsCsv = List("only"),
            ExcludedIdsCsv = List("out"), ExcludePromo = e.GetProperty("noPromo").GetBoolean(), ExcludeBulk = e.GetProperty("noBulk").GetBoolean() };
        var r = new FruviPricingEngine().EvaluateCart(new CartEvaluationRequest(
            e.GetProperty("items").EnumerateArray().Select(i => new CartItemInput(T(i, "id"), i.GetProperty("q").GetInt32(), D(i, "p"), null, D(i, "f"), T(i, "cat"), i.GetProperty("promo").GetBoolean(), i.GetProperty("bulk").GetBoolean())).ToList(),
            "X", new AppConfigSetting { MinOrderForFreeShipping = D(e, "minOrder"), AutoDiscountPct = D(e, "auto"), StandardDeliveryFee = D(e, "fee") }, [coupon]));
        return [.. Same("vale", e.GetProperty("valid").GetBoolean() ? 1m : 0m, r.CouponValid ? 1m : 0m), .. Same("desconto", D(e, "discount"), r.AutoDiscount), .. Same("cupom", D(e, "couponDiscount"), r.CouponDiscount), .. Same("total", D(e, "total"), r.FinalTotal)];
    });

    private static OrderResult Result(JsonElement e) => new ProfitabilityEngine().Evaluate(new OrderEconomics
    {
        Lines = e.GetProperty("lines").EnumerateArray().Select((l, n) => new EconomicLine(n, "p" + n, "", D(l, "rev"), D(l, "disc"), D(l, "cost"), true, D(l, "q"))).ToList(),
        DeliveryFee = D(e, "delivery"), Total = D(e, "total"), ConfirmedFee = N(e, "real"), FeePct = D(e, "fee"), Installments = e.GetProperty("inst").GetInt32(), InstallmentFeePct = D(e, "extra"),
        TaxPct = D(e, "tax"), PackagingEstimate = D(e, "pack"), LogisticsEstimate = D(e, "log"), OtherCostPerUnit = D(e, "other"),
        Returns = D(e, "returns"), FeeRecovered = D(e, "feeBack"), GoodsRecovered = D(e, "goods")
    });

    [Fact]
    public void Resultado_do_pedido() => Each("pedido", e =>
    {
        var r = Result(e);
        return [.. Same("bruta", D(e, "gross"), r.GrossRevenue.Value), .. Same("líquida", D(e, "net"), r.NetRevenue.Value), .. Same("custo", D(e, "cogs"), r.Cogs.Value),
            .. Same("resultado bruto", D(e, "grossResult"), r.GrossResult.Value), .. Same("taxa", D(e, "feeOut"), r.PaymentFee.Value), .. Same("contribuição", D(e, "contribution"), r.Contribution.Value)];
    });

    /// <summary>Somar a contribuição de cada item tem de dar a contribuição do pedido, no centavo.</summary>
    [Fact]
    public void Soma_dos_itens_fecha_com_o_pedido() => Each("pedido", e =>
    {
        var r = Result(e);
        return Same("soma dos itens", r.Contribution.Value, r.Lines.Sum(l => l.Contribution));
    });

    [Fact]
    public void Despesa_proporcional_e_equilibrio()
    {
        Each("rateio", e =>
        {
            var v = FinanceRanges.Prorate(D(e, "amount"), DateOnly.Parse(T(e, "month")), new FinanceRanges.Range(DateOnly.Parse(T(e, "a")), DateOnly.Parse(T(e, "b")), ""));
            return Math.Abs(v - D(e, "result")) > 0.00001m ? [$"rateio {v}"] : [];
        });
        Each("equilibrio", e =>
        {
            int? I(string n) => e.GetProperty(n).ValueKind == JsonValueKind.Null ? null : e.GetProperty(n).GetInt32();
            var r = Breakeven.Project(D(e, "fixed"), D(e, "contribution"), D(e, "revenue"), I("n")!.Value, I("days"), 0m);
            return [.. Same("faturamento", N(e, "required"), r.RequiredRevenue), .. Same("pedidos", I("orders"), r.OrdersPerMonth), .. Same("por dia", I("perDay"), r.OrdersPerDay)];
        });
    }

    [Fact]
    public void Quanto_cada_porcao_consome() => Each("porcao", e =>
        Same("unidades", D(e, "result"), CostUnits.PerPortion(T(e, "sale"), T(e, "unit"), T(e, "label")).Units));
}
