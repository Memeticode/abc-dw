using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace AbcDw.Server;

/// <summary>Reads what a request for a page of rows says about the page and its order.</summary>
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
