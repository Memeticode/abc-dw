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
public sealed record GetRelationColumnsQuery(SqlObjectName Relation) : ISqlQuery<IReadOnlyList<SqlRelationColumn>?>;

/// <summary>A column of a relation, as the database has it.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="TypeName">The engine's name for the column's type.</param>
/// <param name="Column">The column as the model describes it, or null when the model cannot use it.</param>
/// <param name="Unusable">Why the model cannot use the column, or null when it can.</param>
/// <remarks>
/// A column cannot be used when no <see cref="SqlDataKind"/> represents its type, or when its
/// name has characters that <see cref="SqlIdentifier"/> does not allow.
/// </remarks>
public sealed record SqlRelationColumn(string Name, string TypeName, SqlColumn? Column, string? Unusable);
