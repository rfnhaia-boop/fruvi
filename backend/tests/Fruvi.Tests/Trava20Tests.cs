using Fruvi.Algorithms.Models;
using Fruvi.Algorithms.Services;
using Fruvi.Domain.Entities;
using Xunit;

namespace Fruvi.Tests;

/// <summary>Regra do fundador: com campanha, peso e cupom somados, pelo menos 20% da venda fica com a Fruvi.</summary>
public class Trava20Tests
{
    private static readonly FruviPricingEngine Engine = new();
    private static readonly AppConfigSetting Shop = new() { MinOrderForFreeShipping = 150m, StandardDeliveryFee = 15m };
    private static readonly string[] Portions = ["500g", "1 kg", "2 kg", "3 kg", "5 kg", "10 kg", "15 kg", "30 kg"];
    private static readonly decimal[] Kilos = [0.5m, 1m, 2m, 3m, 5m, 10m, 15m, 30m];

    private static (CartEvaluationResult Cart, decimal Cost, decimal Margin) Buy(IEnumerable<(Product P, int Portion, int Qty)> bag, Coupon? coupon, decimal campaignPct)
    {
        var items = bag.ToList();
        Campaign[] campaigns = campaignPct > 0 ? [new() { Id = "c", Active = true, DiscountPct = campaignPct, ProductIdsCsv = string.Join(',', items.Select(i => i.P.Id)) }] : [];
        var cart = items.Select(i =>
        {
            var line = Engine.ResolveLinePrice(i.P, Portions[i.Portion], campaigns);
            return new CartItemInput(i.P.Id, i.Qty, line.UnitPrice, line.Label, line.FloorPrice);
        }).ToList();
        var r = Engine.EvaluateCart(new CartEvaluationRequest(cart, coupon?.Code, Shop, coupon is null ? [] : [coupon]));
        var goods = r.Subtotal - r.AutoDiscount - r.CouponDiscount;
        var cost = items.Sum(i => i.P.Cost * Kilos[i.Portion] * i.Qty);
        return (r, cost, goods > 0 ? (goods - cost) / goods * 100m : 0m);
    }

    private static Product Kg(string id, decimal price, decimal cost) => new() { Id = id, Name = id, Price = price, Cost = cost, Unit = "1 kg", SaleMode = "kg", Active = true };

    [Fact]
    public void Nenhuma_combinacao_de_desconto_fura_os_20_por_cento()
    {
        var rnd = new Random(20);
        for (var n = 0; n < 20_000; n++)
        {
            var bag = Enumerable.Range(0, rnd.Next(1, 9)).Select(i =>
            {
                var price = Math.Round(3m + (decimal)rnd.NextDouble() * 45m, 2);
                // de 3% a 50% de margem no preço cheio: entra também produto que já nasce apertado
                return (Kg("p" + i, price, Math.Round(price * (0.50m + (decimal)rnd.NextDouble() * 0.47m), 2)), rnd.Next(Portions.Length), rnd.Next(1, 4));
            }).ToList();
            decimal pct = new[] { 0.05m, 0.10m, 0.15m, 0.50m }[rnd.Next(4)];
            var coupon = rnd.Next(5) == 0 ? new Coupon { Code = "X", Type = "fixed", Value = 60m, Active = true } : new Coupon { Code = "X", Type = "pct", Value = pct, Active = true };
            var with = Buy(bag, coupon, new[] { 0m, 15m, 40m }[rnd.Next(3)]);
            // ou ficam os 20%, ou o cupom não tirou nem um centavo
            Assert.True(with.Margin >= 20m || with.Cart.CouponDiscount == 0m, $"{with.Margin:0.00}% com cupom de {with.Cart.CouponDiscount}");
        }
    }

    [Fact]
    public void Produto_com_folga_recebe_o_cupom_inteiro()
    {
        var r = Buy([(Kg("a", 13.50m, 9m), 1, 12)], new Coupon { Code = "X", Type = "pct", Value = 0.15m, Active = true }, 0m);
        Assert.InRange(r.Cart.CouponDiscount, 24.20m, 24.30m); // 15% de 162, menos os centavos do piso
        Assert.True(r.Margin > 21m);
    }

    [Fact]
    public void Produto_apertado_segura_o_cupom_dos_outros()
    {
        var tight = Kg("apertado", 14.49m, 12.60m);
        Assert.Equal((0, 10), (tight.MaxOffPct, tight.HoldPct));
        Assert.Equal(14.49m, Engine.ResolveLinePrice(tight, "1 kg", []).UnitPrice); // o preço dele não muda
        var coupon = new Coupon { Code = "X", Type = "pct", Value = 0.15m, Active = true };
        Assert.Equal(0m, Buy([(tight, 1, 6)], coupon, 0m).Cart.CouponDiscount);
        var mixed = Buy([(tight, 1, 6), (Kg("folgado", 13.50m, 9m), 1, 6)], coupon, 0m);
        Assert.InRange(mixed.Cart.CouponDiscount, 0.01m, 0.15m * mixed.Cart.Subtotal);
        Assert.True(mixed.Margin >= 20m);
    }

    [Fact]
    public void Sem_custo_ou_com_folga_nao_segura_nada()
    {
        Assert.Equal(0, Kg("a", 10m, 0m).HoldPct);
        Assert.Equal(0, Kg("b", 10m, 8m).HoldPct);
        Assert.Equal(5, Kg("c", 10m, 8.01m).HoldPct);
    }
}

/// <summary>O cadastro falhava com "já existe uma conta" quando o número curto do endereço repetia o de outro cliente.</summary>
public class NumeroDoEnderecoTests
{
    [Theory]
    [InlineData("Endpoints/AuthEndpoints.cs")]
    [InlineData("Auth/GoogleSignIn.cs")]
    public void Numero_sorteado_e_longo_o_bastante_para_nao_repetir(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Fruvi.Api"))) dir = dir.Parent;
        var code = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Fruvi.Api", file));
        var ids = System.Text.RegularExpressions.Regex.Matches(code, @"\$""(addr|pay)-\{Guid\.NewGuid\(\):N\}""\[\.\.(\d+)\]");
        Assert.NotEmpty(ids);
        Assert.All(ids, m => Assert.True(int.Parse(m.Groups[2].Value) - m.Groups[1].Length - 1 >= 16, m.Value));
    }
}
