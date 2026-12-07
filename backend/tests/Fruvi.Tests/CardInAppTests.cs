using System.Text.Json;
using Fruvi.Api.Payments;
using Xunit;

namespace Fruvi.Tests;

public class CardInAppTests
{
    [Theory]
    [InlineData("""{"id":"ORD1","status":"processed","status_detail":"accredited"}""", "approved")]
    [InlineData("""{"id":"ORD2","status":"failed","transactions":{"payments":[{"status_detail":"insufficient_amount"}]}}""", "rejected")]
    [InlineData("""{"id":"ORD3","status":"action_required","status_detail":"waiting_payment"}""", "pending")]
    [InlineData("""{"id":"ORD4","status":"processing"}""", "pending")]
    public void Le_a_resposta_do_cartao(string json, string status)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(status, MercadoPagoGateway.ReadCard(doc.RootElement).Status);
    }

    [Theory]
    [InlineData("insufficient_amount", "limite")]
    [InlineData("bad_filled_security_code", "CVV")]
    [InlineData("high_risk", "banco recusou")]
    public void Recusa_vira_frase_simples(string detail, string trecho)
        => Assert.Contains(trecho, PaymentRules.CardRefusal(detail));

    [Theory]
    [InlineData("rejected_by_issuer", "banco recusou")]
    [InlineData("insufficient_amount", "limite")]
    public void Resposta_402_real_nao_confunde_com_as_datas(string motivo, string trecho)
    {
        var erro = "Mercado Pago respondeu 402: {\"errors\":[{\"code\":\"failed\",\"details\":[\"PAY01ABC: " + motivo + "\"]}],\"data\":{\"created_date\":\"2026-12-07\"}}";
        Assert.Equal(motivo, MercadoPagoGateway.RefusalReason(erro));
        Assert.Contains(trecho, PaymentRules.CardRefusal(MercadoPagoGateway.RefusalReason(erro)));
    }
}
