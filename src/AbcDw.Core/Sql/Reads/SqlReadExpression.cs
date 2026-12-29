namespace AbcDw;

/// <summary>
/// A piece of a <see cref="ReadQuery"/> that gives a value for each row: a column, a value
/// sent with the query, a comparison, a combination of conditions, a part of a date, the
/// rank of the row among the rows that are read, or what the rows of another relation that
/// belong to the row come to together.
/// </summary>
/// <remarks>The set is closed, and holds what the reads that exist need and nothing more.</remarks>
public abstract record SqlReadExpression
{
    private protected SqlReadExpression()
    {
    }

    /// <summary>The kind of value it gives.</summary>
    public abstract SqlDataKind Kind { get; }
}

/// <summary>A column of a relation the read names.</summary>
/// <param name="Alias">The alias of the relation.</param>
/// <param name="Column">The column.</param>
/// <param name="DataKind">The kind of data it holds.</param>
/// <param name="IsFixedWidth">
/// Whether it is text of a fixed width, which the database fills with spaces at the end.
/// Those are no part of the value: the column is read, compared, and ordered without them.
/// </param>
public sealed record SqlReadColumn(string Alias, SqlColumnName Column, SqlDataKind DataKind, bool IsFixedWidth = false)
    : SqlReadExpression
{
    public override SqlDataKind Kind => DataKind;

    /// <summary>
    /// For text: whether the database itself compares the column character for character.
    /// Such a column is compared, joined, and grouped as it is. Any other is compared through
    /// an expression that compares exactly, which is longer and is right either way.
    /// </summary>
    public bool ComparesExactly { get; init; }

    /// <summary>
    /// Whether a row can have nothing here. Where it cannot, an order by it needs nothing to
    /// put such rows last. True unless it is known not to.
    /// </summary>
    public bool IsNullable { get; init; } = true;
}

/// <summary>
/// The condition that a value is among the values a column has in a set of rows: the rows a
/// thing leads to are found by it, without the read being joined to them.
/// </summary>
/// <param name="Value">The value.</param>
/// <param name="In">The rows.</param>
/// <param name="Of">The column of those rows, under an alias of theirs.</param>
public sealed record SqlReadAmong(SqlReadExpression Value, SqlReadRows In, SqlReadColumn Of) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>A value sent with the query.</summary>
/// <param name="Name">The name of one of <see cref="ReadQuery.Values"/>.</param>
/// <param name="DataKind">The kind of the value.</param>
public sealed record SqlReadParameter(string Name, SqlDataKind DataKind) : SqlReadExpression
{
    public override SqlDataKind Kind => DataKind;
}

/// <summary>
/// Two values set against each other. It holds or it does not: where either is nothing it
/// does not hold, except for <see cref="SqlReadComparisonOperator.Same"/>.
/// </summary>
/// <param name="Operator">How they are compared.</param>
/// <param name="Left">The first value.</param>
/// <param name="Right">The second value.</param>
public sealed record SqlReadComparison(SqlReadComparisonOperator Operator, SqlReadExpression Left, SqlReadExpression Right)
    : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>
/// Whether a text holds another, or begins with it. Unlike a comparison, a search takes no
/// notice of capitals: it finds what a person would, where a comparison tells two texts apart
/// exactly. It does not hold where the text is nothing.
/// </summary>
/// <param name="Text">The text that is searched.</param>
/// <param name="Sought">What is looked for in it, as it stands: no character of it has a meaning of its own.</param>
/// <param name="AtStart">Whether it has to stand at the start of the text. Otherwise anywhere in it.</param>
public sealed record SqlReadTextSearch(SqlReadExpression Text, string Sought, bool AtStart = false) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>Whether a value is nothing. It always holds or does not.</summary>
/// <param name="Value">The value.</param>
public sealed record SqlReadIsNothing(SqlReadExpression Value) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>A part of a date, as a whole number: its year, or its month from 1 to 12. Nothing where the date is nothing.</summary>
/// <param name="Part">Which part.</param>
/// <param name="Of">The date, with or without a time of day.</param>
public sealed record SqlReadDatePart(SqlReadDatePartOf Part, SqlReadExpression Of) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Int32;
}

/// <summary>A part of a date a <see cref="SqlReadDatePart"/> gives.</summary>
public enum SqlReadDatePartOf
{
    Year,
    Month,
}

/// <summary>
/// A rank given to each of the rows a read ranks: which of so many groups of equal size the
/// row falls in when the rows are put in the order of a value, the smallest first. It is one
/// of <see cref="SqlReadRanked.Ranks"/>, and is read by a <see cref="SqlReadRank"/>.
/// </summary>
/// <param name="Of">What the rows are put in the order of: a number or a date. A row that has nothing there has no rank, and takes no place among those that have.</param>
/// <param name="Groups">How many groups, two at least. The first groups are the larger by one where the rows do not divide evenly.</param>
public sealed record SqlReadTile(SqlReadExpression Of, int Groups);

