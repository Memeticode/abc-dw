namespace AbcDw;

/// <summary>
/// Reads the columns of anything rows can be read from, in order, including the columns that
/// the model cannot use. The answer is null when there is no such relation.
/// </summary>
/// <remarks>
/// <see cref="GetTableQuery"/> and <see cref="GetViewQuery"/> fail on a column whose type no
/// data kind represents. This query reports such a column instead, with the reason, so that
/// the columns that can be used are still known.
/// </remarks>
public sealed record GetRelationColumnsQuery(SqlObjectName Relation) : ISqlQuery<IReadOnlyList<SqlRelationColumn>?>
{
    /// <summary>
    /// Whether the comments of the columns are read too. They are asked of the database apart
    /// from the columns, so whoever reads the columns often and shows no comment leaves them
    /// out: every <see cref="SqlRelationColumn.Comment"/> is then null. True unless it is set otherwise.
    /// </summary>
    public bool WithComments { get; init; } = true;
}

/// <summary>A column of a relation, as the database has it.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="TypeName">The engine's name for the column's type.</param>
/// <param name="Column">
/// The column as the model describes it, or null when the model cannot use it. Its own
/// <see cref="SqlColumn.Comment"/> is always null: the comment is <paramref name="Comment"/>.
/// </param>
/// <param name="Unusable">Why the model cannot use the column, or null when it can.</param>
/// <param name="Comment">
/// What the column holds, in the words of the comment the database keeps with it, or null when
/// it has none, and when the query left the comments out. It is read for the columns of a view
/// as well as those of a table, and for a column the model cannot use. A comment that says
/// nothing counts as none. The columns of a SQL Server synonym have none: what it names keeps them.
/// </param>
/// <param name="Readings">
/// The ways the column can be read other than as what <paramref name="Column"/> says, or null
/// when there are none, as for most columns.
/// </param>
/// <remarks>
/// A column cannot be used when no <see cref="SqlDataKind"/> represents its type, or when its
/// name has characters that <see cref="SqlIdentifier"/> does not allow.
/// </remarks>
public sealed record SqlRelationColumn(
    string Name,
    string TypeName,
    SqlColumn? Column,
    string? Unusable,
    string? Comment = null,
    IReadOnlyList<SqlColumnReading>? Readings = null)
{
    /// <summary>
    /// Whether the column is text of a fixed width, which the database fills with spaces at
    /// the end. The spaces are no part of what was put in, and the engines disagree on
    /// whether they are there when the value is read: a <see cref="ReadQuery"/> that is told
    /// reads the column without them.
    /// </summary>
    public bool IsFixedWidth { get; init; }

    /// <summary>
    /// For a column of text: whether the database itself compares it character for character,
    /// so that capitals and spaces at the end count. A <see cref="ReadQuery"/> compares such
    /// a column as it is, and any other through an expression that compares exactly. False
    /// unless the engine says so of the column.
    /// </summary>
    public bool ComparesExactly { get; init; }

    /// <summary>
    /// For a column of text: what the database compares and orders it by, as the engine tells
    /// one such rule from another. Two columns that have the same can be set against each
    /// other as they stand, which is the comparison an index answers. Two that have different
    /// ones cannot, on an engine that will not choose between two rules. Null for any other
    /// column, where the engine does not say, and for a rule that gives way to any other in a
    /// comparison, as the one a PostgreSQL database has for text as it comes does.
    /// </summary>
    public string? Collation { get; init; }
}
