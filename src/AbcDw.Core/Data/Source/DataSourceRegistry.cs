namespace AbcDw;

/// <summary>
/// The tables that record the connections, the data sources, the database each linked source
/// reads, their datasets, and the columns of each dataset, in the <see cref="Schema"/> schema,
/// and how a row of each is written and read.
/// </summary>
/// <remarks>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to registering something.
/// </remarks>
internal static class DataSourceRegistry
{
    public const string Schema = "data_source_registry";

    public static readonly SqlObjectName Connections = new(Schema, "connection");
    public static readonly SqlObjectName Sources = new(Schema, "data_source");
    public static readonly SqlObjectName SourceDatabases = new(Schema, "data_source_database");
    public static readonly SqlObjectName Datasets = new(Schema, "dataset");
    public static readonly SqlObjectName DatasetColumns = new(Schema, "dataset_column");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Type = new("type");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName SourceId = new("source_id");
    private static readonly SqlColumnName BackingSchema = new("backing_schema");
    private static readonly SqlColumnName BackingName = new("backing_name");
    private static readonly SqlColumnName DatasetId = new("dataset_id");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName BackingColumn = new("backing_column");
    private static readonly SqlColumnName DataKind = new("data_kind");
    private static readonly SqlColumnName IsNullable = new("is_nullable");
    private static readonly SqlColumnName MaxLength = new("max_length");
    private static readonly SqlColumnName Precision = new("precision");
    private static readonly SqlColumnName Scale = new("scale");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Server = new("server");
    private static readonly SqlColumnName Port = new("port");
    private static readonly SqlColumnName DatabaseName = new("database_name");
    private static readonly SqlColumnName Login = new("login");
    private static readonly SqlColumnName ConnectionId = new("connection_id");

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // A connection's password is not here: the database keeps it with the connection's link.
        new SqlTable
        {
            Name = Connections,
            Columns =
            [
                Text(Id, DataConnection.MaxIdLength),
                Text(Kind, 40),
                Text(Server, SqlLinkRules.MaxServerLength),
                new SqlColumn { Name = Port, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(DatabaseName, SqlLinkRules.MaxNameOnServerLength),
                Text(Login, SqlLinkRules.MaxNameOnServerLength),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },
        new SqlTable
        {
            Name = Sources,
            Columns =
            [
                Text(Id, DataSource.MaxIdLength),
                Text(Type, 40),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },

        // Which database a source reads, and through which connection. A source that reads
        // this database has no row here.
        new SqlTable
        {
            Name = SourceDatabases,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(ConnectionId, DataConnection.MaxIdLength),
                Text(DatabaseName, SqlLinkRules.MaxNameOnServerLength),
            ],
            KeyColumns = [SourceId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_data_source_database_data_source",
                    Columns = [SourceId],
                    ReferencedTable = Sources,
                    ReferencedColumns = [Id],
                },
                new SqlForeignKey
                {
                    Name = "fk_data_source_database_connection",
                    Columns = [ConnectionId],
                    ReferencedTable = Connections,
                    ReferencedColumns = [Id],
                },
            ],
        },
        new SqlTable
        {
            Name = Datasets,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(Id, SourceDataset.MaxIdLength),
                Text(BackingSchema, SqlIdentifier.MaxLength),
                Text(BackingName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [SourceId, Id],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_dataset_data_source",
                    Columns = [SourceId],
                    ReferencedTable = Sources,
                    ReferencedColumns = [Id],
                },
            ],
        },
        new SqlTable
        {
            Name = DatasetColumns,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(Name, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(BackingColumn, SqlIdentifier.MaxLength),
                Text(DataKind, 40),
                new SqlColumn { Name = IsNullable, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = MaxLength, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Precision, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Scale, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [SourceId, DatasetId, Name],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_dataset_column_dataset",
                    Columns = [SourceId, DatasetId],
                    ReferencedTable = Datasets,
                    ReferencedColumns = [SourceId, Id],
                },
            ],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    // Writing rows

    /// <summary>The command that records a connection.</summary>
    public static InsertRowsCommand Insert(DataConnection connection, SqlContext? context) => new(
        Connections,
        [Id, Kind, Server, Port, DatabaseName, Login, CreatedAt, CreatedBy],
        [[
            connection.Id,
            connection.Kind.ToString(),
            connection.Server,
            connection.Port,
            connection.Database,
            connection.Login,
            DateTimeOffset.UtcNow,
            context?.User,
        ]]);

    /// <summary>The command that records where a connection goes now. Its ID and kind stay as they are.</summary>
    public static UpdateRowsCommand Update(DataConnection connection) => new(
        Connections,
        [
            new SqlColumnValue(Server, connection.Server),
            new SqlColumnValue(Port, connection.Port),
            new SqlColumnValue(DatabaseName, connection.Database),
            new SqlColumnValue(Login, connection.Login),
        ])
    {
        Filters = [Is(Id, connection.Id)],
        ExpectedRowCount = 1,
    };

    /// <summary>The command that removes the record of a connection.</summary>
    public static DeleteRowsCommand DeleteConnection(string id) => new(Connections)
    {
        Filters = [Is(Id, id)],
        ExpectedRowCount = 1,
    };

    /// <summary>The commands that record a data source, and the database it reads when it is a linked one.</summary>
    public static IEnumerable<ISqlCommand> Insert(DataSource source, SqlContext? context)
    {
        yield return new InsertRowsCommand(
            Sources,
            [Id, Type, CreatedAt, CreatedBy],
            [[source.Id, source.Type.ToString(), DateTimeOffset.UtcNow, context?.User]]);
        if (source.ConnectionId is not null)
        {
            yield return new InsertRowsCommand(
                SourceDatabases,
                [SourceId, ConnectionId, DatabaseName],
                [[source.Id, source.ConnectionId, source.Database]]);
        }
    }

    /// <summary>The commands that record a dataset and its columns, the dataset first.</summary>
    public static IEnumerable<ISqlCommand> Insert(SourceDataset dataset, SqlContext? context)
    {
        yield return new InsertRowsCommand(
            Datasets,
            [SourceId, Id, BackingSchema, BackingName, CreatedAt, CreatedBy],
            [[
                dataset.SourceId,
                dataset.Id,
                dataset.BackingRelation.Schema,
                dataset.BackingRelation.Name,
                DateTimeOffset.UtcNow,
                context?.User,
            ]]);

        var rows = dataset.Columns
            .Select((column, position) => (IReadOnlyList<object?>)
            [
                dataset.SourceId,
                dataset.Id,
                column.Column.Name.Name,
                position,
                column.BackingColumn.Name,
                column.Column.DataKind.ToString(),
                column.Column.IsNullable,
                column.Column.MaxLength,
                column.Column.Precision,
                column.Column.Scale,
            ])
            .ToArray();

        // One command takes a limited number of rows, and a relation can have more columns than that.
        foreach (var chunk in rows.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                DatasetColumns,
                [SourceId, DatasetId, Name, Position, BackingColumn, DataKind, IsNullable, MaxLength, Precision, Scale],
                chunk);
        }
    }

