using System.ComponentModel.DataAnnotations;

namespace AbcDw;

/// <summary>
/// A secondary index on a table: an ordered copy of some of its columns that speeds up lookups
/// and sorts on them. The table's key is not an index in this model; see <see cref="SqlTable.KeyColumns"/>.
/// </summary>
/// <remarks>
/// The model holds only what means the same thing on every database engine: ordered key columns,
/// extra included columns, and uniqueness. <see cref="SqlIndexRules"/> lists what is allowed.
/// </remarks>
public sealed class SqlIndex
{
    /// <summary>
    /// The index identifier as authored. It must be 1 to 128 characters, start with a letter
    /// or underscore, and contain only ASCII letters, digits, and underscores.
    /// </summary>
    /// <remarks>
    /// The name must be unique among all the tables, views, and indexes of the table's schema,
    /// not just among the table's own indexes: PostgreSQL keeps them in one namespace.
    /// </remarks>
    [Required]
    [StringLength(SqlIdentifier.MaxLength, MinimumLength = 1)]
    [RegularExpression(SqlIdentifier.Pattern, ErrorMessage = SqlIdentifier.PatternErrorMessage)]
    public required string Name { get; init; }

    /// <summary>
    /// The columns the index is ordered by, most significant first. At least one is needed.
    /// Null sorts as the smallest value, as it does in <see cref="SqlSort"/>, so the index
    /// can serve a <see cref="GetRowsQuery"/> sorted the same way.
    /// </summary>
    /// <remarks>
    /// A key column can hold any kind of value except JSON. A text key column holds at most
    /// <see cref="SqlColumnRules.MaxIndexedLength"/> characters, as <see cref="SqlColumn.MaxLength"/>
    /// describes. On SQL Server, a binary one holds at most 900 bytes.
    /// </remarks>
    public required IReadOnlyList<SqlSort> KeyColumns { get; init; }

    /// <summary>
    /// Columns stored in the index without being part of its order, so a query that needs only
    /// the key and included columns can be answered from the index alone.
    /// </summary>
    public IReadOnlyList<SqlColumnName> IncludedColumns { get; init; } = [];

    /// <summary>
    /// True when no two rows may hold the same values in the key columns. Null counts as a
    /// value: two rows that both hold null in every key column are duplicates.
    /// </summary>
    public bool IsUnique { get; init; }
}
