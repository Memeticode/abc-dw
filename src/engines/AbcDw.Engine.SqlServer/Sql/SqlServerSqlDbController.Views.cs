namespace AbcDw.Engine.SqlServer;

// Views, and describing queries.
public sealed partial class SqlServerSqlDbController
{
    protected override Task CreateOrReplaceViewAsync(SqlView view, CancellationToken cancellationToken) =>
        RunAsync($"CREATE OR ALTER VIEW {Quote(view.Name)}{BodyStart}{view.Definition}", cancellationToken);

    protected override async Task<SqlView?> GetViewAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var definition = await GetDefinitionAsync(name, ViewTypes, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        return new SqlView
        {
            Name = name,
            Definition = Body(definition, "", ""),
            Columns = await GetColumnsAsync(name, ViewTypes, cancellationToken),
        };
    }

    protected override Task<List<SqlObjectName>> GetViewDependenciesAsync(
        SqlObjectName view, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT DISTINCT rs.name, ro.name
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects v ON v.object_id = d.referencing_id
            JOIN sys.schemas vs ON vs.schema_id = v.schema_id
            JOIN sys.objects ro ON ro.object_id = d.referenced_id
            JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
            WHERE vs.name = @schema AND v.name = @name AND v.type = 'V'
            ORDER BY rs.name, ro.name
            """,
            reader => new SqlObjectName(reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            ("schema", view.Schema),
            ("name", view.Name));
    }

    // The views that name the relation are found first, as GetColumnReadersAsync finds them,
    // and each is then asked whether what it reads is this relation.
    protected override async Task<List<SqlObjectName>> GetReadingViewsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var readers = new List<SqlObjectName>();
        foreach (var view in await GetViewsNamingAsync(relation, cancellationToken))
        {
            if (await ReadsAsync(view, relation, cancellationToken))
            {
                readers.Add(view);
            }
        }

        return readers;
    }

    private async Task<bool> ReadsAsync(SqlObjectName view, SqlObjectName relation, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await ReadAsync(
                """
                SELECT TOP (1) 1
                FROM sys.dm_sql_referenced_entities(QUOTENAME(@viewSchema) + N'.' + QUOTENAME(@viewName), N'OBJECT') r
                WHERE r.referenced_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
                """,
                reader => reader.GetInt32(0),
                cancellationToken,
                ("viewSchema", view.Schema),
                ("viewName", view.Name),
                ("schema", relation.Schema),
                ("name", relation.Name));
            return rows.Count > 0;
        }
        catch (Microsoft.Data.SqlClient.SqlException e) when (e.Class == StatementIsWrongClass)
        {
            // The view no longer works, for example because the relation it names is gone,
            // and SQL Server says what is wrong with it instead of what it reads. All that is
            // known is that it names the relation, so it counts as reading it.
            return true;
        }
    }

    protected override async Task<IReadOnlyList<SqlColumn>> GetQueryColumnsAsync(
        string sql, CancellationToken cancellationToken)
    {
        // SQL Server describes a statement's result without running it. A statement that is
        // not valid comes back as one row carrying the error.
        var described = await ReadAsync(
            """
            SELECT name, system_type_name, is_nullable, error_message
            FROM sys.dm_exec_describe_first_result_set(@sql, NULL, 0)
            WHERE is_hidden = 0 OR error_message IS NOT NULL
            ORDER BY column_ordinal
            """,
            reader => (
                Name: reader.IsDBNull(0) ? null : reader.GetString(0),
                Type: reader.IsDBNull(1) ? null : reader.GetString(1),
                IsNullable: reader.IsDBNull(2) || reader.GetBoolean(2),
                Error: reader.IsDBNull(3) ? null : reader.GetString(3)),
            cancellationToken,
            ("sql", sql.Trim().TrimEnd(';')));

        var columns = new List<SqlColumn>();
        foreach (var column in described)
        {
            if (column.Error is not null)
            {
                throw new InvalidOperationException($"The query is not valid: {column.Error}");
            }

            if (string.IsNullOrEmpty(column.Name) || column.Type is null)
            {
                throw new InvalidOperationException(
                    "The query is not valid: every column needs a name. Give computed columns an alias.");
            }

            // The type arrives with its size, such as decimal(38,10) or nvarchar(max).
            var baseType = column.Type.Split('(')[0];
            columns.Add(new SqlColumn
            {
                Name = new SqlColumnName(column.Name),
                DataKind = DataKindOf(baseType, $"Query column '{column.Name}'"),
                IsNullable = column.IsNullable,
            });
        }

        if (columns.Count == 0)
        {
            throw new InvalidOperationException("The query is not valid: it returns no columns.");
        }

        return columns;
    }
}
