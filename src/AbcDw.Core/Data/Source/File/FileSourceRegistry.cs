namespace AbcDw;

/// <summary>
/// The tables that record the connections to directories, the directory of each data source
/// that is one, how the files of each dataset of such a source are read, the files a load has
/// copied, and the loads themselves, in the schema of <see cref="DataSourceRegistry"/>, and how
/// a row of each is written and read.
/// </summary>
/// <remarks>
/// The tables are AbcDw's own and are created when the database is set up. They came later
/// than the tables of <see cref="DataSourceRegistry"/> and are asked for only by what is about
/// directories, so a database that was set up before them keeps its data sources working, and
/// is set up again before a directory can be connected to.
/// </remarks>
internal static class FileSourceRegistry
{
    public static readonly SqlObjectName Connections = new(DataSourceRegistry.Schema, "directory_connection");
    public static readonly SqlObjectName SourceDirectories = new(DataSourceRegistry.Schema, "data_source_directory");
    public static readonly SqlObjectName FileSources = new(DataSourceRegistry.Schema, "file_dataset");
    public static readonly SqlObjectName FileSourceColumns = new(DataSourceRegistry.Schema, "file_dataset_column");
    public static readonly SqlObjectName Files = new(DataSourceRegistry.Schema, "dataset_file");
    public static readonly SqlObjectName Loads = new(DataSourceRegistry.Schema, "dataset_load");
    public static readonly SqlObjectName RejectedFiles = new(DataSourceRegistry.Schema, "dataset_rejected_file");
    public static readonly SqlObjectName Folders = new(DataSourceRegistry.Schema, "file_dataset_folder");
    public static readonly SqlObjectName ArchivedFiles = new(DataSourceRegistry.Schema, "dataset_archived_file");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Path = new("path");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName SourceId = new("source_id");
    private static readonly SqlColumnName ConnectionId = new("connection_id");
    private static readonly SqlColumnName DatasetId = new("dataset_id");
    private static readonly SqlColumnName Pattern = new("pattern");
    private static readonly SqlColumnName Delimiter = new("delimiter");
    private static readonly SqlColumnName Quote = new("quote");
    private static readonly SqlColumnName HasHeader = new("has_header");
    private static readonly SqlColumnName ColumnName = new("column_name");
    private static readonly SqlColumnName Header = new("header");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Size = new("size");
    private static readonly SqlColumnName ModifiedAt = new("modified_at");
    private static readonly SqlColumnName RowCount = new("row_count");
    private static readonly SqlColumnName LoadedAt = new("loaded_at");
    private static readonly SqlColumnName Load = new("load");
    private static readonly SqlColumnName Number = new("number");
    private static readonly SqlColumnName Type = new("type");
    private static readonly SqlColumnName Status = new("status");
    private static readonly SqlColumnName StartedAt = new("started_at");
    private static readonly SqlColumnName EndedAt = new("ended_at");
    private static readonly SqlColumnName FilesLoaded = new("files_loaded");
    private static readonly SqlColumnName FilesRemoved = new("files_removed");
    private static readonly SqlColumnName RowsAdded = new("rows_added");
    private static readonly SqlColumnName RowsRemoved = new("rows_removed");
    private static readonly SqlColumnName Error = new("error");
    private static readonly SqlColumnName StartedBy = new("started_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Reason = new("reason");
    private static readonly SqlColumnName ArchivePath = new("archive_path");
    private static readonly SqlColumnName RejectedPath = new("rejected_path");
    private static readonly SqlColumnName Directory = new("directory");
    private static readonly SqlColumnName ArchivedName = new("archived_name");
    private static readonly SqlColumnName ArchivedAt = new("archived_at");

    /// <summary>The tables, each after the ones its foreign keys refer to, which include tables of <see cref="DataSourceRegistry"/>.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        new SqlTable
        {
            Name = Connections,
            Columns =
            [
                Text(Id, DataConnection.MaxIdLength),
                Text(Path, DirectoryConnection.MaxPathLength),
                Moment(CreatedAt),
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },

        // Which directory a source is, under the directory of which connection.
        new SqlTable
        {
            Name = SourceDirectories,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(ConnectionId, DataConnection.MaxIdLength),
                Text(Path, AllowedDirectories.MaxRelativeLength),
            ],
            KeyColumns = [SourceId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_data_source_directory_data_source",
                    Columns = [SourceId],
                    ReferencedTable = DataSourceRegistry.Sources,
                    ReferencedColumns = [Id],
                },
                new SqlForeignKey
                {
                    Name = "fk_data_source_directory_connection",
                    Columns = [ConnectionId],
                    ReferencedTable = Connections,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // Which files are a dataset's, and how each is read.
        new SqlTable
        {
            Name = FileSources,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(Pattern, FileSource.MaxFileNameLength),
                Text(Delimiter, 1),
                Text(Quote, 1, isNullable: true),
                new SqlColumn { Name = HasHeader, DataKind = SqlDataKind.Boolean, IsNullable = false },
            ],
            KeyColumns = [SourceId, DatasetId],
            ForeignKeys = [ToDataset("fk_file_dataset_dataset")],
        },

        // Where each column of such a dataset is found in a file: under which name of its
        // first line, or at which place in a row.
        new SqlTable
        {
            Name = FileSourceColumns,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(ColumnName, SqlIdentifier.MaxLength),
                Text(Header, FileSource.MaxHeaderLength, isNullable: true),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [SourceId, DatasetId, ColumnName],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_file_dataset_column_file_dataset",
                    Columns = [SourceId, DatasetId],
                    ReferencedTable = FileSources,
                    ReferencedColumns = [SourceId, DatasetId],
                },
            ],
        },

