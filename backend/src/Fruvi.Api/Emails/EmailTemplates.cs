using System.Globalization;
using System.Net;
using System.Text;
using Fruvi.Domain.Entities;

namespace Fruvi.Api.Emails;

public sealed record EmailMessage(string Subject, string Html, string Text);

/// <summary>Uma fruta no e-mail: foto (url completa), nome, detalhe e preço já formatado.</summary>
public sealed record EmailItem(string ImageUrl, string Name, string Detail, string Price);

/// <summary>
/// Os e-mails do cliente. HTML em tabelas e estilo na própria tag, que é o que Gmail e Outlook entendem.
/// Todo texto vindo do cliente passa por <see cref="E"/> antes de entrar no HTML.
/// </summary>
public static class EmailTemplates
{
    private const string Red = "#E5090B", Card = "#1F1D21", Line = "#2F2C31", Soft = "#B9B5BA", Faint = "#8F8A91";
    private static readonly string[] Weekdays = ["Domingo", "Segunda", "Terça", "Quarta", "Quinta", "Sexta", "Sábado"];

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    /// <summary>
    /// Só o primeiro nome e só letras: o nome é digitado por quem cria a conta, e o e-mail vai para o endereço
    /// informado, então não pode virar propaganda ou link para um terceiro.
    /// </summary>
    public static string FirstName(string? name)
    {
        var first = (name ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (first.Length is < 2 or > 20 || !first.All(c => char.IsLetter(c) || c is '-' or '\'')) return string.Empty;
        return first;
    }

    private static string With(string first, string before, string after = "") => first.Length > 0 ? $"{before}, {first}{after}" : before + after;

    public static string Money(decimal v) => "R$ " + v.ToString("N2", CultureInfo.InvariantCulture).Replace(',', '_').Replace('.', ',').Replace('_', '.');

    /// <summary>"2026-12-09" vira "Quarta, 09/12"; sem data válida, fica vazio.</summary>
    public static string Day(string? isoDate)
        => DateTime.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? $"{Weekdays[(int)d.DayOfWeek]}, {d:dd'/'MM}" : string.Empty;

    /// <summary>"Amanhã · 08h às 13h" vira "08h às 13h" (o "amanhã" envelhece dentro da caixa de entrada).</summary>
    public static string Window(string? window) => (window ?? string.Empty).Split('·').Last().Trim();

    public static EmailMessage Confirmed(string baseUrl, string? avatarUrl, Order o, IReadOnlyList<EmailItem> items)
    {
        var first = FirstName(o.CustomerName);
        var paid = o.PaymentStatus == "paid";
        var day = Day(o.DeliveryDate);
        var window = Window(o.DeliveryWindow);
        var list = new StringBuilder();
        foreach (var i in items) list.Append(ItemRow(i));
        var body = Title(With(first, "Tudo certo", "!"), paid ? "Pagamento recebido. Agora é com a gente." : "Pedido confirmado. Agora é com a gente.")
            + Steps(1, paid)
            + Highlight("Chega em", day.Length > 0 ? day : window, day.Length > 0 ? $"{window} · {o.DeliveryPlace}" : o.DeliveryPlace)
            + Box(list + Total(paid ? "Total pago" : "Total", Money(o.Total)))
            + Button(OrderLink(baseUrl, o), "Acompanhar meu pedido");
        var subject = (first.Length > 0 ? $"{first}, seu pedido está garantido" : "Seu pedido está garantido") + " 🍓";
        var text = $"{With(first, "Tudo certo", "!")}\nPedido {o.Id} confirmado.\nEntrega: {day} {window} · {o.DeliveryPlace}\n"
            + string.Join("\n", items.Select(i => $"- {i.Name} ({i.Detail}) {i.Price}"))
            + $"\nTotal: {Money(o.Total)}\nAcompanhe: {OrderLink(baseUrl, o)}";
        return new(subject, Page(baseUrl, avatarUrl, "confirmado", $"Entrega {day} {window}".Trim(), body), text);
    }

    public static EmailMessage OnTheWay(string baseUrl, string? avatarUrl, Order o)
    {
        var first = FirstName(o.CustomerName);
        var window = Window(o.DeliveryWindow);
        var body = Title("Já saiu daqui!", $"Seu pedido está a caminho: {o.DeliveryPlace}.")
            + Steps(3, o.PaymentStatus == "paid")
            + Highlight(o.EarlyDispatch ? "Saiu antes do combinado" : "Hoje", o.EarlyDispatch || window.Length == 0 ? "A caminho" : window, "Esteja no endereço para receber em mãos")
            + Button(OrderLink(baseUrl, o), "Ver meu pedido");
        var text = $"{With(first, "Está chegando", "!")}\nO pedido {o.Id} saiu para entrega.\nAcompanhe: {OrderLink(baseUrl, o)}";
        return new(With(first, "Está chegando") + " 🛵", Page(baseUrl, avatarUrl, "rota", $"Pedido {o.Id} saiu agora", body), text);
    }

    public static EmailMessage Delivered(string baseUrl, string? avatarUrl, Order o)
    {
        var first = FirstName(o.CustomerName);
        var ids = o.LineItems.Select(l => l.ProductId).ToList();
        var tips = new List<string>();
        if (ids.Any(i => i.Contains("morango"))) tips.Add("Lave os morangos só na hora de comer.");
        if (ids.Any(i => i.Contains("banana"))) tips.Add("A banana fica melhor fora da geladeira.");
        if (tips.Count == 0) tips.Add("Lave frutas e folhas só na hora de usar: duram mais.");
        var faces = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin-top:16px\"><tr>");
        foreach (var (face, label, stars) in new[] { ("😍", "Perfeitas", 5), ("🙂", "Boas", 4), ("😕", "Teve problema", 2) })
            faces.Append($"<td width=\"33%\" style=\"padding:0 4px\"><a href=\"{E($"{OrderLink(baseUrl, o)}&nota={stars}")}\" style=\"display:block;background:{Card};border:1px solid {Line};border-radius:16px;padding:12px 4px;text-align:center;text-decoration:none\"><span style=\"font-size:30px\">{face}</span><br><span style=\"font-size:11px;color:#C9C5CA\">{label}</span></a></td>");
        faces.Append("</tr></table>");
        var body = Title(With(first, "Bom apetite", "!"), "Como as frutas chegaram?")
            + faces
            + Box($"<div style=\"font-weight:700\">Dica para durar mais</div><div style=\"color:{Soft};font-size:13px;margin-top:4px\">{E(string.Join(" ", tips))}</div>")
            + $"<p style=\"color:{Soft};font-size:12px;margin:0 0 8px\">Veio algo ruim? Avise em até 24 horas que a gente resolve.</p>";
        var text = $"{With(first, "Bom apetite", "!")}\nO pedido {o.Id} foi entregue. Conte como chegou: {OrderLink(baseUrl, o)}\nVeio algo ruim? Avise em até 24 horas.";
        return new("Chegou! Como vieram as frutas?", Page(baseUrl, avatarUrl, "entregue", "Conte pra gente em 1 toque", body), text);
    }

