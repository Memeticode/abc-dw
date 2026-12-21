using System.Globalization;
using System.Text.Json;

namespace AbcDw;

/// <summary>Reads a value from text, as a person types it or as a file holds it.</summary>
/// <remarks>
/// <para>How a value of each data kind is written:</para>
/// <list type="table">
/// <item><term>Boolean</term><description><c>true</c> or <c>false</c>, in capitals or not</description></item>
/// <item><term>Int16, Int32, Int64</term><description>digits, with a minus sign in front of a negative number, such as <c>-42</c></description></item>
/// <item><term>Float32, Float64, Decimal</term><description>digits with a point before the decimals and nothing between the digits, such as <c>12.5</c>, which a power of ten can follow, as in <c>1.5E3</c></description></item>
/// <item><term>String</term><description>the text itself, with every space it has</description></item>
/// <item><term>Uuid</term><description><c>0f8fad5b-d9cb-469f-a165-70867728950e</c></description></item>
/// <item><term>Binary</term><description>base64</description></item>
/// <item><term>Date</term><description><c>2026-03-31</c></description></item>
/// <item><term>Time</term><description><c>13:45</c> or <c>13:45:00</c>, with up to seven decimals of a second</description></item>
/// <item><term>DateTime</term><description><c>2026-03-31T13:45:00</c>, with a space in place of the T where that is wanted, with or without the seconds and their decimals, or the date alone for the start of that day</description></item>
/// <item><term>DateTimeOffset</term><description>as DateTime, followed by how far it is from UTC, such as <c>+02:00</c>, or by <c>Z</c> for UTC itself. Without either it is taken as UTC.</description></item>
/// <item><term>JSON</term><description>JSON text</description></item>
/// <item><term>Geography, Geometry</term><description>the shape's well-known text, such as <c>POINT (4.47917 51.9225)</c>, as <see cref="SqlShapeText"/> describes it</description></item>
/// </list>
/// <para>
/// A value is read in these ways and no others, so that text cannot be taken for something
/// other than was meant: a date is never read as day, month, and year or as month, day, and
/// year, which cannot be told apart, and a comma is never read as a decimal point. Text for
/// anything but a String or a JSON column is read without the spaces around it.
/// </para>
/// </remarks>
public static class SqlValueText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly string[] TimeFormats = ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"];

    /// <summary>A date and a time of day, with a T or a space between them, and the date alone.</summary>
    private static readonly string[] DateTimeFormats =
    [
        "yyyy-MM-dd",
        .. new[] { "'T'", " " }.SelectMany(between => TimeFormats.Select(time => $"yyyy-MM-dd{between}{time}")),
    ];

    /// <summary>As <see cref="DateTimeFormats"/>, with how far a time is from UTC after it, where that is said.</summary>
    private static readonly string[] DateTimeOffsetFormats =
        DateTimeFormats.Select(format => format.Contains("HH", StringComparison.Ordinal) ? $"{format}K" : format).ToArray();

    /// <summary>The most characters of a value that a message repeats.</summary>
    private const int MaxShown = 60;

    /// <summary>
    /// Reads text as a value for a column: a value of the .NET type listed for the column's
    /// data kind on <see cref="SqlRowSet"/>, except that a whole number is read as a
    /// <see cref="long"/> and a floating-point number as a <see cref="double"/>, whatever the
    /// column holds. A shape is returned as it is written, whatever way the text wrote it.
    /// <see cref="SqlRowRules.CheckValue"/> takes it from there.
    /// </summary>
    /// <param name="text">The text, which stands for a value: text that stands for no value is not for this method.</param>
    /// <param name="column">The column the value is for.</param>
    /// <exception cref="ArgumentException">The text is not a value of the column's data kind as it is written here.</exception>
    public static object Read(string text, SqlColumn column)
    {
        ArgumentNullException.ThrowIfNull(text);
        var kind = column.DataKind;
        if (kind == SqlDataKind.String)
        {
            return text;
        }

        if (kind == SqlDataKind.JSON)
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                return text;
            }
            catch (JsonException)
            {
                throw new ArgumentException($"The value for column '{column.Name.Name}' is not valid JSON.");
            }
        }

        if (SqlShapeText.IsShape(kind))
        {
            try
            {
                return SqlShapeText.Read(text, kind);
            }
            catch (ArgumentException notAShape)
            {
                throw new ArgumentException(
                    $"'{Shown(text)}' is not a valid value for column '{column.Name.Name}', which holds {kind} values, " +
                    $"written like POINT (4.47917 51.9225). {notAShape.Message}");
            }
        }

        var trimmed = text.Trim();
        object? value = kind switch
        {
            SqlDataKind.Boolean => bool.TryParse(trimmed, out var flag) ? flag : null,
            SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64 =>
                long.TryParse(trimmed, NumberStyles.AllowLeadingSign, Invariant, out var whole) ? whole : null,
            SqlDataKind.Float32 or SqlDataKind.Float64 =>
                double.TryParse(trimmed, NumberStyles.Float, Invariant, out var number) ? number : null,
            SqlDataKind.Decimal =>
                decimal.TryParse(trimmed, NumberStyles.Float, Invariant, out var number) ? number : null,
            SqlDataKind.Uuid => Guid.TryParse(trimmed, out var id) ? id : null,
            SqlDataKind.Binary => Base64(trimmed),
            SqlDataKind.Date =>
                DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out var date) ? date : null,
            SqlDataKind.Time =>
                TimeOnly.TryParseExact(trimmed, TimeFormats, Invariant, DateTimeStyles.None, out var time) ? time : null,
            // The column has no time zone, so the value is kept exactly as written.
            SqlDataKind.DateTime =>
                DateTime.TryParseExact(trimmed, DateTimeFormats, Invariant, DateTimeStyles.None, out var moment)
                    ? DateTime.SpecifyKind(moment, DateTimeKind.Unspecified)
                    : null,
            SqlDataKind.DateTimeOffset =>
                DateTimeOffset.TryParseExact(
                    trimmed, DateTimeOffsetFormats, Invariant, DateTimeStyles.AssumeUniversal, out var instant)
                    ? instant
                    : null,
            _ => null,
        };

        return value ?? throw new ArgumentException(
            $"'{Shown(text)}' is not a valid value for column '{column.Name.Name}', which holds {kind} values" +
            $"{HowWritten(kind)}.");
    }

    private static byte[]? Base64(string text)
    {
        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>How a value of a data kind is written, as the end of a sentence about one that is not.</summary>
    private static string HowWritten(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => ", written as true or false",
        SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64 => ", written in digits, like 42",
        SqlDataKind.Float32 or SqlDataKind.Float64 or SqlDataKind.Decimal =>
            ", written with a point before the decimals, like 12.5",
        SqlDataKind.Uuid => ", written like 0f8fad5b-d9cb-469f-a165-70867728950e",
        SqlDataKind.Binary => ", written in base64",
        SqlDataKind.Date => ", written like 2026-03-31",
        SqlDataKind.Time => ", written like 13:45:00",
        SqlDataKind.DateTime => ", written like 2026-03-31T13:45:00",
        SqlDataKind.DateTimeOffset => ", written like 2026-03-31T13:45:00+00:00",
        _ => "",
    };

    /// <summary>The text as a message repeats it: its start, with an ellipsis where it was cut.</summary>
    private static string Shown(string text) => text.Length <= MaxShown ? text : $"{text[..MaxShown]}…";
}
