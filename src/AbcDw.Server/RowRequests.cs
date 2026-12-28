using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace AbcDw.Server;

/// <summary>Reads what a request for a page of rows says about the page, its order, and which rows it is to hold.</summary>
internal static class RowRequests
{
    /// <summary>How many rows a page has when the request does not say.</summary>
    public const int DefaultLimit = 50;

    /// <summary>Reads <c>limit</c> and <c>offset</c> from the query of a request.</summary>
    /// <exception cref="ArgumentException">One of them is not a whole number.</exception>
    public static (int Limit, int Offset) ReadPage(HttpRequest request) =>
        (ReadWholeNumber(request, "limit", DefaultLimit), ReadWholeNumber(request, "offset", 0));

    /// <summary>Reads a sort such as <c>label,-rank</c>.</summary>
    public static SqlSort[] ReadSorts(string? sort) => (sort ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(part => part.StartsWith('-')
            ? new SqlSort(new SqlColumnName(part[1..]), Descending: true)
            : new SqlSort(new SqlColumnName(part)))
        .ToArray();

    /// <summary>
    /// Reads the filters of a request for rows, each given as <c>column:operator:value</c>, such
    /// as <c>label:Contains:nor</c>, or as <c>column:operator</c> for the two that test for
    /// null, such as <c>rank:IsNull</c>. The value is read as the kind of value the column holds.
    /// </summary>
    /// <param name="filters">The filters as the request gave them, or null when it gave none.</param>
    /// <param name="columnOf">
    /// Finds the column a filter names among the columns of what the rows are of, and throws
    /// <see cref="ArgumentException"/> when there is none of that name.
    /// </param>
    /// <exception cref="ArgumentException">A filter is not of that form, names no operator, or lacks the value it needs.</exception>
    public static SqlFilter[] ReadFilters(string[]? filters, Func<string, SqlColumn> columnOf) =>
        (filters ?? []).Select(text => ReadFilter(text, columnOf)).ToArray();

    private static SqlFilter ReadFilter(string text, Func<string, SqlColumn> columnOf)
    {
        var (name, filterOperator, value) = ReadFilterParts(text, "column");
        var column = columnOf(name);

        // A text search compares with text, whatever the column holds; the model then says
        // whether the column can be searched that way.
        return new SqlFilter(
            column.Name,
            filterOperator,
            value is null || filterOperator is SqlFilterOperator.Contains or SqlFilterOperator.StartsWith
                ? value
                : SqlValueText.Read(value, column));
    }

    /// <summary>
    /// Takes a filter apart as it is written, <c>name:operator:value</c>, or <c>name:operator</c>
    /// for the two that test for null: what it names, how it compares, and the value as text,
    /// which is null for those two. What the name stands for and how the value reads is for
    /// the caller to say.
    /// </summary>
    /// <param name="text">The filter as the request gave it.</param>
    /// <param name="named">What a filter names, for the messages: a column, or a field.</param>
    /// <exception cref="ArgumentException">The filter is not of that form, names no operator, or lacks the value it needs.</exception>
    public static (string Name, SqlFilterOperator Operator, string? Value) ReadFilterParts(string text, string named)
    {
        var (name, rest) = SplitOnce(text, "filter", $"{named}:operator:value");
        var separator = rest.IndexOf(':');
        var operatorName = separator < 0 ? rest : rest[..separator];
        if (!Enum.TryParse<SqlFilterOperator>(operatorName, ignoreCase: true, out var filterOperator)
            || !Enum.IsDefined(filterOperator)
            || int.TryParse(operatorName, out _))
        {
            throw new ArgumentException(
                $"'{operatorName}' is not a filter operator. The operators are: " +
                $"{string.Join(", ", Enum.GetNames<SqlFilterOperator>())}.");
        }

        if (filterOperator is SqlFilterOperator.IsNull or SqlFilterOperator.IsNotNull)
        {
            return (name, filterOperator, null);
        }

        return separator < 0
            ? throw new ArgumentException($"The filter '{text}' needs a value, as {named}:operator:value.")
            : (name, filterOperator, rest[(separator + 1)..]);
    }

    /// <summary>Splits text at its first colon.</summary>
    /// <param name="text">The text.</param>
    /// <param name="what">What the text is, for the message when it has no colon.</param>
    /// <param name="form">The form it has to have, for that message.</param>
    public static (string Before, string After) SplitOnce(string text, string what, string form)
    {
        var separator = text.IndexOf(':');
        return separator > 0
            ? (text[..separator], text[(separator + 1)..])
            : throw new ArgumentException($"The {what} '{text}' must be given as {form}.");
    }

    private static int ReadWholeNumber(HttpRequest request, string name, int whenMissing)
    {
        var text = request.Query[name].ToString();
        if (text.Length == 0)
        {
            return whenMissing;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new ArgumentException($"'{name}' must be a whole number, but it is '{text}'.");
    }
}
