using Fruvi.Algorithms.Services;
using Fruvi.Api.Bridge;
using Fruvi.Domain.Entities;
using Fruvi.Domain.Enums;

namespace Fruvi.Tests;

public class BridgeMappingTests
{
    private static readonly AgentsBridgeOptions Opt = new() { Region = "jundiai", FulfillmentCostCents = 120, VariableFeeBps = 0 };
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 18, 0, 0, TimeSpan.Zero);
    private static readonly IPricingEngine Pricing = new FruviPricingEngine();

    private static Product Limao(string mode = "kg") => new()
    {
        Id = "limao", Name = "Limão", Unit = mode == "un" ? "1 un" : "1 kg", SaleMode = mode, Cost = 5.125m, Price = 8.50m,
        UpdatedAtUtc = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc)
    };

    private static Order Ord(string id, DateTime createdUtc, string label, int qty, decimal unitPrice, OrderStage stage = OrderStage.Entregue) => new()
    {
        Id = id, CreatedAtUtc = createdUtc, Stage = stage,
        LineItems = [new OrderLineItem { OrderId = id, ProductId = "limao", Quantity = qty, UnitPrice = unitPrice, Label = label }]
    };

    [Fact]
    public void Offer_usa_centavos_exatos_e_nao_envia_estoque()
    {
        var o = BridgeMapping.Offer(Limao(), Opt, Now, out var skip)!;
        Assert.Null(skip);
        Assert.Equal(513, o.LandedCostCents);           // 5,125 arredonda para cima (away from zero)
        Assert.Equal(850, o.SalePriceCents);
        Assert.Equal(120, o.FulfillmentCostCents);
        Assert.Equal(0, o.AvailableMilli);              // estoque nunca é inventado
        Assert.Equal("kg", o.Unit);
        Assert.Equal("jundiai", o.Region);
        Assert.True(o.CostAt <= Now);
    }

    [Theory]
    [InlineData(0, 8.5, "sem_custo")]
    [InlineData(5, 0, "sem_preco")]
    public void Offer_pula_produto_sem_custo_ou_preco(double cost, double price, string reason)
    {
        var p = Limao(); p.Cost = (decimal)cost; p.Price = (decimal)price;
        Assert.Null(BridgeMapping.Offer(p, Opt, Now, out var skip));
        Assert.Equal(reason, skip);
    }

    [Fact]
    public void Offer_pula_id_invalido_e_respeita_modo_un()
    {
        var bad = Limao(); bad.Id = "limão/x";
        Assert.Null(BridgeMapping.Offer(bad, Opt, Now, out var skip));
        Assert.Equal("id_invalido", skip);
        Assert.Equal("un", BridgeMapping.Offer(Limao("un"), Opt, Now, out _)!.Unit);
    }

    [Fact]
    public void Offer_data_de_custo_futura_vira_agora()
    {
        var p = Limao(); p.UpdatedAtUtc = Now.UtcDateTime.AddHours(5);
        Assert.Equal(Now, BridgeMapping.Offer(p, Opt, Now, out _)!.CostAt);
    }

    [Fact]
    public void Vendas_preenche_dias_sem_pedido_com_zero_e_exclui_hoje_e_recusados()
    {
        var today = new DateOnly(2026, 12, 6);
        var orders = new[]
        {
            Ord("a", new DateTime(2026, 12, 3, 15, 0, 0, DateTimeKind.Utc), "1 kg", 2, 8.5m),
            Ord("b", new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc), "500g", 1, 4.25m),
            Ord("r", new DateTime(2026, 12, 4, 16, 0, 0, DateTimeKind.Utc), "1 kg", 9, 8.5m, OrderStage.Recusado),
            Ord("h", new DateTime(2026, 12, 6, 15, 0, 0, DateTimeKind.Utc), "1 kg", 1, 8.5m)
        };
        var days = BridgeMapping.SalesDays(Limao(), orders, new DateOnly(2026, 12, 3), today, 14, Pricing);
        Assert.Equal([new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 5)], days.Select(d => d.Date));
        Assert.Equal((1, 2000L, 1700L), (days[0].Orders, days[0].QuantityMilli, days[0].RevenueCents));
        Assert.Equal((1, 500L, 425L), (days[1].Orders, days[1].QuantityMilli, days[1].RevenueCents));
        Assert.Equal((0, 0L, 0L), (days[2].Orders, days[2].QuantityMilli, days[2].RevenueCents));
        Assert.All(days, d => Assert.True(d.Complete));
    }

    [Theory]
    [InlineData("500g", 500L)]
    [InlineData("2 kg", 2000L)]
    [InlineData("1 kg · Pronta hoje", 1000L)]
    [InlineData("3 kg (-10%)", 3000L)]
    [InlineData("Caixa fechada", null)]
    [InlineData("balde misterioso", null)]
    public void Porcao_kg_so_aceita_peso_inequivoco(string label, long? expected) => Assert.Equal(expected, BridgeMapping.PortionMilli(Limao(), label));

    [Fact]
    public void Porcao_un_so_aceita_a_propria_unidade()
    {
        var p = Limao("un");
        Assert.Equal(1000L, BridgeMapping.PortionMilli(p, "1 un"));
        Assert.Equal(5000L, BridgeMapping.PortionMilli(p, "5 un"));
        Assert.Null(BridgeMapping.PortionMilli(p, "500g"));
    }

    [Fact]
    public void Vendas_porcao_desconhecida_marca_dia_incompleto_sem_adivinhar()
    {
        var orders = new[] { Ord("x", new DateTime(2026, 12, 4, 15, 0, 0, DateTimeKind.Utc), "balde misterioso", 2, 8.5m) };
        var days = BridgeMapping.SalesDays(Limao(), orders, new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 6), 14, Pricing);
        Assert.False(days.Single(d => d.Date == new DateOnly(2026, 12, 4)).Complete);
    }

    [Fact]
    public void Vendas_dia_vira_pelo_fuso_de_brasilia()
    {
        // 01:00 UTC de 05/12 ainda é 22:00 de 04/12 em Brasília.
        var orders = new[] { Ord("n", new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc), "1 kg", 1, 8.5m) };
        var days = BridgeMapping.SalesDays(Limao(), orders, new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 6), 14, Pricing);
        Assert.Equal(1, days.Single(d => d.Date == new DateOnly(2026, 12, 4)).Orders);
        Assert.Equal(0, days.Single(d => d.Date == new DateOnly(2026, 12, 5)).Orders);
    }

    [Fact]
    public void Vendas_sem_historico_suficiente_nao_envia_nada()
        => Assert.Empty(BridgeMapping.SalesDays(Limao(), [], new DateOnly(2026, 12, 6), new DateOnly(2026, 12, 6), 14, Pricing));
}
