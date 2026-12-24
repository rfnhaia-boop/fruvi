namespace Fruvi.Algorithms.Profitability;

/// <param name="Source">gateway (o provedor informou), manual (alguém registrou que devolveu) ou cancel (devolução do cancelamento).</param>
/// <param name="KnownSinceUtc">Quando a obrigação nasceu. A devolução do cancelamento já nasce descontando o que voltou antes dela.</param>
public sealed record RefundEntry(string Source, decimal Amount, DateTime AtUtc, DateTime? KnownSinceUtc = null, string Label = "");

public sealed record RefundMove(decimal Amount, DateTime AtUtc, string Source);

/// <param name="Total">O que comprovadamente voltou ao cliente.</param>
/// <param name="Possible">O máximo que pode ter voltado, se os registros forem dinheiros diferentes.</param>
/// <param name="Review">Os registros não batem: alguém precisa dizer se é o mesmo dinheiro.</param>
/// <param name="Matched">Um registro à mão e um do provedor foram reconhecidos como o mesmo dinheiro.</param>
public sealed record RefundResult(decimal Total, decimal Possible, bool Review, bool Matched, IReadOnlyList<RefundMove> Moves);

/// <summary>Regra única das devoluções: relatório, caixa e limite de ajuste usam esta mesma conta.</summary>
public static class Refunds
{
    public const string Same = "same", Apart = "apart";

    /// <param name="cap">Total do pedido: devolução nunca passa disso.</param>
    /// <param name="decision">Decisão de uma pessoa para exatamente estes registros: "same", "apart" ou nada.</param>
    public static RefundResult Unify(decimal cap, IReadOnlyList<RefundEntry> entries, string? decision = null)
    {
        var gateway = entries.Where(e => e.Source == "gateway" && e.Amount > 0).OrderBy(e => e.AtUtc).ToList();
        var manual = entries.Where(e => e.Source != "gateway" && e.Amount > 0).OrderBy(e => e.AtUtc).ToList();
        if (gateway.Count == 0 || manual.Count == 0 || decision == Apart)
            return Close(cap, entries.Where(e => e.Amount > 0), null, false);

        // devolução do cancelamento foi calculada depois deste estorno: são dinheiros diferentes por construção
        bool CanBeSame(RefundEntry g, RefundEntry m) => m.KnownSinceUtc is not { } since || g.AtUtc >= since;

        var freeGateway = gateway.ToList();
        var freeManual = manual.ToList();
        var counted = new List<RefundEntry>();
        var matched = false;
        // casado: fica a data do registro à mão, que é quando o dinheiro saiu; o aviso do provedor chega depois
        void Match(IReadOnlyList<RefundEntry> gs, IReadOnlyList<RefundEntry> ms)
        {
            matched = true;
            counted.AddRange(ms);
            foreach (var g in gs) freeGateway.Remove(g);
            foreach (var m in ms) freeManual.Remove(m);
        }
        foreach (var g in gateway)
            if (Subset(freeManual.Where(m => CanBeSame(g, m)).ToList(), g.Amount) is { } same) Match([g], same);
        if (freeGateway.Count > 1 && Subset(freeManual.Where(m => freeGateway.All(g => CanBeSame(g, m))).ToList(), freeGateway.Sum(g => g.Amount)) is { } whole)
            Match(freeGateway.ToList(), whole);
        if (freeGateway.Count > 1 && freeManual.Count > 0)
            foreach (var m in freeManual.ToList())
                if (Subset(freeGateway.Where(g => CanBeSame(g, m)).ToList(), m.Amount) is { } parts) Match(parts, [m]);

        var apartManual = freeManual.Where(m => freeGateway.All(g => !CanBeSame(g, m))).ToList();
        counted.AddRange(apartManual);
        var doubtful = freeManual.Except(apartManual).ToList();
        if (freeGateway.Count == 0 || doubtful.Count == 0)
            return Close(cap, counted.Concat(freeGateway).Concat(doubtful), null, matched);

        // sobra dos dois lados: conta só o lado maior, que é o que está comprovado
        var bigger = freeGateway.Sum(g => g.Amount) >= doubtful.Sum(m => m.Amount) ? freeGateway : doubtful;
        var smaller = ReferenceEquals(bigger, freeGateway) ? doubtful : freeGateway;
        return Close(cap, counted.Concat(bigger), decision == Same ? null : smaller.Sum(e => e.Amount), matched || decision == Same);
    }

