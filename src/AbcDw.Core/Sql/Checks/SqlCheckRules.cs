using System.Globalization;

namespace AbcDw;

/// <summary>
/// The rules every database engine applies to a <see cref="SqlCheckCondition"/>, and how one
/// is said in words. They make a check accepted or refused the same way whichever engine adds it.
/// </summary>
/// <remarks>
/// <para>What each kind of check can be about:</para>
/// <list type="bullet">
/// <item>
/// <see cref="SqlCheckKind.Compare"/> and <see cref="SqlCheckKind.OneOf"/>: a column of any
/// kind but JSON and binary. Only equal and not equal for a column of true or false values or
/// of UUIDs, which have no order.
/// </item>
/// <item><see cref="SqlCheckKind.Between"/>: a column whose values have an order.</item>
/// <item>
/// <see cref="SqlCheckKind.NotBlank"/>, <see cref="SqlCheckKind.MinLength"/>, and
/// <see cref="SqlCheckKind.Like"/>: a column of text.
/// </item>
/// <item>
/// <see cref="SqlCheckKind.CompareColumns"/>: two columns of the same kind, or two of numbers,
/// as for a comparison with a value.
/// </item>
/// </list>
/// </remarks>
public static class SqlCheckRules
{
    /// <summary>The most values a <see cref="SqlCheckKind.OneOf"/> check can list.</summary>
    public const int MaxValues = 100;

    /// <summary>The most characters a pattern can have.</summary>
    public const int MaxPatternLength = 450;

    /// <summary>Checks a condition against the columns of the table it is for.</summary>
    /// <param name="table">The table, for messages.</param>
    /// <param name="columns">The table's columns.</param>
    /// <param name="condition">The condition.</param>
    /// <exception cref="ArgumentException">The condition breaks one of the rules this class lists.</exception>
    public static void Check(SqlObjectName table, IReadOnlyList<SqlColumn> columns, SqlCheckCondition condition)
    {
        _ = ValuesOf(table, columns, condition);
    }

