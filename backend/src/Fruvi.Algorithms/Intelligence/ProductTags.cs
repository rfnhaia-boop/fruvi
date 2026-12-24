namespace Fruvi.Algorithms.Intelligence;

/// <summary>Uma etiqueta que o algoritmo sugere, com o porquê. Nunca muda a estratégia de verdade.</summary>
public sealed record ProductTag(string Key, string Label, string Reason, string Data, string Confidence, string Limit);

/// <param name="Suggested">Estratégia sugerida; vazia quando falta dado ou a atual já serve.</param>
public sealed record StrategyReading(string Suggested, string Reason, string Confidence, IReadOnlyList<ProductTag> Tags, IReadOnlyList<string> Missing);

/// <param name="RepeatPct">De quem comprou, quantos % compraram de novo.</param>
public sealed record TagInput(string Name, int Orders, int TotalOrders, int MinOrders, string RevenueClass, string ContributionClass, string OrdersClass, string Quadrant,
    int Buyers, decimal? RepeatPct, IReadOnlyList<BasketPair> Pairs, MarketReading Market, decimal? MarginPct, int DaysOfHistory, bool Prepared);

/// <summary>Papel comercial de cada produto, só com regra aberta. Pura.</summary>
public static class ProductTags
{
    public const int MinBuyers = 10;

    public static StrategyReading Read(TagInput p)
    {
        var tags = new List<ProductTag>();
        var missing = new List<string>();
        void Tag(string key, string label, string reason, string data, string confidence, string limit = "") => tags.Add(new(key, label, reason, data, confidence, limit));

        // isso não depende de venda
        if (p.Prepared) Tag("convenience", "Conveniência", "Já vem pronto para usar.", "nome do produto", "high");
        if (p.Market.Key == "very_below") Tag("opportunity", "Oportunidade", "Está muito abaixo do mercado.", p.Market.DataWhy, p.Market.DataConfidence, "Subir pode reduzir a venda.");
        if (p.DaysOfHistory < 365) missing.Add($"um ano de vendas para falar de estação (há {p.DaysOfHistory} dias)");

        if (p.TotalOrders < p.MinOrders)
        {
            missing.Add($"{p.MinOrders} pedidos no período (há {p.TotalOrders})");
            return new("", "Ainda não há pedidos suficientes para sugerir uma estratégia.", "none", tags, missing);
        }

        if (p.Buyers >= MinBuyers && p.RepeatPct is >= 30m)
            Tag("recurring", "Recorrência", $"{p.RepeatPct:0.#}% de quem comprou voltou a comprar.", $"{p.Buyers} clientes", p.Buyers >= 30 ? "high" : "medium", "Conta só clientes com cadastro.");
        else if (p.Buyers < MinBuyers) missing.Add($"{MinBuyers} compradores para medir recorrência (há {p.Buyers})");
        var strong = p.Pairs.Where(x => x.Evidence == "strong").ToList();
        if (strong.Count > 0 && p.OrdersClass != "A") Tag("complement", "Complementar", "Costuma sair junto com outro produto.", $"{strong.Max(x => x.Orders)} pedidos juntos", "medium", "Sair junto não é causa.");
        if (p.ContributionClass == "A") Tag("high_contribution", "Alta contribuição", "Está no grupo que sustenta o resultado.", "curva ABC por contribuição", "high");
        if (p.Orders > 0 && p.Quadrant == "low_low" && p.RevenueClass == "C" && p.ContributionClass is "C" or "negative")
            Tag("weak", "Baixo desempenho", "Vende pouco e deixa pouco.", "curva ABC e matriz", "medium", "Pode ser novo, sazonal ou pouco mostrado.");
        if (strong.Count > 0 && p.ContributionClass is "A" or "B" && p.OrdersClass is "A" or "B")
            Tag("basket", "Candidato a cesta", "Sai bastante, deixa contribuição e combina com outro.", $"{strong.Count} combinação(ões) forte(s)", "medium");

        var (suggested, reason, confidence) = (p.OrdersClass, p.ContributionClass) switch
        {
            _ when p.Orders == 0 => ("", "Sem venda no período: não dá para sugerir.", "none"),
            ("A", "A" or "B") when p.Market.Key is "aligned" or "competitive" => ("competitive", "Muito pedido, com bom resultado e preço alinhado: manter competitivo.", "medium"),
            ("A", _) => ("attraction", "Muito pedido: serve para trazer cliente, com margem controlada.", p.Market.DataConfidence == "high" ? "medium" : "low"),
            ("C", "A" or "B") => ("premium", "Pouco pedido e deixa bastante: cliente aceita pagar mais por ele.", "low"),
            _ => ("standard", "Sem sinal que peça tratamento diferente.", "low")
        };
        return new(suggested, reason, confidence, tags, missing);
    }
}
