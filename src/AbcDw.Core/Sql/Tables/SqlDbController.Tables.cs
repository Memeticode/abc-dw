namespace AbcDw;

// Creating and reading tables. Changing one is in SqlDbController.AlterTable.cs.
public abstract partial class SqlDbController
{
    /// <summary>A column as the system catalog describes it, before its type is mapped to a data kind.</summary>
    /// <param name="Name">The column's name.</param>
    /// <param name="TypeName">The engine's name for the column's type.</param>
    /// <param name="IsNullable">Whether the column allows null.</param>
    /// <param name="IsIdentity">Whether the column is an identity column of a table.</param>
    /// <param name="IdentitySeed">The number the first row got or gets, when the column is an identity column of a table.</param>
    /// <param name="IdentityIncrement">How much further on each row's number is, when the column is an identity column of a table.</param>
    /// <param name="MaxLength">The most characters the column holds, when it is a table's text column with such a limit.</param>
    /// <param name="Precision">How many digits the column holds, when it is a table's decimal column with such a limit.</param>
    /// <param name="Scale">How many of those digits are after the decimal point.</param>
    /// <param name="Comment">
    /// What the column holds, when it is a table's column that was given a comment. The columns
    /// of a relation at the other end of a link report it whatever kind of relation it is.
    /// </param>
    /// <param name="ShownTypeName">
    /// The type as it is shown, when that is not <paramref name="TypeName"/>: a column at the
    /// other end of a link to another kind of server is mapped by the name this engine has for
    /// the type it is read as, and shown with the name the other server has for its own.
    /// </param>
    /// <param name="WhyUnusable">
    /// Why the column cannot be used, in a sentence, when the engine knows a better reason than
    /// that no data kind represents its type: what the database lacks to read it, for one.
    /// </param>
    /// <param name="Readings">The other ways the column can be read, or null when there are none.</param>
    /// <param name="ComparesExactly">
    /// For a column of text: whether the database itself compares it character for character,
    /// capitals and spaces at the end counting. False unless the engine says so.
    /// </param>
    /// <param name="Collation">
    /// For a column of text: what the database compares and orders it by, as the engine tells
    /// one such rule from another. Null for any other column, where the engine does not say,
    /// and for a rule that gives way to any other in a comparison.
    /// </param>
    /// <remarks>
    /// Everything after <paramref name="IsNullable"/> is reported for the columns of tables
    /// only, and the three sizes for the columns of a query as well. Engines disagree on what
    /// a view's column says about them.
    /// </remarks>
    protected sealed record SqlCatalogColumn(
        string Name,
        string TypeName,
        bool IsNullable,
        bool IsIdentity = false,
        long? IdentitySeed = null,
        long? IdentityIncrement = null,
        int? MaxLength = null,
        int? Precision = null,
        int? Scale = null,
        string? Comment = null,
        string? ShownTypeName = null,
        string? WhyUnusable = null,
        IReadOnlyList<SqlColumnReading>? Readings = null,
        bool ComparesExactly = false,
        string? Collation = null);

    /// <summary>Maps one of the engine's type names, as its system catalog gives it, to a data kind.</summary>
    /// <param name="typeName">The type name, for example <c>int4</c> or <c>nvarchar</c>.</param>
    /// <param name="owner">What has this type, for the error message.</param>
    /// <exception cref="NotSupportedException">No data kind represents the type.</exception>
    protected abstract SqlDataKind DataKindOf(string typeName, string owner);

    protected SqlColumn ToColumn(SqlObjectName owner, SqlCatalogColumn column)
    {
        var kind = DataKindOf(column.TypeName, $"Column {Label(owner)}.{column.Name}");
        return new SqlColumn
        {
            Name = new SqlColumnName(column.Name),
            DataKind = kind,
            IsNullable = column.IsNullable,
            IsIdentity = column.IsIdentity,
            IdentitySeed = column.IsIdentity ? column.IdentitySeed : null,
            IdentityIncrement = column.IsIdentity ? column.IdentityIncrement : null,
            MaxLength = kind is SqlDataKind.String ? column.MaxLength : null,
            Precision = kind is SqlDataKind.Decimal ? column.Precision : null,
            Scale = kind is SqlDataKind.Decimal ? column.Scale : null,

            // A comment that says nothing, which another tool could have left, is none.
            Comment = string.IsNullOrWhiteSpace(column.Comment) ? null : column.Comment,
        };
    }

    /// <summary>
    /// The statement that gives a column of a table a comment, in place of any it has, or that
    /// takes its comment away when <paramref name="comment"/> is null. It is the only
    /// statement that touches a comment: a statement that creates or alters a table leaves
    /// them alone.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="column">The column, by the name it has when the statement runs.</param>
    /// <param name="comment">The comment, which follows <see cref="SqlColumnRules"/>, or null.</param>
    protected abstract string ColumnCommentSql(SqlObjectName table, SqlColumnName column, string? comment);

    /// <summary>
    /// The statement that gives a table a comment, in place of any it has, or that takes its
    /// comment away when <paramref name="comment"/> is null. Like a column's comment, it is
    /// touched by no other statement.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="comment">The comment, which follows the rules <see cref="SqlTable.Comment"/> lists, or null.</param>
    protected abstract string TableCommentSql(SqlObjectName table, string? comment);

