using System.Text;

namespace Restock.Application.Common;

/// <summary>URL-safe identifiers for categories and brands, e.g. "ბორჯომი" -> "borjomi".</summary>
public static class Slug
{
    // Georgian national transliteration system (2002), Mkhedruli -> Latin.
    private static readonly Dictionary<char, string> Georgian = new()
    {
        ['ა'] = "a", ['ბ'] = "b", ['გ'] = "g", ['დ'] = "d", ['ე'] = "e", ['ვ'] = "v", ['ზ'] = "z",
        ['თ'] = "t", ['ი'] = "i", ['კ'] = "k", ['ლ'] = "l", ['მ'] = "m", ['ნ'] = "n", ['ო'] = "o",
        ['პ'] = "p", ['ჟ'] = "zh", ['რ'] = "r", ['ს'] = "s", ['ტ'] = "t", ['უ'] = "u", ['ფ'] = "p",
        ['ქ'] = "k", ['ღ'] = "gh", ['ყ'] = "q", ['შ'] = "sh", ['ჩ'] = "ch", ['ც'] = "ts", ['ძ'] = "dz",
        ['წ'] = "ts", ['ჭ'] = "ch", ['ხ'] = "kh", ['ჯ'] = "j", ['ჰ'] = "h",
    };

    public static string Create(string text)
    {
        var sb = new StringBuilder(text.Length);
        var lastWasDash = true;   // suppresses a leading dash
        foreach (var raw in text.Trim().ToLowerInvariant())
        {
            var piece = Georgian.TryGetValue(raw, out var latin) ? latin
                : raw is >= 'a' and <= 'z' or >= '0' and <= '9' ? raw.ToString()
                : null;

            if (piece is not null) { sb.Append(piece); lastWasDash = false; }
            else if (!lastWasDash) { sb.Append('-'); lastWasDash = true; }
        }
        return sb.ToString().TrimEnd('-');
    }

    public static bool IsValid(string slug) =>
        slug.Length is > 0 and <= 150 && slug.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
        && !slug.StartsWith('-') && !slug.EndsWith('-');
}