    // Cestas da semana: o botão monta a cesta na sacola do app (#cesta=id, o mesmo id do front)
    private static readonly (string Id, string Name, string Detail)[] Baskets =
    [
        ("feira-casa", "Cesta Frutas da Semana", "Banana, maçã, laranja, mamão, uva, manga e mexerica"),
        ("familia-ceasa", "Cesta Feira Completa", "Frutas, legumes, verduras e tempero para a casa toda"),
        ("reserva-exoticas", "Cesta Premium", "Morango, kiwi, uva, ameixa, manga, pera e tangerina")
    ];

    public static EmailMessage Welcome(string baseUrl, string? avatarUrl, string? name)
    {
        var first = FirstName(name);
        var cards = new StringBuilder();
        foreach (var (id, title, detail) in Baskets)
        {
            var link = E($"{baseUrl}/#cesta={id}");
            cards.Append($"<div style=\"background:{Card};border:1px solid {Line};border-radius:18px;overflow:hidden;margin:14px 0;text-align:left\"><a href=\"{link}\"><img src=\"{E(baseUrl)}/email/cesta-{id}.jpg\" width=\"100%\" alt=\"{E(title)}\" style=\"display:block;width:100%\"></a><div style=\"padding:12px 14px 4px\"><div style=\"font-weight:700;font-size:15px\">{E(title)}</div><div style=\"color:{Soft};font-size:12px;margin-top:3px\">{E(detail)}</div>{Button($"{baseUrl}/#cesta={id}", "Montar esta cesta")}</div></div>");
        }
        var body = Title(With(first, "Boas-vindas", "!"), "Escolha uma cesta: ela já abre montada. Troque o que quiser.")
            + cards;
        var text = $"{With(first, "Boas-vindas", "!")}\nEscolha uma cesta, ela já abre montada:\n"
            + string.Join("\n", Baskets.Select(x => $"- {x.Name}: {baseUrl}/#cesta={x.Id}"));
        var subject = first.Length > 0 ? $"{first}, sua feira agora vai até você" : "Sua feira agora vai até você";
        return new(subject, Page(baseUrl, avatarUrl, "boasvindas", "As cestas desta semana", body), text);
    }

    /// <summary>Recuperar senha: topo é uma arte pronta (email/senha.jpg) e o corpo guia em três passos.</summary>
    public static EmailMessage PasswordReset(string baseUrl, string? avatarUrl, string? name, string email, string link)
    {
        var first = FirstName(name);
        var heading = first.Length > 0
            ? $"Esqueceu a senha, <em style=\"color:#FF4B4E\">{E(first)}?</em>"
            : "Esqueceu a senha?";
        var avatar = avatarUrl is null ? string.Empty
            : $"<td style=\"padding:0 9px 0 0\"><img src=\"{E(avatarUrl)}\" width=\"30\" height=\"30\" alt=\"\" style=\"display:block;border-radius:50%\"></td>";
        var steps = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"table-layout:fixed;margin:20px 0 8px\"><tr>");
        var n = 0;
        foreach (var (title, hint) in new[] { ("Toque", "no botão vermelho"), ("Crie", "a senha nova"), ("Pronto", "é só entrar") })
            steps.Append($"<td width=\"33%\" valign=\"top\" style=\"padding:0 3px;text-align:center\"><div style=\"background:#1C1A1E;border-radius:16px;padding:12px 6px\"><div style=\"width:24px;height:24px;line-height:24px;margin:0 auto 7px;border-radius:50%;background:#3A1517;color:#FF6C6E;font-weight:700;font-size:12px\">{++n}</div><div style=\"font-weight:700;font-size:13px\">{title}</div><div style=\"color:{Faint};font-size:11px;line-height:1.3;margin-top:2px\">{hint}</div></div></td>");
        steps.Append("</tr></table>");

        var html = $"""
            <!doctype html>
            <html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><meta name="color-scheme" content="dark"></head>
            <body style="margin:0;padding:0;background:#0C0B0D">
            <div style="display:none;max-height:0;overflow:hidden">Um toque e você volta para as suas frutas</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#0C0B0D"><tr><td align="center" style="padding:20px 10px">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:420px;background:#141315;border-radius:24px;overflow:hidden;font-family:system-ui,-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:14px;line-height:1.5;color:#ffffff">
              <tr><td align="center" bgcolor="#141315"><img src="{E(baseUrl)}/email/senha.jpg" width="100%" alt="🔒 Fruvi" style="display:block;width:100%;color:#ffffff;font-size:22px;font-weight:700;line-height:90px;text-align:center"></td></tr>
              <tr><td align="center" style="padding:14px 22px 6px">
                <h1 style="margin:0;font-family:Georgia,'Times New Roman',serif;font-size:29px;line-height:1.15;color:#ffffff">{heading}</h1>
                <p style="margin:10px 0 0;color:{Soft}">Acontece. Em um toque você volta para as suas frutas.</p>
                <table role="presentation" cellpadding="0" cellspacing="0" style="margin-top:16px;background:{Card};border:1px solid {Line};border-radius:999px"><tr><td style="padding:6px 6px 6px 8px"><table role="presentation" cellpadding="0" cellspacing="0"><tr>{avatar}<td style="padding:5px 10px 5px {(avatarUrl is null ? 8 : 0)}px;font-size:13px;color:#ffffff">{E(email)}</td></tr></table></td></tr></table>
                <a href="{E(link)}" style="display:block;margin:18px 0 10px;padding:17px;border-radius:999px;background:{Red};background-image:linear-gradient(180deg,#FF2A2D,#C80507);color:#ffffff;font-weight:700;font-size:16px;text-decoration:none;text-align:center">Criar nova senha</a>
                <p style="margin:0;font-size:12px;color:{Faint}">O link vale por 30 minutos e funciona uma vez só</p>
                {steps}
              </td></tr>
              <tr><td align="center" style="padding:0 22px"><div style="border-top:1px solid #29272C;padding-top:14px;font-size:12px;color:{Soft}">Não foi você que pediu? Pode ignorar:<br>sua senha continua a mesma.</div></td></tr>
              <tr><td align="center" style="padding:12px 20px 22px;color:#6F6B71;font-size:11px">Fruvi · Jundiaí-SP<br>A Fruvi nunca pede sua senha por e-mail ou mensagem.</td></tr>
            </table>
            </td></tr></table>
            </body></html>
            """;
        var text = $"{With(first, "Olá", "!")}\n\nPara criar uma nova senha, abra o link (vale por 30 minutos e só pode ser usado uma vez):\n{link}\n\nSe não foi você, ignore este e-mail: sua senha continua a mesma.";
        var subject = (first.Length > 0 ? $"{first}, vamos criar sua nova senha" : "Vamos criar sua nova senha") + " 🍓";
        return new(subject, html, text);
    }

