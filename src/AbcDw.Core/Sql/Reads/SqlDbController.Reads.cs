using System.Globalization;

namespace AbcDw;

// Reading a page of rows worked out from a relation and what is joined to it, as a role.
public abstract partial class SqlDbController
{
    /// <summary>The kinds of data a read returns and takes as values. A read that names another is refused before anything is asked of the database.</summary>
    private static readonly HashSet<SqlDataKind> ReadKinds =
    [
        SqlDataKind.Boolean, SqlDataKind.Int16, SqlDataKind.Int32, SqlDataKind.Int64, SqlDataKind.Float32,
        SqlDataKind.Float64, SqlDataKind.Decimal, SqlDataKind.String, SqlDataKind.Uuid, SqlDataKind.Date,
        SqlDataKind.Time, SqlDataKind.DateTime, SqlDataKind.DateTimeOffset,
    ];

    /// <summary>The statement of a <see cref="ReadQuery"/>, as an engine runs it.</summary>
    /// <param name="Sql">The statement. It refers to a value as <c>@name</c>.</param>
    /// <param name="Values">The values, in the order they are numbered.</param>
    /// <param name="KeyChecks">
    /// How many key checks there are. The statement returns that many counts first, each of
    /// the keys that do not hold, then the number of the row, which is nothing when no row
    /// came with the counts, then the outputs.
    /// </param>
    /// <param name="Outputs">The kind of each output, in order.</param>
    /// <param name="RunAs">The role the statement is run as.</param>
    protected sealed record SqlReadStatement(
        string Sql, IReadOnlyList<SqlParameterValue> Values, int KeyChecks, IReadOnlyList<SqlDataKind> Outputs, SqlRunAs RunAs);

    /// <summary>
    /// Runs the statement of a read through the routine of its role and returns every row
    /// the database gave: the counts of the key checks, the number of the row or null, and
    /// the outputs, each null or the .NET type listed on <see cref="SqlRowSet"/>.
    /// </summary>
    protected abstract Task<List<object?[]>> RunReadAsync(SqlReadStatement statement, CancellationToken cancellationToken);

    /// <summary>One term of an order in which rows with nothing come last, whichever way it goes.</summary>
    /// <param name="expression">What the rows are ordered by.</param>
    /// <param name="descending">Whether the largest comes first.</param>
    protected abstract string OrderNullsLastSql(string expression, bool descending);

    /// <summary>A count that holds more than an integer does: of rows for <c>*</c>, or of the rows that have something in an expression.</summary>
    protected abstract string CountSql(string what);

    /// <summary>The numbering of rows where no order was asked for, as what follows <c>ROW_NUMBER() OVER</c>.</summary>
    protected abstract string NoOrderSql { get; }

    /// <summary>A column of text of a fixed width without the spaces the database fills it with.</summary>
    /// <param name="column">The column, quoted, with its alias.</param>
    protected abstract string UnpaddedSql(string column);

    /// <summary>A value that is true or false, as a condition.</summary>
    protected virtual string TruthSql(string value) => value;

    /// <summary>What the statement returns in one place, said to be of the type its kind is read as, for an engine that asks for that.</summary>
    protected virtual string ReadAsKindSql(string expression, SqlDataKind kind) => expression;

    private async Task<SqlReadResult> ReadPageAsync(ReadQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query.Read);
        ArgumentNullException.ThrowIfNull(query.RunAs);
        if (!Dialect.RunsAsRoles)
        {
            // Nothing is read with more rights than the role's because the role cannot be run as.
            throw new NotSupportedException($"The {EngineName} engine does not run SQL as a role, so it does not answer this read.");
        }

        var statement = ReadStatement(query);
        if (!await GetSnapshotReadsAsync(cancellationToken))
        {
            throw new SnapshotReadsRequiredException();
        }

        var answer = await RunReadAsync(statement, cancellationToken);
        var checks = statement.KeyChecks;
        var broken = answer.Count > 0
            ? Enumerable.Range(0, checks).Where(check => Convert.ToInt64(answer[0][check], CultureInfo.InvariantCulture) != 0).ToArray()
            : [];
        if (broken.Length > 0)
        {
            return new SqlReadResult { Rows = [], BrokenKeyCheck = broken[0] };
        }

