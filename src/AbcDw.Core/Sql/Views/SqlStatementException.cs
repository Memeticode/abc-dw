using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// The database refused a SELECT statement it was asked to describe, and this says where in
/// the statement the fault is, as far as that could be told.
/// </summary>
/// <remarks>
/// <para>
/// The place is a run of characters in the statement as it was given to the query, counted
/// from zero in the characters of a .NET string. It is there to be shown to whoever wrote the
/// statement and decides nothing.
/// </para>
/// <para>
/// The engines do not tell the same. PostgreSQL gives the character at which it gave up, and
/// the word there is the place. SQL Server gives a line for a statement it cannot read and
/// for a column it does not know, and nothing for a table it does not know, but it names what
/// it stumbled over, so the place is where that name stands when it stands there once.
/// </para>
/// </remarks>
public sealed class SqlStatementException : InvalidOperationException
{
    private SqlStatementException(string message, (int Position, int Length)? place, Exception? inner)
        : base(message, inner)
    {
        Position = place?.Position;
        Length = place?.Length;
    }

    /// <summary>Where the faulty part of the statement starts, or null when that could not be told.</summary>
    public int? Position { get; }

    /// <summary>How many characters the faulty part has. Null when <see cref="Position"/> is.</summary>
    public int? Length { get; }

    /// <summary>A refusal whose place is the word at a character of the statement.</summary>
    /// <param name="message">What to tell the user.</param>
    /// <param name="sql">The statement as it was given to the query.</param>
    /// <param name="position">The character the database pointed at, counted from zero.</param>
    /// <param name="inner">The database's own error.</param>
    public static SqlStatementException At(string message, string sql, int position, Exception? inner = null) =>
        new(message, WordAt(sql, position), inner);

    /// <summary>
    /// A refusal the database gave a line for, or no place at all. The place is where a name
    /// the database's message quotes stands, when it stands just once in that line, or in the
    /// statement when there is no line. Failing that it is the line, and without a line there
    /// is no place.
    /// </summary>
    /// <param name="message">What to tell the user.</param>
    /// <param name="sql">The statement as it was given to the query.</param>
    /// <param name="line">The line the database pointed at, counted from one, or null when it gave none.</param>
    /// <param name="said">The database's own message, in which what it stumbled over is quoted.</param>
    /// <param name="inner">The database's own error.</param>
    public static SqlStatementException Near(
        string message, string sql, int? line, string said, Exception? inner = null)
    {
        var within = line is null ? (Start: 0, End: sql.Length) : LineOf(sql, line.Value);
        if (within is not { } scope)
        {
            return new(message, null, inner);
        }

        foreach (Match quoted in Regex.Matches(said, "['\"]([^'\"]+)['\"]"))
        {
            if (OnlyPlaceOf(sql, quoted.Groups[1].Value, scope.Start, scope.End) is { } place)
            {
                return new(message, place, inner);
            }
        }

        if (line is null)
        {
            return new(message, null, inner);
        }

        // The line without the blanks around what it says.
        var start = scope.Start;
        var end = scope.End;
        while (start < end && char.IsWhiteSpace(sql[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(sql[end - 1]))
        {
            end--;
        }

        return new(message, end > start ? (start, end - start) : null, inner);
    }

    /// <summary>
    /// A refusal of something the statement names, where the place is not told by the database
    /// but the name is known. The place is where the first of the spellings that stands in the
    /// statement as a whole word stands first.
    /// </summary>
    /// <param name="message">What to tell the user.</param>
    /// <param name="sql">The statement as it was given.</param>
    /// <param name="spellings">The ways the name may have been written, the likeliest first.</param>
    public static SqlStatementException Naming(string message, string sql, IEnumerable<string> spellings)
    {
        foreach (var spelling in spellings)
        {
            if (PlacesOf(sql, spelling, 0, sql.Length).FirstOrDefault() is { Length: > 0 } place)
            {
                return new(message, place, null);
            }
        }

        return new(message, null, null);
    }

    /// <summary>
    /// The word that stands at a character: a name with the names joined to it by dots, a name
    /// in double quotes, or the one character when it is neither. A place past the end is the
    /// last character.
    /// </summary>
    private static (int Position, int Length)? WordAt(string sql, int position)
    {
        if (sql.Length == 0 || position < 0)
        {
            return null;
        }

        var start = Math.Min(position, sql.Length - 1);
        var end = start;
        while (end < sql.Length)
        {
            if (sql[end] == '"')
            {
                var close = sql.IndexOf('"', end + 1);
                end = close < 0 ? sql.Length : close + 1;
            }
            else if (IsNamePart(sql[end]))
            {
                end++;
                continue;
            }

            // A dot goes on to the next name when one follows it.
            if (end > start && end + 1 < sql.Length && sql[end] == '.' && (IsNamePart(sql[end + 1]) || sql[end + 1] == '"'))
            {
                end++;
                continue;
            }

            break;
        }

        return (start, Math.Max(1, end - start));
    }

    /// <summary>Where a name stands between two places of the statement, when it stands there exactly once as a whole word.</summary>
    private static (int Position, int Length)? OnlyPlaceOf(string sql, string name, int from, int to)
    {
        var places = PlacesOf(sql, name, from, to).Take(2).ToArray();
        return places.Length == 1 ? places[0] : null;
    }

    /// <summary>Every place between two places of the statement where a name stands as a whole word, in order.</summary>
    private static IEnumerable<(int Position, int Length)> PlacesOf(string sql, string name, int from, int to)
    {
        if (name.Length == 0)
        {
            yield break;
        }

        for (var at = from; at + name.Length <= to; at++)
        {
            at = sql.IndexOf(name, at, to - at, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                yield break;
            }

            // A name that starts or ends with a quote or bracket is a whole word by that.
            var after = at + name.Length;
            var joinedBefore = IsNamePart(name[0]) && at > 0 && IsNamePart(sql[at - 1]);
            var joinedAfter = IsNamePart(name[^1]) && after < sql.Length && IsNamePart(sql[after]);
            if (!joinedBefore && !joinedAfter)
            {
                yield return (at, name.Length);
            }
        }
    }

    /// <summary>Where a line of the statement starts and ends, without its line break, or null when there is no such line.</summary>
    private static (int Start, int End)? LineOf(string sql, int line)
    {
        var start = 0;
        for (var current = 1; current < line; current++)
        {
            var next = sql.IndexOf('\n', start);
            if (next < 0)
            {
                return null;
            }

            start = next + 1;
        }

        if (line < 1)
        {
            return null;
        }

        var end = sql.IndexOf('\n', start);
        return (start, end < 0 ? sql.Length : end);
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#' or '@';
}
