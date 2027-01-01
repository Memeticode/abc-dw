namespace AbcDw;

/// <summary>
/// Reads one page of rows worked out from a relation and the relations joined to it, as a
/// role, after making sure of the keys the rows are counted by.
/// </summary>
/// <remarks>
/// <para>
/// It is one statement: the key checks and the rows see the data as it was at one moment.
/// When a key check fails, no row is returned, and the answer says which check it was. On an
/// engine where a statement has one view of the data only by a setting of the database, the
/// query fails with <see cref="SnapshotReadsRequiredException"/> while the setting is off.
/// </para>
/// <para>
/// Text is compared character for character on every engine: case counts, and so do spaces
/// at either end, in conditions, in joins, in key checks, and in the order of rows. A column
/// of a fixed width is read without the spaces the database fills it with, which are no part
/// of its value. Rows with nothing in what they are ordered by come last, whichever way the
/// order goes.
/// </para>
/// <para>
/// Every value is sent apart from the statement, as a parameter of its kind. Nothing here
/// takes a piece of SQL.
/// </para>
/// </remarks>
public sealed record ReadQuery : ISqlQuery<SqlReadResult>
{
    /// <summary>What is read.</summary>
    public required SqlRead Read { get; init; }

    /// <summary>What has to hold for the rows to count each thing once. Rows are returned only when all of it holds.</summary>
    public IReadOnlyList<SqlKeyCheck> KeyChecks { get; init; } = [];

    /// <summary>
    /// Sets of rows that each have to hold a row for any row to be returned: the row a page
    /// is read under is established to be there, for whoever asks, by one. Where one holds
    /// no row, no row is returned, and the answer says which.
    /// </summary>
    public IReadOnlyList<SqlReadRows> RowsRequired { get; init; } = [];

    /// <summary>The values the read names, each under its name and of its kind.</summary>
    public IReadOnlyList<SqlReadValue> Values { get; init; } = [];

    /// <summary>The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>. One row more is asked of the database, to tell whether there are more.</summary>
    public required int Limit
    {
        get;
        init => field = value is >= 1 and <= GetRowsQuery.MaxLimit
            ? value
            : throw new ArgumentOutOfRangeException(
                nameof(Limit), value, $"The limit must be between 1 and {GetRowsQuery.MaxLimit}.");
    }

    /// <summary>How many rows to skip before the first one returned.</summary>
    public long Offset
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Offset), value, "The offset cannot be negative.");
    }

    /// <summary>
    /// The role the rows are read as, with no rights but the role's. It is required: nothing
    /// is read as the login the controller connects with.
    /// </summary>
    public required SqlRunAs RunAs { get; init; }

    /// <summary>
    /// Whether the answer also says how many rows there are in all, whatever the page. It is
    /// counted by the same statement, of the same moment, and costs the database the reading
    /// of every row.
    /// </summary>
    public bool CountsRows { get; init; }
}

/// <summary>
/// Asks for the statement a <see cref="ReadQuery"/> would run, without running it: for
/// reading what an engine writes, and for setting one engine's statement beside another's.
/// </summary>
/// <param name="Read">The read.</param>
/// <remarks>
/// Nothing is asked of the database. The statement names tables and columns, so it is for
/// those who may know where data is kept. It holds no value: each is named as a parameter.
/// </remarks>
public sealed record GetReadStatementQuery(ReadQuery Read) : ISqlQuery<SqlReadStatementText>;

/// <summary>The statement of a read, as text.</summary>
/// <param name="Sql">The statement as the engine writes it, before it is handed to the routine of the role it runs as. A value is named <c>@p0</c>, <c>@p1</c>, and so on.</param>
/// <param name="Parameters">The kind of each value, in the order they are numbered: those of the read, then how many rows to skip, then the most rows to return.</param>
public sealed record SqlReadStatementText(string Sql, IReadOnlyList<SqlDataKind> Parameters);

/// <summary>The rows of a relation, with what is joined to it, that meet a condition, and what each returns.</summary>
public sealed record SqlRead
{
    /// <summary>The relation the rows are read from.</summary>
    public required SqlReadSource From { get; init; }

    /// <summary>What is joined to it, in order. A join keeps every row: a row that finds nothing has nothing for the joined columns.</summary>
    public IReadOnlyList<SqlReadJoin> Joins { get; init; } = [];

    /// <summary>The condition a row meets to be read, or null when every row is.</summary>
    public SqlReadExpression? Where { get; init; }

    /// <summary>
    /// What the rows read are grouped by, or null when each row read is a row of the answer.
    /// With it, the answer has a row for each combination of these values, nothing being a
    /// value of its own, and one row when the list is empty. Text is grouped character for
    /// character. A group is a column, a part of a date, a rank, what the rows a relation is
    /// grouped into give for the row, or a calculation or a condition of such.
    /// </summary>
    public IReadOnlyList<SqlReadExpression>? GroupBy { get; init; }

    /// <summary>
    /// What each row returns, in order. A value of the answer is found by its place here.
    /// In a grouped read an output is one of <see cref="GroupBy"/>, a
    /// <see cref="SqlReadAggregate"/>, a <see cref="SqlReadOnce"/>, or a calculation or a
    /// condition of those and of values sent with the read.
    /// </summary>
    public required IReadOnlyList<SqlReadExpression> Outputs { get; init; }

