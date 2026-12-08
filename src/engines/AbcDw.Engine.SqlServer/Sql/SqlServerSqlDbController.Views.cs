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

    // SQL Server keeps what a view names, and the object each name stands for when it can
    // tell. It cannot for a name outside the database, for a name that was written without
    // its schema, and for something that has been dropped since, which it allows.
    //
    // It keeps all of that in one place for every view, so read the ordinary way this waits
    // for whatever another connection is in the middle of creating. A batch that has just
    // created the view it asks about would then wait for another such batch while that one
    // waits for it, and one of the two would be stopped. So what the view names is read
    // without waiting. Only the rows of this one view are taken, and those are either
    // settled or the batch's own.
    protected override async Task<List<SqlObjectName>> GetViewDependenciesAsync(
        SqlObjectName view, CancellationToken cancellationToken)
    {
        var named = await ReadAsync(
            """
            SELECT DISTINCT
                   CASE WHEN d.referenced_database_name <> DB_NAME() OR d.referenced_server_name IS NOT NULL
                        THEN CONCAT(d.referenced_server_name + N'.', d.referenced_database_name + N'.',
                                    d.referenced_schema_name, N'.', d.referenced_entity_name) END,
                   COALESCE(rs.name, d.referenced_schema_name),
                   COALESCE(ro.name, d.referenced_entity_name)
            FROM sys.sql_expression_dependencies d WITH (NOLOCK)
            JOIN sys.objects v WITH (NOLOCK) ON v.object_id = d.referencing_id
            JOIN sys.schemas vs WITH (NOLOCK) ON vs.schema_id = v.schema_id
            LEFT JOIN sys.objects ro WITH (NOLOCK) ON ro.object_id = d.referenced_id
            LEFT JOIN sys.schemas rs WITH (NOLOCK) ON rs.schema_id = ro.schema_id
            WHERE vs.name = @schema AND v.name = @name AND v.type = 'V' AND d.referenced_class = 1
            ORDER BY 2, 3
            """,
            reader => (
                Outside: reader.IsDBNull(0) ? null : reader.GetString(0),
                Schema: reader.IsDBNull(1) ? null : reader.GetString(1),
                Name: reader.GetString(2)),
            cancellationToken,
            ("schema", view.Schema),
            ("name", view.Name));

        if (named.FirstOrDefault(each => each.Outside is not null).Outside is { } outside)
        {
            throw new NotSupportedException(
                $"{outside} is outside this database, so what a view reads there cannot be told.");
        }

        if (named.FirstOrDefault(each => each.Schema is null) is { Name: not null } bare)
        {
            throw new NotSupportedException(
                $"{bare.Name} is named without its schema, so which object a view means by it cannot be told.");
        }

        return named.Select(each => new SqlObjectName(each.Schema!, each.Name)).ToList();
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

    // SQL Server describes a statement's result without running it: the type of each column
    // with its size, also where the column is computed, and whether it can be null. A
    // statement that is not valid comes back as one row carrying the error. Of text that
    // holds more than one statement, the first is described and none is run.
    protected override async Task<List<SqlCatalogColumn>> DescribeQueryAsync(
        string sql, CancellationToken cancellationToken)
    {
        // max_length is in bytes, two for each character of nvarchar and nchar, and -1 for an
        // unbounded column.
        var described = await ReadAsync(
            """
            SELECT name, TYPE_NAME(system_type_id), is_nullable, error_message,
                   CAST(max_length AS int), CAST(precision AS int), CAST(scale AS int)
            FROM sys.dm_exec_describe_first_result_set(@sql, NULL, 0)
            WHERE is_hidden = 0 OR error_message IS NOT NULL
            ORDER BY column_ordinal
            """,
            reader => (
                Name: reader.IsDBNull(0) ? "" : reader.GetString(0),
                Type: reader.IsDBNull(1) ? null : reader.GetString(1),
                IsNullable: reader.IsDBNull(2) || reader.GetBoolean(2),
                Error: reader.IsDBNull(3) ? null : reader.GetString(3),
                MaxLength: reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                Precision: reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                Scale: reader.IsDBNull(6) ? 0 : reader.GetInt32(6)),
            cancellationToken,
            ("sql", sql.Trim().TrimEnd(';')));

        var columns = new List<SqlCatalogColumn>();
        foreach (var column in described)
        {
            if (column.Error is not null || column.Type is null)
            {
                throw new InvalidOperationException(
                    $"The query is not valid: {column.Error ?? "the type of one of its columns cannot be told."}");
            }

            var isDecimal = column.Type is "decimal" or "numeric" or "money" or "smallmoney";
            columns.Add(new SqlCatalogColumn(
                column.Name,
                column.Type,
                column.IsNullable,
                MaxLength: column.Type switch
                {
                    "nvarchar" or "nchar" when column.MaxLength > 0 => column.MaxLength / 2,
                    "varchar" or "char" when column.MaxLength > 0 => column.MaxLength,
                    _ => null,
                },
                Precision: isDecimal ? column.Precision : null,
                Scale: isDecimal ? column.Scale : null));
        }

        return columns;
    }
}
