using System.Globalization;
using System.Text.RegularExpressions;
using Fruvi.Domain.Entities;
using Fruvi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Fruvi.Api.Catalog;

/// <summary>
/// Quantidade em estoque, só para os produtos em que a equipe informou quanto tem (TrackStock).
/// Guardada em milésimos (gramas para quem vende por kg) para meia porção não virar arredondamento.
/// </summary>
public static class StockControl
{
    private static readonly Regex Weight = new(@"(\d+(?:[.,]\d+)?)\s*(kg|g)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Times = new(@"^(\d{1,2})\s*×\s*(.+)$", RegexOptions.Compiled);
    private static readonly Regex Pack = new(@"^(\d{1,2})\s*(un\b|×)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Acabou a contagem própria. Produto sob demanda não tem como acabar por contagem.</summary>
    public static bool SoldOut(Product p) => !p.OnDemand && p.TrackStock && p.StockMilli <= 0;

    /// <summary>Número inteiro que o resto do app já mostra: só vira zero quando acabou mesmo.</summary>
    public static int Display(int milli) => (Math.Max(0, milli) + 999) / 1000;

    public static void Set(Product p, decimal quantity)
    {
        p.TrackStock = true;
        p.StockMilli = (int)Math.Round(Math.Clamp(quantity, 0m, 100_000m) * 1000m);
        p.Stock = Display(p.StockMilli);
    }

    /// <summary>Quanto uma porção do pedido consome. Caixa fechada não tem peso conhecido, então não baixa.</summary>
    public static int PerPortion(Product p, string? label)
    {
        var portion = (label ?? string.Empty).Split('·')[0].Trim();
        if (portion.Equals("Caixa fechada", StringComparison.OrdinalIgnoreCase)) return 0;
        // "2× 500g" = duas vezes a porção de 500g
        if (Times.Match(portion) is { Success: true } times && !portion.Equals(p.Unit?.Trim(), StringComparison.OrdinalIgnoreCase))
            return int.Parse(times.Groups[1].Value, CultureInfo.InvariantCulture) * PerPortion(p, times.Groups[2].Value);
        if (string.Equals(p.SaleMode, "kg", StringComparison.OrdinalIgnoreCase) && Weight.Match(portion) is { Success: true } m)
        {
            var value = decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            return (int)(m.Groups[2].Value.Equals("kg", StringComparison.OrdinalIgnoreCase) ? value * 1000m : value);
        }
        if (portion.Equals(p.Unit?.Trim(), StringComparison.OrdinalIgnoreCase)) return 1000;
        var pack = Pack.Match(portion);
        return pack.Success ? int.Parse(pack.Groups[1].Value, CultureInfo.InvariantCulture) * 1000 : 1000;
    }

    /// <summary>
    /// Tira do estoque tudo que o pedido pede, ou nada: se um produto não tem o bastante, devolve o nome dele.
    /// O desconto é uma instrução só no banco, então dois pedidos ao mesmo tempo não vendem a mesma fruta.
    /// </summary>
    public static async Task<Product?> TakeAsync(FruviDbContext db, IReadOnlyDictionary<string, Product> products, IReadOnlyCollection<OrderLineItem> lines, CancellationToken ct)
    {
        foreach (var line in lines)
            line.StockMilli = products.TryGetValue(line.ProductId, out var p) && p.TrackStock && !p.OnDemand ? PerPortion(p, line.Label) * line.Quantity : 0;

        var taken = new List<(string Id, int Amount)>();
        foreach (var group in lines.Where(l => l.StockMilli > 0).GroupBy(l => l.ProductId))
        {
            var (id, need) = (group.Key, group.Sum(l => l.StockMilli));
            var rows = await db.Products.Where(p => p.Id == id && p.TrackStock && p.StockMilli >= need)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.StockMilli, p => p.StockMilli - need)
                                          .SetProperty(p => p.Stock, p => (p.StockMilli - need + 999) / 1000), ct);
            if (rows == 0)
            {
                foreach (var done in taken) await AddAsync(db, done.Id, done.Amount, ct);
                foreach (var line in lines) line.StockMilli = 0;
                return await db.Products.AsNoTracking().FirstAsync(p => p.Id == id, ct);
            }
            taken.Add((id, need));
        }
        return null;
    }

    /// <summary>Pedido recusado, vencido ou apagado: a fruta volta. Chamar antes de salvar o pedido.</summary>
    public static async Task ReturnAsync(FruviDbContext db, Order order, CancellationToken ct)
    {
        await db.Entry(order).Collection(o => o.LineItems).LoadAsync(ct);
        foreach (var line in order.LineItems.Where(l => l.StockMilli > 0))
        {
            await AddAsync(db, line.NowProductId, line.StockMilli, ct);
            line.StockMilli = 0;
        }
        await Supply.ReturnAsync(db, order, ct);
    }

    /// <summary>Pedido que nem chegou a ser gravado: devolve o que acabou de sair.</summary>
    public static async Task ReturnAsync(FruviDbContext db, IReadOnlyCollection<OrderLineItem> lines, CancellationToken ct)
    {
        foreach (var line in lines.Where(l => l.StockMilli > 0))
        {
            await AddAsync(db, line.ProductId, line.StockMilli, ct);
            line.StockMilli = 0;
        }
    }

    private static Task AddAsync(FruviDbContext db, string productId, int amount, CancellationToken ct) =>
        db.Products.Where(p => p.Id == productId && p.TrackStock)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.StockMilli, p => p.StockMilli + amount)
                                      .SetProperty(p => p.Stock, p => (p.StockMilli + amount + 999) / 1000), ct);
}