    /// <summary>Para o dono da loja: alguém pediu para entrar no app da equipe.</summary>
    public static EmailMessage TeamAsk(string baseUrl, string name, string email, string link)
    {
        var body = Title("Alguém pediu acesso", "App da equipe Fruvi")
            + Highlight("Quem é", name, email)
            + Button(link, "Ver e decidir")
            + $"<p style=\"color:{Faint};font-size:12px\">Só aprove se essa pessoa te avisou que pediu. Quem entra vê pedidos, clientes e vendas. O link vale por 3 dias.</p>";
        var text = $"{name} ({email}) pediu acesso ao app da equipe Fruvi.\n\nPara aprovar ou recusar (vale por 3 dias):\n{link}\n\nSó aprove se essa pessoa te avisou que pediu.";
        return new("Pedido de acesso ao app da equipe", Plain(baseUrl, $"{name} quer entrar na equipe", body), text);
    }

    public static EmailMessage TeamApproved(string baseUrl, string name, string link)
    {
        var body = Title("Acesso liberado ✅", "Você já pode entrar no app da equipe") + Button(link, "Abrir o app da equipe");
        var text = $"Acesso liberado! Entre no app da equipe com seu e-mail e senha:\n{link}";
        return new("Seu acesso ao app da equipe foi liberado", Plain(baseUrl, "É só entrar", body), text);
    }

