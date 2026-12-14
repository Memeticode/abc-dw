#nullable enable

using System.Collections.Generic;

namespace AbcDw;

public sealed class SqlTable : SqlObject
{
    public override SqlObjectKind Kind => SqlObjectKind.Table;

    /// <summary>Columns in table order.</summary>
    public required IReadOnlyList<SqlColumn> Columns { get; init; }

    /// <summary>The columns that uniquely identify a row, in key order. Empty when the table has no key.</summary>
    public IReadOnlyList<SqlColumnName> KeyColumns { get; init; } = [];

    /// <summary>
    /// The table's secondary indexes. <see cref="CreateIndexCommand"/> adds one to an existing table. Read from the database, they come in name order, and
    /// indexes that <see cref="SqlIndex"/> cannot describe, such as filtered ones, are left out.
    /// </summary>
    public IReadOnlyList<SqlIndex> Indexes { get; init; } = [];

    /// <summary>
    /// The table's foreign keys. <see cref="CreateForeignKeyCommand"/> adds one to an existing table. Read from the database, they come in name order, and foreign
    /// keys that <see cref="SqlForeignKey"/> cannot describe, such as deferrable ones, are left out.
    /// </summary>
    public IReadOnlyList<SqlForeignKey> ForeignKeys { get; init; } = [];

    /// <summary>
    /// The table's checks, as the database has them, in name order. Read from the database
    /// only: a table is created without any, and <see cref="CreateCheckCommand"/> adds one to
    /// it once it exists.
    /// </summary>
    public IReadOnlyList<SqlCheck> Checks { get; init; } = [];

    /// <summary>
    /// What the table holds, in the words of whoever made it, or null for none. It is kept in
    /// the database with the table, where other tools can find it too. At most
    /// <see cref="SqlColumnRules.MaxCommentLength"/> characters, and it cannot be empty or only
    /// spaces: a comment that says nothing is left out. Read from the database, one that says
    /// nothing, which another tool could have left, is none.
    /// </summary>
    /// <remarks><see cref="SetTableCommentCommand"/> gives a table that exists another comment, or takes it away.</remarks>
    public string? Comment { get; init; }
}
