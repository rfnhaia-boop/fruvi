using Fruvi.Algorithms.Profitability;
using Fruvi.Api.Money;
using Fruvi.Domain.Entities;

namespace Fruvi.Tests;

/// <summary>Fase 04G: regra única das devoluções, formas de pagamento e critérios de despesa (contas puras).</summary>
public sealed class Phase04GMathTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static RefundEntry G(decimal v, int day = 0) => new("gateway", v, T0.AddDays(day));
    private static RefundEntry M(decimal v, int day = 0) => new("manual", v, T0.AddDays(day));

    [Fact]
    public void Mesmo_valor_dos_dois_lados_conta_uma_vez_e_guarda_a_data_do_registro()
    {
        var r = Refunds.Unify(100m, [G(10m, 3), M(10m, 1)]);
        Assert.Equal((10m, 10m, false, true), (r.Total, r.Possible, r.Review, r.Matched));
        Assert.Equal(T0.AddDays(1), Assert.Single(r.Moves).AtUtc);
    }

    [Fact]
    public void Dois_registros_a_mao_que_somam_o_estorno_sao_o_mesmo_dinheiro()
    {
        var r = Refunds.Unify(100m, [G(15m, 3), M(10m), M(5m, 1), M(7m, 2)]);
        Assert.Equal((22m, false, true), (r.Total, r.Review, r.Matched)); // 15 casado + 7 por fora
    }

    [Fact]
    public void Valores_que_nao_batem_pedem_conferencia_e_mostram_so_o_comprovado()
    {
        var r = Refunds.Unify(100m, [G(10m, 3), M(6m)]);
        Assert.Equal((10m, 16m, true), (r.Total, r.Possible, r.Review));
        Assert.Equal((10m, false), (Refunds.Unify(100m, [G(10m, 3), M(6m)], Refunds.Same) is var s ? s.Total : 0m, s.Review));
        Assert.Equal((16m, false), (Refunds.Unify(100m, [G(10m, 3), M(6m)], Refunds.Apart) is var a ? a.Total : 0m, a.Review));
    }

    [Fact]
    public void Decisao_de_que_sao_dois_vale_mesmo_com_valores_iguais() =>
        Assert.Equal(20m, Refunds.Unify(100m, [G(10m, 3), M(10m)], Refunds.Apart).Total);

    [Fact]
    public void Devolucao_do_cancelamento_ja_desconta_o_estorno_anterior_e_soma_com_ele()
    {
        // estorno de 30; depois cancelou, sobrou devolver 70 e alguém devolveu
        var r = Refunds.Unify(100m, [G(30m, 0), new("cancel", 70m, T0.AddDays(2), T0.AddDays(1))]);
        Assert.Equal((100m, false), (r.Total, r.Review));
        // devolveu o cancelamento pelo próprio provedor: o aviso posterior é o mesmo dinheiro
        Assert.Equal(100m, Refunds.Unify(100m, [new("cancel", 100m, T0.AddDays(1), T0), G(100m, 2)]).Total);
    }

    [Fact]
    public void Nunca_passa_do_total_do_pedido_e_o_teto_dispensa_conferencia()
    {
        var r = Refunds.Unify(100m, [G(100m, 1), M(40m)]);
        Assert.Equal((100m, false), (r.Total, r.Review));
        Assert.Equal(100m, r.Moves.Sum(m => m.Amount));
    }

    [Fact]
    public void Qualquer_combinacao_fica_entre_o_maior_lado_e_a_soma()
    {
        var random = new Random(4);
        for (var i = 0; i < 4000; i++)
        {
            var cap = random.Next(1, 20000) / 100m;
            var list = Enumerable.Range(0, random.Next(0, 7)).Select(_ => random.Next(2) == 0 ? G(random.Next(1, 3000) / 100m, random.Next(9)) : M(random.Next(1, 3000) / 100m, random.Next(9))).ToList();
            var g = list.Where(e => e.Source == "gateway").Sum(e => e.Amount);
            var m = list.Sum(e => e.Amount) - g;
            var r = Refunds.Unify(cap, list);
            Assert.InRange(r.Total, Math.Min(cap, Math.Max(g, m)), Math.Min(cap, g + m));
            Assert.InRange(r.Possible, r.Total, Math.Min(cap, g + m));
            Assert.Equal(r.Total, r.Moves.Sum(x => x.Amount));
            Assert.Equal(r.Possible > r.Total, r.Review);
        }
    }

    // ---------- formas de pagamento ----------

    private static readonly PaymentModes.History NoHistory = new(null, 0, new Dictionary<string, (decimal, int)>());

    [Fact]
    public void Cada_forma_de_pagamento_tem_a_sua_contribuicao()
    {
        var r = PaymentModes.Build(20m, 10m, new(1m, 5m, 2m, 0m, 0m, 0m), NoHistory);
        decimal? Of(string key) => r.Modes.Single(m => m.Key == key).Contribution;
        Assert.Equal((9.80m, 9.00m, 8.60m, 10.00m), (Of("pix"), Of("card"), Of("card_installments"), Of("cash")));
        Assert.Equal((9.00m, "conservative"), (r.Headline, r.Basis)); // antes mostrava só o Pix: 9,80
        Assert.Null(Of("weighted"));
        Assert.False(r.Modes.Single(m => m.Key == "card_installments").Offered);
    }

    [Fact]
    public void Media_do_que_aconteceu_so_vale_com_amostra_suficiente()
    {
        PaymentModes.History H(int n) => new(3m, n, new Dictionary<string, (decimal, int)> { ["pix"] = (1m, n) });
        Assert.Equal("conservative", PaymentModes.Build(20m, 10m, new(1m, 5m, 2m, 0m, 0m, 0m), H(19)).Basis);
        var r = PaymentModes.Build(20m, 10m, new(1m, 5m, 2m, 0m, 0m, 0m), H(20));
        Assert.Equal((9.40m, "weighted"), (r.Headline, r.Basis));
    }

    [Fact]
    public void Taxa_que_ninguem_informou_fica_sem_valor()
    {
        var r = PaymentModes.Build(20m, 10m, new(1m, null, null, null, 0m, 0m), NoHistory);
        Assert.Equal(Certainty.Pending, r.Modes.Single(m => m.Key == "card").Status);
        Assert.Null(r.Modes.Single(m => m.Key == "card_installments").Contribution);
        Assert.Equal((9.80m, Certainty.Partial), (r.Headline, r.Status)); // só conhece o Pix: não é cenário completo
        Assert.Equal("without_fee", PaymentModes.Build(20m, 10m, new(null, null, null, null, null, null), NoHistory).Basis);
        Assert.Null(PaymentModes.Build(20m, null, new(1m, 5m, 2m, 0m, 0m, 0m), NoHistory).Headline);
    }

    // ---------- despesas ----------

    [Fact]
    public void Despesas_tem_um_criterio_para_cada_pergunta()
    {
        DateOnly D(int m, int d) => new(2026, m, d);
        Expense E(decimal v, int month, DateOnly? due = null, DateOnly? paid = null, bool inOrders = false, string status = "open") =>
            new() { Amount = v, Competence = D(month, 1), DueDate = due, PaidDate = paid, InOrders = inOrders, Status = status };
        Expense[] all =
        [
            E(310m, 12, D(12, 5), D(12, 5)), E(62m, 12, D(12, 20)), E(100m, 11, D(11, 28), D(12, 2)), E(31m, 12, inOrders: true),
            E(500m, 12, status: "cancelled"), E(80m, 11, D(11, 10))
        ];
        var t = ExpenseTotals.Of(all, new(D(12, 1), D(12, 10), ""), D(12, 10));
        Assert.Equal((372m, 120m, 410m, 31m, 80m, 31m), (t.FullMonths, t.Prorated, t.Paid, t.Planned, t.Overdue, t.InOrders));
    }
}
