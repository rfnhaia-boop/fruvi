using System.Text.RegularExpressions;

namespace Fruvi.Infrastructure.Persistence;

/// <summary>
/// Tira de textos livres o que não pode ficar no histórico nem na auditoria: e-mail, CPF, telefone,
/// número de cartão, senha e chaves de acesso. É uma peneira por formato: nomes e endereços passam.
/// </summary>
public static partial class Redact
{
    [GeneratedRegex(@"\b(?:APP_USR|TEST|sk|pk|whsec|ghp|re)[-_][A-Za-z0-9_\-]{8,}|\beyJ[\w\-]+\.[\w\-]+\.[\w\-]*|\bBearer\s+\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Keys();
    [GeneratedRegex(@"\b(senha|password|token|secret|segredo)\b\s*(?:[:=]|é)\s*\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Passwords();
    [GeneratedRegex(@"[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)+")]
    private static partial Regex Emails();
    [GeneratedRegex(@"(?<![\w-])(?:\d[ \-]?){13,19}(?![\w-])")]
    private static partial Regex Cards();
    [GeneratedRegex(@"(?<![\w-])\d{3}\.?\d{3}\.?\d{3}-?\d{2}(?![\w-])")]
    private static partial Regex Cpfs();
    [GeneratedRegex(@"(?<![\w-])(?:\+?55[\s\-]?)?\(?\d{2}\)?[\s\-]?9?\d{4}[\s\-]?\d{4}(?![\w-])")]
    private static partial Regex Phones();

    public static string Text(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var t = Keys().Replace(value, "[chave]");
        t = Passwords().Replace(t, "$1 [oculto]");
        t = Emails().Replace(t, "[e-mail]");
        t = Cards().Replace(t, "[número]");
        t = Cpfs().Replace(t, "[CPF]");
        return Phones().Replace(t, "[telefone]");
    }
}
