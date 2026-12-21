using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AbcDw.Server;

/// <summary>Converts the values of rows between .NET and JSON.</summary>
/// <remarks>
/// <para>How each data kind is written in JSON:</para>
/// <list type="table">
/// <item><term>Boolean</term><description>true or false</description></item>
/// <item><term>Int16, Int32</term><description>a number</description></item>
/// <item><term>Int64, Decimal</term><description>a string of digits, such as "12.5", because a JSON number in a browser cannot hold every such value exactly</description></item>
/// <item><term>Float32, Float64</term><description>a number</description></item>
/// <item><term>String</term><description>a string</description></item>
/// <item><term>Uuid</term><description>a string such as "0f8fad5b-d9cb-469f-a165-70867728950e"</description></item>
/// <item><term>Binary</term><description>a string of base64</description></item>
/// <item><term>Date</term><description>a string such as "2026-03-31"</description></item>
/// <item><term>Time</term><description>a string such as "13:45:00"</description></item>
/// <item><term>DateTime</term><description>a string such as "2026-03-31T13:45:00", with no time zone</description></item>
/// <item><term>DateTimeOffset</term><description>a string such as "2026-03-31T13:45:00+00:00"</description></item>
/// <item><term>JSON</term><description>a string that holds the JSON text</description></item>
/// <item><term>Geography, Geometry</term><description>a string that holds the shape's well-known text, such as "POINT (4.47917 51.9225)"</description></item>
/// </list>
/// <para>
/// Reading is more forgiving than writing: a number is also accepted as a string of digits,
/// and an Int64 or Decimal also as a number. A string is read as <see cref="SqlValueText"/>
/// reads text, which is the one way text is read as a value, wherever it comes from: a
/// request's body, a filter in a query string, or a file of rows.
/// </para>
/// </remarks>
internal static class SqlValueJson
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes a value read from the database as JSON.</summary>
    public static JsonNode? ToJson(object? value) => value switch
    {
        null => null,
        bool flag => JsonValue.Create(flag),
        short number => JsonValue.Create(number),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number.ToString(Invariant)),
        // Engines disagree on how many trailing zeros a decimal comes back with, so none are written.
        decimal number => JsonValue.Create(number.ToString("0.############################", Invariant)),
        // JSON has no way to write infinity or not-a-number.
        float number => float.IsFinite(number) ? JsonValue.Create(number) : JsonValue.Create(number.ToString(Invariant)),
        double number => double.IsFinite(number) ? JsonValue.Create(number) : JsonValue.Create(number.ToString(Invariant)),
        string text => JsonValue.Create(text),
        Guid id => JsonValue.Create(id.ToString()),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        DateOnly date => JsonValue.Create(date.ToString("yyyy-MM-dd", Invariant)),
        TimeOnly time => JsonValue.Create(time.ToString(time.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.FFFFFFF", Invariant)),
        DateTime dateTime => JsonValue.Create(dateTime.ToString(
            dateTime.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-ddTHH:mm:ss" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", Invariant)),
        DateTimeOffset instant => JsonValue.Create(instant.ToString(
            instant.Ticks % TimeSpan.TicksPerSecond == 0 ? "yyyy-MM-ddTHH:mm:sszzz" : "yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", Invariant)),
        _ => throw new NotSupportedException($"A value of type {value.GetType().Name} cannot be written as JSON."),
    };

    /// <summary>Reads a JSON value as a value for a column.</summary>
    /// <exception cref="ArgumentException">The JSON value is not one the column's data kind can be read from.</exception>
    public static object? FromJson(JsonElement json, SqlColumn column)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String:
                return SqlValueText.Read(json.GetString()!, column);
            case JsonValueKind.True or JsonValueKind.False when column.DataKind is SqlDataKind.Boolean:
                return json.GetBoolean();
            case JsonValueKind.Number when IsNumber(column.DataKind):
                return SqlValueText.Read(json.GetRawText(), column);
            case JsonValueKind.Object or JsonValueKind.Array when column.DataKind is SqlDataKind.JSON:
                return json.GetRawText();
            default:
                throw NotValid(json.GetRawText(), column);
        }
    }

    private static bool IsNumber(SqlDataKind kind) => kind is SqlDataKind.Int16 or SqlDataKind.Int32
        or SqlDataKind.Int64 or SqlDataKind.Float32 or SqlDataKind.Float64 or SqlDataKind.Decimal;

    private static ArgumentException NotValid(string text, SqlColumn column) => new(
        $"'{text}' is not a valid value for column '{column.Name.Name}', which holds {column.DataKind} values.");
}
