namespace AbcDw;

/// <summary>
/// The tables that record the connections, the data sources, the database each linked source
/// reads, their datasets, the columns of each dataset, every revision of the comments users
/// gave those columns, and every revision of the descriptions of the sources and the datasets,
/// in the <see cref="Schema"/> schema, and how a row of each is written and read.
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
    public static readonly SqlObjectName ColumnComments = new(Schema, "dataset_column_comment");
    public static readonly SqlObjectName SourceDescriptions = new(Schema, "data_source_description");
    public static readonly SqlObjectName DatasetDescriptions = new(Schema, "dataset_description");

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
    private static readonly SqlColumnName DataKind = new("data_kind");
    private static readonly SqlColumnName IsNullable = new("is_nullable");
    private static readonly SqlColumnName MaxLength = new("max_length");
    private static readonly SqlColumnName Precision = new("precision");
    private static readonly SqlColumnName Scale = new("scale");
    private static readonly SqlColumnName Reading = new("reading");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Server = new("server");
    private static readonly SqlColumnName Port = new("port");
    private static readonly SqlColumnName DatabaseName = new("database_name");
    private static readonly SqlColumnName Login = new("login");
    private static readonly SqlColumnName Encryption = new("encryption");
    private static readonly SqlColumnName PasswordSecret = new("password_secret");
    private static readonly SqlColumnName ConnectionId = new("connection_id");
    private static readonly SqlColumnName ColumnName = new("column_name");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName ColumnComment = new("column_comment");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Description = new("description");

    private static readonly SqlColumnName[] ColumnCommentNames =
        [SourceId, DatasetId, ColumnName, Revision, ColumnComment, ChangedAt, ChangedBy, Comment];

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

                // How the connection is encrypted. A connection that was recorded before this
                // was kept has none, and is as a connection was then: encrypted when the
                // server offers it.
                Text(Encryption, 20, isNullable: true),

                // The name of the secret the connection signs in with, for one that names a
                // secret. The password itself is not here, whichever way it was given.
                Text(PasswordSecret, SecretRules.MaxNameLength, isNullable: true),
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
                Text(DataKind, 40),
                new SqlColumn { Name = IsNullable, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = MaxLength, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Precision, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Scale, DataKind = SqlDataKind.Int32 },

                // How the dataset reads the column, when that is not as what its relation keeps it as.
                Text(Reading, 40, isNullable: true),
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

        // The comments users gave the columns of datasets, every revision of each: what it said
        // from then on, or null when it was taken away, who gave it, when, and why. A revision
        // is never changed. The comment a source keeps with a column is not here: it is read
        // where the rows are.
        new SqlTable
        {
            Name = ColumnComments,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(ColumnName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(ColumnComment, SqlColumnRules.MaxCommentLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [SourceId, DatasetId, ColumnName, Revision],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_dataset_column_comment_dataset_column",
                    Columns = [SourceId, DatasetId, ColumnName],
                    ReferencedTable = DatasetColumns,
                    ReferencedColumns = [SourceId, DatasetId, Name],
                },
            ],
        },

        // Every revision of the description of each data source, and then of each dataset: what
        // it said from then on, or null when it was taken away, who changed it, when, and why. A
        // revision is never changed. The comment a source keeps with the relation behind a
        // dataset is not here: it is read where the rows are.
        new SqlTable
        {
            Name = SourceDescriptions,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Description, DescriptionRules.MaxLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [SourceId, Revision],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_data_source_description_data_source",
                    Columns = [SourceId],
                    ReferencedTable = Sources,
                    ReferencedColumns = [Id],
                },
            ],
        },
        new SqlTable
        {
            Name = DatasetDescriptions,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Description, DescriptionRules.MaxLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [SourceId, DatasetId, Revision],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_dataset_description_dataset",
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
        [Id, Kind, Server, Port, DatabaseName, Login, CreatedAt, CreatedBy, Encryption, PasswordSecret],
        [[
            connection.Id,
            connection.Kind.ToString(),
            connection.Server,
            connection.Port,
            connection.Database,
            connection.Login,
            DateTimeOffset.UtcNow,
            context?.User,
            connection.Encryption.ToString(),
            connection.PasswordSecret,
        ]]);

    /// <summary>The command that records where a connection goes now. Its ID and kind stay as they are.</summary>
    public static UpdateRowsCommand Update(DataConnection connection) => new(
        Connections,
        [
            new SqlColumnValue(Server, connection.Server),
            new SqlColumnValue(Port, connection.Port),
            new SqlColumnValue(DatabaseName, connection.Database),
            new SqlColumnValue(Login, connection.Login),
            new SqlColumnValue(Encryption, connection.Encryption.ToString()),
            new SqlColumnValue(PasswordSecret, connection.PasswordSecret),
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
                column.Name.Name,
                position,
                column.DataKind.ToString(),
                column.IsNullable,
                column.MaxLength,
                column.Precision,
                column.Scale,
                dataset.Readings.TryGetValue(column.Name, out var reading) ? reading.ToString() : null,
            ])
            .ToArray();

        // One command takes a limited number of rows, and a relation can have more columns than that.
        foreach (var chunk in rows.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                DatasetColumns,
                [SourceId, DatasetId, Name, Position, DataKind, IsNullable, MaxLength, Precision, Scale, Reading],
                chunk);
        }
    }

    /// <summary>
    /// The commands that remove the record of a data source: every revision of its description,
    /// the database it reads, then the source.
    /// </summary>
    public static IEnumerable<ISqlCommand> DeleteSource(string id)
    {
        yield return new DeleteRowsCommand(SourceDescriptions) { Filters = [Is(SourceId, id)] };
        yield return new DeleteRowsCommand(SourceDatabases) { Filters = [Is(SourceId, id)] };
        yield return new DeleteRowsCommand(Sources)
        {
            Filters = [Is(Id, id)],
            ExpectedRowCount = 1,
        };
    }

    /// <summary>
    /// The command that records a revision of the comment users gave a column of a dataset. It
    /// fails when the column has a revision of that number already, which is what keeps two
    /// changes that are made at the same moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(SourceDatasetColumnComment revision) => new(
        ColumnComments,
        ColumnCommentNames,
        [[
            revision.SourceId,
            revision.DatasetId,
            revision.Column.Name,
            revision.Revision,
            revision.Text,
            revision.ChangedAt,
            revision.ChangedBy,
            revision.Comment,
        ]]);

    /// <summary>
    /// The command that records a revision of the description of a data source, or of a
    /// dataset. It fails when there is a revision of that number already, which is what keeps
    /// two changes that are made at the same moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(DataSourceDescriptionRevision revision) => revision.DatasetId is null
        ? new(
            SourceDescriptions,
            [SourceId, Revision, Description, ChangedAt, ChangedBy, Comment],
            [[
                revision.SourceId,
                revision.Revision,
                revision.Description,
                revision.ChangedAt,
                revision.ChangedBy,
                revision.Comment,
            ]])
        : new(
            DatasetDescriptions,
            [SourceId, DatasetId, Revision, Description, ChangedAt, ChangedBy, Comment],
            [[
                revision.SourceId,
                revision.DatasetId,
                revision.Revision,
                revision.Description,
                revision.ChangedAt,
                revision.ChangedBy,
                revision.Comment,
            ]]);

    /// <summary>
    /// The commands that remove the record of a dataset: every revision of its description and
    /// of the comments users gave its columns, then its columns, then the dataset.
    /// </summary>
    public static IEnumerable<ISqlCommand> DeleteDataset(string sourceId, string id)
    {
        yield return new DeleteRowsCommand(DatasetDescriptions) { Filters = DescriptionsOf(sourceId, id) };
        yield return new DeleteRowsCommand(ColumnComments) { Filters = CommentsOf(sourceId, id) };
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

    /// <summary>The filter that finds one connection.</summary>
    public static SqlFilter[] ConnectionIs(string id) => [Is(Id, id)];

    public static DataConnection ToConnection(RegistryRow row) => new()
    {
        Id = row.Text(Id),
        Kind = Enum.Parse<SqlLinkKind>(row.Text(Kind)),
        Server = row.Text(Server),
        Port = (int)row[Port]!,
        Database = row.Text(DatabaseName),
        Login = row.Text(Login),
        Encryption = Enum.TryParse<SqlLinkEncryption>((string?)row[Encryption], out var encryption)
            ? encryption
            : SqlLinkEncryption.Prefer,
        PasswordSecret = (string?)row[PasswordSecret],
    };

    /// <summary>The filter that finds one data source.</summary>
    public static SqlFilter[] SourceIs(string id) => [Is(Id, id)];

    /// <summary>
    /// The filter that finds what belongs to one data source in a table that has a column for
    /// it: its datasets, their columns, or the revisions of its description or of theirs.
    /// </summary>
    public static SqlFilter[] OfSource(string sourceId) => [Is(SourceId, sourceId)];

    /// <summary>The filter that finds one dataset.</summary>
    public static SqlFilter[] DatasetIs(string sourceId, string id) => [Is(SourceId, sourceId), Is(Id, id)];

    /// <summary>The filter that finds the columns of one dataset.</summary>
    public static SqlFilter[] ColumnsOf(string sourceId, string datasetId) => [Is(SourceId, sourceId), Is(DatasetId, datasetId)];

    /// <summary>The order the columns of a dataset are read in: dataset by dataset, in the order they were registered.</summary>
    public static SqlSort[] ColumnOrder { get; } = [new(SourceId), new(DatasetId), new(Position)];

    /// <summary>The filter that finds the revisions of the comments on the columns of one dataset.</summary>
    public static SqlFilter[] CommentsOf(string sourceId, string datasetId) =>
        [Is(SourceId, sourceId), Is(DatasetId, datasetId)];

    /// <summary>The filter that finds the revisions of the comment on one column of a dataset.</summary>
    public static SqlFilter[] CommentsOf(string sourceId, string datasetId, SqlColumnName column) =>
        [.. CommentsOf(sourceId, datasetId), Is(ColumnName, column.Name)];

    /// <summary>The revision a row of the column comment table records.</summary>
    public static SourceDatasetColumnComment ToColumnComment(RegistryRow row) => new(
        row.Text(SourceId),
        row.Text(DatasetId),
        new SqlColumnName(row.Text(ColumnName)),
        (int)row[Revision]!,
        (string?)row[ColumnComment],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The filter that finds the revisions of the description of one dataset.</summary>
    public static SqlFilter[] DescriptionsOf(string sourceId, string datasetId) =>
        [Is(SourceId, sourceId), Is(DatasetId, datasetId)];

    /// <summary>The revision a row of the data source description table records.</summary>
    public static DataSourceDescriptionRevision ToSourceDescription(RegistryRow row) => new(
        row.Text(SourceId),
        null,
        (int)row[Revision]!,
        (string?)row[Description],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The revision a row of the dataset description table records.</summary>
    public static DataSourceDescriptionRevision ToDatasetDescription(RegistryRow row) => new(
        row.Text(SourceId),
        row.Text(DatasetId),
        (int)row[Revision]!,
        (string?)row[Description],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The filter that finds the rows that say which database the sources on one connection read.</summary>
    public static SqlFilter[] OnConnection(string connectionId) => [Is(ConnectionId, connectionId)];

    /// <summary>
    /// The data sources that rows of the data source table record, each with the connection
    /// and database that a row of the source database table gives it, when there is one, the
    /// connection and directory that a row of the source directory table of
    /// <see cref="FileSourceRegistry"/> gives it, when there is one, and the description the
    /// latest of its rows of the source description table gives it.
    /// </summary>
    public static IEnumerable<DataSource> ToSources(
        IEnumerable<RegistryRow> sources,
        IEnumerable<RegistryRow> databases,
        IEnumerable<RegistryRow> descriptions,
        IEnumerable<RegistryRow> directories)
    {
        var databaseOf = databases.ToDictionary(row => row.Text(SourceId));
        var directoryOf = directories.Select(FileSourceRegistry.ToSourceDirectory).ToDictionary(row => row.SourceId);
        var descriptionsOf = descriptions.Select(ToSourceDescription).ToLookup(revision => revision.SourceId);
        return sources.Select(row =>
        {
            var id = row.Text(Id);
            var database = databaseOf.GetValueOrDefault(id);
            var isDirectory = directoryOf.TryGetValue(id, out var directory);
            return new DataSource
            {
                Id = id,
                ConnectionId = database?.Text(ConnectionId),
                Database = database?.Text(DatabaseName),
                DirectoryConnectionId = isDirectory ? directory.ConnectionId : null,
                Directory = isDirectory ? directory.Directory : null,
                Description = DataSourceDescriptionRevision.CurrentOf(descriptionsOf[id]),
            };
        });
    }

    /// <summary>
    /// Whether a row of the data source table records a source that is a directory, whose
    /// directory a row of the source directory table of <see cref="FileSourceRegistry"/> says.
    /// </summary>
    public static bool IsDirectory(RegistryRow source) => source.Text(Type) == nameof(DataSourceType.Directory);

    /// <summary>The source a row of the source database table belongs to, and the database it reads.</summary>
    public static (string SourceId, string Database) ToSourceDatabase(RegistryRow row) =>
        (row.Text(SourceId), row.Text(DatabaseName));

    /// <summary>
    /// The dataset a row of the dataset table records, with the columns that belong to it and
    /// the description the latest of the revisions of its description gives it.
    /// </summary>
    /// <param name="row">The row of the dataset table.</param>
    /// <param name="columns">Its rows of the dataset column table.</param>
    /// <param name="descriptions">Its rows of the dataset description table, or none where its description is not wanted.</param>
    public static SourceDataset ToDataset(
        RegistryRow row, IEnumerable<RegistryRow> columns, IEnumerable<RegistryRow> descriptions)
    {
        var read = columns.ToArray();
        return new SourceDataset
        {
            SourceId = row.Text(SourceId),
            Id = row.Text(Id),
            BackingRelation = new SqlObjectName(row.Text(BackingSchema), row.Text(BackingName)),
            Columns = read.Select(ToColumn).ToArray(),
            Readings = read
                .Where(column => column[Reading] is not null)
                .ToDictionary(
                    column => new SqlColumnName(column.Text(Name)),
                    column => Enum.Parse<SqlColumnReading>(column.Text(Reading))),
            Description = DataSourceDescriptionRevision.CurrentOf(descriptions.Select(ToDatasetDescription)),
        };
    }

    /// <summary>
    /// The dataset a row of the dataset table records, without its columns, with the
    /// description the latest of its rows of the dataset description table gives it.
    /// </summary>
    public static SourceDatasetName ToDatasetName(RegistryRow row, IEnumerable<RegistryRow> descriptions) => new(
        row.Text(SourceId),
        row.Text(Id),
        new SqlObjectName(row.Text(BackingSchema), row.Text(BackingName)),
        DataSourceDescriptionRevision.CurrentOf(descriptions.Select(ToDatasetDescription)));

    /// <summary>The source and dataset a row of the dataset table records.</summary>
    public static (string SourceId, string DatasetId) KeyOf(RegistryRow dataset) => (dataset.Text(SourceId), dataset.Text(Id));

    /// <summary>The source and dataset a row of the dataset column table, or of the dataset description table, belongs to.</summary>
    public static (string SourceId, string DatasetId) DatasetOf(RegistryRow column) => (column.Text(SourceId), column.Text(DatasetId));

    private static SqlColumn ToColumn(RegistryRow row) => new()
    {
        Name = new SqlColumnName(row.Text(Name)),
        DataKind = Enum.Parse<SqlDataKind>(row.Text(DataKind)),
        IsNullable = (bool)row[IsNullable]!,
        MaxLength = (int?)row[MaxLength],
        Precision = (int?)row[Precision],
        Scale = (int?)row[Scale],
    };

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);
}