    /// <summary>The commands that remove the record of a data source, the database it reads first.</summary>
    public static IEnumerable<ISqlCommand> DeleteSource(string id)
    {
        yield return new DeleteRowsCommand(SourceDatabases) { Filters = [Is(SourceId, id)] };
        yield return new DeleteRowsCommand(Sources)
        {
            Filters = [Is(Id, id)],
            ExpectedRowCount = 1,
        };
    }

    /// <summary>The commands that remove the record of a dataset, its columns first.</summary>
    public static IEnumerable<ISqlCommand> DeleteDataset(string sourceId, string id)
    {
        yield return new DeleteRowsCommand(DatasetColumns) { Filters = [Is(SourceId, sourceId), Is(DatasetId, id)] };
        yield return new DeleteRowsCommand(Datasets)
        {
            Filters = [Is(SourceId, sourceId), Is(Id, id)],
            ExpectedRowCount = 1,
        };
    }

    // Reading rows

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>
    /// Reads every row of a registry table that meets the filters. A query returns one page,
    /// so the pages are read one after another until there are no more.
    /// </summary>
    public static async Task<List<Row>> ReadAllAsync(
        ISqlDbController sql,
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var rows = new List<Row>();
        while (true)
        {
            var page = await sql.QueryAsync(
                new GetRowsQuery(table, GetRowsQuery.MaxLimit, rows.Count) { Filters = filters, Sorts = sorts },
                context,
                cancellationToken);
            rows.AddRange(page.Rows.Select(values => new Row(page.Columns, values)));
            if (page.Rows.Count == 0 || rows.Count >= page.TotalRowCount)
            {
                return rows;
            }
        }
    }

    /// <summary>The filter that finds one connection.</summary>
    public static SqlFilter[] ConnectionIs(string id) => [Is(Id, id)];