    /// <summary>
    /// Checks a condition, as <see cref="Check"/> does, and returns its values read for its
    /// column: each the .NET type listed on <see cref="SqlRowSet"/> for the column's data kind.
    /// Empty for a kind of check that takes no values or takes a pattern.
    /// </summary>
    /// <exception cref="ArgumentException">The condition breaks one of the rules this class lists.</exception>
    public static IReadOnlyList<object> ValuesOf(
        SqlObjectName table, IReadOnlyList<SqlColumn> columns, SqlCheckCondition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var column = Find(table, columns, condition.Column);
        var name = $"column '{column.Name.Name}'";
        var kind = column.DataKind;

        if (kind is SqlDataKind.JSON or SqlDataKind.Binary)
        {
            throw new ArgumentException(
                $"A check of {Label(table)} cannot be about {name}, which holds {kind} values. " +
                "Values of that kind cannot be compared.");
        }

        var takesComparison = condition.Kind is SqlCheckKind.Compare or SqlCheckKind.CompareColumns;
        var takesValues = condition.Kind is SqlCheckKind.Compare or SqlCheckKind.Between or SqlCheckKind.OneOf
            or SqlCheckKind.Like;
        var what = $"A check that {Verb(condition.Kind)}";

        if (takesComparison != condition.Comparison.HasValue)
        {
            throw new ArgumentException(takesComparison
                ? $"{what} needs to say how the values compare."
                : $"{what} does not take a comparison.");
        }

        if (!takesValues && condition.Values.Count > 0)
        {
            throw new ArgumentException($"{what} does not take values.");
        }

        if ((condition.Kind is SqlCheckKind.MinLength) != condition.Length.HasValue)
        {
            throw new ArgumentException(condition.Length.HasValue
                ? $"{what} does not take a length."
                : $"{what} needs the fewest characters the text has.");
        }

        if ((condition.Kind is SqlCheckKind.CompareColumns) != condition.OtherColumn.HasValue)
        {
            throw new ArgumentException(condition.OtherColumn.HasValue
                ? $"{what} does not take another column."
                : $"{what} needs the column to compare to.");
        }

        switch (condition.Kind)
        {
            case SqlCheckKind.Compare:
                CheckComparison(table, column, condition.Comparison!.Value);
                CheckCount(condition, 1, "one value");
                return Read(column, condition.Values);

            case SqlCheckKind.Between:
            {
                CheckOrdered(table, column);
                CheckCount(condition, 2, "two values: the smallest and the largest");
                var values = Read(column, condition.Values);
                if (Compare(values[0], values[1]) > 0)
                {
                    throw new ArgumentException(
                        $"A check that {name} of {Label(table)} is between two values needs the smaller one first, " +
                        $"not {Shown(condition.Values[0])} and then {Shown(condition.Values[1])}.");
                }

                return values;
            }

            case SqlCheckKind.OneOf:
            {
                CheckComparison(table, column, SqlComparison.Equal);
                if (condition.Values.Count is 0 or > MaxValues)
                {
                    throw new ArgumentException(
                        $"A check that {name} of {Label(table)} holds one of some values needs 1 to {MaxValues} " +
                        $"values, not {condition.Values.Count}.");
                }

                var values = Read(column, condition.Values);
                for (var i = 0; i < values.Count; i++)
                {
                    for (var j = 0; j < i; j++)
                    {
                        if (Compare(values[i], values[j]) == 0)
                        {
                            throw new ArgumentException(
                                $"A check that {name} of {Label(table)} holds one of some values lists " +
                                $"{Shown(condition.Values[i])} more than once.");
                        }
                    }
                }

                return values;
            }

            case SqlCheckKind.NotBlank:
                CheckText(table, column, "is not blank");
                return [];

            case SqlCheckKind.MinLength:
                CheckText(table, column, "has a number of characters");
                if (condition.Length < 1 || condition.Length > column.MaxLength)
                {
                    throw new ArgumentException(
                        $"A check that {name} of {Label(table)} has at least a number of characters needs a number " +
                        $"from 1 to {(column.MaxLength is { } max ? $"{max}, the most the column holds" : "any")}, " +
                        $"not {condition.Length}.");
                }

                return [];

            case SqlCheckKind.Like:
            {
                CheckText(table, column, "matches a pattern");
                CheckCount(condition, 1, "one pattern");
                var pattern = condition.Values[0];
                if (pattern.Length is 0 or > MaxPatternLength)
                {
                    throw new ArgumentException(
                        $"A check that {name} of {Label(table)} matches a pattern needs a pattern of 1 to " +
                        $"{MaxPatternLength} characters, not {pattern.Length}.");
                }

                if (pattern.Contains('\0', StringComparison.Ordinal))
                {
                    throw new ArgumentException(
                        $"The pattern of a check of {Label(table)} holds a null character, which cannot be kept.");
                }

                return [];
            }

            case SqlCheckKind.CompareColumns:
            {
                var comparison = condition.Comparison!.Value;
                var other = Find(table, columns, condition.OtherColumn!.Value);
                if (other.Name == column.Name)
                {
                    throw new ArgumentException(
                        $"A check of {Label(table)} cannot compare {name} to itself.");
                }

                CheckComparison(table, column, comparison);
                CheckComparison(table, other, comparison);
                if (column.DataKind != other.DataKind && !(IsNumber(column.DataKind) && IsNumber(other.DataKind)))
                {
                    throw new ArgumentException(
                        $"A check of {Label(table)} cannot compare {name}, which holds {column.DataKind} values, " +
                        $"to column '{other.Name.Name}', which holds {other.DataKind} values. Both must hold the " +
                        "same kind of value, or both numbers.");
                }

                return [];
            }

            default:
                throw new ArgumentException($"'{condition.Kind}' is not a known kind of check.");
        }

        // Checks that there are as many values as the kind of check takes.
        static void CheckCount(SqlCheckCondition condition, int count, string what)
        {
            if (condition.Values.Count != count)
            {
                throw new ArgumentException(
                    $"A check that {Verb(condition.Kind)} needs {what}, not {condition.Values.Count}.");
            }
        }
    }

    /// <summary>
    /// The condition in words, such as <c>price is at least 0</c>, as messages and the history
    /// of a definition say it.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <param name="kind">
    /// The data kind of the column the check is about, which says whether its values are
    /// text and so are written in quotes. Null when that is not known.
    /// </param>
    public static string Describe(SqlCheckCondition condition, SqlDataKind? kind = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var column = condition.Column.Name;
        string Value(int i) => kind is SqlDataKind.String ? Quoted(condition.Values[i]) : condition.Values[i];

        return condition.Kind switch
        {
            SqlCheckKind.Compare => $"{column} {Words(condition.Comparison)} {Value(0)}",
            SqlCheckKind.Between => $"{column} is from {Value(0)} to {Value(1)}",
            SqlCheckKind.OneOf =>
                $"{column} is one of {string.Join(", ", condition.Values.Select((_, i) => Value(i)))}",
            SqlCheckKind.NotBlank => $"{column} is not blank",
            SqlCheckKind.MinLength =>
                $"{column} has at least {(condition.Length == 1 ? "1 character" : $"{condition.Length} characters")}",
            SqlCheckKind.Like => $"{column} matches {Quoted(condition.Values.FirstOrDefault() ?? "")}",
            SqlCheckKind.CompareColumns =>
                $"{column} {Words(condition.Comparison)} {condition.OtherColumn?.Name}",
            _ => condition.Kind.ToString(),
        };
    }

