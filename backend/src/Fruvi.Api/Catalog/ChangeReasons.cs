namespace Fruvi.Api.Catalog;

/// <summary>Motivos que a equipe escolhe ao mexer à mão em preço ou cupom. Lista fechada: nada de texto livre.</summary>
public static class ChangeReasons
{
    public static readonly IReadOnlyDictionary<string, string> Price = new Dictionary<string, string>
    {
        ["custo"] = "Custo mudou", ["mercado"] = "Preço de mercado", ["promocao"] = "Promoção",
        ["correcao"] = "Correção de erro", ["outro"] = "Outro motivo"
    };

    public static readonly IReadOnlyDictionary<string, string> Coupon = new Dictionary<string, string>
    {
        ["campanha"] = "Campanha de vendas", ["cortesia"] = "Cortesia", ["correcao"] = "Correção de erro",
        ["encerramento"] = "Encerramento", ["outro"] = "Outro motivo"
    };

    public static string? Find(IReadOnlyDictionary<string, string> list, string? code) =>
        code is not null && list.TryGetValue(code.Trim(), out var label) ? label : null;

    /// <summary>Motivo mandado no corpo ou, para chamadas sem corpo, em ?reason=.</summary>
    public static string? Given(HttpContext ctx, string? body) => body ?? ctx.Request.Query["reason"].FirstOrDefault();

    public static IResult Missing(IReadOnlyDictionary<string, string> list) =>
        Results.BadRequest(new { error = "Escolha o motivo da mudança.", code = "reason_required", reasons = list });
}