    private static string Plain(string baseUrl, string preview, string body) => $"""
        <!doctype html>
        <html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><meta name="color-scheme" content="dark"></head>
        <body style="margin:0;padding:0;background:#0C0B0D">
        <div style="display:none;max-height:0;overflow:hidden">{E(preview)}</div>
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#0C0B0D"><tr><td align="center" style="padding:20px 10px">
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:420px;background:#141315;border-radius:22px;overflow:hidden;font-family:system-ui,-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:14px;line-height:1.5;color:#ffffff">
          <tr><td align="center" bgcolor="{Red}" style="padding:16px;background:{Red}"><img src="{E(baseUrl)}/email/logo.png" width="86" height="29" alt="Fruvi" style="display:block;color:#ffffff;font-size:22px;font-weight:800"></td></tr>
          <tr><td align="center" style="padding:24px 22px">{body}</td></tr>
        </table>
        </td></tr></table>
        </body></html>
        """;

    // ---------- peças ----------

    private static string Title(string title, string subtitle)
        => $"<h1 style=\"margin:0;font-size:27px;line-height:1.15;color:#ffffff\">{E(title)}</h1><p style=\"margin:8px 0 0;color:{Soft}\">{E(subtitle)}</p>";

    private static string Steps(int done, bool paid)
    {
        var names = new[] { paid ? "Pago" : "Recebido", "Separando", "A caminho", "Entregue" };
        var sb = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:20px 0 4px\"><tr>");
        for (var i = 0; i < names.Length; i++)
            sb.Append($"<td width=\"25%\" style=\"padding:0 2px;text-align:center\"><div style=\"height:5px;border-radius:9px;background:{(i < done ? "#FF2A2D" : "#302E32")};line-height:5px;font-size:1px\">&nbsp;</div><div style=\"font-size:11px;margin-top:7px;color:{(i < done ? "#ffffff" : "#6F6B71")}\">{names[i]}</div></td>");
        return sb.Append("</tr></table>").ToString();
    }

