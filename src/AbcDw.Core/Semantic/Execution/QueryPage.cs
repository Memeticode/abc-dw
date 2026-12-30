namespace AbcDw.Semantic;

/// <summary>Which rows of a query are asked for: one page of one node, under the rows above it.</summary>
public sealed record QueryPageRequest
{
    /// <summary>The ID of the node.</summary>
    public required string Node { get; init; }

    /// <summary>
    /// The rows the page is under, from the root down, each as the node it is a row of and
    /// what tells it apart. None for the root. A row is named by its identity as a page gave
    /// it, never by where it stood on a page or by what it shows.
    /// </summary>
    public IReadOnlyList<QueryRowKey> Ancestors { get; init; } = [];

    /// <summary>
    /// The <see cref="QueryPage.Version"/> of the page the rows above were taken from, or null
    /// to ask whatever has changed since. With it, a page under rows that were read from
    /// other definitions, other columns, or another context is not read: it is told to be
    /// stale. It says what the caller has seen, and gives no leave to read anything.
    /// </summary>
    public string? Version { get; init; }

    /// <summary>How many rows to skip before the first one returned.</summary>
    public long Offset { get; init; }

    /// <summary>The most rows to return, from 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit { get; init; } = 100;

    /// <summary>
    /// Whether the page also says how many rows the node has in all under the rows above,
    /// counted by the same read, of the same moment. It costs the reading of every such row,
    /// so it is asked for where it is shown.
    /// </summary>
    public bool IncludeTotal { get; init; }

    /// <summary>The most rows one page can hold.</summary>
    public const int MaxLimit = GetRowsQuery.MaxLimit;
}

/// <summary>A row of a node, by what tells it from the other rows under the same row above.</summary>
/// <param name="Node">The ID of the node.</param>
/// <param name="Identity">
/// Each part of the row's identity under the name a page gives it: a key field for a member,
/// a segment for a row of segment values. A value is null, or a <see cref="string"/>, a
/// <see cref="long"/>, a <see cref="decimal"/> or <see cref="double"/>, a <see cref="bool"/>,
/// a <see cref="DateOnly"/>, or a <see cref="DateTime"/>.
/// </param>
public sealed record QueryRowKey(string Node, IReadOnlyDictionary<string, object?> Identity);

/// <summary>
/// One page of the rows of one node of a query, read from the data, or why it was not read.
/// </summary>
/// <remarks>
/// A page holds the rows of its node only. What a row opens into is named by
/// <see cref="Children"/> and is read when it is asked for, with the row's
/// <see cref="QueryPageRow.Identity"/> as the row above.
/// </remarks>
public sealed class QueryPage
{
    /// <summary>The ID of the node.</summary>
    public required string Node { get; init; }

    /// <summary>Why the page was not read, or null when it was. When it is set there are no rows.</summary>
    public QueryPageFailure? Failure { get; init; }

    /// <summary>True when the page was read. It can still have no rows: nothing met what was asked.</summary>
    public bool IsRead => Failure is null;

    /// <summary>What each row shows, in order, as the description of the query has it.</summary>
    public IReadOnlyList<QueryColumn> Columns { get; init; } = [];

    /// <summary>The rows, in the order the query asks for.</summary>
    public IReadOnlyList<QueryPageRow> Rows { get; init; } = [];

    /// <summary>What each row opens into: the nodes below, by ID, each with how its members start from the row.</summary>
    public IReadOnlyList<QueryPageChild> Children { get; init; } = [];

    /// <summary>How many rows were skipped before the first one here.</summary>
    public long Offset { get; init; }

    /// <summary>The most rows that were asked for.</summary>
    public int Limit { get; init; }

    /// <summary>Whether rows follow the last one here.</summary>
    public bool HasMore { get; init; }

    /// <summary>
    /// The outputs that hold an entity whose population names a field to stand for it: the field,
    /// and why it is not read where it is not. A row then shows the key of the entity there.
    /// </summary>
    public IReadOnlyList<QueryPageRepresentation> Representations { get; init; } = [];

    /// <summary>
    /// How many rows the node has in all under the rows above, when the request asked for
    /// that. Null when it did not, and when the page asked for lies past the last row.
    /// </summary>
    public long? Total { get; init; }

    /// <summary>
    /// What the page was read from, as a mark: every definition, mapping, and column the query
    /// reads, and the restrictions and filters it was asked under. Another mark means one of
    /// them has changed. A page below is asked for with it, to be told when the rows it is
    /// asked under are of an earlier state. Null for a page that was refused before the query
    /// was found in the data.
    /// </summary>
    public string? Version { get; init; }
}

