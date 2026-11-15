using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Restock.Api.Common;

/// <summary>
/// Money and quantities travel as strings ("1284.50"). JavaScript has no decimal type, so a
/// numeric(14,2) sent as a JSON number can come back from the frontend with a rounding error.
/// Reading accepts both forms, so clients may send numbers if they are careful.
/// </summary>
public sealed class DecimalStringConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return reader.GetDecimal();
        if (reader.TokenType == JsonTokenType.String
            && decimal.TryParse(reader.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new JsonException("Expected a decimal number, as a string like \"12.50\" or a JSON number.");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}
