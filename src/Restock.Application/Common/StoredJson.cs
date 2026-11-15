using System.Text.Json;
using System.Text.Json.Serialization;

namespace Restock.Application.Common;

/// <summary>
/// Serializer settings for JSON that Restock stores and later returns to clients as is: audit-log
/// changes and notification payloads.
/// </summary>
/// <remarks>
/// Enums are written as the labels the API and the database use (<c>"bank_transfer"</c>,
/// <c>"shipped"</c>), never as their numeric values. A number would expose the order of the C#
/// declaration, which is an implementation detail, and would change meaning if a member were
/// ever inserted. Rows written before this setting existed keep their numeric values.
/// </remarks>
internal static class StoredJson
{
    /// <summary>Web defaults (camelCase names) with enums as snake_case labels.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };
}
