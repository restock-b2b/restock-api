using System.Globalization;
using Restock.Domain.Enums;

namespace Restock.Application.Common;

/// <summary>
/// A text in every language the platform is offered in. Server-generated text that a user reads
/// later (emails, notifications) is written in <em>their</em> language, picked with <see cref="In"/>.
/// </summary>
/// <param name="Georgian">The Georgian text.</param>
/// <param name="English">The English text.</param>
internal sealed record LocalizedText(string Georgian, string English)
{
    /// <summary>The text in <paramref name="language"/>.</summary>
    public string In(Language language) => language == Language.En ? English : Georgian;

    /// <summary>
    /// A person's own words (a rejection reason, a note), shown as written in every language.
    /// Null stays null.
    /// </summary>
    public static LocalizedText? Verbatim(string? text) => text is null ? null : new LocalizedText(text, text);
}

/// <summary>Language helpers shared by the services and the API.</summary>
public static class Languages
{
    /// <summary>
    /// The platform language for a BCP 47 tag such as <c>en-GB</c> or <c>ka</c>, by its primary
    /// subtag; null when the platform does not offer it.
    /// </summary>
    public static Language? FromTag(string? tag)
    {
        var primary = tag?.Split('-', 2)[0].Trim().ToLowerInvariant();
        return primary switch
        {
            "ka" => Language.Ka,
            "en" => Language.En,
            _ => null,
        };
    }
}

/// <summary>Number formatting for server-generated text, independent of the server's culture.</summary>
internal static class Text
{
    /// <summary>An amount of lari: "1219.42 ₾" in Georgian, "1219.42 GEL" in English.</summary>
    public static string Gel(decimal amount, Language language)
    {
        var value = amount.ToString("0.00", CultureInfo.InvariantCulture);
        return language == Language.En ? $"{value} GEL" : $"{value} ₾";
    }

    /// <summary>A date as yyyy-MM-dd, which reads the same in both languages.</summary>
    public static string Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
}
