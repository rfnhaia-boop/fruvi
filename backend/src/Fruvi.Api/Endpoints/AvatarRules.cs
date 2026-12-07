using System.Text.RegularExpressions;

namespace Fruvi.Api.Endpoints;

/// <summary>So aceita personagem + fundo conhecidos, ou uma foto JPEG pequena (o app reduz antes de enviar).</summary>
public static partial class AvatarRules
{
    private const string PhotoPrefix = "data:image/jpeg;base64,";
    public const int MaxPhotoChars = 200_000;

    [GeneratedRegex(@"^(p(0[1-9]|1[0-9]|2[0-4])|f-(morango|banana|laranja|abacate|pessego|uva|melancia|abacaxi|manga|pera|maca|limao|cenoura|tomate|coco|kiwi))\|(rosa|coral|laranja|sol|lima|mata|menta|ceu|anil|uva|ameixa|areia|noite|#[0-9a-fA-F]{6})\z")]
    private static partial Regex CharacterRx();

    public static bool IsValid(string value)
    {
        if (CharacterRx().IsMatch(value)) return true;
        if (!value.StartsWith(PhotoPrefix, StringComparison.Ordinal) || value.Length > MaxPhotoChars) return false;
        var b64 = value[PhotoPrefix.Length..];
        if (b64.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='))) return false;
        var bytes = new byte[b64.Length];
        return Convert.TryFromBase64String(b64, bytes, out var n) && n > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
    }
}