/// <summary>The rank a row was given among the rows its relation is read from: a whole number from 1, or nothing.</summary>
/// <param name="Alias">The alias of the relation, whose rows are <see cref="SqlReadSource.Ranked"/>.</param>
/// <param name="Tile">Which of the ranks those rows are given.</param>
public sealed record SqlReadRank(string Alias, SqlReadTile Tile) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Int64;
}

/// <summary>How two values are compared. Text is compared character for character, and is larger where it goes on.</summary>
public enum SqlReadComparisonOperator
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,

    /// <summary>Equal, or both nothing. It always holds or does not, whatever is missing.</summary>
    Same,
}

/// <summary>Conditions combined.</summary>
/// <param name="Operator">How they are combined.</param>
/// <param name="Operands">The conditions: one for <see cref="SqlReadLogicOperator.Not"/>, one or more for the others.</param>
public sealed record SqlReadLogic(SqlReadLogicOperator Operator, IReadOnlyList<SqlReadExpression> Operands) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>How conditions are combined.</summary>
public enum SqlReadLogicOperator
{
    /// <summary>All of them hold.</summary>
    And,

    /// <summary>At least one of them holds.</summary>
    Or,

    /// <summary>The one does not hold. Where it cannot be told whether it holds, neither can this.</summary>
    Not,
}

/// <summary>
/// One value worked out from the rows of a group: how many there are, or the sum, the
/// average, the smallest, or the largest of something each row has. It is an output of a
/// grouped read.
/// </summary>
/// <param name="Function">What is worked out.</param>
/// <param name="Of">
/// What each row gives to it. Null for a count of rows. A count that is given something
/// counts the rows that have it.
/// </param>
/// <param name="When">
/// A condition a row meets to be taken, or null when every row of the group is. A group in
/// which no row meets it is still a row of the answer: its count is zero, and its sum,
/// smallest, and largest are nothing.
/// </param>
/// <remarks>
/// What goes in exact comes out exact. A count is a 64-bit integer. A sum of integers or
/// decimals is a decimal, worked out so that a sum of integers cannot run out of 64 bits,
/// and a sum of floating-point numbers is one. An average is the sum over the count of the
/// rows that have a value, divided as <see cref="SqlReadDivision"/> divides: exact to ten
/// decimal places where the values are exact, and never the engine's own average, which
/// the engines round differently. The smallest and the largest are of the kind they are
/// taken of.
/// </remarks>
public sealed record SqlReadAggregate(SqlReadAggregateFunction Function, SqlReadExpression? Of = null, SqlReadExpression? When = null)
    : SqlReadExpression
{
    public override SqlDataKind Kind => Function switch
    {
        SqlReadAggregateFunction.Count => SqlDataKind.Int64,
        SqlReadAggregateFunction.Sum or SqlReadAggregateFunction.Average => IsExact(Of?.Kind) ? SqlDataKind.Decimal : SqlDataKind.Float64,
        _ => Of?.Kind ?? SqlDataKind.Int64,
    };

    /// <summary>Whether a kind of number is held exactly: an integer or a decimal, and not a floating-point number.</summary>
    internal static bool IsExact(SqlDataKind? kind) =>
        kind is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64 or SqlDataKind.Decimal;
}

/// <summary>What a <see cref="SqlReadAggregate"/> works out.</summary>
public enum SqlReadAggregateFunction
{
    /// <summary>How many rows.</summary>
    Count,

    /// <summary>The sum of a number each row has. Nothing where no row has one.</summary>
    Sum,

    /// <summary>The average of a number each row has, over the rows that have one. Nothing where no row has one.</summary>
    Average,

    /// <summary>The smallest of a number or a date each row has.</summary>
    Minimum,

    /// <summary>The largest of a number or a date each row has.</summary>
    Maximum,
}

/// <summary>
/// The rows of a relation, with what is joined to it, that meet a condition: what a
/// <see cref="SqlReadOnce"/> works a value out from.
/// </summary>
/// <param name="From">The relation the rows are read from.</param>
/// <param name="Joins">What is joined to it. A join keeps every row.</param>
/// <param name="Where">The condition a row meets, or null when every row does.</param>
public sealed record SqlReadRows(SqlReadSource From, IReadOnlyList<SqlReadJoin> Joins, SqlReadExpression? Where);

