using System.ComponentModel.DataAnnotations;

namespace AbcDw;

/// <summary>
/// A rule that every row of a table must refer to an existing row of another table, or of the
/// same table: the values in <see cref="Columns"/> must match the values in
/// <see cref="ReferencedColumns"/> of some row in <see cref="ReferencedTable"/>.
/// </summary>
/// <remarks>
/// <para>
/// The database enforces the rule. It rejects a new or changed row that refers to a missing
/// row, and it refuses to drop a table that a foreign key still refers to. <see cref="OnDelete"/>
/// says what happens when a row that other rows refer to is deleted. A row that holds null in
/// any of <see cref="Columns"/> refers to nothing and is not checked.
/// </para>
/// <para>
/// A foreign key does not make lookups on its columns faster. Add a <see cref="SqlIndex"/> on
/// the same columns for that. <see cref="SqlForeignKeyRules"/> lists what is allowed.
/// </para>
/// </remarks>
public sealed class SqlForeignKey
{
    /// <summary>
    /// The foreign key identifier as authored. It must be 1 to 128 characters, start with a
    /// letter or underscore, and contain only ASCII letters, digits, and underscores.
    /// </summary>
    /// <remarks>
    /// The name must be unique among all the tables, views, routines, and foreign keys of the
    /// table's schema, not just among the table's own foreign keys: SQL Server keeps them in
    /// one namespace.
    /// </remarks>
    [Required]
    [StringLength(SqlIdentifier.MaxLength, MinimumLength = 1)]
    [RegularExpression(SqlIdentifier.Pattern, ErrorMessage = SqlIdentifier.PatternErrorMessage)]
    public required string Name { get; init; }

    /// <summary>The columns of this table that refer to the other table. At least one is needed.</summary>
    /// <remarks>
    /// A column can hold any kind of value except JSON. It is the same size as the column it
    /// refers to: text of the same max length, which is at most
    /// <see cref="SqlColumnRules.MaxIndexedLength"/> characters, and decimal numbers of the same
    /// precision and scale. On SQL Server, a binary column holds at most 900 bytes.
    /// </remarks>
    public required IReadOnlyList<SqlColumnName> Columns { get; init; }

    /// <summary>The table referred to. It can be the table the foreign key is on.</summary>
    public required SqlObjectName ReferencedTable { get; init; }

    /// <summary>
    /// The columns of <see cref="ReferencedTable"/> that <see cref="Columns"/> match, one for
    /// each and in the same order. Each pair must hold the same kind of value. Together they
    /// must be the referenced table's key or the key columns of one of its unique indexes.
    /// </summary>
    public required IReadOnlyList<SqlColumnName> ReferencedColumns { get; init; }

    /// <summary>
    /// What happens to the rows of this table that refer to a row of <see cref="ReferencedTable"/>
    /// when that row is deleted. By default the delete is refused.
    /// </summary>
    /// <remarks>
    /// With <see cref="SqlForeignKeyAction.Cascade"/>, deleting one row can delete rows in several
    /// tables, one foreign key after another. A delete may reach a table along one such chain
    /// only, so a table cannot cascade from itself, and its cascading foreign keys cannot lead
    /// back to the same table by different routes.
    /// </remarks>
    public SqlForeignKeyAction OnDelete { get; init; } = SqlForeignKeyAction.NoAction;
}
