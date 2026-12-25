using System.Globalization;
using Fruvi.Api.Orders;

namespace Fruvi.Api.Push;

/// <summary>
/// Datas que enchem a mesa. Cada uma avisa duas vezes: dois dias antes do último dia de receber e na véspera dele.
/// O último dia sai do calendário de entrega da loja, então o aviso nunca oferece um dia fechado.
/// </summary>
public static class Seasons
{
    /// <param name="Until">Até quando ainda serve receber (a véspera da festa).</param>
    public sealed record Season(string Name, Func<int, DateTime> Until, string Title, string Body, string LastTitle, string LastBody);
    public sealed record Wave(Season Season, DateTime Deadline, bool Last)
    {
        public string Title => Last ? Season.LastTitle : Season.Title;
        public string Body => (Last ? Season.LastBody : Season.Body).Replace("{dia}", DayText(Deadline));
    }

    public static readonly Season[] All =
    [
        new("Ano Novo", y => new(y, 12, 31), "O Ano Novo tá chegando 🥂", "Faça a feira da virada. Dá para receber até {dia}.",
            "Última chamada para a virada 🍇", "Peça hoje e receba amanhã, a tempo da ceia."),
        new("Páscoa", y => Easter(y).AddDays(-1), "Páscoa de mesa cheia 🐣", "Faça a feira do almoço de domingo. Dá para receber até {dia}.",
            "Última chamada para a Páscoa 🥗", "Peça hoje e receba amanhã, a tempo do almoço."),
        new("Dia das Mães", y => Nth(y, 5, DayOfWeek.Sunday, 2).AddDays(-1), "Domingo é dia dela 💐", "Que tal um café da manhã cheio de fruta? Dá para receber até {dia}.",
            "Última chamada para o Dia das Mães 🍓", "Peça hoje e receba amanhã."),
        new("Dia dos Pais", y => Nth(y, 8, DayOfWeek.Sunday, 2).AddDays(-1), "Domingo é dia do pai 🍍", "Faça a feira do almoço dele. Dá para receber até {dia}.",
            "Última chamada para o Dia dos Pais 🥗", "Peça hoje e receba amanhã."),
        new("Natal", y => new(y, 12, 24), "O Natal tá chegando 🎄", "Faça a feira da ceia. Dá para receber até {dia}.",
            "Última chamada para a ceia 🎅", "Peça hoje e receba amanhã, a tempo da ceia."),
    ];

    /// <summary>Os avisos de data entre os dois dias, contando os dois. Domingo não tem mensagem.</summary>
    public static List<Wave> Between(DeliveryPlan plan, DateTime from, DateTime to)
    {
        var list = new List<Wave>();
        for (var year = from.Year; year <= to.Year; year++)
            foreach (var season in All)
            {
                var until = season.Until(year);
                if (Enumerable.Range(0, 5).Select(i => until.AddDays(-i)).Where(plan.Opens).Take(1).ToList() is not [var deadline]) continue;
                foreach (var before in new[] { 2, 1 })
                    if (deadline.AddDays(-before) is var day && day >= from.Date && day <= to.Date && day.DayOfWeek != DayOfWeek.Sunday)
                        list.Add(new(season, deadline, before == 1));
            }
        return list;
    }

    private static readonly string[] Names = ["domingo", "segunda", "terça", "quarta", "quinta", "sexta", "sábado"];
    private static string DayText(DateTime d) => $"{Names[(int)d.DayOfWeek]}, {d.ToString("dd/MM", CultureInfo.InvariantCulture)}";

    private static DateTime Nth(int year, int month, DayOfWeek weekday, int n)
    {
        var first = new DateTime(year, month, 1);
        return first.AddDays(((int)weekday - (int)first.DayOfWeek + 7) % 7 + 7 * (n - 1));
    }

    /// <summary>Domingo de Páscoa pela conta gregoriana.</summary>
    public static DateTime Easter(int y)
    {
        int a = y % 19, b = y / 100, c = y % 100, h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
        int l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7, m = (a + 11 * h + 22 * l) / 451, n = h + l - 7 * m + 114;
        return new DateTime(y, n / 31, n % 31 + 1);
    }
}
