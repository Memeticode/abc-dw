using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace AbcDw;

/// <summary>
/// Makes data sources of files, and loads the rows of their files into the tables they read.
/// </summary>
/// <remarks>
/// <para>
/// A data source of files is one feed: the files of one directory that one pattern takes, read
/// one way into one table. That table is the source's one dataset and has the source's ID. A
/// directory is read by as many sources as it holds kinds of file, and a file by one of them.
/// <see cref="DataSourceController"/> reads such a source as it does any other: its rows, its
/// description, and the comments on its columns. It is made, loaded, and dropped here.
/// </para>
/// <para>
/// Making one is one <see cref="BatchCommand"/>: the records, the table, and the view are made
/// together, or not at all. It copies no rows.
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
public sealed class FileSourceController(ISqlDbController sql, AllowedDirectories directories)
{
    /// <summary>How long the database is given for one statement of a load, unless the caller says otherwise.</summary>
    public static readonly TimeSpan StatementTimeout = TimeSpan.FromHours(1);

    private readonly DataSourceController _sources = new(sql);

    /// <summary>
    /// The files a directory of a connection holds now, by name in order, each with the data
    /// source that reads it, when one does. This is what someone who is about to make a data
    /// source of files chooses from, so no data source is asked for.
    /// </summary>
    /// <param name="connectionId">The ID of the connection to a directory.</param>
    /// <param name="directory">
    /// Where the files are from the connection's directory: the names of the directories on the
    /// way with a <c>/</c> between them, or nothing for the connection's directory itself.
    /// </param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">The directory is not written as one under its connection's.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection does not exist, or the directory is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory is not there, or cannot be read.</exception>
    public async Task<IReadOnlyList<DirectoryFile>> ListFilesAsync(
        string connectionId, string directory, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var path = await ResolveAsync(connectionId, directory, context, cancellationToken);
        var read = await PatternsInAsync(
            connectionId, await NowAsync(directory, context, cancellationToken), context, cancellationToken);
        return AllowedDirectories.FilesIn(path)
            .Select(file => new DirectoryFile(
                file.Name,
                file.Length,
                ModifiedAt(file),
                read.FirstOrDefault(each => FileSource.Matches(each.Pattern, file.Name)).SourceId))
            .ToArray();
    }

