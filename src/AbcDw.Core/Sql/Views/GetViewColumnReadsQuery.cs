namespace AbcDw;

/// <summary>
/// Lists which columns of a table, view, or other relation each view that reads it directly
/// reads, according to database metadata: in order of the views' schemas and names, then of
/// the columns' names.
/// </summary>
/// <param name="Relation">The relation that is read.</param>
/// <remarks>
/// <para>
/// A view that selects every column with <c>*</c> reads each column the relation had when the
/// view was made. A view that names the relation and no longer works, because something it
/// names is gone, is listed as reading nothing: what it reads cannot be told.
/// </para>
/// <para>
/// The answer is empty when nothing reads the relation, and when the relation does not exist.
/// </para>
/// </remarks>
public sealed record GetViewColumnReadsQuery(SqlObjectName Relation) : ISqlQuery<IReadOnlyList<SqlViewColumnRead>>;

/// <summary>That a view reads a column of a relation.</summary>
/// <param name="View">The view.</param>
/// <param name="Column">The column of the relation it reads.</param>
public sealed record SqlViewColumnRead(SqlObjectName View, SqlColumnName Column);
