using Fruvi.Algorithms.Purchasing;
using Fruvi.Domain.Entities;

namespace Fruvi.Api.Endpoints;

/// <summary>
/// Cidades onde a Fruvi entrega (decisão do fundador, 25/12/2026). A cidade fica guardada junto do bairro
/// ("Centro · Valinhos"), então chega ao pedido, ao fornecedor e à equipe sem coluna nova no banco.
/// A loja recebe esta lista pelo bootstrap.
/// </summary>
public static class DeliveryCities
{
    public static readonly IReadOnlyList<string> All =
        ["Jundiaí", "Várzea Paulista", "Campo Limpo Paulista", "Vinhedo", "Louveira", "Valinhos", "Itupeva"];

    /// <summary>
    /// Quanto cada cidade soma na taxa e no valor da entrega grátis da loja (decisão do fundador, 25/12/2026).
    /// É um acréscimo, e não o valor cheio: mudar a taxa no painel move todas as cidades juntas.
    /// Com a taxa em R$ 15 e grátis em R$ 150: R$ 15, R$ 20 ou R$ 30, e grátis em R$ 200 nas duas mais longe.
    /// </summary>
    public sealed record Rate(string City, decimal FeeExtra, decimal FreeExtra);

    public static readonly IReadOnlyList<Rate> Rates =
    [
        new("Jundiaí", 0m, 0m), new("Várzea Paulista", 0m, 0m),
        new("Campo Limpo Paulista", 5m, 0m), new("Louveira", 5m, 0m), new("Itupeva", 5m, 0m),
        new("Vinhedo", 15m, 50m), new("Valinhos", 15m, 50m)
    ];

    /// <summary>Acréscimo da cidade; sem cidade conhecida vale a taxa da loja.</summary>
    public static Rate RateOf(string? city) => Rates.FirstOrDefault(r => r.City == Find(city)) ?? new(string.Empty, 0m, 0m);

    public static string Sentence => string.Join(", ", All.Take(All.Count - 1)) + " e " + All[^1];

    /// <summary>Nome certo da cidade atendida ("varzea paulista" → "Várzea Paulista"); vazio quando não atende.</summary>
    public static string Find(string? name)
    {
        var plain = TableText.Plain(name).Trim();
        return plain.Length == 0 ? string.Empty : All.FirstOrDefault(c => TableText.Plain(c) == plain) ?? string.Empty;
    }

    /// <summary>Cidade dentro de "bairro · cidade" ou do endereço inteiro do pedido; vazio quando não dá para saber.</summary>
    public static string In(string? text) =>
        (text ?? string.Empty).Split('·').Reverse().Select(Find).FirstOrDefault(c => c.Length > 0) ?? string.Empty;

    /// <summary>Endereço da tela antiga (sem tipo) gravava "Jundiaí · SP" para qualquer lugar: não vale como confirmação.</summary>
    public static string Of(UserAddress? saved) => saved is null || saved.PlaceType.Length == 0 ? string.Empty : In(saved.Neighborhood);

    public static string Join(string? neighborhood, string city)
    {
        var area = string.Join(" · ", (neighborhood ?? string.Empty).Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Find(p).Length == 0 && !p.Equals("SP", StringComparison.OrdinalIgnoreCase)));
        if (area.Length > 90) area = area[..90];
        return area.Length == 0 ? city : $"{area} · {city}";
    }

    public static string Refusal(string city) => $"Ainda não entregamos em {city}. Entregamos em {Sentence}.";
}
