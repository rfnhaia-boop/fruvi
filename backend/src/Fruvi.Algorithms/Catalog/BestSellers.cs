namespace Fruvi.Algorithms.Catalog;

/// <summary>Ordem de "Mais vendidos". Pura: recebe o que foi vendido de verdade, já sem cancelados e devolvidos.</summary>
public static class BestSellers
{
    /// <param name="Measure">kg, ou a embalagem em que saiu (un, maco, bandeja, caixa...).</param>
    public sealed record Sold(string OrderId, string ProductId, string Measure, decimal Quantity);
    public sealed record Row(string ProductId, int Orders, decimal Quantity, string Measure);

    /// <summary>
    /// "orders" compara em quantos pedidos diferentes o produto apareceu, então quilo e unidade convivem.
    /// "kg" e "units" comparam quantidade e só aceitam quem é vendido naquela medida: 3 kg nunca disputa com 3 maços.
    /// </summary>
    public static IReadOnlyList<Row> Rank(IEnumerable<Sold> sold, string by) =>
        sold.Where(s => s.Quantity > 0 && (by == "orders" || (s.Measure == "kg") == (by == "kg")))
            .GroupBy(s => s.ProductId)
            .Select(g =>
            {
                // o mesmo produto em medidas diferentes: a quantidade mostrada é só a da medida mais comum
                var main = g.GroupBy(s => s.Measure).OrderByDescending(m => m.Count()).ThenBy(m => m.Key, StringComparer.Ordinal).First();
                return new Row(g.Key, g.Select(s => s.OrderId).Distinct().Count(), main.Sum(s => s.Quantity), main.Key);
            })
            .OrderByDescending(r => by == "orders" ? r.Orders : r.Quantity).ThenByDescending(r => r.Orders).ThenBy(r => r.ProductId, StringComparer.Ordinal)
            .ToList();
}