    /// <summary>The order of the rows, the most significant first. It has to tell every row from every other, or a page is not the same page each time.</summary>
    public IReadOnlyList<SqlReadOrder> OrderBy { get; init; } = [];
}

/// <summary>A relation as a read names it.</summary>
/// <param name="Relation">The table or view.</param>
/// <param name="Alias">The name its columns are read under in this read.</param>
public sealed record SqlReadSource(SqlObjectName Relation, string Alias)
{
    /// <summary>
    /// The rows that are read under the alias in place of every row of the relation, each
    /// with its ranks among them, when the read ranks rows. Null when the relation is read as
    /// it stands.
    /// </summary>
    public SqlReadRanked? Ranked { get; init; }

    /// <summary>
    /// The rows that are read under the alias in place of every row of the relation, when the
    /// rows of the relation are taken together by some of their columns: one row for each
    /// combination of values of those columns, with what is worked out from the rows that
    /// have it. Null when the relation is read as it stands. A relation is ranked or
    /// grouped, never both.
    /// </summary>
    public SqlReadGrouped? Grouped { get; init; }
}

/// <summary>A relation joined to what is read before it.</summary>
/// <param name="To">The relation that is joined.</param>
/// <param name="On">The condition that sets its rows against the rows read so far.</param>
public sealed record SqlReadJoin(SqlReadSource To, SqlReadExpression On)
{
    /// <summary>
    /// Whether a row that finds nothing joined is left out. A join keeps every row unless
    /// this is set: a row with nothing to join keeps its place, with nothing for what the
    /// joined relation would give. Set, the read has only the rows that find something,
    /// which is how a row is asked to have at least one of what is joined: the groups of a
    /// relation that is taken together hold a row exactly for what has one. Such groups
    /// need give nothing but what they are grouped by.
    /// </summary>
    public bool IsRequired { get; init; }
}

/// <summary>One thing the rows are ordered by.</summary>
/// <param name="Output">The place of the output among <see cref="SqlRead.Outputs"/>.</param>
/// <param name="Descending">Whether the largest comes first.</param>
public sealed record SqlReadOrder(int Output, bool Descending = false);

/// <summary>
/// Something that has to hold of a relation: it has one row for each combination of values
/// of some columns, and no row with nothing in one of them.
/// </summary>
/// <param name="Relation">The relation.</param>
/// <param name="Columns">The columns, each as a column of the relation under its alias.</param>
public sealed record SqlKeyCheck(SqlReadSource Relation, IReadOnlyList<SqlReadColumn> Columns);

/// <summary>A value a read names.</summary>
/// <param name="Name">The name <see cref="SqlReadParameter"/> refers to it by.</param>
/// <param name="Kind">The kind of the value.</param>
/// <param name="Value">The value as the .NET type listed on <see cref="SqlRowSet"/> for the kind, or null for nothing.</param>
public sealed record SqlReadValue(string Name, SqlDataKind Kind, object? Value);

/// <summary>What a <see cref="ReadQuery"/> returned.</summary>
public sealed record SqlReadResult
{
    /// <summary>The rows of the page, each with a value for every output in order: null, or the .NET type listed on <see cref="SqlRowSet"/> for its kind.</summary>
    public required IReadOnlyList<IReadOnlyList<object?>> Rows { get; init; }

    /// <summary>Whether rows follow the last one returned.</summary>
    public bool HasMore { get; init; }

    /// <summary>
    /// How many rows there are in all, when the query asked for that. Null when it did not,
    /// and when a page past the last row was asked for, which holds no row to say it.
    /// </summary>
    public long? TotalRows { get; init; }

    /// <summary>
    /// The place among <see cref="ReadQuery.KeyChecks"/> of the first check that did not hold,
    /// or null when all held. When it is set there are no rows: none was read on a key that
    /// does not hold.
    /// </summary>
    public int? BrokenKeyCheck { get; init; }

    /// <summary>
    /// The place among <see cref="ReadQuery.RowsRequired"/> of the first set that held no
    /// row, or null when each held one. When it is set there are no rows.
    /// </summary>
    public int? MissingRows { get; init; }
}

/// <summary>
/// A number a <see cref="ReadQuery"/> works out does not fit what holds it: a sum of more
/// than 38 digits, a whole number beyond 64 bits, or an exact calculation whose numbers have
/// more digits before the decimal point than <see cref="SqlReadArithmetic"/> says it takes.
/// Nothing is returned, and no number is given less exactly in its place.
/// </summary>
public sealed class SqlNumberOutOfRangeException(Exception inner)
    : InvalidOperationException("A number the read works out has more digits than a result can hold.", inner);

/// <summary>
/// A <see cref="ReadQuery"/> was asked of a database that does not give a statement one view
/// of the data, where that is a setting: see <see cref="GetSnapshotReadsQuery"/>.
/// </summary>
public sealed class SnapshotReadsRequiredException()
    : InvalidOperationException(
        "The database does not give a statement one view of the data, so what is read first and what is read last " +
        "could be of two moments. An administrator can turn that on for the database, on the Administration page.");