    /// <summary>Whether a comparison can be made between values of a data kind.</summary>
    public static bool CanCompare(SqlDataKind kind, SqlComparison comparison) =>
        kind is not (SqlDataKind.JSON or SqlDataKind.Binary)
        && (comparison is SqlComparison.Equal or SqlComparison.NotEqual || IsOrdered(kind));

    /// <summary>Whether values of a data kind have an order, so that one can be smaller than another.</summary>
    public static bool IsOrdered(SqlDataKind kind) =>
        kind is not (SqlDataKind.JSON or SqlDataKind.Binary or SqlDataKind.Boolean or SqlDataKind.Uuid);

    private static bool IsNumber(SqlDataKind kind) =>
        kind is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64 or SqlDataKind.Float32
            or SqlDataKind.Float64 or SqlDataKind.Decimal;

    private static string Words(SqlComparison? comparison) => comparison switch
    {
        SqlComparison.Equal => "is",
        SqlComparison.NotEqual => "is not",
        SqlComparison.LessThan => "is less than",
        SqlComparison.LessThanOrEqual => "is at most",
        SqlComparison.GreaterThan => "is more than",
        _ => "is at least",
    };

    /// <summary>What a kind of check asks, as the middle of a sentence that begins "A check that".</summary>
    private static string Verb(SqlCheckKind kind) => kind switch
    {
        SqlCheckKind.Compare => "compares a column to a value",
        SqlCheckKind.Between => "a column is between two values",
        SqlCheckKind.OneOf => "a column holds one of some values",
        SqlCheckKind.NotBlank => "a column is not blank",
        SqlCheckKind.MinLength => "a column has at least a number of characters",
        SqlCheckKind.Like => "a column matches a pattern",
        _ => "compares two columns",
    };

    private static SqlColumn Find(SqlObjectName table, IReadOnlyList<SqlColumn> columns, SqlColumnName name) =>
        columns.FirstOrDefault(column => column.Name == name)
        ?? throw new ArgumentException($"{Label(table)} has no column named '{name.Name}' for a check to be about.");

    private static void CheckComparison(SqlObjectName table, SqlColumn column, SqlComparison comparison)
    {
        if (!CanCompare(column.DataKind, comparison))
        {
            throw new ArgumentException(
                $"A check of {Label(table)} can only say that column '{column.Name.Name}' is or is not a value, " +
                $"because it holds {column.DataKind} values, which have no order.");
        }
    }

    private static void CheckOrdered(SqlObjectName table, SqlColumn column)
    {
        if (!IsOrdered(column.DataKind))
        {
            throw new ArgumentException(
                $"A check of {Label(table)} cannot say that column '{column.Name.Name}' is between two values, " +
                $"because it holds {column.DataKind} values, which have no order.");
        }
    }

    private static void CheckText(SqlObjectName table, SqlColumn column, string what)
    {
        if (column.DataKind is not SqlDataKind.String)
        {
            throw new ArgumentException(
                $"A check of {Label(table)} cannot say that column '{column.Name.Name}' {what}, because it holds " +
                $"{column.DataKind} values, not text.");
        }
    }

    /// <summary>Reads each value as one for the column, as it could be stored in it.</summary>
    private static List<object> Read(SqlColumn column, IReadOnlyList<string> values)
    {
        return values
            .Select(text =>
            {
                if (text is null)
                {
                    throw new ArgumentException($"A check of column '{column.Name.Name}' cannot compare it to no value.");
                }

                if (text.Contains('\0', StringComparison.Ordinal))
                {
                    throw new ArgumentException(
                        $"A value of a check of column '{column.Name.Name}' holds a null character, which cannot be kept.");
                }

                // Never null here, so whether the column allows null does not matter.
                var value = SqlRowRules.CheckValue(SqlValueText.Read(text, column), column)!;

                // Not every engine has a number that is not one, or one that is infinite.
                return value is double and (double.NaN or double.PositiveInfinity or double.NegativeInfinity)
                    or float and (float.NaN or float.PositiveInfinity or float.NegativeInfinity)
                    ? throw new ArgumentException(
                        $"A check of column '{column.Name.Name}' cannot compare it to {text.Trim()}, which is not a " +
                        "number every engine can hold.")
                    : value;
            })
            .ToList();
    }

    /// <summary>
    /// Compares two values read for one column. Text compares character for character, by
    /// the number of each character, as the engines compare it in a check.
    /// </summary>
    private static int Compare(object left, object right) => (left, right) switch
    {
        (string a, string b) => string.CompareOrdinal(a, b),
        (IComparable a, _) => a.CompareTo(right),
        _ => left.Equals(right) ? 0 : 1,
    };

    private static string Quoted(string text) => $"\"{text}\"";

    private static string Shown(string text) => Quoted(text);

    private static string Label(SqlObjectName table) => $"{table.Schema}.{table.Name}";
}