    public static DataConnection ToConnection(Row row) => new()
    {
        Id = row.Text(Id),
        Kind = Enum.Parse<SqlLinkKind>(row.Text(Kind)),
        Server = row.Text(Server),
        Port = (int)row[Port]!,
        Database = row.Text(DatabaseName),
        Login = row.Text(Login),
    };

    /// <summary>The filter that finds one data source.</summary>
    public static SqlFilter[] SourceIs(string id) => [Is(Id, id)];

    /// <summary>The filter that finds the datasets, or the dataset columns, of one data source.</summary>
    public static SqlFilter[] OfSource(string sourceId) => [Is(SourceId, sourceId)];

    /// <summary>The filter that finds one dataset.</summary>
    public static SqlFilter[] DatasetIs(string sourceId, string id) => [Is(SourceId, sourceId), Is(Id, id)];

    /// <summary>The filter that finds the columns of one dataset.</summary>
    public static SqlFilter[] ColumnsOf(string sourceId, string datasetId) => [Is(SourceId, sourceId), Is(DatasetId, datasetId)];

    /// <summary>The order the columns of a dataset are read in: dataset by dataset, in the order they were registered.</summary>
    public static SqlSort[] ColumnOrder { get; } = [new(SourceId), new(DatasetId), new(Position)];

    /// <summary>The filter that finds the rows that say which database the sources on one connection read.</summary>
    public static SqlFilter[] OnConnection(string connectionId) => [Is(ConnectionId, connectionId)];

    /// <summary>
    /// The data sources that rows of the data source table record, each with the connection
    /// and database that a row of the source database table gives it, when there is one.
    /// </summary>
    public static IEnumerable<DataSource> ToSources(IEnumerable<Row> sources, IEnumerable<Row> databases)
    {
        var databaseOf = databases.ToDictionary(row => row.Text(SourceId));
        return sources.Select(row =>
        {
            var database = databaseOf.GetValueOrDefault(row.Text(Id));
            return new DataSource
            {
                Id = row.Text(Id),
                ConnectionId = database?.Text(ConnectionId),
                Database = database?.Text(DatabaseName),
            };
        });
    }

    /// <summary>The source a row of the source database table belongs to, and the database it reads.</summary>
    public static (string SourceId, string Database) ToSourceDatabase(Row row) =>
        (row.Text(SourceId), row.Text(DatabaseName));

    /// <summary>The dataset a row of the dataset table records, with the columns that belong to it.</summary>
    public static SourceDataset ToDataset(Row row, IEnumerable<Row> columns) => new()
    {
        SourceId = row.Text(SourceId),
        Id = row.Text(Id),
        BackingRelation = new SqlObjectName(row.Text(BackingSchema), row.Text(BackingName)),
        Columns = columns.Select(ToColumn).ToArray(),
    };

    /// <summary>The dataset a row of the dataset table records, without its columns.</summary>
    public static SourceDatasetName ToDatasetName(Row row) => new(
        row.Text(SourceId), row.Text(Id), new SqlObjectName(row.Text(BackingSchema), row.Text(BackingName)));

    /// <summary>The source and dataset a row of the dataset table records.</summary>
    public static (string SourceId, string DatasetId) KeyOf(Row dataset) => (dataset.Text(SourceId), dataset.Text(Id));

    /// <summary>The source and dataset a row of the dataset column table belongs to.</summary>
    public static (string SourceId, string DatasetId) DatasetOf(Row column) => (column.Text(SourceId), column.Text(DatasetId));

    private static SourceDatasetColumn ToColumn(Row row) => new(
        new SqlColumn
        {
            Name = new SqlColumnName(row.Text(Name)),
            DataKind = Enum.Parse<SqlDataKind>(row.Text(DataKind)),
            IsNullable = (bool)row[IsNullable]!,
            MaxLength = (int?)row[MaxLength],
            Precision = (int?)row[Precision],
            Scale = (int?)row[Scale],
        },
        new SqlColumnName(row.Text(BackingColumn)));

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);

    /// <summary>One row of a registry table, read by column name.</summary>
    public sealed class Row(IReadOnlyList<SqlColumn> columns, IReadOnlyList<object?> values)
    {
        public object? this[SqlColumnName column]
        {
            get
            {
                for (var i = 0; i < columns.Count; i++)
                {
                    if (columns[i].Name == column)
                    {
                        return values[i];
                    }
                }

                throw new InvalidOperationException($"The registry has no column named '{column.Name}'.");
            }
        }

        public string Text(SqlColumnName column) => (string)this[column]!;
    }
}