        // The counts come with every row, and alone where there is no row: then the number of the row is nothing.
        var rows = answer
            .Where(row => row[checks] is not null)
            .Select(row => (IReadOnlyList<object?>)row[(checks + 1)..])
            .ToList();
        var hasMore = rows.Count > query.Limit;
        return new SqlReadResult { Rows = hasMore ? rows.GetRange(0, query.Limit) : rows, HasMore = hasMore };
    }

    /// <summary>Writes the one statement of a read, with every value as a parameter.</summary>
    private SqlReadStatement ReadStatement(ReadQuery query)
    {
        var read = query.Read;
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in read.Joins.Select(join => join.To).Prepend(read.From))
        {
            if (!aliases.Add(source.Alias))
            {
                throw new ArgumentException($"The read names two relations '{source.Alias}'. Each has a name of its own.");
            }
        }

        if (read.Outputs.Count == 0)
        {
            throw new ArgumentException("The read returns nothing. It returns one output at least.");
        }

        // A value is numbered in the order it is given, whatever it is called.
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var values = new List<SqlParameterValue>();
        foreach (var value in query.Values)
        {
            CheckReadKind(value.Kind, $"value '{value.Name}'");
            if (!names.TryAdd(value.Name, $"p{values.Count}"))
            {
                throw new ArgumentException($"The read is given two values named '{value.Name}'.");
            }

            values.Add(new SqlParameterValue(names[value.Name], value.Kind, value.Value ?? DBNull.Value));
        }

        string Named(SqlReadSource source) => $"{Quote(source.Relation)} AS {Quote(source.Alias)}";

        string Column(SqlReadColumn column)
        {
            CheckReadKind(column.DataKind, $"column '{column.Column.Name}'");
            var name = $"{Quote(column.Alias)}.{Quote(column.Column)}";
            return column.IsFixedWidth && column.DataKind == SqlDataKind.String ? UnpaddedSql(name) : name;
        }

        string Value(SqlReadExpression expression)
        {
            switch (expression)
            {
                case SqlReadColumn column:
                    return aliases.Contains(column.Alias)
                        ? Column(column)
                        : throw new ArgumentException(
                            $"The read names column '{column.Column.Name}' of '{column.Alias}', which it does not read.");

                case SqlReadParameter parameter:
                    return names.TryGetValue(parameter.Name, out var numbered)
                        ? $"@{numbered}"
                        : throw new ArgumentException($"The read names value '{parameter.Name}', which it is not given.");

                default:
                    throw new NotSupportedException("A read does not return a condition as a value.");
            }
        }

        // Text is compared, grouped, and ordered character for character.
        string Compared(SqlReadExpression expression) =>
            expression.Kind == SqlDataKind.String ? CheckTextSql(Value(expression)) : Value(expression);

        string Condition(SqlReadExpression expression)
        {
            switch (expression)
            {
                case SqlReadComparison comparison:
                    var sign = comparison.Operator switch
                    {
                        SqlReadComparisonOperator.Equal => "=",
                        SqlReadComparisonOperator.NotEqual => "<>",
                        SqlReadComparisonOperator.LessThan => "<",
                        SqlReadComparisonOperator.LessThanOrEqual => "<=",
                        SqlReadComparisonOperator.GreaterThan => ">",
                        SqlReadComparisonOperator.GreaterThanOrEqual => ">=",
                        SqlReadComparisonOperator.Same => "IS NOT DISTINCT FROM",
                        _ => throw new NotSupportedException($"A read does not compare by {comparison.Operator}."),
                    };
                    var exact = $"{Compared(comparison.Left)} {sign} {Compared(comparison.Right)}";

                    // What is exactly equal is also equal as the column itself compares, which
                    // is the comparison an index on the column answers. Asking for both finds
                    // the same rows and lets such an index find them, where the exact
                    // comparison alone reads every row.
                    return comparison is
                    {
                        Operator: SqlReadComparisonOperator.Equal,
                        Left: SqlReadColumn { DataKind: SqlDataKind.String, IsFixedWidth: false },
                        Right: SqlReadParameter { DataKind: SqlDataKind.String },
                    }
                    or
                    {
                        Operator: SqlReadComparisonOperator.Equal,
                        Left: SqlReadParameter { DataKind: SqlDataKind.String },
                        Right: SqlReadColumn { DataKind: SqlDataKind.String, IsFixedWidth: false },
                    }
                        ? $"{Value(comparison.Left)} = {Value(comparison.Right)} AND {exact}"
                        : exact;

                case SqlReadLogic { Operator: SqlReadLogicOperator.Not, Operands: [var one] }:
                    return $"NOT ({Condition(one)})";

                case SqlReadLogic { Operator: SqlReadLogicOperator.And or SqlReadLogicOperator.Or, Operands.Count: > 0 } logic:
                    var word = logic.Operator == SqlReadLogicOperator.And ? " AND " : " OR ";
                    return string.Join(word, logic.Operands.Select(operand => $"({Condition(operand)})"));

                case SqlReadLogic logic:
                    throw new ArgumentException($"{logic.Operator} is given {logic.Operands.Count} conditions, which it cannot combine.");

                default:
                    return expression.Kind == SqlDataKind.Boolean
                        ? TruthSql(Value(expression))
                        : throw new ArgumentException($"A value of kind {expression.Kind} is not a condition.");
            }
        }

        // Each check counts the combinations of its columns that have more than one row, or
        // a row with nothing in one of the columns.
        var checks = query.KeyChecks.Select((check, at) =>
        {
            if (check.Columns.Count == 0 || check.Columns.Any(column => column.Alias != check.Relation.Alias))
            {
                throw new ArgumentException("A key check names the columns of its own relation, one at least.");
            }

            // A check reads its relation by itself, under a name of its own.
            var grouped = string.Join(
                ", ", check.Columns.Select(column => column.DataKind == SqlDataKind.String ? CheckTextSql(Column(column)) : Column(column)));
            var filled = string.Join(" OR ", check.Columns.Select(column => $"{CountSql(Column(column))} < {CountSql("*")}"));
            return
                $"(SELECT {CountSql("*")} FROM (SELECT 1 AS one FROM {Named(check.Relation)} " +
                $"GROUP BY {grouped} HAVING {CountSql("*")} > 1 OR {filled}) AS broken) AS k{at.ToString(CultureInfo.InvariantCulture)}";
        }).ToList();

        var outputs = read.Outputs.Select(Value).ToList();
        var kinds = read.Outputs.Select(output => output.Kind).ToList();
        var order = read.OrderBy.Select(term => term.Output >= 0 && term.Output < outputs.Count
            ? OrderNullsLastSql(Compared(read.Outputs[term.Output]), term.Descending)
            : throw new ArgumentException($"The read is ordered by output {term.Output}, which it does not have.")).ToList();
        var joins = string.Concat(read.Joins.Select(join => $"\n        LEFT JOIN {Named(join.To)} ON {Condition(join.On)}"));
        var where = read.Where is null ? "" : $"\n    WHERE {Condition(read.Where)}";

        // The page is cut by the number of the row, and one row more than the limit is asked
        // for, which tells whether rows follow.
        var offset = $"p{values.Count}";
        values.Add(new SqlParameterValue(offset, SqlDataKind.Int64, query.Offset));
        var limit = $"p{values.Count}";
        values.Add(new SqlParameterValue(limit, SqlDataKind.Int64, (long)query.Limit));

        var counts = Enumerable.Range(0, checks.Count).Select(at => $"k{at.ToString(CultureInfo.InvariantCulture)}").ToList();
        var returned = counts.Select(count => ReadAsKindSql($"k.{count}", SqlDataKind.Int64))
            .Append(ReadAsKindSql("r.n", SqlDataKind.Int64))
            .Concat(kinds.Select((kind, at) => ReadAsKindSql($"r.c{at.ToString(CultureInfo.InvariantCulture)}", kind)));
        var holds = string.Concat(counts.Select(count => $"k.{count} = 0 AND "));

        // The one row of k holds the count of each check. The rows are joined to it only where
        // every count is nothing, so a key that does not hold gives back that row alone.
        var sql =
            $"""
            SELECT {string.Join(", ", returned)}
            FROM (
                SELECT {(checks.Count > 0 ? string.Join(",\n           ", checks) : "1 AS one")}
            ) AS k
            LEFT JOIN (
                SELECT ROW_NUMBER() OVER {(order.Count > 0 ? $"(ORDER BY {string.Join(", ", order)})" : NoOrderSql)} AS n,
                       {string.Join(",\n           ", outputs.Select((output, at) => $"{output} AS c{at.ToString(CultureInfo.InvariantCulture)}"))}
                FROM {Named(read.From)}{joins}{where}
            ) AS r ON {holds}r.n > @{offset} AND r.n <= @{offset} + @{limit} + 1
            ORDER BY r.n
            """;
        return new SqlReadStatement(sql, values, checks.Count, kinds, query.RunAs);
    }

    private void CheckReadKind(SqlDataKind kind, string what)
    {
        if (!ReadKinds.Contains(kind))
        {
            throw new NotSupportedException($"A read does not take {what}, which is of kind {kind}.");
        }
    }
}