    private static RefundResult Close(decimal cap, IEnumerable<RefundEntry> entries, decimal? doubt, bool matched)
    {
        var moves = new List<RefundMove>();
        var left = Math.Max(0m, cap);
        foreach (var e in entries.OrderBy(e => e.AtUtc))
        {
            var amount = Math.Min(e.Amount, left);
            if (amount <= 0) continue;
            left -= amount;
            moves.Add(new(amount, e.AtUtc, e.Source));
        }
        var total = moves.Sum(m => m.Amount);
        var possible = Math.Min(Math.Max(0m, cap), total + (doubt ?? 0m));
        return new(total, possible, possible > total, matched, moves);
    }

    /// <summary>Um conjunto de registros que soma exatamente o valor, ou nulo.</summary>
    public static IReadOnlyList<RefundEntry>? Subset(IReadOnlyList<RefundEntry> items, decimal target)
    {
        if (target <= 0 || items.Count == 0) return null;
        if (items.FirstOrDefault(i => i.Amount == target) is { } single) return [single];
        var reach = new Dictionary<decimal, List<RefundEntry>> { [0m] = [] };
        foreach (var item in items.Take(16))
            foreach (var (sum, used) in reach.ToList())
                if (sum + item.Amount <= target) reach.TryAdd(sum + item.Amount, [.. used, item]);
        return reach.GetValueOrDefault(target);
    }
}

/// <summary>Contribuição de uma unidade em cada forma de pagamento. Taxa que ninguém informou fica sem valor.</summary>
public static class PaymentModes
{
    public const int MinSample = 20;

    public sealed record Rates(decimal? Pix, decimal? Card, decimal? PerInstallment, decimal? Cash, decimal? Tax, decimal? OtherPerUnit);
    /// <summary>Taxa que de fato aconteceu: soma das taxas dividida pela soma das vendas.</summary>
    public sealed record History(decimal? WeightedPct, int Orders, IReadOnlyDictionary<string, (decimal Pct, int Orders)> ByMode);
    public sealed record Mode(string Key, string Label, decimal? FeePct, decimal? Contribution, string Status, bool Offered, string Basis);
    public sealed record Result(decimal? Headline, string Status, string Basis, IReadOnlyList<Mode> Modes);

    public static Result Build(decimal price, decimal? cost, Rates rates, History history)
    {
        decimal? With(decimal? fee) => cost is null || fee is null ? null
            : ProfitabilityEngine.Cents(price - cost.Value - price * (fee.Value + (rates.Tax ?? 0m)) / 100m - (rates.OtherPerUnit ?? 0m));
        var complete = rates.Tax is not null && rates.OtherPerUnit is not null;
        Mode Of(string key, string label, decimal? fee, bool offered = true, string basis = "policy", bool full = true)
        {
            var value = With(fee);
            return new(key, label, fee, value, value is null ? Certainty.Pending : complete && full ? Certainty.Estimated : Certainty.Partial, offered, basis);
        }

        decimal?[] accepted = [rates.Pix, rates.Card, rates.Cash];
        var known = accepted.Where(f => f is not null).ToList();
        var enough = history.WeightedPct is not null && history.Orders >= MinSample;
        var conservative = Of("conservative", "Cenário conservador", known.Count > 0 ? known.Max() : null, basis: "worst_known", full: known.Count == accepted.Length);
        var weighted = Of("weighted", "Média do que aconteceu", enough ? history.WeightedPct : null, basis: "history");
        var modes = new List<Mode>
        {
            Of("pix", "Pix", rates.Pix), Of("card", "Cartão à vista", rates.Card),
            // a loja cobra tudo em 1x hoje; a linha existe para a conta de quando parcelar
            Of("card_installments", "Cartão em 2x", rates.Card is { } c && rates.PerInstallment is { } p ? c + p : null, offered: false),
            Of("cash", "Dinheiro", rates.Cash), conservative, weighted
        };
        var headline = enough ? weighted : conservative;
        // sem nenhuma taxa informada ainda dá para mostrar a conta sem a taxa, marcada como incompleta
        return headline.Contribution is null && cost is not null
            ? new(With(0m), Certainty.Partial, "without_fee", modes)
            : new(headline.Contribution, headline.Status, headline.Contribution is null ? "none" : headline.Key, modes);
    }
}
