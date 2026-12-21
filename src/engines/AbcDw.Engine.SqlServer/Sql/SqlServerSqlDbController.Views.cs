using System.Text.RegularExpressions;

namespace AbcDw.Engine.SqlServer;

// Views, and describing queries.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>A call that sends a query to another server, and the function's name.</summary>
    [GeneratedRegex(@"\b(OPENQUERY|OPENROWSET|OPENDATASOURCE)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex OtherServerFunction();

    protected override Task CreateOrReplaceViewAsync(SqlView view, CancellationToken cancellationToken)
    {
        var create = $"CREATE OR ALTER VIEW {Quote(view.Name)}{BodyStart}{view.Definition}";
        if (view.Owner is not { } owner)
        {
            return RunAsync(create, cancellationToken);
        }

        // A view that is made belongs to whom its schema belongs to, as the tables do, and
        // SQL Server does not ask whether whoever reads a view may read what the view reads
        // where both have one owner. Made the role's, the view has an owner of its own, and
        // it is asked of everything the view reads. A view that is altered keeps its owner.
        return RunInTransactionAsync(
            [create, $"ALTER AUTHORIZATION ON OBJECT::{Quote(view.Name)} TO {Quote(owner)}"], cancellationToken);
    }

    // CREATE VIEW has to be the first statement of a batch, so the procedure runs it as a batch of its own.
    protected override IReadOnlyList<string> CreateViewInProcedureSql(SqlView view)
    {
        var create = $"CREATE VIEW {Quote(view.Name)}{BodyStart}{view.Definition}";
        var run = $"EXEC (N'{create.Replace("'", "''", StringComparison.Ordinal)}')";
        return view.Owner is { } owner
            ? [run, $"ALTER AUTHORIZATION ON OBJECT::{Quote(view.Name)} TO {Quote(owner)}"]
            : [run];
    }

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
            Owner = await GetOwnerAsync(name, cancellationToken),
        };
    }

    /// <summary>Whom an object belongs to: the one it was given to, or else the owner of its schema.</summary>
    private async Task<string?> GetOwnerAsync(SqlObjectName name, CancellationToken cancellationToken) =>
        (await ReadAsync(
            """
            SELECT USER_NAME(COALESCE(o.principal_id, s.principal_id))
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @name
            """,
            reader => reader.IsDBNull(0) ? null : reader.GetString(0),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name))).FirstOrDefault();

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

        // A query that is sent to another server whole names nothing SQL Server keeps track of,
        // so it is looked for in the view's text.
        var definition = (await ReadAsync(
            "SELECT OBJECT_DEFINITION(OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name)))",
            reader => reader.IsDBNull(0) ? "" : reader.GetString(0),
            cancellationToken,
            ("schema", view.Schema),
            ("name", view.Name)))[0];
        if (OtherServerFunction().Match(definition) is { Success: true } sent)
        {
            throw new NotSupportedException(
                $"{sent.Groups[1].Value.ToUpperInvariant()} asks another server directly, so what a view reads there cannot be told.");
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

    protected override async Task<List<SqlViewColumnRead>> GetViewColumnReadsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var reads = new List<SqlViewColumnRead>();
        foreach (var view in await GetViewsNamingAsync(relation, cancellationToken))
        {
            try
            {
                var columns = await ReadAsync(
                    """
                    SELECT DISTINCT r.referenced_minor_name
                    FROM sys.dm_sql_referenced_entities(QUOTENAME(@viewSchema) + N'.' + QUOTENAME(@viewName), N'OBJECT') r
                    WHERE r.referenced_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
                      AND r.referenced_minor_name IS NOT NULL
                    """,
                    reader => reader.GetString(0),
                    cancellationToken,
                    ("viewSchema", view.Schema),
                    ("viewName", view.Name),
                    ("schema", relation.Schema),
                    ("name", relation.Name));
                reads.AddRange(columns.Select(column => new SqlViewColumnRead(view, new SqlColumnName(column))));
            }
            catch (Microsoft.Data.SqlClient.SqlException e) when (e.Class == StatementIsWrongClass)
            {
                // The view no longer works, and SQL Server says what is wrong with it instead of what it reads.
            }
        }

        return reads;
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
        // unbounded column. A type that is made in .NET, such as geography, has no name among
        // the system's types, and is named by what the column says it is.
        var statement = sql.Trim().TrimEnd(';');
        var described = await ReadAsync(
            """
            SELECT name, COALESCE(TYPE_NAME(system_type_id), user_type_name), is_nullable, error_message,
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
            ("sql", statement));

        var columns = new List<SqlCatalogColumn>();
        foreach (var column in described)
        {
            if (column.Error is not null)
            {
                throw SqlStatementException.Near(
                    $"The query is not valid: {ThroughLinkedServer(column.Error)}",
                    sql,
                    await FaultyLineAsync(sql, statement, cancellationToken),
                    column.Error);
            }

            if (column.Type is null)
            {
                throw new InvalidOperationException("The query is not valid: the type of one of its columns cannot be told.");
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

    // "The batch could not be analyzed because of compile errors": it follows the error that says what is wrong.
    private const int CouldNotBeAnalyzedNumber = 11501;

    /// <summary>
    /// The line of a statement at which SQL Server finds it faulty, counted from one in the
    /// statement as it was given, or null when SQL Server gives none.
    /// </summary>
    /// <remarks>
    /// The function that describes a statement says what is wrong with it but not where. The
    /// procedure that does the same raises the errors themselves, and those of the statement
    /// carry its line: one it cannot read, or a column it does not know. An error about
    /// something the statement names, such as a table that is not there, is raised from
    /// inside the procedure and has no line of the statement.
    /// </remarks>
    private async Task<int?> FaultyLineAsync(string sql, string statement, CancellationToken cancellationToken)
    {
        try
        {
            await ReadAsync("EXEC sys.sp_describe_first_result_set @sql", _ => 0, cancellationToken, ("sql", statement));
            return null;
        }
        catch (Microsoft.Data.SqlClient.SqlException e)
        {
            foreach (Microsoft.Data.SqlClient.SqlError error in e.Errors)
            {
                if (string.IsNullOrEmpty(error.Procedure) && error.Number != CouldNotBeAnalyzedNumber && error.LineNumber >= 1)
                {
                    // The blanks before the statement were not sent, and may hold lines.
                    var linesBefore = sql[..(sql.Length - sql.TrimStart().Length)].Count(c => c == '\n');
                    return error.LineNumber + linesBefore;
                }
            }

            return null;
        }
    }
}
