using System.Globalization;

namespace AbcDw.Semantic;

/// <summary>
/// How a plain value is written as text where a definition states one: a value in an
/// expression, or a value a segment lists.
/// </summary>
/// <remarks>
/// The writing is the same everywhere and takes no account of a language or a country:
/// <c>1234.5</c> for a number, <c>true</c> or <c>false</c>, <c>2026-03-01</c> for a date, and
/// <c>2026-03-01T14:30:00</c> for a date with a time of day. Text is taken as it is.
/// </remarks>
public static class ValueText
{
    private static readonly string[] DateTimeFormats =
        ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"];

    /// <summary>Whether a text reads as a value of a kind. Nothing reads as <see cref="ValueKind.JSON"/>.</summary>
    public static bool Reads(ValueKind kind, string text) => kind switch
    {
        ValueKind.Text => true,
        ValueKind.WholeNumber => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        ValueKind.Number => decimal.TryParse(
            text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _),
        ValueKind.Boolean => text is "true" or "false",
        ValueKind.Date => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        ValueKind.DateTime => DateTime.TryParseExact(
            text, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        _ => false,
    };

    /// <summary>The value a text states, as the .NET type a database is asked with.</summary>
    /// <returns>
    /// A <see cref="string"/>, a <see cref="long"/>, a <see cref="decimal"/>, a <see cref="bool"/>,
    /// a <see cref="DateOnly"/>, or a <see cref="DateTime"/> with an unspecified kind.
    /// </returns>
    /// <exception cref="ArgumentException">The text does not read as a value of the kind.</exception>
    public static object Parse(ValueKind kind, string text) => Reads(kind, text)
        ? kind switch
        {
            ValueKind.WholeNumber => long.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
            ValueKind.Number => decimal.Parse(
                text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture),
            ValueKind.Boolean => text is "true",
            ValueKind.Date => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            ValueKind.DateTime => DateTime.ParseExact(text, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None),
            _ => text,
        }
        : throw new ArgumentException($"'{text}' does not read as a value of kind {kind}. Write {WritingOf(kind)}.");

    /// <summary>How a value of a kind is written, for a message that refuses one.</summary>
    public static string WritingOf(ValueKind kind) => kind switch
    {
        ValueKind.WholeNumber => "a whole number such as 42",
        ValueKind.Number => "a number such as 1234.5",
        ValueKind.Boolean => "true or false",
        ValueKind.Date => "a date such as 2026-03-01",
        ValueKind.DateTime => "a date with a time such as 2026-03-01T14:30:00",
        ValueKind.JSON => "nothing: no JSON value can be stated",
        _ => "any text",
    };
}
