using System.Globalization;
using System.Text.Json;

namespace AbcDw.Reporting;

/// <summary>A period a reader set: every day from the first to the last, both taken. The same day twice is that one day.</summary>
/// <param name="From">The first day.</param>
/// <param name="Through">The last day.</param>
public readonly record struct DateRange(DateOnly From, DateOnly Through);

/// <summary>
/// What a reader of a report has set for now, by the ID of the parameter each is for. It is
/// given beside the report each time a page is read, and is never kept with it: the report
/// and its history say the same whatever anyone looks at.
/// </summary>
/// <remarks>
/// A value is of a parameter the report declares, and says no more than that parameter
/// takes: two days. Nothing here is a condition, a field, or anything else that says what
/// may be read. What a value narrows is said by the report, and what a person may read is
/// said by the application, in the context it gives.
/// </remarks>
public sealed class ReportValues
{
    /// <summary>Nothing set: every parameter is left as it is.</summary>
    public static ReportValues None { get; } = new();

    /// <summary>The period set for each parameter that is a date range, by the ID of the parameter. A parameter that is not there is not set.</summary>
    public IReadOnlyDictionary<string, DateRange> Ranges { get; init; } = new Dictionary<string, DateRange>(StringComparer.Ordinal);

    /// <summary>
    /// Reads values as a request writes them: an object with, for each parameter that is
    /// set, its ID and an object with the two days, <c>{ "period": { "from": "2026-03-02", "through": "2026-03-06" } }</c>.
    /// </summary>
    /// <param name="values">The JSON.</param>
    /// <param name="errors">
    /// Everything that is wrong with it as a text, each with a path under <c>$.values</c>.
    /// None when the values were read. Whether the report declares the parameters, and
    /// whether each period ends no earlier than it starts, is told when the values are used.
    /// </param>
    /// <returns>The values, or null when something is wrong with the text.</returns>
    public static ReportValues? Read(JsonElement values, out IReadOnlyList<ReportError> errors)
    {
        const string root = "$.values";
        var found = new List<ReportError>();
        errors = found;
        void Fail(string code, string path, string message) => found.Add(new(code, path, Element: null, Query: null, Node: null, message));

        if (values.ValueKind is not JsonValueKind.Object)
        {
            Fail(
                ReportErrorCode.InvalidValue, root,
                "The values are written as an object, with the ID of each parameter that is set and what it is set to. For nothing set, leave them out.");
            return null;
        }

        var ranges = new Dictionary<string, DateRange>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values.EnumerateObject())
        {
            var path = $"{root}.{value.Name}";
            if (!seen.Add(value.Name))
            {
                Fail(ReportErrorCode.DuplicateProperty, path, $"The values say '{value.Name}' more than once.");
                continue;
            }

            if (value.Value.ValueKind is not JsonValueKind.Object)
            {
                Fail(
                    ReportErrorCode.InvalidValue, path,
                    $"The value of '{value.Name}' is written as an object with the two days, 'from' and 'through'. To set nothing, leave '{value.Name}' out.");
                continue;
            }

            var days = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
            foreach (var day in value.Value.EnumerateObject())
            {
                if (day.Name is not ("from" or "through"))
                {
                    Fail(ReportErrorCode.UnknownProperty, $"{path}.{day.Name}", $"The value of '{value.Name}' does not say '{day.Name}'. It says: from, through.");
                }
                else if (!days.TryAdd(day.Name, null))
                {
                    Fail(ReportErrorCode.DuplicateProperty, $"{path}.{day.Name}", $"The value of '{value.Name}' says '{day.Name}' more than once.");
                }
                else if (day.Value.ValueKind is not JsonValueKind.String)
                {
                    Fail(
                        ReportErrorCode.InvalidValue, $"{path}.{day.Name}",
                        $"The value of '{value.Name}' says '{day.Name}' as something that is no text. A day is written as text, such as \"2026-03-02\".");
                }
                else if (Day(day.Value.GetString()!) is { } read)
                {
                    days[day.Name] = read;
                }
                else
                {
                    Fail(
                        ReportErrorCode.InvalidDate, $"{path}.{day.Name}",
                        $"The value of '{value.Name}' says '{day.Name}' as {day.Value.GetRawText()}, which is no day of the calendar. " +
                        "A day is written as its year, month, and day, such as 2026-03-02, with no time of day.");
                }
            }

            foreach (var name in new[] { "from", "through" })
            {
                if (!days.ContainsKey(name))
                {
                    Fail(
                        ReportErrorCode.MissingProperty, $"{path}.{name}",
                        $"The value of '{value.Name}' does not say '{name}'. A period says both of its days: for one day, say it twice.");
                }
            }

            if (days.GetValueOrDefault("from") is { } from && days.GetValueOrDefault("through") is { } through)
            {
                ranges[value.Name] = new(from, through);
            }
        }

        return found.Count == 0 ? new() { Ranges = ranges } : null;
    }

    /// <summary>A day as it is written, or null when the text is not exactly one: four digits, two, and two, of a day there is.</summary>
    private static DateOnly? Day(string text) =>
        text.Length == 10
        && text.All(letter => letter is '-' or (>= '0' and <= '9'))
        && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;
}