/// <summary>One row of a page.</summary>
/// <param name="Identity">
/// What tells the row from the others under the same row above, whether it is shown or not:
/// the key of a member, the segment values of a row of them. It is what a page below is asked
/// with, and is kept apart from what the row shows.
/// </param>
/// <param name="Values">What the row shows, by the ID of the output.</param>
public sealed record QueryPageRow(IReadOnlyDictionary<string, object?> Identity, IReadOnlyDictionary<string, object?> Values)
{
    /// <summary>
    /// What stands for the entity an output holds, by the ID of the output, for the outputs
    /// that have something read to stand for them. Their value is still the key of the entity.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Shown { get; init; } = new Dictionary<string, object?>();
}

/// <summary>What stands for the entities one output of a page holds.</summary>
/// <param name="Output">The ID of the output.</param>
/// <param name="Entity">The ID of the population the entities are of.</param>
/// <param name="Field">The ID of the field of that entity that stands for one of them.</param>
/// <param name="Kind">The kind of that field, when it is read.</param>
/// <param name="NotShown">Why it is not read, when it is not: the rows then show the key alone.</param>
public sealed record QueryPageRepresentation(string Output, string Entity, string Field, ValueKind? Kind, string? NotShown);

/// <summary>A node that the rows of a page open into.</summary>
/// <param name="Node">The ID of the node below.</param>
/// <param name="Scope">Where its members start from.</param>
/// <param name="Through">The field that is followed from the row, when one is.</param>
public sealed record QueryPageChild(string Node, QueryChildScope Scope, string? Through);

/// <summary>Why a page was not read.</summary>
/// <param name="Code">Which of <see cref="QueryPageFailureCode"/> it is.</param>
/// <param name="Message">What is wrong and what to do about it, naming nothing of where data is kept.</param>
public sealed record QueryPageFailure(string Code, string Message)
{
    /// <summary>What the query asks that cannot be, when that is why.</summary>
    public IReadOnlyList<QueryError> Errors { get; init; } = [];

    /// <summary>What of the query was not found in the data, when that is why.</summary>
    public IReadOnlyList<BindingDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>
    /// The table and columns the failure is about, for those who may know where data is kept.
    /// It is never part of <see cref="Message"/>.
    /// </summary>
    public string? Physical { get; init; }
}

/// <summary>The reasons a page is not read.</summary>
public static class QueryPageFailureCode
{
    /// <summary>The query asks for something that cannot be: see <see cref="QueryPageFailure.Errors"/>.</summary>
    public const string InvalidQuery = "InvalidQuery";

    /// <summary>Something the query asks for is not found in the data: see <see cref="QueryPageFailure.Diagnostics"/>.</summary>
    public const string NotBound = "NotBound";

    /// <summary>The query has no node of the ID that was asked for.</summary>
    public const string NodeNotFound = "NodeNotFound";

    /// <summary>
    /// The rows above are not rows the node is under: too few or too many of them, one of
    /// another node, or one whose identity lacks a part or has one of another kind. It is
    /// another thing than a page with no rows, which was read.
    /// </summary>
    public const string InvalidPath = "InvalidPath";

    /// <summary>
    /// A row the page was asked under is not a row of its node for whoever asks: it was never
    /// one, it is one no longer, or it is outside what they may read. Which of these is not
    /// said. Reading the page above again shows the rows there are.
    /// </summary>
    public const string PathNotFound = "PathNotFound";

    /// <summary>
    /// The definitions, the columns, or the context have changed since the page the rows above
    /// were taken from was read. The pages above are to be read again.
    /// </summary>
    public const string StaleRequest = "StaleRequest";

    /// <summary>The database lacks the routine queries are read through as the consumer. Setting the database up makes it.</summary>
    public const string ConsumerReadsNotSetUp = "ConsumerReadsNotSetUp";

    /// <summary>The database does not give a statement one view of the data, so what is read first and last could be of two moments.</summary>
    public const string SnapshotReadsOff = "SnapshotReadsOff";

    /// <summary>A dataset has more than one row for a key, or a row with an empty key. Nothing was read, since an entity would be counted twice.</summary>
    public const string KeyDoesNotHold = "KeyDoesNotHold";

    /// <summary>
    /// A number the page works out does not fit what holds it: a sum or another decimal of
    /// more than 28 digits, a whole number beyond 64 bits, an exact division whose first number
    /// has more than sixteen digits before its decimal point, or an exact product whose numbers
    /// have more than thirteen and fourteen. Nothing is given, and no number is given less
    /// exactly in its place.
    /// </summary>
    public const string NumberOutOfRange = "NumberOutOfRange";

    /// <summary>The query is sound and found in the data, and what it asks is not read yet.</summary>
    public const string NotReadYet = "NotReadYet";
}
