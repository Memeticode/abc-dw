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
    /// <param name="KeyChecks">How many key checks there are.</param>
    /// <param name="RowsRequired">How many sets of rows have to hold a row.</param>
    /// <param name="Outputs">The kind of each output, in order.</param>
    /// <param name="RunAs">The role the statement is run as.</param>
    /// <remarks>
    /// The statement returns, in order: for each key check the count of the keys that do not
    /// hold, for each set of required rows nothing or one where it holds no row, the number
    /// of the row, which is nothing when no row came with those, and the outputs.
    /// </remarks>
    protected sealed record SqlReadStatement(
        string Sql,
        IReadOnlyList<SqlParameterValue> Values,
        int KeyChecks,
        int RowsRequired,
        IReadOnlyList<SqlDataKind> Outputs,
        SqlRunAs RunAs,
        bool CountsRows = false)
    {
        /// <summary>
        /// How many 64-bit integers a row of the answer begins with: the checks, the number
        /// of the row, and how many rows there are in all where that is counted.
        /// </summary>
        public int Leading => KeyChecks + RowsRequired + 1 + (CountsRows ? 1 : 0);

        /// <summary>Where in a row of the answer the number of the row is.</summary>
        public int Numbered => KeyChecks + RowsRequired;
    }

    /// <summary>
    /// Runs the statement of a read through the routine of its role and returns every row
    /// the database gave: <see cref="SqlReadStatement.Leading"/> integers, the last of them
    /// null where no row came with the checks, and the outputs, each null or the .NET type
    /// listed on <see cref="SqlRowSet"/>.
    /// </summary>
    protected abstract Task<List<object?[]>> RunReadAsync(SqlReadStatement statement, CancellationToken cancellationToken);

    /// <summary>
    /// One term of an order in which rows with nothing come last, whichever way it goes,
    /// written with no more than the case needs.
    /// </summary>
    /// <param name="value">What the rows are ordered by, as it is read.</param>
    /// <param name="compared">The same as it is compared: for text, character for character.</param>
    /// <param name="descending">Whether the largest comes first.</param>
    /// <param name="canBeNothing">Whether a row can have nothing there.</param>
    protected abstract string OrderNullsLastSql(string value, string compared, bool descending, bool canBeNothing);

    /// <summary>A count that holds more than an integer does: of rows for <c>*</c>, or of the rows that have something in an expression.</summary>
    protected abstract string CountSql(string what);

    /// <summary>The numbering of rows where no order was asked for, as what follows <c>ROW_NUMBER() OVER</c>.</summary>
    protected abstract string NoOrderSql { get; }

    /// <summary>A column of text of a fixed width without the spaces the database fills it with.</summary>
    /// <param name="column">The column, quoted, with its alias.</param>
    protected abstract string UnpaddedSql(string column);

    /// <summary>
    /// The sum of a number over the rows of a group, exact where the number is: a sum of
    /// integers is worked out as a decimal, so that it cannot run out of 64 bits.
    /// </summary>
    /// <param name="value">What is added up.</param>
    /// <param name="kind">The kind of number it is.</param>
    protected abstract string SumSql(string value, SqlDataKind kind);

    /// <summary>
    /// One number divided by another, nothing where the second is nothing or zero. Where
    /// both are exact, the result is a decimal rounded to ten decimal places, a half going
    /// away from zero, with the same digits on every engine: each side is taken to ten
    /// decimal places first, the first with up to sixteen digits before them. Otherwise it
    /// is a floating-point number, each side taken as one of 64 bits first.
    /// </summary>
    /// <remarks>An exact division is written as one thing, and any other as two things with a sign between them.</remarks>
    protected abstract string DivisionSql(string numerator, string denominator, bool isExact);

    /// <summary>Whether an exception is the database saying a number it worked out does not fit its type.</summary>
    protected abstract bool IsNumberOutOfRange(Exception exception);

    /// <summary>A part of a date as a 32-bit integer: its year, or its month from 1 to 12.</summary>
    /// <param name="part">Which part.</param>
    /// <param name="date">The date, with or without a time of day, as it is written.</param>
    protected abstract string DatePartSql(SqlReadDatePartOf part, string date);

    private static bool IsNumber(SqlDataKind kind) => SqlReadExpression.IsNumber(kind);

    /// <summary>A whole number taken as one of 64 bits, so that what is worked out from it is worked out in 64 bits.</summary>
    /// <param name="value">The number, as it is written.</param>
    /// <param name="isOneThing">Whether it is written as one thing, as a name or a call is, and not as several set beside each other.</param>
    protected abstract string WholeNumberSql(string value, bool isOneThing);

    /// <summary>A number taken as a floating-point number of 64 bits.</summary>
    /// <param name="value">The number, as it is written.</param>
    /// <param name="isOneThing">Whether it is written as one thing, as a name or a call is, and not as several set beside each other.</param>
    protected abstract string FloatSql(string value, bool isOneThing);

    /// <summary>How what a number is written as holds together: as one thing, as a name or a call is, as things multiplied or divided, or as things added or subtracted.</summary>
    private const int OneThing = 0, Product = 1, Sum = 2;

    /// <summary>A number of a calculation as it is written.</summary>
    /// <param name="Sql">How it is written.</param>
    /// <param name="Binds">How what is written holds together: <see cref="OneThing"/>, <see cref="Product"/>, or <see cref="Sum"/>.</param>
    /// <param name="Places">For an exact number: how many decimal places it has at most as it is written, or null when that is not known.</param>
    private readonly record struct WrittenNumber(string Sql, int Binds, int? Places);

    /// <summary>An exact number as a calculation is given it, with what the writer knows of it.</summary>
    /// <param name="Sql">How it is written.</param>
    /// <param name="Places">How many decimal places it has at most, or null when that is not known.</param>
    /// <param name="IsWorkedOut">Whether it is what an exact calculation gave, or what such numbers come to over rows: a decimal the statement itself made one of ten places.</param>
    protected readonly record struct SqlExactNumber(string Sql, int? Places, bool IsWorkedOut);

    /// <summary>
    /// An exact number as it is multiplied where a decimal is among the numbers: taken to ten
    /// decimal places, a half going away from zero. Null where it is multiplied as it stands.
    /// </summary>
    /// <param name="number">The number.</param>
    /// <param name="isFirst">Whether it is the first of the two that are multiplied.</param>
    protected abstract string? ExactFactorSql(SqlExactNumber number, bool isFirst);

    /// <summary>
    /// An exact number as it is added or subtracted where a decimal is among the numbers:
    /// taken to ten decimal places, a half going away from zero, so that the sum is exact
    /// and has ten places at most. Null where it is added as it stands.
    /// </summary>
    protected abstract string? ExactTermSql(SqlExactNumber number);

    /// <summary>
    /// The product of two exact numbers rounded to ten decimal places, a half going away
    /// from zero. Null where the product stands as it is written: it has no more places, or
    /// the engine rounds it there by itself.
    /// </summary>
    /// <param name="product">The two numbers, as <see cref="ExactFactorSql"/> gave them, multiplied.</param>
    /// <param name="places">How many decimal places the two numbers have together at most, or null when that is not known.</param>
    protected abstract string? ExactProductSql(string product, int? places);

    /// <summary>A value that is true or false, as a condition.</summary>
    protected virtual string TruthSql(string value) => value;

    /// <summary>A condition as a value: true, false, or nothing where it cannot be told whether it holds.</summary>
    protected virtual string TruthValueSql(string condition) => $"({condition})";

    /// <summary>What the statement returns in one place, said to be of the type its kind is read as, for an engine that asks for that.</summary>
    /// <param name="expression">What is returned there.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="hasTenPlaces">
    /// Whether it is a decimal an exact calculation gave, which is written with ten decimal
    /// places on every engine. An engine whose calculations come out with fewer says so here.
    /// </param>
    protected virtual string ReadAsKindSql(string expression, SqlDataKind kind, bool hasTenPlaces = false) => expression;

    /// <summary>
    /// Whether a number is what an exact calculation gave, or what such numbers come to over
    /// rows: their sum, their average, the smallest, or the largest of them. It is a decimal
    /// the statement itself made one of ten places, on every engine.
    /// </summary>
    private static bool IsWorkedOut(SqlReadExpression? number) => number switch
    {
        SqlReadArithmetic { Kind: SqlDataKind.Decimal } => true,
        SqlReadAggregate { Function: SqlReadAggregateFunction.Average, Kind: SqlDataKind.Decimal } => true,
        SqlReadAggregate { Function: SqlReadAggregateFunction.Sum or SqlReadAggregateFunction.Minimum or SqlReadAggregateFunction.Maximum } of =>
            IsWorkedOut(of.Of),
        SqlReadGroupedValue given => IsWorkedOut(given.Aggregate),
        SqlReadOnce once => IsWorkedOut(once.Aggregate),
        _ => false,
    };

    /// <summary>
    /// Whether what a read returns in one place is a decimal that exact numbers added,
    /// subtracted, or multiplied gave, or what such numbers come to over rows: it is written
    /// with ten decimal places. A division has ten as it is worked out.
    /// </summary>
    private static bool HasTenPlaces(SqlReadExpression? output) => output switch
    {
        SqlReadArithmetic { Kind: SqlDataKind.Decimal, Operator: not SqlReadArithmeticOperator.Divide } => true,
        SqlReadAggregate { Function: SqlReadAggregateFunction.Sum or SqlReadAggregateFunction.Minimum or SqlReadAggregateFunction.Maximum } of =>
            HasTenPlaces(of.Of),
        SqlReadGroupedValue given => HasTenPlaces(given.Aggregate),
        SqlReadOnce once => HasTenPlaces(once.Aggregate),
        _ => false,
    };

    /// <summary>
    /// What ends the statement of a read that also counts all its rows, on an engine that has
    /// to be told so. The page holds a few rows and the count takes every one, so an engine
    /// that plans a statement by how few rows are wanted plans such a read wrongly unless it
    /// is told that all of them are. Nothing on an engine that needs no telling.
    /// </summary>
    protected virtual string CountedReadEndSql => "";

    /// <summary>
    /// What ends the one row of checks of a read, on an engine that has to be kept from
    /// working that row out more than once. The row is named in two places: where the checks
    /// are returned, and where the rows are joined to them. An engine that puts the row into
    /// each place that names it works every check out twice, and each check reads a relation.
    /// Nothing on an engine that works the row out once as it stands.
    /// </summary>
    protected virtual string ChecksOnceSql => "";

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

        List<object?[]> answer;
        try
        {
            answer = await RunReadAsync(statement, cancellationToken);
        }
        catch (Exception tooLarge) when (tooLarge is OverflowException || IsNumberOutOfRange(tooLarge))
        {
            // The database could not hold the number, or it has more digits than a decimal here holds.
            throw new SqlNumberOutOfRangeException(tooLarge);
        }

        // The checks come with every row, and alone where there is no row: then the number of the row is nothing.
        long Check(int at) => answer.Count > 0 ? Convert.ToInt64(answer[0][at], CultureInfo.InvariantCulture) : 0;
        for (var at = 0; at < statement.KeyChecks; at++)
        {
            if (Check(at) != 0)
            {
                return new SqlReadResult { Rows = [], BrokenKeyCheck = at };
            }
        }

        for (var at = 0; at < statement.RowsRequired; at++)
        {
            if (Check(statement.KeyChecks + at) != 0)
            {
                return new SqlReadResult { Rows = [], MissingRows = at };
            }
        }

        var numbered = statement.Numbered;
        var found = answer.Where(row => row[numbered] is not null).ToList();
        var rows = found.Select(row => (IReadOnlyList<object?>)row[statement.Leading..]).ToList();
        var hasMore = rows.Count > query.Limit;

        // Every row says how many there are in all. With no row, there are none when the page
        // is the first, and past the last row nothing says how many came before.
        long? total = !statement.CountsRows ? null
            : found.Count > 0 ? Convert.ToInt64(found[0][numbered + 1], CultureInfo.InvariantCulture)
            : query.Offset == 0 ? 0
            : null;
        return new SqlReadResult { Rows = hasMore ? rows.GetRange(0, query.Limit) : rows, HasMore = hasMore, TotalRows = total };
    }

    /// <summary>Writes the one statement of a read, with every value as a parameter, and nothing in it that the read at hand does not need.</summary>
    private SqlReadStatement ReadStatement(ReadQuery query)
    {
        var read = query.Read;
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

        // The names the relations of a read are read under. Rows that are read beside the
        // read, for a check or for a value worked out once, have names of their own: those
        // are the ones that hold while they are written.
        static Dictionary<string, SqlReadSource> AliasesOf(SqlReadSource from, IEnumerable<SqlReadJoin> joined)
        {
            var named = new Dictionary<string, SqlReadSource>(StringComparer.Ordinal);
            foreach (var source in joined.Select(join => join.To).Prepend(from))
            {
                if (!ReadAlias().IsMatch(source.Alias))
                {
                    throw new ArgumentException($"'{source.Alias}' is no name to read a relation under: it is small letters and digits, a letter first.");
                }

                if (!named.TryAdd(source.Alias, source))
                {
                    throw new ArgumentException($"The read names two relations '{source.Alias}'. Each has a name of its own.");
                }
            }

            return named;
        }

        var aliases = AliasesOf(read.From, read.Joins);

        // The values that hold what a text is searched for, by what is looked for.
        var patterns = new Dictionary<string, string>(StringComparer.Ordinal);

        // Whether a row can have nothing for what an expression gives, as far as the read tells.
        static bool MayBeNothing(SqlReadExpression expression) => expression switch
        {
            SqlReadColumn column => column.IsNullable,
            SqlReadDatePart part => MayBeNothing(part.Of),
            SqlReadRank rank => MayBeNothing(rank.Tile.Of),

            // A count is zero for a row that is joined to no group, where what it is counted for is the row itself.
            SqlReadGroupedValue { Aggregate.Function: SqlReadAggregateFunction.Count, Owner: null } => false,

            // Whether there is nothing can always be told.
            SqlReadIsNothing => false,
            _ => true,
        };

        // The names of what a set of rows gives beside the columns of its relation: its ranks, what it hands on, or
        // what its groups come to. None is the name of a column that is read from the same rows.
        static IReadOnlyList<string> Names(string letter, int count, IEnumerable<SqlColumnName> columns)
        {
            var taken = columns.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var prefix = letter; ; prefix += letter)
            {
                var names = Enumerable.Range(0, count).Select(at => $"{prefix}{at.ToString(CultureInfo.InvariantCulture)}").ToList();
                if (!names.Any(taken.Contains))
                {
                    return names;
                }
            }
        }

        static IReadOnlyList<string> RankNames(SqlReadRanked ranked) => Names("w", ranked.Ranks.Count, ranked.Columns);
        static IReadOnlyList<string> HandedNames(SqlReadRanked ranked) => Names("h", ranked.Handed.Count, ranked.Columns);
        static IReadOnlyList<string> GroupedNames(SqlReadGrouped grouped) =>
            Names("m", grouped.Aggregates.Count, grouped.By.Select(column => column.Column));

        static int IndexOf<TItem>(IReadOnlyList<TItem> among, TItem item)
        {
            for (var at = 0; at < among.Count; at++)
            {
                if (Equals(among[at], item))
                {
                    return at;
                }
            }

            return -1;
        }

        // A relation under the name it is read by. One whose rows are ranked is read from those
        // rows: the columns of it that are named, each rank beside them, and what they hand on.
        // One whose rows are grouped is read from the groups: what they are grouped by, and what
        // each group comes to.
        string Named(SqlReadSource source)
        {
            if (source.Ranked is null && source.Grouped is null)
            {
                return $"{Quote(source.Relation)} AS {source.Alias}";
            }

            if (source.Ranked is not null && source.Grouped is not null)
            {
                throw new ArgumentException($"The rows of '{source.Alias}' are said to be ranked and to be grouped. They are one or the other.");
            }

            var of = source.Ranked?.Rows ?? source.Grouped!.Rows;
            if (of.From.Relation != source.Relation || of.From.Alias != source.Alias)
            {
                throw new ArgumentException(
                    $"The rows of '{source.Alias}' that are {(source.Ranked is null ? "grouped" : "ranked")} are of another relation, or read under another name.");
            }

            if (source.Ranked is { } ranked)
            {
                if (ranked.Ranks.Count == 0)
                {
                    throw new ArgumentException($"The rows of '{source.Alias}' are said to be ranked, and are given no rank.");
                }

                var names = RankNames(ranked);
                var handed = HandedNames(ranked);
                var rows = Rows(ranked.Rows, () => string.Join(
                    ",\n       ",
                    ranked.Columns.Select(column => $"{source.Alias}.{Quote(column)}")
                        .Concat(ranked.Ranks.Select((tile, at) => $"{TileSql(tile, ranked.Ties)} AS {names[at]}"))
                        .Concat(ranked.Handed.Select((value, at) => $"{Value(value)} AS {handed[at]}"))));
                return $"(\n{Indented(rows)}\n) AS {source.Alias}";
            }

            var grouped = source.Grouped!;
            if (grouped.By.Count == 0 || grouped.By.Any(column => column.Alias != source.Alias))
            {
                throw new ArgumentException($"The rows of '{source.Alias}' are grouped by columns of their own relation, one at least.");
            }

            if (grouped.Aggregates.Count == 0)
            {
                throw new ArgumentException($"The rows of '{source.Alias}' are said to be grouped, and nothing is worked out from the groups.");
            }

            // What the rows are grouped by is read from a group under its own name. Text the database does not itself
            // compare exactly is grouped by what it is compared as: every row of a group then has the same text.
            string By(SqlReadColumn column)
            {
                var value = Column(column);
                return IsText(column) && !IsExact(column) ? $"MIN({value}) AS {Quote(column.Column)}"
                    : value == $"{column.Alias}.{Quote(column.Column)}" ? value
                    : $"{value} AS {Quote(column.Column)}";
            }

            var given = GroupedNames(grouped);
            var groups = Rows(
                grouped.Rows,
                () => string.Join(
                    ",\n       ",
                    grouped.By.Select(By).Concat(grouped.Aggregates.Select((aggregate, at) => $"{AggregateSql(aggregate)} AS {given[at]}"))),
                () => string.Join(", ", grouped.By.Select(column => Grouping(column))));
            return $"(\n{Indented(groups)}\n) AS {source.Alias}";
        }

        // What is joined to the rows read so far. A join keeps every row. What is joined as rows of its own is set in under the join.
        string JoinSql(SqlReadJoin join) =>
            $"\n    LEFT JOIN {Named(join.To).Replace("\n", "\n    ", StringComparison.Ordinal)} ON {Condition(join.On)}";

        // Which of so many groups a row falls in. Rows with the same value keep one order, that
        // of what tells them apart. A row with nothing to be ranked by has no rank, and is kept
        // apart from the others so that it takes no place among them.
        string TileSql(SqlReadTile tile, IReadOnlyList<SqlReadColumn> ties)
        {
            if (!IsNumber(tile.Of.Kind) && tile.Of.Kind is not (SqlDataKind.Date or SqlDataKind.DateTime))
            {
                throw new NotSupportedException($"A read does not rank rows by a value of kind {tile.Of.Kind}: by a number or a date.");
            }

            if (tile.Groups < 2)
            {
                throw new ArgumentException($"A rank puts rows in two groups at least, and is asked for {tile.Groups}.");
            }

            var value = Value(tile.Of);
            var order = string.Join(", ", ties.Where(tie => !tie.Equals(tile.Of)).Select(tie => Grouping(tie)).Prepend(value));
            var groups = tile.Groups.ToString(CultureInfo.InvariantCulture);
            return MayBeNothing(tile.Of)
                ? $"CASE WHEN {value} IS NOT NULL THEN NTILE({groups}) OVER (PARTITION BY CASE WHEN {value} IS NULL THEN 1 ELSE 0 END ORDER BY {order}) END"
                : $"NTILE({groups}) OVER (ORDER BY {order})";
        }

        string Column(SqlReadColumn column)
        {
            CheckReadKind(column.DataKind, $"column '{column.Column.Name}'");
            var name = $"{column.Alias}.{Quote(column.Column)}";
            return column.IsFixedWidth && column.DataKind == SqlDataKind.String ? UnpaddedSql(name) : name;
        }

        // Where an output of a grouped read is written, what it is made of is read from the groups: this gives the
        // name a group has for something, or nothing for what is written from other things. It is set only then.
        Func<SqlReadExpression, string?>? inAGroup = null;

        string Value(SqlReadExpression expression)
        {
            if (inAGroup?.Invoke(expression) is { } ofTheGroup)
            {
                return ofTheGroup;
            }

            switch (expression)
            {
                case SqlReadColumn column:
                    return aliases.ContainsKey(column.Alias)
                        ? Column(column)
                        : throw new ArgumentException(
                            $"The read names column '{column.Column.Name}' of '{column.Alias}', which it does not read.");

                case SqlReadDatePart part:
                    return part.Of.Kind is SqlDataKind.Date or SqlDataKind.DateTime
                        ? DatePartSql(part.Part, Value(part.Of))
                        : throw new ArgumentException($"A value of kind {part.Of.Kind} has no year and no month: a date has.");

                case SqlReadRank rank:
                    // A rank is read from the rows that are ranked, under the name it has there.
                    if (aliases.TryGetValue(rank.Alias, out var of) && of.Ranked is { } among)
                    {
                        for (var at = 0; at < among.Ranks.Count; at++)
                        {
                            if (among.Ranks[at] == rank.Tile)
                            {
                                return $"{rank.Alias}.{RankNames(among)[at]}";
                            }
                        }
                    }

                    throw new ArgumentException($"The read names a rank of '{rank.Alias}', whose rows are not given that rank.");

                case SqlReadGroupedValue given:
                    // What a group gives is read from the groups, under the name it has there. A row that found no
                    // group has nothing there, which for a count is none: zero.
                    if (aliases.TryGetValue(given.Alias, out var groups) && groups.Grouped is { } grouped
                        && IndexOf(grouped.Aggregates, given.Aggregate) is >= 0 and var found)
                    {
                        var name = $"{given.Alias}.{GroupedNames(grouped)[found]}";
                        if (given.Aggregate.Function != SqlReadAggregateFunction.Count)
                        {
                            return name;
                        }

                        // Where the groups are of something the row is joined to, a row that found nothing of it has
                        // no count either: none is what there are of something that is there.
                        return given.Owner is { } owner ? $"CASE WHEN {Value(owner)} IS NOT NULL THEN COALESCE({name}, 0) END" : $"COALESCE({name}, 0)";
                    }

                    // Or from rows that are ranked, which read it where they were ranked and hand it on.
                    foreach (var (alias, source) in aliases)
                    {
                        if (source.Ranked is { } handing && IndexOf(handing.Handed, given) is >= 0 and var handed)
                        {
                            return $"{alias}.{HandedNames(handing)[handed]}";
                        }
                    }

                    throw new ArgumentException($"The read names what the groups of '{given.Alias}' come to, and no rows it reads are grouped to give that.");

                case SqlReadParameter parameter:
                    return names.TryGetValue(parameter.Name, out var numbered)
                        ? $"@{numbered}"
                        : throw new ArgumentException($"The read names value '{parameter.Name}', which it is not given.");

                case SqlReadArithmetic calculation:
                    return Calculation(calculation, Number).Sql;

                // A condition is a value where a value is asked for: true, false, or nothing where it cannot be told.
                case SqlReadComparison or SqlReadLogic or SqlReadTextSearch or SqlReadIsNothing or SqlReadAmong:
                    return TruthValueSql(Condition(expression));

                default:
                    throw new NotSupportedException(
                        "A read takes a column, a value, a calculation, a condition, a part of a date, a rank, or what a group " +
                        "gives there: an aggregate is an output of a grouped read.");
            }
        }

        // What a number of a calculation is written as, or null for one that is itself a calculation, which is worked
        // out from its own numbers. Among the groups of a grouped read, a calculation the read is grouped by is read
        // from the groups like anything else they give, and is not worked out again.
        string? Number(SqlReadExpression number) => inAGroup?.Invoke(number) ?? (number is SqlReadArithmetic ? null : Value(number));

        // A calculation as it is written. A number of it that holds together less tightly than what it stands in, or
        // as tightly without standing first, is put in brackets, so that everything is worked out in the order it
        // was asked. What a number is written as that is no calculation to be worked out here is for the reader given.
        WrittenNumber Calculation(SqlReadArithmetic calculation, Func<SqlReadExpression, string?> read)
        {
            WrittenNumber Written(SqlReadExpression number) =>
                !IsNumber(number.Kind) ? throw new ArgumentException($"A calculation is of two numbers, and is given a value of kind {number.Kind}.")
                : read(number) is { } sql ? new(sql, OneThing, number.Places)
                : number is SqlReadArithmetic inner ? Calculation(inner, read)
                : throw new ArgumentException($"A calculation is given a value of kind {number.Kind} that is not read where it stands.");

            // Each of the two numbers is written once, however often what is written is looked at.
            var (first, second) = (calculation.Left, calculation.Right);
            var (left, right) = (Written(first), Written(second));
            static string In(WrittenNumber number, int within, bool isFirst) =>
                number.Binds > within || (number.Binds == within && !isFirst) ? $"({number.Sql})" : number.Sql;

            if (calculation.Operator is SqlReadArithmeticOperator.Divide)
            {
                var isExact = calculation.Kind is SqlDataKind.Decimal;
                return new(DivisionSql(left.Sql, right.Sql, isExact), isExact ? OneThing : Product, isExact ? 10 : null);
            }

            var level = calculation.Operator is SqlReadArithmeticOperator.Multiply ? Product : Sum;
            var sign = calculation.Operator switch
            {
                SqlReadArithmeticOperator.Add => "+",
                SqlReadArithmeticOperator.Subtract => "-",
                SqlReadArithmeticOperator.Multiply => "*",
                _ => throw new NotSupportedException($"A read does not calculate by {calculation.Operator}."),
            };
            switch (calculation.Kind)
            {
                // Every number is taken as a floating-point number of 64 bits first, whatever it was.
                case SqlDataKind.Float64:
                    string Float(SqlReadExpression number, WrittenNumber written, bool isFirst) =>
                        number.Kind is SqlDataKind.Float64 ? In(written, level, isFirst) : FloatSql(written.Sql, written.Binds == OneThing);

                    return new($"{Float(first, left, isFirst: true)} {sign} {Float(second, right, isFirst: false)}", level, null);

                // The first number is taken as one of 64 bits, and so all that is worked out from it with the second is.
                case SqlDataKind.Int64:
                    var wide = first.Kind is SqlDataKind.Int64 ? In(left, level, isFirst: true) : WholeNumberSql(left.Sql, left.Binds == OneThing);
                    return new($"{wide} {sign} {In(right, level, isFirst: false)}", level, 0);
            }

            // An exact number as it stands among decimals: as the engine takes it to ten places, which it then has, or
            // as it is written, with the places it has. What an exact calculation gave is a decimal of ten already.
            WrittenNumber Exact(SqlReadExpression number, WrittenNumber written, bool isFirst)
            {
                var exact = new SqlExactNumber(written.Sql, written.Places, IsWorkedOut(number));
                return (level == Product ? ExactFactorSql(exact, isFirst) : ExactTermSql(exact)) is { } taken
                    ? new(taken, OneThing, 10)
                    : new(In(written, level, isFirst), OneThing, written.Places);
            }

            var (one, another) = (Exact(first, left, isFirst: true), Exact(second, right, isFirst: false));
            var calculated = $"{one.Sql} {sign} {another.Sql}";
            if (level == Sum)
            {
                // A sum has the places of the number that has more: nothing is lost, and nothing is rounded.
                return new(calculated, Sum, one.Places is { } some && another.Places is { } more ? Math.Max(some, more) : null);
            }

            // A product has the places of both its numbers together, and is rounded where those may be more than ten.
            var together = one.Places + another.Places;
            return ExactProductSql(calculated, together) is { } rounded ? new(rounded, OneThing, 10) : new(calculated, Product, together);
        }

        // Text the database itself compares character for character is compared as it is.
        // Any other is compared through the expression that does, which both sides then are.
        static bool IsText(SqlReadExpression expression) => expression.Kind == SqlDataKind.String;
        static bool IsExact(SqlReadExpression expression) => expression is SqlReadColumn { ComparesExactly: true };
        static bool AreExact(SqlReadExpression one, SqlReadExpression other) =>
            (IsExact(one) && (IsExact(other) || other is SqlReadParameter)) || (IsExact(other) && one is SqlReadParameter);
        string Grouping(SqlReadExpression expression) =>
            IsText(expression) && !IsExact(expression) ? CheckTextSql(Value(expression)) : Value(expression);

        // The rows of something read beside the read, written under their own names, and grouped where they are.
        string Rows(SqlReadRows rows, Func<string> selected, Func<string>? groupedBy = null)
        {
            var ofTheRead = aliases;
            aliases = AliasesOf(rows.From, rows.Joins);
            try
            {
                var joined = string.Concat(rows.Joins.Select(JoinSql));
                return $"SELECT {selected()}\nFROM {Named(rows.From)}{joined}{(rows.Where is null ? "" : $"\nWHERE {Condition(rows.Where)}")}" +
                       (groupedBy is null ? "" : $"\nGROUP BY {groupedBy()}");
            }
            finally
            {
                aliases = ofTheRead;
            }
        }

        // One value worked out from the rows of a group.
        string AggregateSql(SqlReadAggregate aggregate)
        {
            // A row the condition does not hold for gives nothing, which no aggregate takes.
            string Taken(string value) => aggregate.When is null ? value : $"CASE WHEN {Condition(aggregate.When)} THEN {value} END";
            switch (aggregate)
            {
                case { Function: SqlReadAggregateFunction.Count, Of: null }:
                    return CountSql(aggregate.When is null ? "*" : Taken("1"));

                case { Function: SqlReadAggregateFunction.Count, Of: { } of }:
                    return CountSql(Taken(Value(of)));

                case { Function: SqlReadAggregateFunction.Sum, Of: { } of } when IsNumber(of.Kind):
                    return SumSql(Taken(Value(of)), of.Kind);

                // The sum over the count of the rows that have a value, divided as any two
                // numbers are: the engines' own averages round differently.
                case { Function: SqlReadAggregateFunction.Average, Of: { } of } when IsNumber(of.Kind):
                    return DivisionSql(SumSql(Taken(Value(of)), of.Kind), CountSql(Taken(Value(of))), SqlReadExpression.IsExact(of.Kind));

                case { Function: SqlReadAggregateFunction.Minimum or SqlReadAggregateFunction.Maximum, Of: { } of }
                    when IsNumber(of.Kind) || of.Kind is SqlDataKind.Date or SqlDataKind.Time or SqlDataKind.DateTime or SqlDataKind.DateTimeOffset:
                    return $"{(aggregate.Function == SqlReadAggregateFunction.Minimum ? "MIN" : "MAX")}({Taken(Value(of))})";

                default:
                    throw new NotSupportedException(
                        $"A read does not work out {aggregate.Function} of {(aggregate.Of is null ? "nothing" : $"a value of kind {aggregate.Of.Kind}")}.");
            }
        }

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
                    var plain = $"{Value(comparison.Left)} {sign} {Value(comparison.Right)}";
                    var isEquality = comparison.Operator
                        is SqlReadComparisonOperator.Equal or SqlReadComparisonOperator.NotEqual or SqlReadComparisonOperator.Same;
                    if (!IsText(comparison.Left) || !IsText(comparison.Right)
                        || (isEquality && AreExact(comparison.Left, comparison.Right)))
                    {
                        // Which of two texts comes first is still asked character for character: the order the database keeps is its own.
                        return plain;
                    }

                    var exact = $"{CheckTextSql(Value(comparison.Left))} {sign} {CheckTextSql(Value(comparison.Right))}";

                    // What is exactly equal is also equal as the column itself compares, which
                    // is the comparison an index on the column answers. Asking for both finds
                    // the same rows and lets such an index find them, where the exact
                    // comparison alone reads every row.
                    return comparison is
                    {
                        Operator: SqlReadComparisonOperator.Equal,
                        Left: SqlReadColumn { IsFixedWidth: false },
                        Right: SqlReadParameter,
                    }
                    or
                    {
                        Operator: SqlReadComparisonOperator.Equal,
                        Left: SqlReadParameter,
                        Right: SqlReadColumn { IsFixedWidth: false },
                    }
                        ? $"{plain} AND {exact}"
                        : exact;

                case SqlReadTextSearch search:
                    if (!IsText(search.Text))
                    {
                        throw new ArgumentException($"A value of kind {search.Text.Kind} is not searched: a text is.");
                    }

                    // What is looked for is sent as a value, with what has a meaning in a pattern taken as it is written.
                    // The same search is the same value wherever it is written, so that a search rows are grouped by
                    // reads the same where it is returned and where it is grouped by.
                    var lookedFor = $"{(search.AtStart ? "" : "%")}{EscapeLike(search.Sought)}%";
                    if (!patterns.TryGetValue(lookedFor, out var pattern))
                    {
                        patterns[lookedFor] = pattern = $"p{values.Count}";
                        values.Add(new SqlParameterValue(pattern, SqlDataKind.String, lookedFor));
                    }

                    return TextMatchSql(Value(search.Text), pattern);

                case SqlReadIsNothing nothing:
                    return $"{Value(nothing.Value)} IS NULL";

                case SqlReadAmong among:
                    var bothExact = !IsText(among.Value) || (IsExact(among.Value) && IsExact(among.Of));
                    var sought = bothExact ? Value(among.Value) : CheckTextSql(Value(among.Value));
                    return $"{sought} IN ({OnOneLine(Rows(among.In, () => bothExact ? Value(among.Of) : CheckTextSql(Value(among.Of))))})";

                case SqlReadLogic { Operator: SqlReadLogicOperator.Not, Operands: [var one] }:
                    return $"NOT ({Condition(one)})";

                case SqlReadLogic { Operator: SqlReadLogicOperator.And or SqlReadLogicOperator.Or, Operands: [var only] }:
                    return Condition(only);

                case SqlReadLogic { Operator: SqlReadLogicOperator.And or SqlReadLogicOperator.Or, Operands.Count: > 1 } logic:
                    // A condition that is itself one thing stands without brackets: only what is made of several is set apart.
                    var word = logic.Operator == SqlReadLogicOperator.And ? " AND " : " OR ";
                    return string.Join(word, logic.Operands.Select(operand =>
                    {
                        var written = Condition(operand);
                        return operand is SqlReadLogic { Operator: not SqlReadLogicOperator.Not, Operands.Count: > 1 } inner && inner.Operator != logic.Operator
                            || (logic.Operator == SqlReadLogicOperator.Or && written.Contains(" AND ", StringComparison.Ordinal))
                            ? $"({written})"
                            : written;
                    }));

                case SqlReadLogic logic:
                    throw new ArgumentException($"{logic.Operator} is given {logic.Operands.Count} conditions, which it cannot combine.");

                default:
                    return expression.Kind == SqlDataKind.Boolean
                        ? TruthSql(Value(expression))
                        : throw new ArgumentException($"A value of kind {expression.Kind} is not a condition.");
            }
        }

        // What has to hold for any row to be given, each as one value of one row. A key check
        // counts the combinations of its columns that have more than one row, or a row with
        // nothing in one of the columns. A set of required rows gives nothing where it holds a row.
        var checks = new List<string>();
        foreach (var check in query.KeyChecks)
        {
            if (check.Columns.Count == 0 || check.Columns.Any(column => column.Alias != check.Relation.Alias))
            {
                throw new ArgumentException("A key check names the columns of its own relation, one at least.");
            }

            AliasesOf(check.Relation, []);
            var grouped = string.Join(", ", check.Columns.Select(column => IsText(column) && !IsExact(column) ? CheckTextSql(Column(column)) : Column(column)));
            var filled = string.Join(" OR ", check.Columns.Select(column => $"{CountSql(Column(column))} < {CountSql("*")}"));
            checks.Add(
                $"(SELECT {CountSql("*")} FROM (SELECT 1 AS one FROM {Named(check.Relation)} " +
                $"GROUP BY {grouped} HAVING {CountSql("*")} > 1 OR {filled}) AS broken) AS k{checks.Count.ToString(CultureInfo.InvariantCulture)}");
        }

        foreach (var required in query.RowsRequired)
        {
            checks.Add($"CASE WHEN EXISTS ({OnOneLine(Rows(required, () => "1"))}) THEN 0 ELSE 1 END AS k{checks.Count.ToString(CultureInfo.InvariantCulture)}");
        }

        var kinds = read.Outputs.Select(output => output.Kind).ToList();
        var joins = string.Concat(read.Joins.Select(JoinSql));
        var where = read.Where is null ? "" : $"\nWHERE {Condition(read.Where)}";
        var from = $"{Named(read.From)}{joins}{where}";
        List<string> outputs;
        Func<int, bool> canBeNothing;
        if (read.GroupBy is { } groups)
        {
            // The rows are grouped first, in a read of its own that gives each group's values
            // and aggregates. What is worked out once for all rows is read beside it, each
            // from rows of its own. What the answer returns, and its order, is worked out from those.
            var aggregates = new List<SqlReadAggregate>();
            var onces = new List<(SqlReadRows Rows, List<SqlReadAggregate> Aggregates)>();

            // The same aggregate asked for twice, as by a count and a share of it, is worked out once.
            static string Placed(List<SqlReadAggregate> among, SqlReadAggregate aggregate)
            {
                var at = among.IndexOf(aggregate);
                if (at < 0)
                {
                    at = among.Count;
                    among.Add(aggregate);
                }

                return $"m{at.ToString(CultureInfo.InvariantCulture)}";
            }

            // An aggregate of the group, or a value worked out once: what an output is, or is worked out from.
            string? Operand(SqlReadExpression expression)
            {
                switch (expression)
                {
                    case SqlReadAggregate aggregate:
                        return $"g.{Placed(aggregates, aggregate)}";

                    case SqlReadOnce once:
                        var at = onces.FindIndex(each => ReferenceEquals(each.Rows, once.Over));
                        if (at < 0)
                        {
                            at = onces.Count;
                            onces.Add((once.Over, []));
                        }

                        return $"p{at.ToString(CultureInfo.InvariantCulture)}.{Placed(onces[at].Aggregates, once.Aggregate)}";

                    default:
                        return null;
                }
            }

            // The name the groups have for something an output is, or is made of: something the read is grouped by, an
            // aggregate of the group, or a value worked out once. Nothing for what is written from other things, a
            // calculation or a condition of those, and for a value sent with the read. Anything else is of no one group.
            string? OfTheGroup(SqlReadExpression expression)
            {
                for (var at = 0; at < groups.Count; at++)
                {
                    if (groups[at] == expression)
                    {
                        return $"g.g{at.ToString(CultureInfo.InvariantCulture)}";
                    }
                }

                return expression switch
                {
                    _ when Operand(expression) is { } operand => operand,
                    SqlReadArithmetic or SqlReadComparison or SqlReadLogic or SqlReadIsNothing or SqlReadParameter => null,
                    _ => throw new ArgumentException(
                        "An output of a grouped read is one of what it is grouped by, an aggregate, a value worked out once, or a " +
                        "calculation or a condition of those and of values sent with the read."),
                };
            }

            // An output is written from what the groups give, and from nothing of a row.
            string Grouped(SqlReadExpression expression)
            {
                inAGroup = OfTheGroup;
                try
                {
                    return Value(expression);
                }
                finally
                {
                    inAGroup = null;
                }
            }

            string Selected(IEnumerable<SqlReadAggregate> among) => string.Join(
                ",\n       ",
                among.Select((aggregate, at) => $"{AggregateSql(aggregate)} AS m{at.ToString(CultureInfo.InvariantCulture)}"));

            outputs = read.Outputs.Select(Grouped).ToList();
            canBeNothing = at => read.Outputs[at] is not (SqlReadAggregate { Function: SqlReadAggregateFunction.Count }
                or SqlReadOnce { Aggregate.Function: SqlReadAggregateFunction.Count })
                && MayBeNothing(read.Outputs[at]);

            // Text the database does not itself compare exactly is grouped by what it is
            // compared as. Every row of a group then has the same text, and the group is
            // given it as it is written.
            var keys = groups
                .Select((group, at) =>
                    $"{(IsText(group) && !IsExact(group) ? $"MIN({Value(group)})" : Value(group))} AS g{at.ToString(CultureInfo.InvariantCulture)}")
                .ToList();
            if (keys.Count == 0 && aggregates.Count == 0)
            {
                // One row whatever is read, for an answer made only of what is worked out once.
                keys.Add($"{CountSql("*")} AS g0");
            }

            var selected = string.Join(",\n       ", aggregates.Count > 0 ? keys.Append(Selected(aggregates)) : keys);
            var groupBy = groups.Count > 0 ? $"\nGROUP BY {string.Join(", ", groups.Select(Grouping))}" : "";

            // Each set of rows a value is worked out once from is read by itself, under its own
            // condition and its own names, and gives one row, which stands beside every group.
            var beside = onces
                .Select((once, at) =>
                    $"\nCROSS JOIN (\n{Indented(Rows(once.Rows, () => Selected(once.Aggregates)))}\n) AS p{at.ToString(CultureInfo.InvariantCulture)}")
                .ToList();
            from = $"(\n{Indented($"SELECT {selected}\nFROM {from}{groupBy}")}\n) AS g{string.Concat(beside)}";
        }
        else
        {
            outputs = read.Outputs.Select(Value).ToList();
            canBeNothing = at => MayBeNothing(read.Outputs[at]);
        }

        // Text is ordered character for character whatever the database compares it as: the
        // order a database keeps for text is its own, and differs from one to the next.
        var order = read.OrderBy.Select(term => term.Output >= 0 && term.Output < outputs.Count
            ? OrderNullsLastSql(
                outputs[term.Output],
                IsText(read.Outputs[term.Output]) ? CheckTextSql(outputs[term.Output]) : outputs[term.Output],
                term.Descending,
                canBeNothing(term.Output))
            : throw new ArgumentException($"The read is ordered by output {term.Output}, which it does not have.")).ToList();

        // The page is cut by the number of the row, and one row more than the limit is asked
        // for, which tells whether rows follow.
        var offset = $"p{values.Count}";
        values.Add(new SqlParameterValue(offset, SqlDataKind.Int64, query.Offset));
        var limit = $"p{values.Count}";
        values.Add(new SqlParameterValue(limit, SqlDataKind.Int64, (long)query.Limit));
        var page = $"r.n > @{offset} AND r.n <= @{offset} + @{limit} + 1";
        var numbered =
            $"SELECT ROW_NUMBER() OVER {(order.Count > 0 ? $"(ORDER BY {string.Join(", ", order)})" : NoOrderSql)} AS n,\n       " +
            (query.CountsRows ? $"{CountSql("*")} OVER () AS t,\n       " : "") +
            string.Join(",\n       ", outputs.Select((output, at) => $"{output} AS c{at.ToString(CultureInfo.InvariantCulture)}")) +
            $"\nFROM {from}";
        var counts = Enumerable.Range(0, checks.Count).Select(at => $"k{at.ToString(CultureInfo.InvariantCulture)}").ToList();
        var returned = string.Join(
            ", ",
            counts.Select(count => ReadAsKindSql($"k.{count}", SqlDataKind.Int64))
                .Append(ReadAsKindSql("r.n", SqlDataKind.Int64))
                .Concat(query.CountsRows ? [ReadAsKindSql("r.t", SqlDataKind.Int64)] : Array.Empty<string>())
                .Concat(kinds.Select((kind, at) =>
                    ReadAsKindSql($"r.c{at.ToString(CultureInfo.InvariantCulture)}", kind, HasTenPlaces(read.Outputs[at])))));

        // With nothing to check, the rows are numbered and the page is cut from them. With
        // checks, the one row of k holds each of them, and the rows are joined to it only
        // where every one is nothing: what does not hold gives back that row alone.
        var sql = checks.Count == 0
            ? $"SELECT {returned}\nFROM (\n{Indented(numbered)}\n) AS r\nWHERE {page}\nORDER BY r.n"
            : $"SELECT {returned}\nFROM (\n{Indented($"SELECT {string.Join(",\n       ", checks)}{ChecksOnceSql}")}\n) AS k\n" +
              $"LEFT JOIN (\n{Indented(numbered)}\n) AS r ON {string.Concat(counts.Select(count => $"k.{count} = 0 AND "))}{page}\nORDER BY r.n";
        return new SqlReadStatement(
            query.CountsRows ? sql + CountedReadEndSql : sql, values, query.KeyChecks.Count, query.RowsRequired.Count, kinds, query.RunAs, query.CountsRows);
    }

    /// <summary>
    /// A piece of a statement that was written over several lines, on one. A bracket that stood
    /// at the end or the start of a line keeps no space inside it: no value is written into a
    /// statement, and no name it quotes holds a bracket.
    /// </summary>
    private static string OnOneLine(string sql) =>
        string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace("( ", "(", StringComparison.Ordinal)
            .Replace(" )", ")", StringComparison.Ordinal);

    /// <summary>A piece of a statement set four spaces in, line for line.</summary>
    private static string Indented(string sql) => "    " + sql.Replace("\n", "\n    ", StringComparison.Ordinal);

    /// <summary>What a relation is read under in a read: small letters and digits, a letter first, so that it is written as it is.</summary>
    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9]*$")]
    private static partial System.Text.RegularExpressions.Regex ReadAlias();

    private void CheckReadKind(SqlDataKind kind, string what)
    {
        if (!ReadKinds.Contains(kind))
        {
            throw new NotSupportedException($"A read does not take {what}, which is of kind {kind}.");
        }
    }
}
