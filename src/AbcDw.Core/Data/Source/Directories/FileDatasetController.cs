using System.Runtime.CompilerServices;
using System.Text;

namespace AbcDw;

/// <summary>
/// Registers files of a directory as a dataset, and loads the rows of those files into the
/// table the dataset reads. The data source of such a dataset is a directory, which
/// <see cref="DataSourceController"/> creates and drops as it does any other, and which removes
/// the dataset as it does any other.
/// </summary>
/// <remarks>
/// <para>
/// Registering is one <see cref="BatchCommand"/>, as it is for every dataset: the record, the
/// table, and the view are made together, or not at all. It copies no rows.
/// </para>
/// <para>
/// A load copies rows, and is one unit as well: when a file cannot be read, or a row of one is
/// refused, nothing of the load is kept, and the dataset holds what it held before. Every load
/// is recorded, whatever came of it. A file that was copied is remembered by its name, its
/// size, and when it was last written, which is how a later load tells that it has changed.
/// </para>
/// <para>
/// The registry's own tables are not created here. They are created when the database is set
/// up, and every method fails with <see cref="DatabaseNotSetUpException"/> until then.
/// </para>
/// </remarks>
/// <param name="sql">The controller that reaches the database.</param>
/// <param name="directories">Which directories of the host may be read.</param>
public sealed class FileDatasetController(ISqlDbController sql, AllowedDirectories directories)
{
    /// <summary>How long the database is given for one statement of a load, unless the caller says otherwise.</summary>
    public static readonly TimeSpan StatementTimeout = TimeSpan.FromHours(1);

    private readonly DataSourceController _sources = new(sql);