    /// <summary>
    /// The comments of the tables of a schema, or of the one table named, each with the name of
    /// its table, in any order. A table with no comment is not there; one whose comment says
    /// nothing may be.
    /// </summary>
    /// <param name="schema">The schema.</param>
    /// <param name="table">The name of the one table to read the comment of, or null for every table of the schema.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    protected abstract Task<List<(string Table, string Comment)>> GetTableCommentsAsync(
        string schema, string? table, CancellationToken cancellationToken);

    /// <summary>The tables of a schema, in any order. Empty when the schema does not exist.</summary>
    protected abstract Task<List<SqlObjectName>> GetTableNamesAsync(string schema, CancellationToken cancellationToken);

    /// <summary>The columns of a table in table order. Empty when the table does not exist.</summary>
    protected abstract Task<List<SqlColumn>> GetTableColumnsAsync(
        SqlObjectName table, CancellationToken cancellationToken);

    /// <summary>The key columns of a table in key order. Empty for a view or a table with no key.</summary>
    protected abstract Task<List<SqlColumnName>> GetKeyColumnsAsync(
        SqlObjectName name, CancellationToken cancellationToken);

    private async Task CreateTableAsync(SqlTable table, CancellationToken cancellationToken)
    {
        if (table.Columns.Count == 0)
        {
            throw new ArgumentException($"Table {Label(table.Name)} has no columns.");
        }

        if (table.Checks.Count > 0)
        {
            throw new ArgumentException(
                $"Table {Label(table.Name)} is created without checks. They are added to it once it exists.");
        }

        SqlColumnRules.CheckComment($"Table {Label(table.Name)}", table.Comment);
        SqlColumnRules.Check(table);
        SqlIndexRules.Check(table);
        SqlForeignKeyRules.Check(table);

        // Writing the statements checks every name in the table, so a name that is not safe
        // is refused before the database is asked anything.
        _ = CreateTableStatements(table);

        await CheckIndexNamesAsync(table.Name, table.Indexes, cancellationToken);
        await CheckForeignKeyNamesAsync(table.Name, table.ForeignKeys, cancellationToken);

        // How long a text column of a foreign key can be depends on the column it refers to.
        // So the tables that are referred to are read first, the columns are given their
        // sizes, and the foreign keys are checked against the table as it is going to be.
        var referenced = await GetReferencedTablesAsync(table, cancellationToken);
        var sized = new SqlTable
        {
            Name = table.Name,
            Columns = SqlColumnRules.Sized(table, name => referenced.GetValueOrDefault(name)),
            KeyColumns = table.KeyColumns,
            Indexes = table.Indexes,
            ForeignKeys = table.ForeignKeys,
            Comment = table.Comment,
        };
        await CheckForeignKeysAsync(sized, referenced, cancellationToken);
        await RunInTransactionAsync(CreateTableStatements(sized), cancellationToken);
    }

    /// <summary>
    /// The statements that create a table, then give it and its columns their comments, then
    /// create each of its indexes.
    /// </summary>
    private List<string> CreateTableStatements(SqlTable table)
    {
        var indexed = SqlColumnRules.IndexedColumns(table);
        var parts = table.Columns
            .Select(column => Dialect.ColumnSql(
                column, table.KeyColumns.Contains(column.Name), indexed.Contains(column.Name)))
            .ToList();

        if (table.KeyColumns.Count > 0)
        {
            parts.Add($"PRIMARY KEY ({string.Join(", ", table.KeyColumns.Select(Quote))})");
        }

        parts.AddRange(table.ForeignKeys.Select(ForeignKeySql));

        var statements = new List<string> { $"CREATE TABLE {Quote(table.Name)} ({string.Join(", ", parts)})" };
        if (table.Comment is not null)
        {
            statements.Add(TableCommentSql(table.Name, table.Comment));
        }

        statements.AddRange(table.Columns
            .Where(column => column.Comment is not null)
            .Select(column => ColumnCommentSql(table.Name, column.Name, column.Comment)));
        statements.AddRange(table.Indexes.Select(index => CreateIndexSql(table.Name, index)));
        return statements;
    }

    protected async Task<SqlTable?> GetTableAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        if (!await ObjectExistsAsync(name, SqlObjectKind.Table, cancellationToken))
        {
            return null;
        }

        return new SqlTable
        {
            Name = name,
            Columns = await GetTableColumnsAsync(name, cancellationToken),
            KeyColumns = await GetKeyColumnsAsync(name, cancellationToken),
            Indexes = await GetIndexesAsync(name, cancellationToken),
            ForeignKeys = await GetForeignKeysAsync(name, cancellationToken),
            Checks = await GetChecksAsync(name, cancellationToken),
            Comment = (await GetCommentsAsync(name.Schema, name.Name, cancellationToken)).GetValueOrDefault(name.Name),
        };
    }

    /// <summary>
    /// The comments of the tables of a schema, or of the one table named, by table name,
    /// leaving out a comment that says nothing, which another tool could have left.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> GetCommentsAsync(
        string schema, string? table, CancellationToken cancellationToken) =>
        (await GetTableCommentsAsync(schema, table, cancellationToken))
            .Where(comment => !string.IsNullOrWhiteSpace(comment.Comment))
            .ToDictionary(comment => comment.Table, comment => comment.Comment, StringComparer.Ordinal);

    private async Task SetTableCommentAsync(SetTableCommentCommand command, CancellationToken cancellationToken)
    {
        var label = Label(command.Table);
        SqlColumnRules.CheckComment($"Table {label}", command.Comment);

        // Writing the statement checks the table's name, so a name that is not safe is refused
        // before the database is asked anything.
        var statement = TableCommentSql(command.Table, command.Comment);
        if (!await ObjectExistsAsync(command.Table, SqlObjectKind.Table, cancellationToken))
        {
            throw new InvalidOperationException($"Cannot give table {label} a comment because it does not exist.");
        }

        await RunAsync(statement, cancellationToken);
    }
}
