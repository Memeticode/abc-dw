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
    /// <remarks>
    /// Everything after <paramref name="IsNullable"/> is reported for the columns of tables
    /// only. Engines disagree on what a view's column says about them.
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
        int? Scale = null);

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
        };
    }

    /// <summary>
    /// The definition of one column inside CREATE TABLE: its quoted name, its type with the
    /// column's max length or precision and scale, whether it allows null, and whether it is
    /// an identity column, with its seed and increment.
    /// </summary>
    /// <param name="column">
    /// The column. A text column that is part of the key, of an index's key, or of a foreign
    /// key always arrives with a max length.
    /// </param>
    /// <param name="isKey">True when the column is part of the table's key, which never allows null.</param>
    /// <param name="isIndexed">
    /// True when the column is part of the key, of an index's key, or of a foreign key. Some
    /// engines need such a column to have a bounded size, also when it does not hold text.
    /// </param>
    /// <remarks>
    /// An identity column counts within the whole range of its kind: it can start at any
    /// number the kind holds and goes on, up or down, until the next number is one the kind
    /// cannot hold.
    /// </remarks>
    protected abstract string ColumnSql(SqlColumn column, bool isKey, bool isIndexed);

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
        };
        await CheckForeignKeysAsync(sized, referenced, cancellationToken);
        await RunInTransactionAsync(CreateTableStatements(sized), cancellationToken);
    }

    /// <summary>The statements that create a table and then each of its indexes.</summary>
    private List<string> CreateTableStatements(SqlTable table)
    {
        var indexed = SqlColumnRules.IndexedColumns(table);
        var parts = table.Columns
            .Select(column => ColumnSql(column, table.KeyColumns.Contains(column.Name), indexed.Contains(column.Name)))
            .ToList();

        if (table.KeyColumns.Count > 0)
        {
            parts.Add($"PRIMARY KEY ({string.Join(", ", table.KeyColumns.Select(Quote))})");
        }

        parts.AddRange(table.ForeignKeys.Select(ForeignKeySql));

        var statements = new List<string> { $"CREATE TABLE {Quote(table.Name)} ({string.Join(", ", parts)})" };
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
        };
    }
}