    /// <summary>
    /// The files the directory of a data source holds now, by name in order, each with the
    /// dataset whose pattern takes it, when one does.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is no directory, its connection is gone, or its
    /// directory is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory is not there, or cannot be read.</exception>
    public async Task<IReadOnlyList<SourceFile>> ListFilesAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var directory = await DirectoryOfAsync(source, context, cancellationToken);
        var patterns = await PatternsOfAsync(sourceId, context, cancellationToken);
        return AllowedDirectories.FilesIn(directory)
            .Select(file => new SourceFile(
                file.Name,
                file.Length,
                ModifiedAt(file),
                patterns.FirstOrDefault(each => FileDataset.Matches(each.Pattern, file.Name)).DatasetId))
            .ToArray();
    }

    /// <summary>
    /// Says whether the directory of a data source can be read now, and why not when it cannot.
    /// Nothing is changed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data source does not exist or is no directory.</exception>
    public async Task<DataSourceState> GetStateAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        try
        {
            AllowedDirectories.FilesIn(await DirectoryOfAsync(source, context, cancellationToken));
            return new DataSourceState(null, []);
        }
        catch (Exception unread) when (unread is IOException or InvalidOperationException)
        {
            return new DataSourceState(unread.Message, []);
        }
    }

    /// <summary>The most rows the start of a file is shown with.</summary>
    public const int MaxPreviewRows = 200;

    /// <summary>How much of a file is read to show its start, in characters.</summary>
    private const int PreviewCharacters = 1 << 18;

    /// <summary>
    /// Reads the start of a file of a data source's directory as delimited text, for someone
    /// who is about to register it, or null when the directory has no file of that name.
    /// Nothing is kept.
    /// </summary>
    /// <param name="sourceId">The ID of the data source.</param>
    /// <param name="fileName">The name of the file, as <see cref="ListFilesAsync"/> gives it.</param>
    /// <param name="delimiter">The character between the cells of a row, or null to find it from the first line.</param>
    /// <param name="quote">The character a cell is put in to hold what it otherwise could not, or null when the file uses none.</param>
    /// <param name="hasHeader">Whether the first line names the columns.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="MaxPreviewRows"/>.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">The limit is out of range, or the delimiter and the quote break a rule.</exception>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is no directory, or its directory is one that
    /// may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory or the file cannot be read.</exception>
    /// <exception cref="InvalidDataException">The file is not text in UTF-8.</exception>
    public async Task<FilePreview?> PreviewAsync(
        string sourceId,
        string fileName,
        char? delimiter = null,
        char? quote = '"',
        bool hasHeader = true,
        int limit = 50,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > MaxPreviewRows)
        {
            throw new ArgumentException($"The start of a file is shown with from 1 to {MaxPreviewRows} rows, not {limit}.");
        }

        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var directory = await DirectoryOfAsync(source, context, cancellationToken);

        // The file is one the directory lists, so its name leads nowhere else.
        if (AllowedDirectories.FilesIn(directory).FirstOrDefault(each => each.Name == fileName) is not { } file)
        {
            return null;
        }

        string text;
        bool isWhole;
        try
        {
            using var reader = Open(file.FullName);
            var start = new char[PreviewCharacters];
            var read = await reader.ReadBlockAsync(start, cancellationToken);
            isWhole = reader.Peek() == -1;
            text = new string(start, 0, read);
        }
        catch (DecoderFallbackException)
        {
            throw NotUtf8(file.Name);
        }

        // What was cut off in the middle of a line is left out, so that the last row shown is a whole one.
        if (!isWhole && text.LastIndexOfAny(['\n', '\r']) is > 0 and var lastEnd)
        {
            text = text[..lastEnd];
        }

        var parsed = DelimitedText.Read(text, delimiter, quote, limit + (hasHeader ? 1 : 0));
        var first = hasHeader && parsed.Rows.Count > 0 ? parsed.Rows[0] : null;
        var rows = parsed.Rows.Skip(hasHeader ? 1 : 0).Take(limit).ToArray();
        var width = parsed.Rows.Count == 0 ? 0 : parsed.Rows.Max(row => row.Cells.Count);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new List<FilePreviewColumn>();
        for (var at = 0; at < width; at++)
        {
            var header = first is not null && at < first.Cells.Count ? first.Cells[at]?.Trim() : null;
            var proposed = (header is null ? null : FileDataset.ColumnNameOf(header)) ?? $"column_{at + 1}";
            var name = proposed;
            for (var again = 2; !names.Add(name); again++)
            {
                name = $"{proposed}_{again}";
            }

            var place = at;
            columns.Add(new FilePreviewColumn(
                at + 1,
                string.IsNullOrEmpty(header) ? null : header,
                name,
                KindOf(rows.Select(row => place < row.Cells.Count ? row.Cells[place] : null))));
        }

        return new FilePreview(
            file.Name,
            parsed.Delimiter,
            quote,
            hasHeader,
            columns,
            rows.Select(row => row.Cells).ToArray(),
            parsed.HasMoreRows || !isWhole,
            parsed.Problems.Select(problem => $"Line {problem.Line}: {problem.Message}").ToArray());
    }

    /// <summary>The kinds a column of a file is tried as, the narrowest first, before it is taken for text.</summary>
    private static readonly SqlDataKind[] KindsTried =
    [
        SqlDataKind.Int64, SqlDataKind.Decimal, SqlDataKind.Boolean, SqlDataKind.Date, SqlDataKind.Time,
        SqlDataKind.DateTime, SqlDataKind.DateTimeOffset, SqlDataKind.Uuid,
    ];

    /// <summary>
    /// The kind of value every cell that holds something can be read as, or text when there is
    /// no such kind or no cell holds anything.
    /// </summary>
    private static SqlDataKind KindOf(IEnumerable<string?> cells)
    {
        var held = cells.Where(cell => !string.IsNullOrWhiteSpace(cell)).Select(cell => cell!.Trim()).ToArray();
        if (held.Length == 0)
        {
            return SqlDataKind.String;
        }

        foreach (var kind in KindsTried)
        {
            var column = new SqlColumn { Name = new("tried"), DataKind = kind };
            if (held.All(cell => IsWrittenAs(cell, column)))
            {
                return kind;
            }
        }

        return SqlDataKind.String;
    }

    private static bool IsWrittenAs(string cell, SqlColumn column)
    {
        // Digits that start with a zero are a code, such as a postal code, and not a number: as a number they would lose the zero.
        if (column.DataKind is SqlDataKind.Int64 or SqlDataKind.Decimal
            && cell.TrimStart('-') is { Length: > 1 } digits
            && digits[0] == '0'
            && char.IsAsciiDigit(digits[1]))
        {
            return false;
        }

        try
        {
            SqlRowRules.CheckValue(SqlValueText.Read(cell, column), column);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a dataset of files as it was registered, or null when there is no dataset of that
    /// ID or it is not one of files.
    /// </summary>
    public async Task<FileDataset?> GetAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DirectoryRegistry.RequireAsync(sql, context, cancellationToken);
        if (await _sources.GetDatasetAsync(sourceId, id, context, cancellationToken) is not { } dataset)
        {
            return null;
        }

        var rows = await ReadAllAsync(
            DirectoryRegistry.FileDatasets, DirectoryRegistry.DatasetIs(sourceId, id), [], context, cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var found = await ReadAllAsync(
            DirectoryRegistry.FileDatasetColumns, DirectoryRegistry.DatasetIs(sourceId, id), [], context, cancellationToken);
        return DirectoryRegistry.ToFileDataset(rows[0], found, dataset);
    }

    /// <summary>
    /// Registers files of a data source's directory as a dataset: records it, creates the
    /// table its rows are copied into, and creates the view that transformations read. No row
    /// is copied: <see cref="LoadAsync"/> does that.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The dataset breaks a rule of <see cref="FileDataset.Check"/>, or a file its pattern
    /// takes now does not have one of its columns.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is no directory, the dataset is registered already,
    /// something else has the name its view or its table would have, another dataset of the
    /// source has the same pattern or takes a file this one would take, or the directory
    /// cannot be read.
    /// </exception>
    public async Task RegisterAsync(
        FileDataset definition, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRegisterAsync(definition, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that register the dataset, with the files as they are now.</summary>
    public async Task<BatchCommand> PlanRegisterAsync(
        FileDataset definition, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Check();
        var source = await RequireSourceAsync(definition.SourceId, context, cancellationToken);
        var label = $"Dataset '{definition.Id}' of data source '{definition.SourceId}'";
        if (await _sources.GetDatasetAsync(definition.SourceId, definition.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"{label} is already registered.");
        }

        var dataset = definition.ToDataset(source);
        dataset.Check();
        var table = definition.IngestTable();

        // The view is made in place of whatever has its name, so a name that is taken is refused.
        foreach (var kind in new[] { SqlObjectKind.Table, SqlObjectKind.View })
        {
            if (await sql.QueryAsync(new ObjectExistsQuery(dataset.Relation, kind), context, cancellationToken))
            {
                throw new InvalidOperationException(
                    $"{label} cannot be registered because {Label(dataset.Relation)} already exists and is not a dataset.");
            }
        }

        if (await sql.QueryAsync(new GetRelationColumnsQuery(table.Name), context, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                $"{label} cannot be registered because {Label(table.Name)} already exists and is not a dataset's table.");
        }

        // A file is a dataset's once, as a table is.
        var others = await PatternsOfAsync(definition.SourceId, context, cancellationToken);
        if (others.FirstOrDefault(other => string.Equals(other.Pattern, definition.Pattern, StringComparison.OrdinalIgnoreCase))
            is { DatasetId: { } same })
        {
            throw new InvalidOperationException(
                $"The files {definition.Pattern} of data source '{definition.SourceId}' are already registered as dataset '{same}'.");
        }

        string directory;
        IReadOnlyList<FileInfo> files;
        try
        {
            directory = await DirectoryOfAsync(source, context, cancellationToken);
            files = AllowedDirectories.FilesIn(directory).Where(file => definition.Takes(file.Name)).ToArray();
        }
        catch (IOException unread)
        {
            throw new InvalidOperationException($"{label} cannot be registered. {unread.Message}");
        }

        foreach (var file in files)
        {
            if (others.FirstOrDefault(other => FileDataset.Matches(other.Pattern, file.Name)) is { DatasetId: { } taken })
            {
                throw new InvalidOperationException(
                    $"{label} cannot be registered because its pattern takes the file {file.Name}, which is a file of " +
                    $"dataset '{taken}'.");
            }

            try
            {
                CheckFirstLine(file.FullName, file.Name, definition);
            }
            catch (InvalidDataException unlike)
            {
                // What is wrong with a file is what is wrong with the request: the dataset is not as the files are.
                throw new ArgumentException(unlike.Message);
            }
        }

        // A consumer reads the views of a data source, and so does SQL that users write, as the
        // engineer's role. Neither is given the schema that holds the tables the files are
        // copied into: those are read through the views.
        ISqlCommand[] readable = sql.Dialect.RunsAsRoles
            ? [new GrantSchemaCommand(source.Schema, AbcDwRoles.Consumer, SqlSchemaAccess.Read)]
            : [];
        await AbcDwRoles.RequireAsync(sql, context, cancellationToken);
        ISqlCommand[] described = definition.Description is null
            ? []
            : [DataSourceRegistry.Record(new DataSourceDescriptionRevision(
                definition.SourceId, definition.Id, 1, definition.Description, DateTimeOffset.UtcNow, context?.User,
                context?.Comment))];

        var dialect = sql.Dialect;
        var view =
            $"SELECT {string.Join(", ", dataset.Columns.Select(column => dialect.ReadAs(column)))} " +
            $"FROM {dialect.Quote(table.Name)}";
        return new BatchCommand(
        [
            .. DataSourceRegistry.Insert(dataset, context),
            .. described,
            .. DirectoryRegistry.Insert(definition),
            new CreateSchemaCommand(source.Schema),
            .. readable,
            new CreateSchemaCommand(source.IngestSchema),
            new CreateTableCommand(table),
            new CreateOrReplaceViewCommand(new SqlView { Name = dataset.Relation, Definition = view }),
        ]);
    }

    /// <summary>
    /// The files of a dataset, by name in order: those in the directory that its pattern takes,
    /// each said to be new, copied, or changed since it was copied, and those a load copied
    /// that are gone from the directory.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The dataset is not registered as one of files, its connection is gone, or its directory
    /// is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory is not there, or cannot be read.</exception>
    public async Task<IReadOnlyList<DatasetFile>> GetFilesAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var definition = await RequireAsync(sourceId, id, context, cancellationToken);
        var directory = await DirectoryOfAsync(source, context, cancellationToken);
        return FilesOf(definition, directory, await CopiedAsync(sourceId, id, context, cancellationToken));
    }

    /// <summary>
    /// The files the loads of a dataset copied, by name in order, each as it was when it was
    /// copied. The directory is not looked into, so this can be read when it cannot be.
    /// </summary>
    public async Task<IReadOnlyList<DatasetFile>> GetCopiedFilesAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        SourceDataset.CheckId(id);
        await DirectoryRegistry.RequireAsync(sql, context, cancellationToken);
        return (await CopiedAsync(sourceId, id, context, cancellationToken))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The loads of a dataset, the latest first. Empty when it has had none, or there is no such dataset.</summary>
    public async Task<IReadOnlyList<DatasetLoad>> GetLoadsAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        SourceDataset.CheckId(id);
        await DirectoryRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await ReadAllAsync(
            DirectoryRegistry.Loads,
            DirectoryRegistry.DatasetIs(sourceId, id),
            DirectoryRegistry.LatestFirst,
            context,
            cancellationToken);
        return rows.Select(DirectoryRegistry.ToLoad).ToArray();
    }

    /// <summary>
    /// Loads a dataset from its files, and records the load. An incremental load copies the
    /// files that are new and those that have changed since they were copied, in place of
    /// what it held of them. A reload copies every file that is there, in place of everything
    /// the dataset held.
    /// </summary>
    /// <param name="sourceId">The ID of the data source.</param>
    /// <param name="id">The ID of the dataset.</param>
    /// <param name="type">What to copy.</param>
    /// <param name="context">Who is loading it and why, or null when that is not known.</param>
    /// <param name="statementTimeout">
    /// How long the database is given for one statement of the load, such as taking the rows of
    /// one file, or null for <see cref="StatementTimeout"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the load. Nothing of a cancelled load is kept, and it is not recorded.</param>
    /// <returns>
    /// The load as it was recorded. One that failed says why, with the file and the line where
    /// it is about one, and has copied nothing: the dataset holds what it held before.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is no directory, or the dataset is not registered as
    /// one of files.
    /// </exception>
    public async Task<DatasetLoad> LoadAsync(
        string sourceId,
        string id,
        DatasetLoadType type,
        SqlContext? context = null,
        TimeSpan? statementTimeout = null,
        CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var definition = await RequireAsync(sourceId, id, context, cancellationToken);
        var table = source.IngestTableOf(id);
        var startedAt = Now();
        var latest = await sql.QueryAsync(
            new GetRowsQuery(DirectoryRegistry.Loads, 1)
            {
                Filters = DirectoryRegistry.DatasetIs(sourceId, id),
                Sorts = DirectoryRegistry.LatestFirst,
            },
            context,
            cancellationToken);
        var number = latest.Rows.Count == 0
            ? 1
            : DirectoryRegistry.ToLoad(new RegistryRow(latest.Columns, latest.Rows[0])).Number + 1;

        DatasetLoad Ended(DatasetLoadStatus status, int filesLoaded, int filesRemoved, long added, long removed, string? error) =>
            new(sourceId, id, number, type, status, startedAt, Now(), filesLoaded, filesRemoved, added, removed, error,
                context?.User, context?.Comment);

        try
        {
            var directory = await DirectoryOfAsync(source, context, cancellationToken);
            var copiedBefore = await CopiedAsync(sourceId, id, context, cancellationToken);
            var files = FilesOf(definition, directory, copiedBefore);

            await using var batch = await sql.BeginBatchAsync(context, statementTimeout ?? StatementTimeout, cancellationToken);
            long rowsRemoved = 0;
            var filesRemoved = 0;
            DatasetFile[] toCopy;
            if (type is DatasetLoadType.Reload)
            {
                rowsRemoved = copiedBefore.Sum(file => file.Rows ?? 0);
                filesRemoved = files.Count(file => file.State is DatasetFileState.Gone);
                if (copiedBefore.Count > 0)
                {
                    await batch.ExecuteAsync(new DeleteRowsCommand(table) { AllRows = true }, cancellationToken);
                    await batch.ExecuteAsync(DirectoryRegistry.DeleteFiles(sourceId, id), cancellationToken);
                }

                toCopy = files.Where(file => file.State is not DatasetFileState.Gone).ToArray();
            }
            else
            {
                // What the dataset holds of a file that has changed gives way to the file as it is now.
                foreach (var changed in files.Where(file => file.State is DatasetFileState.Changed))
                {
                    rowsRemoved += changed.Rows ?? 0;
                    await batch.ExecuteAsync(
                        new DeleteRowsCommand(table)
                        {
                            Filters = [new SqlFilter(new(FileDataset.SourceFileColumn), SqlFilterOperator.Equal, changed.Name)],
                        },
                        cancellationToken);
                    await batch.ExecuteAsync(DirectoryRegistry.DeleteFile(sourceId, id, changed.Name), cancellationToken);
                }

                toCopy = files.Where(file => file.State is DatasetFileState.New or DatasetFileState.Changed).ToArray();
            }

            SqlColumnName[] columns =
            [
                .. definition.Columns.Select(column => column.Column.Name),
                .. FileDataset.OwnColumns.Select(column => column.Name),
            ];
            var copied = new List<DatasetFile>();
            long rowsAdded = 0;
            foreach (var file in toCopy)
            {
                var path = Path.Combine(directory, file.Name);
                var counter = new RowCounter();
                await batch.ExecuteAsync(
                    new BulkInsertRowsCommand(
                        table, columns, ReadAsync(path, file.Name, definition, startedAt, counter, cancellationToken)),
                    cancellationToken);

                // A file that was being written while it was read is not one whose rows can be relied on.
                var after = new FileInfo(path);
                if (!after.Exists || after.Length != file.Size || ModifiedAt(after) != file.ModifiedAt)
                {
                    throw new IOException(
                        $"File {file.Name} was changed while it was being read. Load again once it is whole.");
                }

                copied.Add(file with { State = DatasetFileState.Loaded, Rows = counter.Rows, LoadedAt = startedAt, Load = number });
                rowsAdded += counter.Rows;
            }

            foreach (var command in DirectoryRegistry.Insert(sourceId, id, copied))
            {
                await batch.ExecuteAsync(command, cancellationToken);
            }

            // The rows and the record of them are there together, or not at all.
            var load = Ended(DatasetLoadStatus.Succeeded, copied.Count, filesRemoved, rowsAdded, rowsRemoved, null);
            await batch.ExecuteAsync(DirectoryRegistry.Insert(load), cancellationToken);
            await batch.CommitAsync(cancellationToken);
            return load;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // The batch has been undone. That the load failed is recorded in a write of its own.
            var failed = Ended(DatasetLoadStatus.Failed, 0, 0, 0, 0, failure.Message);
            await sql.ExecuteAsync(DirectoryRegistry.Insert(failed), context, cancellationToken);
            return failed;
        }
    }

    /// <summary>Counts the rows that are read from a file.</summary>
    private sealed class RowCounter
    {
        public long Rows { get; set; }
    }

    /// <summary>
    /// The rows of a file as the dataset has them, a row at a time: a value for each column of
    /// the dataset that comes from the files, then the file's name, then when the load started.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The file is not written as delimited text is, lacks a column of the dataset, or holds a
    /// row that cannot be a row of the dataset. The message names the file, and the line where
    /// it is about one.
    /// </exception>
    private static async IAsyncEnumerable<IReadOnlyList<object?>> ReadAsync(
        string path,
        string name,
        FileDataset definition,
        DateTimeOffset loadedAt,
        RowCounter counter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The file is read as the rows are asked for, and not on the way to asking for the first.
        await Task.Yield();
        using var text = Open(path);
        var problems = new List<DelimitedTextProblem>();
        using var rows = DelimitedText.ReadRows(text, definition.Delimiter, definition.Quote, problems).GetEnumerator();
        var places = definition.HasHeader ? null : definition.Columns.Select(column => column.Position!.Value - 1).ToArray();
        var cells = places is null ? 0 : places.Max() + 1;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!rows.MoveNext())
                {
                    break;
                }
            }
            catch (DecoderFallbackException)
            {
                throw NotUtf8(name);
            }

            var row = rows.Current;
            if (problems.Count > 0)
            {
                throw Refused(name, problems[0].Line, problems[0].Message);
            }

            if (places is null)
            {
                places = PlacesIn(row, name, definition);
                cells = row.Cells.Count;
                continue;
            }

            if (definition.HasHeader ? row.Cells.Count != cells : row.Cells.Count < cells)
            {
                throw Refused(
                    name,
                    row.Line,
                    definition.HasHeader
                        ? $"It has {Cells(row.Cells.Count)}, and the first line of the file names {cells} columns."
                        : $"It has {Cells(row.Cells.Count)}, and the dataset reads column {cells} of each row.");
            }

            var values = new object?[places.Length + 2];
            for (var i = 0; i < places.Length; i++)
            {
                try
                {
                    values[i] = ReferenceDataImportController.ReadCell(row.Cells[places[i]], definition.Columns[i].Column);
                }
                catch (ArgumentException refusal)
                {
                    var column = definition.Columns[i];
                    throw Refused(
                        name,
                        row.Line,
                        $"{(definition.HasHeader ? $"Column '{column.Header}'" : $"Column {column.Position}")}: {refusal.Message}");
                }
            }

            values[^2] = name;
            values[^1] = loadedAt;
            counter.Rows++;
            yield return values;
        }

        if (problems.Count > 0)
        {
            throw Refused(name, problems[0].Line, problems[0].Message);
        }
    }

    /// <summary>
    /// Checks the first line of a file against a dataset whose files name their columns: that
    /// it names each column of the dataset, once. A file with nothing in it is not looked at.
    /// </summary>
    /// <exception cref="InvalidDataException">The first line does not, or the file is not written as delimited text is.</exception>
    private static void CheckFirstLine(string path, string name, FileDataset definition)
    {
        if (!definition.HasHeader)
        {
            return;
        }

        using var text = Open(path);
        var problems = new List<DelimitedTextProblem>();
        try
        {
            foreach (var row in DelimitedText.ReadRows(text, definition.Delimiter, definition.Quote, problems))
            {
                if (problems.Count > 0)
                {
                    throw Refused(name, problems[0].Line, problems[0].Message);
                }

                PlacesIn(row, name, definition);
                return;
            }
        }
        catch (DecoderFallbackException)
        {
            throw NotUtf8(name);
        }
    }

    /// <summary>Where each column of a dataset is in the rows of a file, going by the file's first line.</summary>
    private static int[] PlacesIn(DelimitedTextRow first, string name, FileDataset definition)
    {
        var named = first.Cells.Select(cell => cell?.Trim() ?? "").ToArray();
        var places = new int[definition.Columns.Count];
        for (var i = 0; i < places.Length; i++)
        {
            var header = definition.Columns[i].Header!.Trim();
            var found = Enumerable.Range(0, named.Length).Where(at => named[at] == header).ToArray();
            if (found.Length == 0)
            {
                throw new InvalidDataException(
                    $"File {name} has no column named '{header}'. Its first line names: {string.Join(", ", named)}.");
            }

            if (found.Length > 1)
            {
                throw new InvalidDataException($"File {name} names the column '{header}' more than once in its first line.");
            }

            places[i] = found[0];
        }

        return places;
    }

    /// <summary>
    /// Opens a file as text in UTF-8, or in what a mark at its start says it is written in.
    /// Bytes that are not text in it are refused, not passed over.
    /// </summary>
    private static StreamReader Open(string path) => new(
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan),
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
        detectEncodingFromByteOrderMarks: true);

    private static InvalidDataException Refused(string name, int line, string reason) =>
        new($"Line {line} of file {name} was refused. {reason}");

    private static InvalidDataException NotUtf8(string name) =>
        new($"File {name} is not written in UTF-8, which is how the text of a file is read.");

    private static string Cells(int count) => count == 1 ? "1 cell" : $"{count} cells";

    /// <summary>
    /// The files of a dataset, by name in order: those of a directory that its pattern takes,
    /// set against the files its loads copied.
    /// </summary>
    private static IReadOnlyList<DatasetFile> FilesOf(
        FileDataset definition, string directory, IReadOnlyList<DatasetFile> copied)
    {
        var copiedAs = copied.ToDictionary(file => file.Name, StringComparer.Ordinal);
        var files = new List<DatasetFile>();
        foreach (var file in AllowedDirectories.FilesIn(directory).Where(file => definition.Takes(file.Name)))
        {
            var modifiedAt = ModifiedAt(file);
            if (!copiedAs.Remove(file.Name, out var before))
            {
                files.Add(new DatasetFile(file.Name, DatasetFileState.New, file.Length, modifiedAt, null, null, null));
            }
            else if (before.Size == file.Length && before.ModifiedAt == modifiedAt)
            {
                files.Add(before);
            }
            else
            {
                files.Add(before with { State = DatasetFileState.Changed, Size = file.Length, ModifiedAt = modifiedAt });
            }
        }

        files.AddRange(copiedAs.Values.Select(gone => gone with { State = DatasetFileState.Gone }));
        return files.OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>The files the loads of a dataset copied, each as it was then.</summary>
    private async Task<IReadOnlyList<DatasetFile>> CopiedAsync(
        string sourceId, string id, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadAllAsync(DirectoryRegistry.Files, DirectoryRegistry.DatasetIs(sourceId, id), [], context, cancellationToken))
        .Select(DirectoryRegistry.ToFile)
        .ToArray();

    /// <summary>The pattern of each dataset of files of a data source.</summary>
    private async Task<IReadOnlyList<(string DatasetId, string Pattern)>> PatternsOfAsync(
        string sourceId, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadAllAsync(DirectoryRegistry.FileDatasets, DirectoryRegistry.OfSource(sourceId), [], context, cancellationToken))
        .Select(row => (DirectoryRegistry.DatasetOf(row), DirectoryRegistry.PatternOf(row)))
        .OrderBy(each => each.Item1, StringComparer.Ordinal)
        .ToArray();

    private async Task<DataSource> RequireSourceAsync(string sourceId, SqlContext? context, CancellationToken cancellationToken)
    {
        await DirectoryRegistry.RequireAsync(sql, context, cancellationToken);
        var source = await _sources.GetAsync(sourceId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{sourceId}' does not exist.");
        return source.Type is DataSourceType.Directory
            ? source
            : throw new InvalidOperationException(
                $"Data source '{sourceId}' is not a directory, so it has no files and no datasets of files.");
    }

    private async Task<FileDataset> RequireAsync(
        string sourceId, string id, SqlContext? context, CancellationToken cancellationToken) =>
        await GetAsync(sourceId, id, context, cancellationToken)
        ?? throw new InvalidOperationException(
            $"Dataset '{id}' of data source '{sourceId}' is not registered as a dataset of files.");

    /// <summary>The directory of a data source, as the host knows it.</summary>
    private async Task<string> DirectoryOfAsync(DataSource source, SqlContext? context, CancellationToken cancellationToken)
    {
        var connection = await DirectoryRegistry.FindConnectionAsync(sql, source.DirectoryConnectionId!, context, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Connection '{source.DirectoryConnectionId}', which data source '{source.Id}' is a directory of, no longer exists.");
        return directories.Resolve(connection, source.Directory!);
    }

    /// <summary>
    /// When a file was last written, to the millisecond: as much as every engine keeps of a
    /// moment, so that what was recorded of a file can be compared with the file.
    /// </summary>
    private static DateTimeOffset ModifiedAt(FileInfo file) => ToMillisecond(new DateTimeOffset(file.LastWriteTimeUtc));

    private static DateTimeOffset Now() => ToMillisecond(DateTimeOffset.UtcNow);

    private static DateTimeOffset ToMillisecond(DateTimeOffset moment) =>
        new(moment.Ticks - (moment.Ticks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);

    private Task<List<RegistryRow>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        RegistryRow.ReadAllAsync(sql, table, filters, sorts, context, cancellationToken);

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";
}