        // The files whose rows a dataset holds, each as it was when a load copied it.
        new SqlTable
        {
            Name = Files,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(Name, FileSource.MaxFileNameLength),
                new SqlColumn { Name = Size, DataKind = SqlDataKind.Int64, IsNullable = false },
                Moment(ModifiedAt),
                new SqlColumn { Name = RowCount, DataKind = SqlDataKind.Int64, IsNullable = false },
                Moment(LoadedAt),
                new SqlColumn { Name = Load, DataKind = SqlDataKind.Int32, IsNullable = false },
            ],
            KeyColumns = [SourceId, DatasetId, Name],
            ForeignKeys = [ToDataset("fk_dataset_file_dataset")],
        },

        // Every load of a dataset, whatever came of it.
        new SqlTable
        {
            Name = Loads,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                new SqlColumn { Name = Number, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Type, 20),
                Text(Status, 20),
                Moment(StartedAt),
                Moment(EndedAt),
                new SqlColumn { Name = FilesLoaded, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = FilesRemoved, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = RowsAdded, DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = RowsRemoved, DataKind = SqlDataKind.Int64, IsNullable = false },
                Text(Error, DatasetLoad.MaxErrorLength, isNullable: true),
                Text(StartedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [SourceId, DatasetId, Number],
            ForeignKeys = [ToDataset("fk_dataset_load_dataset")],
        },
    ];

    /// <summary>
    /// The table of the files that loads rejected, which came after the others. A database
    /// that was set up before it lacks it until it is set up again: until then no rejection is
    /// known there, and a load asks for the set-up.
    /// </summary>
    public static IReadOnlyList<SqlTable> RejectionTables { get; } =
    [
        // The files a load rejected, each as it was then, with why.
        new SqlTable
        {
            Name = RejectedFiles,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                new SqlColumn { Name = Load, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, FileSource.MaxFileNameLength),
                new SqlColumn { Name = Size, DataKind = SqlDataKind.Int64, IsNullable = false },
                Moment(ModifiedAt),
                Text(Reason, DatasetLoad.MaxErrorLength),
            ],
            KeyColumns = [SourceId, DatasetId, Load, Name],
            ForeignKeys = [ToDataset("fk_dataset_rejected_file_dataset")],
        },
    ];

    /// <summary>
    /// The tables of where files are moved to, which came after the others. A database that
    /// was set up before them lacks them until it is set up again: until then no source there
    /// has a folder, and giving one a folder asks for the set-up.
    /// </summary>
    public static IReadOnlyList<SqlTable> FolderTables { get; } =
    [
        // Where the files of a dataset are moved once a load has dealt with them.
        new SqlTable
        {
            Name = Folders,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(ArchivePath, AllowedDirectories.MaxRelativeLength, isNullable: true),
                Text(RejectedPath, AllowedDirectories.MaxRelativeLength, isNullable: true),
            ],
            KeyColumns = [SourceId, DatasetId],
            ForeignKeys = [ToDataset("fk_file_dataset_folder_dataset")],
        },

        // Where the file a dataset's rows were copied from is now, once it was moved: the
        // latest copy of each name. An earlier copy of the same name stays where it was moved
        // to, and is no longer told of here.
        new SqlTable
        {
            Name = ArchivedFiles,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(Name, FileSource.MaxFileNameLength),
                Text(Directory, AllowedDirectories.MaxRelativeLength),
                Text(ArchivedName, FileSource.MaxFileNameLength + 40),
                Moment(ArchivedAt),
            ],
            KeyColumns = [SourceId, DatasetId, Name],
            ForeignKeys = [ToDataset("fk_dataset_archived_file_dataset")],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    private static SqlColumn Moment(SqlColumnName name) =>
        new() { Name = name, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false };

    private static SqlForeignKey ToDataset(string name) => new()
    {
        Name = name,
        Columns = [SourceId, DatasetId],
        ReferencedTable = DataSourceRegistry.Datasets,
        ReferencedColumns = [SourceId, Id],
    };

    /// <summary>Checks that the database has these tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    // Connections

    /// <summary>The command that records a connection.</summary>
    public static InsertRowsCommand Insert(DirectoryConnection connection, SqlContext? context) => new(
        Connections,
        [Id, Path, CreatedAt, CreatedBy],
        [[connection.Id, connection.Path, DateTimeOffset.UtcNow, context?.User]]);

    /// <summary>The command that records where a connection goes now. Its ID stays as it is.</summary>
    public static UpdateRowsCommand Update(DirectoryConnection connection) => new(
        Connections, [new SqlColumnValue(Path, connection.Path)])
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

    /// <summary>The filter that finds one connection.</summary>
    public static SqlFilter[] ConnectionIs(string id) => [Is(Id, id)];

    public static DirectoryConnection ToConnection(RegistryRow row) =>
        new() { Id = row.Text(Id), Path = row.Text(Path) };

    /// <summary>
    /// Reads a connection, or null when there is none of that ID, and in a database that was
    /// set up before there were any, which is told without asking for its tables.
    /// </summary>
    public static async Task<DirectoryConnection?> FindConnectionAsync(
        ISqlDbController sql, string id, SqlContext? context, CancellationToken cancellationToken)
    {
        if (!await sql.QueryAsync(new ObjectExistsQuery(Connections, SqlObjectKind.Table), context, cancellationToken))
        {
            return null;
        }

        var rows = await RegistryRow.ReadAllAsync(sql, Connections, ConnectionIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : ToConnection(rows[0]);
    }

    // The directory of a source

    /// <summary>The command that records which directory a data source is.</summary>
    public static InsertRowsCommand InsertDirectory(DataSource source) => new(
        SourceDirectories,
        [SourceId, ConnectionId, Path],
        [[source.Id, source.DirectoryConnectionId, source.Directory]]);

    /// <summary>The command that removes the record of which directory a data source is.</summary>
    public static DeleteRowsCommand DeleteDirectory(string sourceId) => new(SourceDirectories)
    {
        Filters = [Is(SourceId, sourceId)],
    };

    /// <summary>The filter that finds what belongs to one data source, in a table that has a column for it.</summary>
    public static SqlFilter[] OfSource(string sourceId) => [Is(SourceId, sourceId)];

    /// <summary>The filter that finds the rows that say which sources are directories of one connection.</summary>
    public static SqlFilter[] OnConnection(string connectionId) => [Is(ConnectionId, connectionId)];

    /// <summary>The source a row of the source directory table belongs to, its connection, and its directory.</summary>
    public static (string SourceId, string ConnectionId, string Directory) ToSourceDirectory(RegistryRow row) =>
        (row.Text(SourceId), row.Text(ConnectionId), row.Text(Path));

    // Which files a source reads, and how

    /// <summary>
    /// The commands that record which files a data source reads and how. The tables key what
    /// they hold by the source and by its dataset, which has the source's ID.
    /// </summary>
    public static IEnumerable<ISqlCommand> Insert(FileSource dataset)
    {
        yield return new InsertRowsCommand(
            FileSources,
            [SourceId, DatasetId, Pattern, Delimiter, Quote, HasHeader],
            [[
                dataset.SourceId,
                dataset.SourceId,
                dataset.Pattern,
                dataset.Delimiter.ToString(),
                dataset.Quote?.ToString(),
                dataset.HasHeader,
            ]]);

        var rows = dataset.Columns
            .Select(column => (IReadOnlyList<object?>)
            [
                dataset.SourceId,
                dataset.SourceId,
                column.Column.Name.Name,
                dataset.HasHeader ? column.Header!.Trim() : null,
                dataset.HasHeader ? null : column.Position,
            ])
            .ToArray();
        foreach (var chunk in rows.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                FileSourceColumns, [SourceId, DatasetId, ColumnName, Header, Position], chunk);
        }
    }

    /// <summary>
    /// The commands that remove what is recorded of the files of a dataset: its loads, the
    /// files they copied, where its columns are found, and how its files are read.
    /// </summary>
    public static IEnumerable<ISqlCommand> DeleteDataset(string sourceId, string id, bool keepsRejectedFiles, bool keepsFolders)
    {
        if (keepsRejectedFiles)
        {
            yield return new DeleteRowsCommand(RejectedFiles) { Filters = DatasetIs(sourceId, id) };
        }

        if (keepsFolders)
        {
            yield return new DeleteRowsCommand(ArchivedFiles) { Filters = DatasetIs(sourceId, id) };
            yield return new DeleteRowsCommand(Folders) { Filters = DatasetIs(sourceId, id) };
        }

        yield return new DeleteRowsCommand(Loads) { Filters = DatasetIs(sourceId, id) };
        yield return new DeleteRowsCommand(Files) { Filters = DatasetIs(sourceId, id) };
        yield return new DeleteRowsCommand(FileSourceColumns) { Filters = DatasetIs(sourceId, id) };
        yield return new DeleteRowsCommand(FileSources) { Filters = DatasetIs(sourceId, id), ExpectedRowCount = 1 };
    }

    /// <summary>The filter that finds what belongs to one dataset.</summary>
    public static SqlFilter[] DatasetIs(string sourceId, string datasetId) =>
        [Is(SourceId, sourceId), Is(DatasetId, datasetId)];

    /// <summary>The dataset a row of the file dataset table belongs to.</summary>
    public static string DatasetOf(RegistryRow row) => row.Text(DatasetId);

    /// <summary>The pattern a row of the file dataset table records.</summary>
    public static string PatternOf(RegistryRow row) => row.Text(Pattern);

    /// <summary>
    /// Which files a data source reads and how, as a row of the file dataset table records it,
    /// with the columns the source was made with and where each is found in a file.
    /// </summary>
    /// <param name="row">The row of the file dataset table.</param>
    /// <param name="found">Its rows of the file dataset column table.</param>
    /// <param name="dataset">The table of the source, as the dataset it was recorded as.</param>
    public static FileSource ToFileSource(
        RegistryRow row, IEnumerable<RegistryRow> found, SourceDataset dataset, FileSourceFolders? folders = null)
    {
        var places = found.ToDictionary(column => column.Text(ColumnName));
        return new FileSource
        {
            SourceId = dataset.SourceId,
            Pattern = row.Text(Pattern),
            Delimiter = row.Text(Delimiter)[0],
            Quote = ((string?)row[Quote])?[0],
            HasHeader = (bool)row[HasHeader]!,
            Folders = folders ?? FileSourceFolders.None,
            Columns = dataset.Columns
                .Where(column => !FileSource.IsOwnColumn(column.Name))
                .Select(column => places.TryGetValue(column.Name.Name, out var place)
                    ? new FileSourceColumn(column, (string?)place[Header], (int?)place[Position])
                    : new FileSourceColumn(column))
                .ToArray(),
        };
    }

    // Files

    /// <summary>The commands that record the files a load copied.</summary>
    public static IEnumerable<ISqlCommand> Insert(string sourceId, string datasetId, IReadOnlyList<DatasetFile> files)
    {
        var rows = files
            .Select(file => (IReadOnlyList<object?>)
            [
                sourceId, datasetId, file.Name, file.Size, file.ModifiedAt, file.Rows, file.LoadedAt, file.Load,
            ])
            .ToArray();
        foreach (var chunk in rows.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                Files, [SourceId, DatasetId, Name, Size, ModifiedAt, RowCount, LoadedAt, Load], chunk);
        }
    }

    /// <summary>The command that removes the record of one file a load copied.</summary>
    public static DeleteRowsCommand DeleteFile(string sourceId, string datasetId, string name) => new(Files)
    {
        Filters = [.. DatasetIs(sourceId, datasetId), Is(Name, name)],
        ExpectedRowCount = 1,
    };

    /// <summary>The command that removes the record of every file a dataset's loads copied.</summary>
    public static DeleteRowsCommand DeleteFiles(string sourceId, string datasetId) => new(Files)
    {
        Filters = DatasetIs(sourceId, datasetId),
    };

    /// <summary>The file a row of the dataset file table records, as it was when it was copied.</summary>
    public static DatasetFile ToFile(RegistryRow row) => new(
        row.Text(Name),
        DatasetFileState.Loaded,
        (long)row[Size]!,
        (DateTimeOffset)row[ModifiedAt]!,
        (long)row[RowCount]!,
        (DateTimeOffset)row[LoadedAt]!,
        (int)row[Load]!);

    // Loads

    /// <summary>
    /// The command that records a load. It fails when the dataset has a load of that number
    /// already, which is what keeps two loads that run at the same moment from both being kept.
    /// </summary>
    public static InsertRowsCommand Insert(DatasetLoad load) => new(
        Loads,
        [
            SourceId, DatasetId, Number, Type, Status, StartedAt, EndedAt, FilesLoaded, FilesRemoved, RowsAdded,
            RowsRemoved, Error, StartedBy, Comment,
        ],
        [[
            load.SourceId,
            load.DatasetId,
            load.Number,
            load.Type.ToString(),
            load.Status.ToString(),
            load.StartedAt,
            load.EndedAt,
            load.FilesLoaded,
            load.FilesRemoved,
            load.RowsAdded,
            load.RowsRemoved,
            load.Error is { Length: > DatasetLoad.MaxErrorLength } ? load.Error[..DatasetLoad.MaxErrorLength] : load.Error,
            load.StartedBy,
            load.Comment,
        ]]);

    /// <summary>The order the loads of a dataset are read in: the latest first.</summary>
    public static SqlSort[] LatestFirst { get; } = [new(Number, Descending: true)];

    /// <summary>Says of a load that did not fail what could not be done once it was kept, such as moving a file.</summary>
    public static UpdateRowsCommand SetError(DatasetLoad load, string error) => new(Loads, [new SqlColumnValue(Error, error)])
    {
        Filters = [.. DatasetIs(load.SourceId, load.DatasetId), new SqlFilter(Number, SqlFilterOperator.Equal, load.Number)],
        ExpectedRowCount = 1,
    };

    // Rejected files

    /// <summary>Whether the database has the table that records rejected files, which one set up before it was kept lacks.</summary>
    public static Task<bool> KeepsRejectedFilesAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(RejectedFiles, SqlObjectKind.Table), context, cancellationToken);

    public static IEnumerable<ISqlCommand> InsertRejected(string sourceId, string datasetId, int load, IReadOnlyList<RejectedFile> files)
    {
        var rows = files
            .Select(file => (IReadOnlyList<object?>)
            [
                sourceId,
                datasetId,
                load,
                file.Name,
                file.Size,
                file.ModifiedAt,
                file.Reason.Length > DatasetLoad.MaxErrorLength ? file.Reason[..DatasetLoad.MaxErrorLength] : file.Reason,
            ])
            .ToArray();
        foreach (var chunk in rows.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(RejectedFiles, [SourceId, DatasetId, Load, Name, Size, ModifiedAt, Reason], chunk);
        }
    }

    // Folders, and the files that were moved to the archive

    /// <summary>Whether the database has the tables of where files are moved to, which one set up before them lacks.</summary>
    public static Task<bool> KeepsFoldersAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        sql.QueryAsync(new ObjectExistsQuery(ArchivedFiles, SqlObjectKind.Table), context, cancellationToken);

    public static Task RequireFoldersAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, FolderTables.Select(table => table.Name), context, cancellationToken);

    /// <summary>Records the folders of a source in place of those it had. A source without a folder has no row.</summary>
    public static IEnumerable<ISqlCommand> SetFolders(string sourceId, FileSourceFolders folders)
    {
        yield return new DeleteRowsCommand(Folders) { Filters = DatasetIs(sourceId, sourceId) };
        if (folders.Any)
        {
            yield return InsertFolders(sourceId, folders);
        }
    }

    public static InsertRowsCommand InsertFolders(string sourceId, FileSourceFolders folders) => new(
        Folders, [SourceId, DatasetId, ArchivePath, RejectedPath], [[sourceId, sourceId, folders.Archive, folders.Rejected]]);

    /// <summary>
    /// The paths that data sources of files have written with an environment variable in them:
    /// the directory of each such source, and its folders, by the source's ID in order. None
    /// where the database keeps no sources of files.
    /// </summary>
    public static async Task<IReadOnlyList<(string SourceId, string Path)>> PathsWithVariablesAsync(
        ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken)
    {
        var paths = new List<(string SourceId, string Path)>();
        if (await sql.QueryAsync(new ObjectExistsQuery(SourceDirectories, SqlObjectKind.Table), context, cancellationToken))
        {
            paths.AddRange(
                (await RegistryRow.ReadAllAsync(sql, SourceDirectories, [], [], context, cancellationToken))
                .Select(row => (row.Text(SourceId), row.Text(Path))));
        }

        if (await KeepsFoldersAsync(sql, context, cancellationToken))
        {
            foreach (var (sourceId, folders) in (await RegistryRow.ReadAllAsync(sql, Folders, [], [], context, cancellationToken))
                     .Select(ToFolders))
            {
                paths.AddRange(new[] { folders.Archive, folders.Rejected }.OfType<string>().Select(folder => (sourceId, folder)));
            }
        }

        return paths
            .Where(each => EnvironmentValues.AreNamedIn(each.Path))
            .OrderBy(each => each.SourceId, StringComparer.Ordinal)
            .ToArray();
    }

    public static (string SourceId, FileSourceFolders Folders) ToFolders(RegistryRow row) =>
        (row.Text(SourceId), new FileSourceFolders((string?)row[ArchivePath], (string?)row[RejectedPath]));

    /// <summary>Records where the file of a name is moved to, in place of where an earlier file of that name was.</summary>
    public static IEnumerable<ISqlCommand> SetArchived(
        string sourceId, string name, string directory, string archivedName, DateTimeOffset at)
    {
        yield return DeleteArchived(sourceId, name);
        yield return new InsertRowsCommand(
            ArchivedFiles,
            [SourceId, DatasetId, Name, Directory, ArchivedName, ArchivedAt],
            [[sourceId, sourceId, name, directory, archivedName, at]]);
    }

    public static DeleteRowsCommand DeleteArchived(string sourceId, string name) => new(ArchivedFiles)
    {
        Filters = [.. DatasetIs(sourceId, sourceId), Is(Name, name)],
    };

    public static (string Name, string Directory, string ArchivedName) ToArchived(RegistryRow row) =>
        (row.Text(Name), row.Text(Directory), row.Text(ArchivedName));

    public static (int Load, RejectedFile File) ToRejected(RegistryRow row) => (
        (int)row[Load]!,
        new RejectedFile(row.Text(Name), (long)row[Size]!, (DateTimeOffset)row[ModifiedAt]!, row.Text(Reason)));

    public static DatasetLoad ToLoad(RegistryRow row) => new(
        row.Text(SourceId),
        row.Text(DatasetId),
        (int)row[Number]!,
        Enum.Parse<DatasetLoadType>(row.Text(Type)),
        Enum.Parse<DatasetLoadStatus>(row.Text(Status)),
        (DateTimeOffset)row[StartedAt]!,
        (DateTimeOffset)row[EndedAt]!,
        (int)row[FilesLoaded]!,
        (int)row[FilesRemoved]!,
        (long)row[RowsAdded]!,
        (long)row[RowsRemoved]!,
        (string?)row[Error],
        (string?)row[StartedBy],
        (string?)row[Comment]);

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);
}