    private static string OrderLink(string baseUrl, Order o) => $"{baseUrl}/#pedido={o.Id}";

    private static string Box(string inner)
        => $"<div style=\"background:{Card};border:1px solid {Line};border-radius:16px;padding:12px 14px;margin:16px 0;text-align:left\">{inner}</div>";

    private static string Highlight(string label, string big, string small)
        => $"<div style=\"background:{Card};border:1px solid {Line};border-radius:16px;padding:16px;margin:16px 0\"><div style=\"color:#A29DA3;font-size:11px;text-transform:uppercase;letter-spacing:1px\">{E(label)}</div><div style=\"font-size:25px;font-weight:700;line-height:1.3\">{E(big)}</div><div style=\"color:{Soft};font-size:13px\">{E(small)}</div></div>";

    private static string ItemRow(EmailItem i)
        => $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\"><tr><td width=\"60\" style=\"padding:6px 0\"><img src=\"{E(i.ImageUrl)}\" width=\"48\" height=\"48\" alt=\"\" style=\"display:block;border-radius:12px;object-fit:cover\"></td><td style=\"text-align:left\"><div style=\"font-weight:700\">{E(i.Name)}</div><div style=\"color:{Faint};font-size:12px\">{E(i.Detail)}</div></td><td style=\"text-align:right;white-space:nowrap\">{E(i.Price)}</td></tr></table>";

    private static string Total(string label, string value)
        => $"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"border-top:1px solid #322F34;margin-top:8px\"><tr><td style=\"padding-top:10px;text-align:left\">{E(label)}</td><td style=\"padding-top:10px;text-align:right;font-weight:700\">{E(value)}</td></tr></table>";

    private static string Button(string url, string label)
        => $"<a href=\"{E(url)}\" style=\"display:block;margin:16px 0 8px;padding:15px;border-radius:999px;background:{Red};color:#ffffff;font-weight:700;font-size:15px;text-decoration:none;text-align:center\">{E(label)}</a>";

    private static string HeroText(string hero) => hero switch
    {
        "confirmado" => "🧺 Sua cesta está separada",
        "rota" => "🛵 A caminho da sua porta",
        "entregue" => "🍓 Chegou fresquinho",
        _ => "🥭 Frutas frescas na sua porta"
    };

    private static string Page(string baseUrl, string? avatarUrl, string hero, string preview, string body)
    {
        var avatar = avatarUrl is null ? string.Empty
            : $"<img src=\"{E(avatarUrl)}\" width=\"38\" height=\"38\" alt=\"\" style=\"border-radius:50%;background:#FFE3E3\">";
        return $"""
            <!doctype html>
            <html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><meta name="color-scheme" content="dark"></head>
            <body style="margin:0;padding:0;background:#0C0B0D">
            <div style="display:none;max-height:0;overflow:hidden">{E(preview)}</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#0C0B0D"><tr><td align="center" style="padding:20px 10px">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:480px;background:#141315;border-radius:22px;overflow:hidden;font-family:system-ui,-apple-system,'Segoe UI',Roboto,Arial,sans-serif;font-size:14px;line-height:1.5;color:#ffffff">
              <tr><td bgcolor="{Red}" style="padding:16px 20px;background:{Red}"><table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr>
                <td><img src="{E(baseUrl)}/email/logo.png" width="86" height="29" alt="Fruvi" style="display:block;color:#ffffff;font-size:22px;font-weight:800"></td>
                <td align="right">{avatar}</td></tr></table></td></tr>
              <tr><td align="center" bgcolor="#7A0C0E" style="background:#7A0C0E"><img src="{E(baseUrl)}/email/{hero}.jpg" width="100%" alt="{E(HeroText(hero))}" style="display:block;width:100%;color:#ffffff;font-size:17px;font-weight:700;line-height:90px;text-align:center"></td></tr>
              <tr><td align="center" style="padding:22px 20px 8px">{body}</td></tr>
              <tr><td align="center" style="padding:16px 20px 20px;border-top:1px solid #262428;color:#6F6B71;font-size:11px">Fruvi · Jundiaí-SP<br>Você recebeu porque tem uma conta na Fruvi.</td></tr>
            </table>
            </td></tr></table>
            </body></html>
            """;
    }
}