/// <summary>
/// Rows of a relation that are ranked before anything else is asked of them: the rows that
/// meet a condition are each given their ranks among those rows, and what reads the relation
/// under its alias reads these rows, with their ranks, in place of every row of the relation.
/// </summary>
/// <param name="Rows">
/// The rows that are ranked: of the same relation under the same alias, with what is joined
/// for the ranks to be worked out, and the condition a row meets to be among them. The
/// relation there can itself be ranked, for a rank among rows that an earlier rank narrowed.
/// </param>
/// <param name="Columns">The columns of the relation that what reads these rows names. No other column of it can be read from them.</param>
/// <param name="Ranks">The ranks each row is given, each once.</param>
/// <param name="Ties">
/// What puts rows with the same value in one order, so that a rank is the same each time it
/// is asked: columns of the relation that tell its rows apart.
/// </param>
public sealed record SqlReadRanked(
    SqlReadRows Rows, IReadOnlyList<SqlColumnName> Columns, IReadOnlyList<SqlReadTile> Ranks, IReadOnlyList<SqlReadColumn> Ties)
{
    /// <summary>
    /// What is joined to the rows that are ranked gives for each of them, where what reads
    /// these rows names it too: each <see cref="SqlReadGroupedValue"/> here is read where the
    /// rows are ranked and handed on with them, so that the rows it is worked out from are
    /// read once and not again beside the ranked rows.
    /// </summary>
    public IReadOnlyList<SqlReadGroupedValue> Handed { get; init; } = [];
}

/// <summary>
/// Rows of a relation taken together by the values of some of their columns before anything
/// else is asked of them: the rows that meet a condition give one row for each combination of
/// values of those columns, with what is worked out from the rows that have it. What reads
/// the relation under its alias reads these rows in place of every row of the relation.
/// </summary>
/// <remarks>
/// It is how what many rows say of one thing is read beside that thing. Joined on the columns
/// it is grouped by, it gives at most one row for each row it is joined to, so it never
/// repeats one, and a row that finds no group keeps its place. Rows that have nothing in a
/// column they are grouped by are a group that is joined to no row.
/// </remarks>
/// <param name="Rows">
/// The rows that are grouped: of the same relation under the same alias, with what is joined
/// to it for what is worked out, and the condition a row meets to be among them.
/// </param>
/// <param name="By">
/// The columns of the relation the rows are grouped by, one at least, which are read from the
/// groups under their own names. Text is grouped character for character.
/// </param>
/// <param name="Aggregates">What is worked out from the rows of each group, each once. One is read by a <see cref="SqlReadGroupedValue"/>.</param>
public sealed record SqlReadGrouped(SqlReadRows Rows, IReadOnlyList<SqlReadColumn> By, IReadOnlyList<SqlReadAggregate> Aggregates);

/// <summary>
/// What the group a row is joined to gives for one aggregate, among the groups its relation
/// is read as: one of <see cref="SqlReadGrouped.Aggregates"/> of the relation under the
/// alias, or one that rows that are ranked hand on.
/// </summary>
/// <param name="Alias">The alias of the relation whose rows are <see cref="SqlReadSource.Grouped"/>.</param>
/// <param name="Aggregate">Which of what those groups give.</param>
/// <remarks>
/// A row that is joined to no group has zero for a count, and nothing for a sum, an average,
/// a smallest, or a largest. It is a value of the row like a column is: it is returned,
/// compared, ordered by, grouped by, ranked by, and a date among them is taken a part of.
/// </remarks>
public sealed record SqlReadGroupedValue(string Alias, SqlReadAggregate Aggregate) : SqlReadExpression
{
    public override SqlDataKind Kind => Aggregate.Kind;
}

/// <summary>
/// One value worked out once for all the rows of a grouped read, from rows of its own: a
/// total every row is set against, such as the count a row's count is a share of.
/// </summary>
/// <param name="Over">
/// The rows it is worked out from. They are read by themselves, under their own condition,
/// and not taken from the rows the answer is grouped from: those may be fewer. Values that
/// name the same <see cref="SqlReadRows"/>, the very same one, are read together, once.
/// </param>
/// <param name="Aggregate">What is worked out from them.</param>
public sealed record SqlReadOnce(SqlReadRows Over, SqlReadAggregate Aggregate) : SqlReadExpression
{
    public override SqlDataKind Kind => Aggregate.Kind;
}

/// <summary>
/// One value divided by another, in a grouped read: each an aggregate of the group or a
/// <see cref="SqlReadOnce"/>. It is nothing where either is nothing or the second is zero.
/// </summary>
/// <param name="Numerator">What is divided.</param>
/// <param name="Denominator">What it is divided by.</param>
/// <remarks>
/// Where both are exact, so is the result: a decimal rounded to ten decimal places, a half
/// going away from zero, the same digits on every engine. It takes a numerator of up to
/// sixteen digits before its decimal point and ten after, and fails with
/// <see cref="SqlNumberOutOfRangeException"/> beyond that. Where either is a floating-point
/// number, so is the result.
/// </remarks>
public sealed record SqlReadDivision(SqlReadExpression Numerator, SqlReadExpression Denominator) : SqlReadExpression
{
    public override SqlDataKind Kind =>
        SqlReadAggregate.IsExact(Numerator.Kind) && SqlReadAggregate.IsExact(Denominator.Kind) ? SqlDataKind.Decimal : SqlDataKind.Float64;
}