    /// <summary>
    /// The directories a directory of a connection holds itself, by name in order: where
    /// someone who is choosing the directory of a data source can go on to.
    /// </summary>
    /// <exception cref="ArgumentException">The directory is not written as one under its connection's.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection does not exist, or the directory is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory is not there, or cannot be read.</exception>
    public async Task<IReadOnlyList<string>> ListDirectoriesAsync(
        string connectionId, string directory, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        AllowedDirectories.DirectoriesIn(await ResolveAsync(connectionId, directory, context, cancellationToken));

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
    /// Reads the start of a file of a directory of a connection as delimited text, for someone
    /// who is about to make a data source of such files, or null when the directory has no file
    /// of that name. Nothing is kept.
    /// </summary>
    /// <param name="connectionId">The ID of the connection to a directory.</param>
    /// <param name="directory">Where the file is from the connection's directory, as <see cref="ListFilesAsync(string, string, SqlContext?, CancellationToken)"/> takes it.</param>
    /// <param name="fileName">The name of the file, as that list gives it.</param>
    /// <param name="delimiter">The character between the cells of a row, or null to find it from the first line.</param>
    /// <param name="quote">The character a cell is put in to hold what it otherwise could not, or null when the file uses none.</param>
    /// <param name="hasHeader">Whether the first line names the columns.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="MaxPreviewRows"/>.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">
    /// The limit is out of range, the delimiter and the quote break a rule, or the directory is
    /// not written as one under its connection's.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The connection does not exist, or the directory is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory or the file cannot be read.</exception>
    /// <exception cref="InvalidDataException">The file is not text in UTF-8.</exception>
    public async Task<FilePreview?> PreviewAsync(
        string connectionId,
        string directory,
        string fileName,
        char? delimiter = null,
        char? quote = '"',
        bool hasHeader = true,
        int limit = 50,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        CheckPreviewLimit(limit);
        return await PreviewInAsync(
            await ResolveAsync(connectionId, directory, context, cancellationToken),
            fileName,
            delimiter,
            quote,
            hasHeader,
            limit,
            cancellationToken);
    }

    private static void CheckPreviewLimit(int limit)
    {
        if (limit is < 1 or > MaxPreviewRows)
        {
            throw new ArgumentException($"The start of a file is shown with from 1 to {MaxPreviewRows} rows, not {limit}.");
        }
    }

    /// <summary>The start of a file of a directory the host may read, or null when the directory has no file of that name.</summary>
    private static async Task<FilePreview?> PreviewInAsync(
        string directory,
        string fileName,
        char? delimiter,
        char? quote,
        bool hasHeader,
        int limit,
        CancellationToken cancellationToken)
    {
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
            var proposed = (header is null ? null : FileSource.ColumnNameOf(header)) ?? $"column_{at + 1}";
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
    /// Reads which files a data source of files reads and how, as it was made, or null when
    /// there is no data source of that ID or it is not one of files.
    /// </summary>
    public async Task<FileSource?> GetAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        // The table of a data source of files is its one dataset, and has the source's ID.
        var id = sourceId;
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        if (await _sources.GetDatasetAsync(sourceId, id, context, cancellationToken) is not { } dataset)
        {
            return null;
        }

        var rows = await ReadAllAsync(
            FileSourceRegistry.FileSources, FileSourceRegistry.DatasetIs(sourceId, id), [], context, cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var found = await ReadAllAsync(
            FileSourceRegistry.FileSourceColumns, FileSourceRegistry.DatasetIs(sourceId, id), [], context, cancellationToken);
        return FileSourceRegistry.ToFileSource(rows[0], found, dataset, await FoldersOfAsync(sourceId, context, cancellationToken));
    }

    /// <summary>The folders of a data source. None where it has none, or the database does not keep folders yet.</summary>
    private async Task<FileSourceFolders> FoldersOfAsync(string sourceId, SqlContext? context, CancellationToken cancellationToken)
    {
        if (!await FileSourceRegistry.KeepsFoldersAsync(sql, context, cancellationToken))
        {
            return FileSourceFolders.None;
        }

        var rows = await ReadAllAsync(
            FileSourceRegistry.Folders, FileSourceRegistry.DatasetIs(sourceId, sourceId), [], context, cancellationToken);
        return rows.Count == 0 ? FileSourceFolders.None : FileSourceRegistry.ToFolders(rows[0]).Folders;
    }

    /// <summary>The folders of the sources of a connection that have any. None where the database does not keep folders yet.</summary>
    private async Task<IReadOnlyList<(string SourceId, FileSourceFolders Folders)>> FoldersOnAsync(
        string connectionId, SqlContext? context, CancellationToken cancellationToken)
    {
        if (!await FileSourceRegistry.KeepsFoldersAsync(sql, context, cancellationToken))
        {
            return [];
        }

        var onConnection = (await ReadAllAsync(
                FileSourceRegistry.SourceDirectories, FileSourceRegistry.OnConnection(connectionId), [], context, cancellationToken))
            .Select(each => FileSourceRegistry.ToSourceDirectory(each).SourceId)
            .ToHashSet(StringComparer.Ordinal);
        return (await ReadAllAsync(FileSourceRegistry.Folders, [], [], context, cancellationToken))
            .Select(FileSourceRegistry.ToFolders)
            .Where(each => onConnection.Contains(each.SourceId))
            .OrderBy(each => each.SourceId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Checks the folders a data source is to move its files to: that each is a directory
    /// under its connection's that is there, is not the directory its files arrive in, and is
    /// not a directory a data source reads its files from.
    /// </summary>
    /// <exception cref="ArgumentException">A folder is written as none can be, is where the files arrive, or the two are one.</exception>
    /// <exception cref="InvalidOperationException">A folder is not there, may not be read, or is read by a data source.</exception>
    private async Task CheckFoldersAsync(
        DataSource source, FileSourceFolders folders, SqlContext? context, CancellationToken cancellationToken)
    {
        folders.Check(source.Directory!);
        var connection = await FileSourceRegistry.FindConnectionAsync(sql, source.DirectoryConnectionId!, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{source.DirectoryConnectionId}' does not exist.");
        var readers = (await ReadAllAsync(
                FileSourceRegistry.SourceDirectories, FileSourceRegistry.OnConnection(connection.Id), [], context, cancellationToken))
            .Select(FileSourceRegistry.ToSourceDirectory)
            .OrderBy(each => each.SourceId, StringComparer.Ordinal)
            .ToArray();

        // The folders are held to the rules as they are now, with the value of each variable they name.
        var arrivals = await NowAsync(source.Directory!, context, cancellationToken);
        var now = new List<string>();
        foreach (var (folder, what) in new[] { (folders.Archive, "archive"), (folders.Rejected, "rejected") })
        {
            if (folder is null)
            {
                continue;
            }

            var place = await NowAsync(folder, context, cancellationToken);
            if (string.Equals(place, arrivals, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"The {what} folder is the directory the files arrive in. A file is moved out of that directory, " +
                    "so the folder is another one.");
            }

            if (now.Contains(place, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "The archive folder and the rejected folder are the same directory. They are two, so that a file that " +
                    "was copied is told from one that was not.");
            }

            now.Add(place);
            if (!Directory.Exists(directories.Resolve(connection, place)))
            {
                throw new InvalidOperationException(
                    $"The {what} folder {PlaceOf(connection, place)} is not there, as the host sees it. It is made " +
                    "first, by whoever keeps the directory: AbcDw makes no directory.");
            }

            foreach (var reader in readers)
            {
                if (string.Equals(await AsItIsNowAsync(reader.Directory, context, cancellationToken), place, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"The {what} folder {PlaceOf(connection, place)} is where data source '{reader.SourceId}' reads its files " +
                        "from. A file that is moved there would be read as one of its files.");
                }
            }
        }
    }

    /// <summary>
    /// A path under a connection's directory as it is now: as it is written, with the value of
    /// each environment variable it names in place of the tag, which is what the host reads.
    /// A path that names no variable is as it is written.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The path names a variable there is none of, or comes to something that cannot be a path
    /// under a connection's directory, such as one with <c>..</c> in it.
    /// </exception>
    private async Task<string> NowAsync(string written, SqlContext? context, CancellationToken cancellationToken)
    {
        if (!EnvironmentValues.AreNamedIn(written))
        {
            return written;
        }

        try
        {
            var now = (await EnvironmentValues.ReadAsync(sql, context, cancellationToken)).ApplyAsText(written, "directory");
            AllowedDirectories.CheckRelative(now);
            return now;
        }
        catch (ArgumentException refused)
        {
            throw new InvalidOperationException($"The directory '{written}' cannot be read as it is written now. {refused.Message}");
        }
    }

    /// <summary>A path as it is now, or as it is written where what it comes to now cannot be said: for telling two paths apart.</summary>
    private async Task<string> AsItIsNowAsync(string written, SqlContext? context, CancellationToken cancellationToken)
    {
        try
        {
            return await NowAsync(written, context, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return written;
        }
    }

    /// <summary>
    /// The directory a data source of files reads and the folders it moves its files to, each
    /// as it is now: from the directory of its connection, with the value of each environment
    /// variable it names in place of the tag.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is not one of files, or a path names a variable there
    /// is none of, or comes to something that cannot be a path under a connection's directory.
    /// </exception>
    public async Task<FileSourcePlaces> GetPlacesAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var folders = await FoldersOfAsync(sourceId, context, cancellationToken);
        return new FileSourcePlaces(
            await NowAsync(source.Directory!, context, cancellationToken),
            folders.Archive is null ? null : await NowAsync(folders.Archive, context, cancellationToken),
            folders.Rejected is null ? null : await NowAsync(folders.Rejected, context, cancellationToken));
    }

    /// <summary>How a message names a directory under a connection's.</summary>
    private static string PlaceOf(DirectoryConnection connection, string relative) => relative.Length == 0
        ? $"(the directory of connection '{connection.Id}' itself)"
        : $"{relative} of connection '{connection.Id}'";

    /// <summary>
    /// Gives a data source of files the folders its files are moved to, in place of those it
    /// had. Files that were moved before stay where they are, and are still read from there.
    /// </summary>
    /// <param name="sourceId">The ID of the data source.</param>
    /// <param name="folders">The folders, or <see cref="FileSourceFolders.None"/> for files that stay where they arrive.</param>
    /// <param name="context">Who is changing them and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">A folder is written as none can be, is where the files arrive, or the two are one.</exception>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is not one of files, or a folder is not there, may not
    /// be read, or is read by a data source.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables of folders are missing: the database was set up before they were kept.</exception>
    public async Task SetFoldersAsync(
        string sourceId, FileSourceFolders folders, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanSetFoldersAsync(sourceId, folders, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that give the data source of files its folders. See <see cref="SetFoldersAsync"/>.</summary>
    public async Task<BatchCommand> PlanSetFoldersAsync(
        string sourceId, FileSourceFolders folders, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        await RequireAsync(sourceId, context, cancellationToken);
        await FileSourceRegistry.RequireFoldersAsync(sql, context, cancellationToken);
        await CheckFoldersAsync(source, folders, context, cancellationToken);
        return new BatchCommand([.. FileSourceRegistry.SetFolders(sourceId, folders)]);
    }

    /// <summary>
    /// Makes a data source of files: records the source with the directory its files are in,
    /// which of them it reads and how, creates the table their rows are copied into, and creates
    /// the view that transformations read, all as one change. No row is copied:
    /// <see cref="LoadAsync"/> does that.
    /// </summary>
    /// <remarks>
    /// A data source of files is one feed: the files of one directory that one pattern takes,
    /// read one way into one table. The table is its only dataset and has the source's ID, so
    /// SQL reads it as <c>source_orders.orders</c>. A directory can be read by as many sources
    /// as there are kinds of file in it, and a file is read by one of them.
    /// </remarks>
    /// <param name="source">The data source, which names a connection to a directory and a directory under it.</param>
    /// <param name="definition">Which files it reads and how, said for the same source.</param>
    /// <param name="context">Who is making it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The source or the definition breaks a rule of its own, the source names no directory, the
    /// definition is said for another source, or a file the pattern takes now does not have one
    /// of the columns.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// There is a data source of that ID already, or a schema that would be its own, its
    /// connection does not exist, another source reads the same files of the directory or a
    /// file this one would read, or the directory cannot be read.
    /// </exception>
    public async Task CreateAsync(
        DataSource source, FileSource definition, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanCreateAsync(source, definition, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that make the data source of files, with the files as they are now.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DataSource source, FileSource definition, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(definition);
        if (source.Type is not DataSourceType.Directory)
        {
            throw new ArgumentException(
                $"Data source '{source.Id}' names no connection to a directory, so there are no files for it to read.");
        }

        if (definition.SourceId != source.Id)
        {
            throw new ArgumentException(
                $"Which files data source '{source.Id}' reads is said for data source '{definition.SourceId}'. " +
                "The two are one source.");
        }

        definition.Check();
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var recorded = await _sources.PlanRecordAsync(
            source, [source.Schema, source.IngestSchema], context, cancellationToken);
        if (await FileSourceRegistry.FindConnectionAsync(sql, source.DirectoryConnectionId!, context, cancellationToken) is null)
        {
            throw new InvalidOperationException($"Connection '{source.DirectoryConnectionId}' does not exist.");
        }

        var label = $"Data source '{source.Id}'";
        var dataset = definition.ToDataset(source);
        dataset.Check();
        if (definition.Folders.Any)
        {
            await FileSourceRegistry.RequireFoldersAsync(sql, context, cancellationToken);
            await CheckFoldersAsync(source, definition.Folders, context, cancellationToken);
        }

        // A directory that files are moved to is not one a source reads: what was moved there would be read as its files.
        var arrivals = await NowAsync(source.Directory!, context, cancellationToken);
        foreach (var each in await FoldersOnAsync(source.DirectoryConnectionId!, context, cancellationToken))
        {
            foreach (var folder in new[] { each.Folders.Archive, each.Folders.Rejected }.OfType<string>())
            {
                if (string.Equals(await AsItIsNowAsync(folder, context, cancellationToken), arrivals, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"{label} cannot read {PlaceOf(source)}: data source '{each.SourceId}' moves its files there, and a file that " +
                        "was moved there would be read as a file of this one.");
                }
            }
        }

        // A file is one source's, as a table is one dataset's.
        var others = await PatternsInAsync(source.DirectoryConnectionId!, arrivals, context, cancellationToken);
        if (others.FirstOrDefault(other => string.Equals(other.Pattern, definition.Pattern, StringComparison.OrdinalIgnoreCase))
            is { SourceId: { } same })
        {
            throw new InvalidOperationException(
                $"The files {definition.Pattern} of {PlaceOf(source)} are already read by data source '{same}'.");
        }

        IReadOnlyList<FileInfo> files;
        try
        {
            var directory = await DirectoryOfAsync(source, context, cancellationToken);
            files = AllowedDirectories.FilesIn(directory).Where(file => definition.Takes(file.Name)).ToArray();
        }
        catch (IOException unread)
        {
            throw new InvalidOperationException($"{label} cannot be made. {unread.Message}");
        }

        foreach (var file in files)
        {
            if (others.FirstOrDefault(other => FileSource.Matches(other.Pattern, file.Name)) is { SourceId: { } taken })
            {
                throw new InvalidOperationException(
                    $"{label} cannot be made because its pattern {definition.Pattern} takes the file {file.Name}, " +
                    $"which data source '{taken}' reads already. A file is read by one data source.");
            }

            try
            {
                CheckFirstLine(file.FullName, file.Name, definition);
            }
            catch (InvalidDataException unlike)
            {
                // What is wrong with a file is what is wrong with the request: the source is not as the files are.
                throw new ArgumentException(unlike.Message);
            }
        }

        // A consumer reads the views of a data source, and so does SQL that users write, as the
        // engineer's role. Neither is given the schema that holds the table the files are
        // copied into: that is read through the view.
        ISqlCommand[] readable = sql.Dialect.RunsAsRoles
            ? [new GrantSchemaCommand(source.Schema, AbcDwRoles.Consumer, SqlSchemaAccess.Read)]
            : [];
        await AbcDwRoles.RequireAsync(sql, context, cancellationToken);
        var dialect = sql.Dialect;
        var table = definition.IngestTable();
        var view =
            $"SELECT {string.Join(", ", dataset.Columns.Select(column => dialect.ReadAs(column)))} " +
            $"FROM {dialect.Quote(table.Name)}";
        return new BatchCommand(
        [
            .. recorded,
            FileSourceRegistry.InsertDirectory(source),
            .. DataSourceRegistry.Insert(dataset, context),
            .. FileSourceRegistry.Insert(definition),
            .. definition.Folders.Any ? [FileSourceRegistry.InsertFolders(source.Id, definition.Folders)] : Array.Empty<ISqlCommand>(),
            new CreateSchemaCommand(source.Schema),
            .. readable,
            new CreateSchemaCommand(source.IngestSchema),
            new CreateTableCommand(table),
            new CreateOrReplaceViewCommand(new SqlView { Name = dataset.Relation, Definition = view }),
        ]);
    }

    /// <summary>
    /// Drops a data source of files whole: its view, the table its rows were copied into, with
    /// every row in it, its two schemas, and the record of it, with its description, the
    /// comments users gave its columns, and what was recorded of its loads. Its files are left
    /// where they are.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is not one of files, or a view in the database still
    /// reads it.
    /// </exception>
    public async Task DropAsync(string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropAsync(sourceId, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that drop the data source of files.</summary>
    public async Task<BatchCommand> PlanDropAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);

        // A source is its one table, so the two go together. One that was made when a directory
        // was a source can have several, and they all go.
        var commands = new List<ISqlCommand>();
        foreach (var dataset in await _sources.ListDatasetsAsync(sourceId, context, cancellationToken))
        {
            commands.AddRange(await _sources.PlanRemoveDatasetAsync(
                source,
                dataset.Id,
                [
                    new DropObjectCommand(source.IngestTableOf(dataset.Id), SqlObjectKind.Table),
                    .. FileSourceRegistry.DeleteDataset(
                        sourceId,
                        dataset.Id,
                        await FileSourceRegistry.KeepsRejectedFilesAsync(sql, context, cancellationToken),
                        await FileSourceRegistry.KeepsFoldersAsync(sql, context, cancellationToken)),
                ],
                context,
                cancellationToken));
        }

        return new BatchCommand(
        [
            .. commands,
            new DropSchemaCommand(source.Schema),
            new DropSchemaCommand(source.IngestSchema),
            FileSourceRegistry.DeleteDirectory(sourceId),
            .. DataSourceRegistry.DeleteSource(sourceId),
        ]);
    }

    /// <summary>
    /// The files of a data source of files, by name in order: those in its directory that its
    /// pattern takes, each said to be new, copied, changed since it was copied, or still
    /// arriving, and those a load copied that are no longer there, each said to be in the
    /// archive folder, with where, or gone.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is not one of files, its connection is gone, or its
    /// directory is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory is not there, or cannot be read.</exception>
    public async Task<IReadOnlyList<DatasetFile>> GetFilesAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var definition = await RequireAsync(sourceId, context, cancellationToken);
        var files = (await ListAsync(source, definition, context, cancellationToken)).Files;

        // A file is marked with the latest load that rejected it as it is now. One that has been
        // written since, or copied since, is as any other file.
        var rejections = (await RejectedAsync(sourceId, context, cancellationToken))
            .GroupBy(rejection => rejection.File.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.MaxBy(rejection => rejection.Load), StringComparer.Ordinal);
        return files
            .Select(file => file.State is not DatasetFileState.Gone
                && file.ArchivedAs is null
                && rejections.TryGetValue(file.Name, out var rejection)
                && rejection.Load > (file.Load ?? 0)
                && rejection.File.Size == file.Size
                && rejection.File.ModifiedAt == file.ModifiedAt
                    ? file with { Rejection = new DatasetFileRejection(rejection.Load, rejection.File.Reason) }
                    : file)
            .ToArray();
    }

    /// <summary>The files the loads of a data source rejected, each with its load. None where the database does not record them yet.</summary>
    private async Task<IReadOnlyList<(int Load, RejectedFile File)>> RejectedAsync(
        string sourceId, SqlContext? context, CancellationToken cancellationToken) =>
        await FileSourceRegistry.KeepsRejectedFilesAsync(sql, context, cancellationToken)
            ? (await ReadAllAsync(
                FileSourceRegistry.RejectedFiles, FileSourceRegistry.DatasetIs(sourceId, sourceId), [], context, cancellationToken))
            .Select(FileSourceRegistry.ToRejected)
            .ToArray()
            : [];

    /// <summary>
    /// The files the loads of a data source of files copied, by name in order, each as it was
    /// when it was copied. The directory is not looked into, so this can be read when it cannot be.
    /// </summary>
    public async Task<IReadOnlyList<DatasetFile>> GetCopiedFilesAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        return (await CopiedAsync(sourceId, context, cancellationToken))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The loads of a data source of files, the latest first. Empty when it has had none, or there is no such source.</summary>
    public async Task<IReadOnlyList<DatasetLoad>> GetLoadsAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await ReadAllAsync(
            FileSourceRegistry.Loads,
            FileSourceRegistry.DatasetIs(sourceId, sourceId),
            FileSourceRegistry.LatestFirst,
            context,
            cancellationToken);
        var rejected = (await RejectedAsync(sourceId, context, cancellationToken))
            .ToLookup(rejection => rejection.Load, rejection => rejection.File);
        return rows
            .Select(FileSourceRegistry.ToLoad)
            .Select(load => rejected.Contains(load.Number)
                ? load with { Rejected = rejected[load.Number].OrderBy(file => file.Name, StringComparer.Ordinal).ToArray() }
                : load)
            .ToArray();
    }

    /// <summary>
    /// Checks the files a load of a data source of files would copy, without loading anything:
    /// each is read from its first line to its last as the load would read it, and everything
    /// that is wrong with it is told, where a load stops at the first. Nothing is written, to
    /// the database or to the directory, and no file is moved.
    /// </summary>
    /// <param name="sourceId">The ID of the data source.</param>
    /// <param name="type">
    /// Which load's files to check: the new and the changed ones, which an incremental load
    /// copies, or every file a reload copies: those in the directory and those in the archive folder.
    /// </param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>
    /// A check for each file, by name in order. Of a file with many problems the first
    /// <see cref="FileCheck.MaxProblemsKept"/> are kept and all are counted. A file that is
    /// still arriving is left out, as a load leaves it.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is not one of files, its connection is gone, or its
    /// directory is one that may not be read.
    /// </exception>
    /// <exception cref="IOException">The directory is not there, or cannot be read.</exception>
    public async Task<IReadOnlyList<FileCheck>> CheckAsync(
        string sourceId,
        DatasetLoadType type = DatasetLoadType.Incremental,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var definition = await RequireAsync(sourceId, context, cancellationToken);
        var listing = await ListAsync(source, definition, context, cancellationToken);
        var files = listing.Files
            .Where(file => file.State is DatasetFileState.New or DatasetFileState.Changed
                || (type is DatasetLoadType.Reload && file.State is DatasetFileState.Loaded))
            .ToArray();

        // Reading a file whole takes the time its size asks for, which the caller does not wait out on its own thread.
        return await Task.Run(
            () => files.Select(file => CheckFile(listing.Paths[file.Name], file, definition, cancellationToken)).ToArray(),
            cancellationToken);
    }

    /// <summary>Reads one file whole and gathers what is wrong with it. A file that cannot be opened says so as its one problem.</summary>
    private static FileCheck CheckFile(string path, DatasetFile file, FileSource definition, CancellationToken cancellationToken)
    {
        long rows = 0;
        long count = 0;
        var kept = new List<FileProblem>();
        void Tell(FileProblem problem)
        {
            count++;
            if (kept.Count < FileCheck.MaxProblemsKept)
            {
                kept.Add(problem);
            }
        }

        try
        {
            foreach (var (_, problem) in Scan(path, file.Name, definition))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (problem is null)
                {
                    rows++;
                }
                else
                {
                    Tell(problem);
                }
            }
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            Tell(new FileProblem(null, $"File {file.Name} could not be read. {unread.Message}"));
        }

        return new FileCheck(file, rows, count, kept);
    }

    /// <summary>
    /// Loads a data source of files from its files, and records the load. An incremental load
    /// copies the files that are new and those that have changed since they were copied, in
    /// place of what it held of them. A reload copies every file that is there, and every
    /// file that was moved to the archive folder, in place of what the source's table held. A
    /// file that cannot be copied is rejected and the others are copied all the same. Where
    /// the source has folders, the files are moved to them once the load is kept.
    /// </summary>
    /// <param name="sourceId">The ID of the data source.</param>
    /// <param name="type">What to copy.</param>
    /// <param name="context">Who is loading it and why, or null when that is not known.</param>
    /// <param name="statementTimeout">
    /// How long the database is given for one statement of the load, such as taking the rows of
    /// one file, or null for <see cref="StatementTimeout"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the load. Nothing of a cancelled load is kept, and it is not recorded.</param>
    /// <returns>
    /// The load as it was recorded. One that rejected a file is <see cref="DatasetLoadStatus.Incomplete"/>
    /// and names each such file with the reason. One that failed says why and has copied
    /// nothing: the dataset holds what it held before. One that did not fail and could not
    /// move a file says so as its error.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A file is copied whole or not at all, and one that is rejected changes nothing: the
    /// table keeps what it held of the file, under a reload too, so a file that cannot be read
    /// takes no rows away. A file is rejected when it is not written as the source's files
    /// are, holds a row that cannot be a row of the table, cannot be opened, or is changed
    /// while it is read.
    /// </para>
    /// <para>
    /// The files that are copied, and the record of them and of those that were rejected, are
    /// kept together or not at all. When a file is rejected, what the load had done is undone,
    /// the files after it are read through once, so that everything that would be rejected is
    /// found in one go, and the load is done again without them.
    /// </para>
    /// <para>
    /// A source with an archive folder has each file that was copied moved there, under
    /// <see cref="FileSource.MovedName"/>: those this load copied, and those an earlier load
    /// copied that are still where they arrived. Where a file goes is recorded with the load,
    /// before it is moved, so a file is either where it arrived or where the record says. A
    /// source with a rejected folder has each file moved there that was rejected for what it
    /// holds, with a note beside it, under <see cref="FileSource.NoteName"/>, that says
    /// everything that is wrong with it; one that could not be opened, or changed while it
    /// was read, stays. No file is ever written over. A file that was written within <see cref="FileSource.SettleTime"/>
    /// is left for the next load by a source that has a folder.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist or is not one of files.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that records rejected files is missing: the database was set up before it was kept.</exception>
    public async Task<DatasetLoad> LoadAsync(
        string sourceId,
        DatasetLoadType type,
        SqlContext? context = null,
        TimeSpan? statementTimeout = null,
        CancellationToken cancellationToken = default)
    {
        var source = await RequireSourceAsync(sourceId, context, cancellationToken);
        var definition = await RequireAsync(sourceId, context, cancellationToken);
        await AbcDwDatabase.RequireTablesAsync(sql, [FileSourceRegistry.RejectedFiles], context, cancellationToken);
        var id = sourceId;
        var table = source.IngestTableOf(id);
        var startedAt = Now();
        var latest = await sql.QueryAsync(
            new GetRowsQuery(FileSourceRegistry.Loads, 1)
            {
                Filters = FileSourceRegistry.DatasetIs(sourceId, id),
                Sorts = FileSourceRegistry.LatestFirst,
            },
            context,
            cancellationToken);
        var number = latest.Rows.Count == 0
            ? 1
            : FileSourceRegistry.ToLoad(new RegistryRow(latest.Columns, latest.Rows[0])).Number + 1;

        DatasetLoad Ended(DatasetLoadStatus status, int filesLoaded, int filesRemoved, long added, long removed, string? error) =>
            new(sourceId, id, number, type, status, startedAt, Now(), filesLoaded, filesRemoved, added, removed, error,
                context?.User, context?.Comment);

        // A place for a file in a folder that no file has yet, on the disk or in this load.
        string Free(string folder, string name, string mark, HashSet<string> chosen)
        {
            for (var copy = 1; ; copy++)
            {
                var place = Path.Combine(folder, FileSource.MovedName(name, mark, startedAt, copy));
                if (!File.Exists(place) && chosen.Add(place))
                {
                    return place;
                }
            }
        }

        DatasetLoad done;
        var moves = new List<(string Name, string From, string To, string What)>();
        var problems = new List<string>();
        try
        {
            var listing = await ListAsync(source, definition, context, cancellationToken);
            var files = listing.Files;
            var copiedBefore = listing.CopiedBefore;
            var keepsFolders = await FileSourceRegistry.KeepsFoldersAsync(sql, context, cancellationToken);
            var (archive, archiveAt, archiveProblem) = await FolderOfAsync(
                listing.Connection, definition.Folders.Archive, "archive", context, cancellationToken);
            var (rejectedFolder, _, rejectedProblem) = await FolderOfAsync(
                listing.Connection, definition.Folders.Rejected, "rejected", context, cancellationToken);
            problems.AddRange(new[] { archiveProblem, rejectedProblem }.OfType<string>());

            // A file that is still arriving is left as it is: not copied, and what the table holds of it stays.
            var arriving = files
                .Where(file => file.State is DatasetFileState.Arriving)
                .Select(file => file.Name)
                .ToHashSet(StringComparer.Ordinal);
            SqlColumnName[] columns =
            [
                .. definition.Columns.Select(column => column.Column.Name),
                .. FileSource.OwnColumns.Select(column => column.Name),
            ];
            var rejected = new List<RejectedFile>();
            var forWhatTheyHold = new HashSet<string>(StringComparer.Ordinal);
            var toArchive = new List<(string Name, string From, string To, string What)>();

            // The load with the rejected files left out: the load as it was recorded, or the file
            // that was rejected on the way, with why and the files that were to be copied after it.
            async Task<(DatasetLoad? Load, DatasetFile? Refused, string? Reason, bool ForWhatItHolds, DatasetFile[] After)> LoadWithoutAsync()
            {
                var aside = rejected.Select(file => file.Name).ToHashSet(StringComparer.Ordinal);
                toArchive.Clear();
                await using var batch = await sql.BeginBatchAsync(context, statementTimeout ?? StatementTimeout, cancellationToken);
                long rowsRemoved = 0;
                var filesRemoved = 0;
                DatasetFile[] toCopy;
                DatasetFile[] replaced = [];
                if (type is DatasetLoadType.Reload)
                {
                    // What the table holds of a file that is rejected or still arriving stays, and everything else gives way.
                    var kept = copiedBefore.Where(file => aside.Contains(file.Name) || arriving.Contains(file.Name)).ToArray();
                    replaced = copiedBefore.Where(file => !aside.Contains(file.Name) && !arriving.Contains(file.Name)).ToArray();
                    rowsRemoved = replaced.Sum(file => file.Rows ?? 0);
                    filesRemoved = files.Count(file => file.State is DatasetFileState.Gone);
                    if (replaced.Length > 0 && kept.Length == 0)
                    {
                        await batch.ExecuteAsync(new DeleteRowsCommand(table) { AllRows = true }, cancellationToken);
                        await batch.ExecuteAsync(FileSourceRegistry.DeleteFiles(sourceId, id), cancellationToken);
                    }
                    else if (replaced.Length > 0)
                    {
                        await batch.ExecuteAsync(
                            new DeleteRowsCommand(table)
                            {
                                Filters = kept
                                    .Select(file => new SqlFilter(new(FileSource.SourceFileColumn), SqlFilterOperator.NotEqual, file.Name))
                                    .ToArray(),
                            },
                            cancellationToken);
                        foreach (var file in replaced)
                        {
                            await batch.ExecuteAsync(FileSourceRegistry.DeleteFile(sourceId, id, file.Name), cancellationToken);
                        }
                    }

                    toCopy = files
                        .Where(file => file.State is DatasetFileState.New or DatasetFileState.Changed or DatasetFileState.Loaded
                            && !aside.Contains(file.Name))
                        .ToArray();
                }
                else
                {
                    // What the dataset holds of a file that has changed gives way to the file as it is now.
                    foreach (var changed in files.Where(file => file.State is DatasetFileState.Changed && !aside.Contains(file.Name)))
                    {
                        rowsRemoved += changed.Rows ?? 0;
                        await batch.ExecuteAsync(
                            new DeleteRowsCommand(table)
                            {
                                Filters = [new SqlFilter(new(FileSource.SourceFileColumn), SqlFilterOperator.Equal, changed.Name)],
                            },
                            cancellationToken);
                        await batch.ExecuteAsync(FileSourceRegistry.DeleteFile(sourceId, id, changed.Name), cancellationToken);
                    }

                    toCopy = files
                        .Where(file => file.State is DatasetFileState.New or DatasetFileState.Changed && !aside.Contains(file.Name))
                        .ToArray();
                }

                var copied = new List<DatasetFile>();
                long rowsAdded = 0;
                for (var at = 0; at < toCopy.Length; at++)
                {
                    var file = toCopy[at];
                    var path = listing.Paths[file.Name];
                    var counter = new RowCounter();
                    FileInfo before;
                    try
                    {
                        before = new FileInfo(path);
                        if (!before.Exists)
                        {
                            throw new IOException($"File {file.Name} is no longer there.");
                        }

                        await batch.ExecuteAsync(
                            new BulkInsertRowsCommand(
                                table, columns, ReadAsync(path, file.Name, definition, startedAt, counter, cancellationToken)),
                            cancellationToken);

                        // A file that was being written while it was read is not one whose rows can be relied on.
                        var after = new FileInfo(path);
                        if (!after.Exists || after.Length != before.Length || ModifiedAt(after) != ModifiedAt(before))
                        {
                            throw new IOException(
                                $"File {file.Name} was changed while it was being read. Load again once it is whole.");
                        }
                    }
                    catch (Exception refusal) when (refusal is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        // The file is at fault and not the load. Leaving here undoes what the batch has done.
                        return (null, file, refusal.Message, refusal is InvalidDataException, toCopy[(at + 1)..]);
                    }

                    copied.Add(file with
                    {
                        State = DatasetFileState.Loaded,
                        Size = before.Length,
                        ModifiedAt = ModifiedAt(before),
                        Rows = counter.Rows,
                        LoadedAt = startedAt,
                        Load = number,
                    });
                    rowsAdded += counter.Rows;
                }

                foreach (var command in FileSourceRegistry.Insert(sourceId, id, copied))
                {
                    await batch.ExecuteAsync(command, cancellationToken);
                }

                var copiedNow = copied.Select(file => file.Name).ToHashSet(StringComparer.Ordinal);
                if (keepsFolders)
                {
                    // Where a file that a reload took the rows of was moved to is no longer told of.
                    foreach (var gone in replaced.Where(file => !copiedNow.Contains(file.Name)))
                    {
                        await batch.ExecuteAsync(FileSourceRegistry.DeleteArchived(sourceId, gone.Name), cancellationToken);
                    }
                }

                if (archive is not null)
                {
                    // What this load copied from where it arrived goes to the archive folder, and so does what an
                    // earlier load copied that is still there. Where each goes is kept with the load, before it is moved.
                    var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var stillThere = files.Where(file => file.State is DatasetFileState.Loaded
                        && file.ArchivedAs is null
                        && !copiedNow.Contains(file.Name)
                        && !aside.Contains(file.Name));
                    foreach (var file in copied.Where(file => file.ArchivedAs is null).Concat(stillThere))
                    {
                        var to = Free(archive, file.Name, "archived", chosen);
                        toArchive.Add((file.Name, listing.Paths[file.Name], to, "archive"));
                        foreach (var command in FileSourceRegistry.SetArchived(
                            sourceId, file.Name, archiveAt!, Path.GetFileName(to), startedAt))
                        {
                            await batch.ExecuteAsync(command, cancellationToken);
                        }
                    }
                }

                // The rows and the record of them are there together, or not at all.
                var load = Ended(
                    rejected.Count == 0 ? DatasetLoadStatus.Succeeded : DatasetLoadStatus.Incomplete,
                    copied.Count,
                    filesRemoved,
                    rowsAdded,
                    rowsRemoved,
                    null) with { Rejected = rejected.Count == 0 ? [] : rejected.ToArray() };
                await batch.ExecuteAsync(FileSourceRegistry.Insert(load), cancellationToken);
                foreach (var command in FileSourceRegistry.InsertRejected(sourceId, id, number, load.Rejected))
                {
                    await batch.ExecuteAsync(command, cancellationToken);
                }

                await batch.CommitAsync(cancellationToken);
                return (load, null, null, false, []);
            }

            while (true)
            {
                var (load, refused, reason, forWhatItHolds, after) = await LoadWithoutAsync();
                if (load is not null)
                {
                    done = load;
                    break;
                }

                var isFirst = rejected.Count == 0;
                rejected.Add(new RejectedFile(refused!.Name, refused.Size, refused.ModifiedAt, reason!));
                if (forWhatItHolds)
                {
                    forWhatTheyHold.Add(refused.Name);
                }

                if (isFirst)
                {
                    // The files after the first that is rejected are read through once, so that the
                    // load is done again once for everything that is wrong, and not once for each file.
                    var found = await Task.Run(
                        () => after
                            .Select(file => (File: file, Problem: FirstProblemOf(listing.Paths[file.Name], file.Name, definition, cancellationToken)))
                            .Where(each => each.Problem.Reason is not null)
                            .ToArray(),
                        cancellationToken);
                    foreach (var (file, problem) in found)
                    {
                        rejected.Add(new RejectedFile(file.Name, file.Size, file.ModifiedAt, problem.Reason!));
                        if (problem.ForWhatItHolds)
                        {
                            forWhatTheyHold.Add(file.Name);
                        }
                    }
                }
            }

            moves.AddRange(toArchive);
            if (rejectedFolder is not null)
            {
                // A file that was rejected for what it holds goes to the rejected folder. One that is in the
                // archive folder, which only a reload reads, stays there.
                var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var arrived = files.Where(file => file.ArchivedAs is null).Select(file => file.Name).ToHashSet(StringComparer.Ordinal);
                moves.AddRange(rejected
                    .Where(file => forWhatTheyHold.Contains(file.Name) && arrived.Contains(file.Name))
                    .Select(file => (file.Name, listing.Paths[file.Name], Free(rejectedFolder, file.Name, "rejected", chosen), "rejected")));
            }
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // The batch has been undone. That the load failed is recorded in a write of its own.
            var failed = Ended(DatasetLoadStatus.Failed, 0, 0, 0, 0, failure.Message);
            await sql.ExecuteAsync(FileSourceRegistry.Insert(failed), context, cancellationToken);
            return failed;
        }

        // The load is kept. A file that cannot be moved stays where it is, and the load says so. A file
        // that went to the rejected folder has a note written beside it, of everything that is wrong with it.
        await Task.Run(
            () =>
            {
                foreach (var move in moves)
                {
                    try
                    {
                        File.Move(move.From, move.To, overwrite: false);
                    }
                    catch (Exception unmoved) when (unmoved is IOException or UnauthorizedAccessException)
                    {
                        problems.Add($"File {move.Name} was not moved to the {move.What} folder. {unmoved.Message}");
                        continue;
                    }

                    if (move.What != "rejected")
                    {
                        continue;
                    }

                    try
                    {
                        var file = done.Rejected.First(each => each.Name == move.Name);
                        var check = CheckFile(
                            move.To,
                            new DatasetFile(file.Name, DatasetFileState.New, file.Size, file.ModifiedAt, null, null, null),
                            definition,
                            cancellationToken);
                        var note = Path.Combine(Path.GetDirectoryName(move.To)!, FileSource.NoteName(Path.GetFileName(move.To)));
                        using var written = new StreamWriter(
                            new FileStream(note, FileMode.CreateNew, FileAccess.Write, FileShare.None),
                            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        written.Write(NoteOf(source, definition, done, file, Path.GetFileName(move.To), check));
                    }
                    catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
                    {
                        problems.Add($"No note was written beside file {move.Name} in the rejected folder. {unwritten.Message}");
                    }
                }
            },
            cancellationToken);

        if (problems.Count == 0)
        {
            return done;
        }

        var told = string.Join(" ", problems);
        told = told.Length > DatasetLoad.MaxErrorLength ? told[..DatasetLoad.MaxErrorLength] : told;
        await sql.ExecuteAsync(FileSourceRegistry.SetError(done, told), context, cancellationToken);
        return done with { Error = told };
    }

    /// <summary>
    /// The note that is written beside a rejected file: which file it is, which load rejected
    /// it, and everything that is wrong with it, each with its line, as a check would tell it.
    /// </summary>
    /// <param name="source">The data source.</param>
    /// <param name="definition">Which files the source reads.</param>
    /// <param name="load">The load that rejected the file.</param>
    /// <param name="file">The file as the load rejected it, with the first thing that was wrong with it.</param>
    /// <param name="movedName">The name the file has in the rejected folder.</param>
    /// <param name="check">What reading the file whole came to.</param>
    private static string NoteOf(
        DataSource source, FileSource definition, DatasetLoad load, RejectedFile file, string movedName, FileCheck check)
    {
        var line = Environment.NewLine;
        var note = new StringBuilder();
        note.Append(CultureInfo.InvariantCulture, $"{file.Name} was rejected by load {load.Number} of data source {source.Id}, ");
        note.Append(CultureInfo.InvariantCulture, $"which started at {load.StartedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC.{line}");
        note.Append(CultureInfo.InvariantCulture, $"Nothing of it was copied: the source holds of it what it held before.{line}");
        note.Append(CultureInfo.InvariantCulture, $"It was moved here as {movedName}.{line}{line}");

        // A file that reads well now was rejected for what the load said, which is then all there is to tell.
        var problems = check.ProblemCount == 0 ? [new FileProblem(null, file.Reason)] : check.Problems;
        var count = Math.Max(check.ProblemCount, 1);
        note.Append(count == 1
            ? "1 thing is wrong with it:"
            : count > problems.Count
                ? string.Create(CultureInfo.InvariantCulture, $"{count} things are wrong with it. The first {problems.Count}:")
                : string.Create(CultureInfo.InvariantCulture, $"{count} things are wrong with it:"));
        note.Append(line).Append(line);
        foreach (var problem in problems)
        {
            note.Append(problem.Line is { } at
                ? string.Create(CultureInfo.InvariantCulture, $"Line {at}: {problem.Message}")
                : problem.Message);
            note.Append(line);
        }

        if (count > problems.Count)
        {
            note.Append(CultureInfo.InvariantCulture, $"And {count - problems.Count} more after these.{line}");
        }

        note.Append(line);
        note.Append(CultureInfo.InvariantCulture, $"Put right, the file goes back to {PlaceOf(source)}, under a name that {definition.Pattern} takes, ");
        note.Append(CultureInfo.InvariantCulture, $"and the next load copies it.{line}");
        return note.ToString();
    }

    /// <summary>A folder of a source as the host knows it, or why no file can be moved to it. Neither for a source without that folder.</summary>
    private async Task<(string? Path, string? Relative, string? Problem)> FolderOfAsync(
        DirectoryConnection connection, string? written, string what, SqlContext? context, CancellationToken cancellationToken)
    {
        if (written is null)
        {
            return (null, null, null);
        }

        try
        {
            var relative = await NowAsync(written, context, cancellationToken);
            var folder = directories.Resolve(connection, relative);
            return Directory.Exists(folder)
                ? (folder, relative, null)
                : (null, null, $"The {what} folder {PlaceOf(connection, relative)} is not there, so no file was moved to it.");
        }
        catch (Exception refused) when (refused is InvalidOperationException or ArgumentException)
        {
            return (null, null, $"No file was moved to the {what} folder. {refused.Message}");
        }
    }

    /// <summary>
    /// The first thing that is wrong with a file, as a load says it, and whether it is wrong
    /// for what it holds and not for how it could be reached. No reason for a file that reads well.
    /// </summary>
    private static (string? Reason, bool ForWhatItHolds) FirstProblemOf(
        string path, string name, FileSource definition, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var (_, problem) in Scan(path, name, definition))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (problem is not null)
                {
                    return (ReasonOf(name, problem), true);
                }
            }

            return (null, false);
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return ($"File {name} could not be read. {unread.Message}", false);
        }
    }

    /// <summary>What is wrong with a file as a load says it: with the file's name, and the line where it is about one.</summary>
    private static string ReasonOf(string name, FileProblem problem) =>
        problem.Line is { } line ? Refused(name, line, problem.Message).Message : problem.Message;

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
        FileSource definition,
        DateTimeOffset loadedAt,
        RowCounter counter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The file is read as the rows are asked for, and not on the way to asking for the first.
        await Task.Yield();
        foreach (var (values, problem) in Scan(path, name, definition))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (problem is not null)
            {
                // A load takes a file whole or not at all, so the first thing wrong with it ends the reading.
                throw new InvalidDataException(ReasonOf(name, problem));
            }

            values![^2] = name;
            values[^1] = loadedAt;
            counter.Rows++;
            yield return values;
        }
    }

    /// <summary>
    /// Reads a file from its first line to its last as a load would, and gives what each row
    /// came to: the values of the dataset's columns that come from the files, with two places
    /// left after them for the dataset's own, or what is wrong with the row. Reading goes on
    /// past a row that has something wrong with it. It ends at something that is wrong with
    /// the file as a whole, which has no line: text that is not UTF-8, or a first line that
    /// does not name the dataset's columns.
    /// </summary>
    private static IEnumerable<(object?[]? Values, FileProblem? Problem)> Scan(string path, string name, FileSource definition)
    {
        using var text = Open(path);
        var problems = new List<DelimitedTextProblem>();
        using var rows = DelimitedText.ReadRows(text, definition.Delimiter, definition.Quote, problems).GetEnumerator();
        var places = definition.HasHeader ? null : definition.Columns.Select(column => column.Position!.Value - 1).ToArray();
        var cells = places is null ? 0 : places.Max() + 1;
        var told = 0;
        while (true)
        {
            var isText = true;
            try
            {
                if (!rows.MoveNext())
                {
                    break;
                }
            }
            catch (DecoderFallbackException)
            {
                isText = false;
            }

            if (!isText)
            {
                yield return (null, new FileProblem(null, NotUtf8(name).Message));
                yield break;
            }

            var row = rows.Current;
            if (problems.Count > told)
            {
                // The row is not written as a row is, so nothing is made of its cells.
                for (; told < problems.Count; told++)
                {
                    yield return (null, new FileProblem(problems[told].Line, problems[told].Message));
                }

                continue;
            }

            if (places is null)
            {
                string? unnamed = null;
                try
                {
                    places = PlacesIn(row, name, definition);
                }
                catch (InvalidDataException refusal)
                {
                    unnamed = refusal.Message;
                }

                if (unnamed is not null)
                {
                    yield return (null, new FileProblem(null, unnamed));
                    yield break;
                }

                cells = row.Cells.Count;
                continue;
            }

            if (definition.HasHeader ? row.Cells.Count != cells : row.Cells.Count < cells)
            {
                yield return (
                    null,
                    new FileProblem(
                        row.Line,
                        definition.HasHeader
                            ? $"It has {Cells(row.Cells.Count)}, and the first line of the file names {cells} columns."
                            : $"It has {Cells(row.Cells.Count)}, and the dataset reads column {cells} of each row."));
                continue;
            }

            var values = new object?[places.Length + 2];
            List<FileProblem>? refused = null;
            for (var i = 0; i < places.Length; i++)
            {
                try
                {
                    values[i] = ReferenceDataImportController.ReadCell(row.Cells[places[i]], definition.Columns[i].Column);
                }
                catch (ArgumentException refusal)
                {
                    var column = definition.Columns[i];
                    (refused ??= []).Add(new FileProblem(
                        row.Line,
                        $"{(definition.HasHeader ? $"Column '{column.Header}'" : $"Column {column.Position}")}: {refusal.Message}"));
                }
            }

            if (refused is null)
            {
                yield return (values, null);
                continue;
            }

            foreach (var problem in refused)
            {
                yield return (null, problem);
            }
        }

        for (; told < problems.Count; told++)
        {
            yield return (null, new FileProblem(problems[told].Line, problems[told].Message));
        }
    }

    /// <summary>
    /// Checks the first line of a file against a dataset whose files name their columns: that
    /// it names each column of the dataset, once. A file with nothing in it is not looked at.
    /// </summary>
    /// <exception cref="InvalidDataException">The first line does not, or the file is not written as delimited text is.</exception>
    private static void CheckFirstLine(string path, string name, FileSource definition)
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
    private static int[] PlacesIn(DelimitedTextRow first, string name, FileSource definition)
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

    /// <summary>The files of a source as they are now, with what they are set against and where each is read from.</summary>
    /// <param name="Connection">The connection the source's directory is under.</param>
    /// <param name="CopiedBefore">The files the loads copied, each as it was then.</param>
    /// <param name="Files">The files, by name in order.</param>
    /// <param name="Paths">Where each file that is there is read from, by its name: where it arrived, or where it was moved to.</param>
    private sealed record Listing(
        DirectoryConnection Connection,
        IReadOnlyList<DatasetFile> CopiedBefore,
        IReadOnlyList<DatasetFile> Files,
        IReadOnlyDictionary<string, string> Paths);

    /// <summary>
    /// The files of a data source: those of its directory that its pattern takes, set against
    /// the files its loads copied, and those its loads moved to the archive folder.
    /// </summary>
    private async Task<Listing> ListAsync(
        DataSource source, FileSource definition, SqlContext? context, CancellationToken cancellationToken)
    {
        var connection = await FileSourceRegistry.FindConnectionAsync(sql, source.DirectoryConnectionId!, context, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Connection '{source.DirectoryConnectionId}', which data source '{source.Id}' is a directory of, no longer exists.");
        var directory = directories.Resolve(connection, await NowAsync(source.Directory!, context, cancellationToken));
        var copied = await CopiedAsync(source.Id, context, cancellationToken);

        // Where the file of each name was moved to, as the host knows the place.
        var archived = new Dictionary<string, (string Relative, string Path)>(StringComparer.Ordinal);
        if (await FileSourceRegistry.KeepsFoldersAsync(sql, context, cancellationToken))
        {
            var moved = await ReadAllAsync(
                FileSourceRegistry.ArchivedFiles, FileSourceRegistry.DatasetIs(source.Id, source.Id), [], context, cancellationToken);
            foreach (var (name, folder, archivedName) in moved.Select(FileSourceRegistry.ToArchived))
            {
                try
                {
                    archived[name] = (
                        folder.Length == 0 ? archivedName : $"{folder}/{archivedName}",
                        Path.Combine(directories.Resolve(connection, folder), archivedName));
                }
                catch (Exception refused) when (refused is InvalidOperationException or ArgumentException)
                {
                    // A folder that may no longer be read holds nothing that is read.
                }
            }
        }

        var (files, paths) = FilesOf(definition, directory, copied, archived, Now());
        return new(connection, copied, files, paths);
    }

    /// <summary>
    /// The files of a dataset, by name in order, and where each that is there is read from:
    /// those of a directory that its pattern takes, set against the files its loads copied,
    /// and the copied ones that were moved to the archive folder and are there.
    /// </summary>
    private static (IReadOnlyList<DatasetFile> Files, IReadOnlyDictionary<string, string> Paths) FilesOf(
        FileSource definition,
        string directory,
        IReadOnlyList<DatasetFile> copied,
        IReadOnlyDictionary<string, (string Relative, string Path)> archived,
        DateTimeOffset now)
    {
        var copiedAs = copied.ToDictionary(file => file.Name, StringComparer.Ordinal);
        var files = new List<DatasetFile>();
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in AllowedDirectories.FilesIn(directory).Where(file => definition.Takes(file.Name)))
        {
            paths[file.Name] = file.FullName;
            var modifiedAt = ModifiedAt(file);

            // A source that moves its files leaves one alone that may still be being written.
            var isArriving = definition.Folders.Any && now - modifiedAt < FileSource.SettleTime;
            if (!copiedAs.Remove(file.Name, out var before))
            {
                files.Add(new DatasetFile(
                    file.Name, isArriving ? DatasetFileState.Arriving : DatasetFileState.New, file.Length, modifiedAt, null, null, null));
            }
            else if (before.Size == file.Length && before.ModifiedAt == modifiedAt)
            {
                files.Add(before);
            }
            else
            {
                files.Add(before with
                {
                    State = isArriving ? DatasetFileState.Arriving : DatasetFileState.Changed,
                    Size = file.Length,
                    ModifiedAt = modifiedAt,
                });
            }
        }

        foreach (var absent in copiedAs.Values)
        {
            if (archived.TryGetValue(absent.Name, out var place) && File.Exists(place.Path))
            {
                paths[absent.Name] = place.Path;
                files.Add(absent with { ArchivedAs = place.Relative });
            }
            else
            {
                files.Add(absent with { State = DatasetFileState.Gone });
            }
        }

        return (files.OrderBy(file => file.Name, StringComparer.Ordinal).ToArray(), paths);
    }

    /// <summary>The files the loads of a data source of files copied, each as it was then.</summary>
    private async Task<IReadOnlyList<DatasetFile>> CopiedAsync(
        string sourceId, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadAllAsync(FileSourceRegistry.Files, FileSourceRegistry.DatasetIs(sourceId, sourceId), [], context, cancellationToken))
        .Select(FileSourceRegistry.ToFile)
        .ToArray();

    /// <summary>
    /// The pattern of each data source that reads a directory of a connection, by the source's
    /// ID in order. Two sources read the same directory when they name the same connection and
    /// the same way from it, whatever the case of the letters.
    /// </summary>
    private async Task<IReadOnlyList<(string SourceId, string Pattern)>> PatternsInAsync(
        string connectionId, string directory, SqlContext? context, CancellationToken cancellationToken)
    {
        // Two sources read one directory when their directories are one as they are now, whatever variable each names.
        var readers = new List<string>();
        foreach (var each in (await ReadAllAsync(
                     FileSourceRegistry.SourceDirectories, FileSourceRegistry.OnConnection(connectionId), [], context, cancellationToken))
                 .Select(FileSourceRegistry.ToSourceDirectory))
        {
            if (string.Equals(
                    await AsItIsNowAsync(each.Directory, context, cancellationToken), directory, StringComparison.OrdinalIgnoreCase))
            {
                readers.Add(each.SourceId);
            }
        }

        var patterns = new List<(string SourceId, string Pattern)>();
        foreach (var sourceId in readers.Order(StringComparer.Ordinal))
        {
            patterns.AddRange(
                (await ReadAllAsync(
                    FileSourceRegistry.FileSources, FileSourceRegistry.OfSource(sourceId), [], context, cancellationToken))
                .Select(row => (sourceId, FileSourceRegistry.PatternOf(row))));
        }

        return patterns;
    }

    /// <summary>A directory of a connection, as the host knows it.</summary>
    private async Task<string> ResolveAsync(
        string connectionId, string directory, SqlContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directory);
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var connection = await FileSourceRegistry.FindConnectionAsync(sql, connectionId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{connectionId}' does not exist.");
        return directories.Resolve(connection, await NowAsync(directory, context, cancellationToken));
    }

    /// <summary>How a message names the directory of a data source.</summary>
    private static string PlaceOf(DataSource source) => source.Directory!.Length == 0
        ? $"the directory of connection '{source.DirectoryConnectionId}'"
        : $"directory {source.Directory} of connection '{source.DirectoryConnectionId}'";

    private async Task<DataSource> RequireSourceAsync(string sourceId, SqlContext? context, CancellationToken cancellationToken)
    {
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var source = await _sources.GetAsync(sourceId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{sourceId}' does not exist.");
        return source.Type is DataSourceType.Directory
            ? source
            : throw new InvalidOperationException(
                $"Data source '{sourceId}' is not a data source of files, so it has no files and no loads.");
    }

    private async Task<FileSource> RequireAsync(string sourceId, SqlContext? context, CancellationToken cancellationToken) =>
        await GetAsync(sourceId, context, cancellationToken)
        ?? throw new InvalidOperationException(
            $"Data source '{sourceId}' has no table of the same ID that its files are copied into, so it was made " +
            "before a data source of files became one feed. It is dropped and made again.");

    /// <summary>The directory of a data source, as the host knows it.</summary>
    private async Task<string> DirectoryOfAsync(DataSource source, SqlContext? context, CancellationToken cancellationToken)
    {
        var connection = await FileSourceRegistry.FindConnectionAsync(sql, source.DirectoryConnectionId!, context, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Connection '{source.DirectoryConnectionId}', which data source '{source.Id}' is a directory of, no longer exists.");
        return directories.Resolve(connection, await NowAsync(source.Directory!, context, cancellationToken));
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
