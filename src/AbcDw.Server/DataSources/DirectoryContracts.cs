namespace AbcDw.Server;

// The JSON documents the endpoints for directories, files, and datasets of files take and return.

/// <summary>A connection to a directory as it was recorded.</summary>
/// <param name="Id">The connection's ID.</param>
/// <param name="Path">The directory it goes to, as a whole path on the host.</param>
public sealed record DirectoryConnectionDto(string Id, string Path)
{
    public static DirectoryConnectionDto From(DirectoryConnection connection) => new(connection.Id, connection.Path);
}

/// <summary>The request to make a connection to a directory, to show what making it would do, or to try the directory.</summary>
/// <param name="Id">The ID the connection is to have. It plays no part in trying.</param>
/// <param name="Path">The directory, as a whole path on the host.</param>
public sealed record CreateDirectoryConnectionRequest(string? Id, string? Path);

/// <summary>The request to change which directory a connection goes to.</summary>
/// <param name="Path">The directory, as a whole path on the host.</param>
public sealed record ChangeDirectoryConnectionRequest(string? Path);

/// <summary>What the directory of a connection looks like at the moment it was asked.</summary>
/// <param name="Reached">Whether the directory was read.</param>
/// <param name="Error">Why it was not read, or null when it was.</param>
/// <param name="Directories">The directories in it, each of which can be the directory of a data source, by name in order.</param>
/// <param name="Files">How many files the directory itself holds.</param>
public sealed record DirectoryConnectionStateDto(bool Reached, string? Error, IReadOnlyList<string> Directories, int Files)
{
    public static DirectoryConnectionStateDto From(DirectoryConnectionState state) =>
        new(state.Reached, state.Error, state.Directories, state.Files);
}

/// <summary>Whether this deployment limits which directories of the host a connection can be made to, and to which.</summary>
/// <param name="Setting">The host's setting that sets the limit.</param>
/// <param name="Limited">
/// Whether there is a limit. Without one, a connection can be made to any directory apart from
/// the host's own folders, which are refused either way.
/// </param>
/// <param name="Directories">
/// The directories of the limit, each as a whole path: a connection goes to one of them or to a
/// directory under one. Empty when there is no limit.
/// </param>
public sealed record AllowedDirectoriesDto(string Setting, bool Limited, IReadOnlyList<string> Directories);

/// <summary>What a directory of a connection holds, as it is now.</summary>
/// <param name="Directory">
/// Which directory, as the names of the directories on the way from the connection's with a
/// <c>/</c> between them, or nothing for the connection's directory itself.
/// </param>
/// <param name="Directories">The directories in it, by name in order, each of which can be looked into the same way.</param>
/// <param name="Files">Its files, by name in order.</param>
public sealed record DirectoryContentsDto(
    string Directory, IReadOnlyList<string> Directories, IReadOnlyList<DirectoryFileDto> Files);

/// <summary>A file of a directory of a connection, as it is now.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Size">How many bytes it holds.</param>
/// <param name="ModifiedAt">When it was last written.</param>
/// <param name="SourceId">The data source whose pattern takes the file, or null when none does.</param>
public sealed record DirectoryFileDto(string Name, long Size, DateTimeOffset ModifiedAt, string? SourceId)
{
    public static DirectoryFileDto From(DirectoryFile file) => new(file.Name, file.Size, file.ModifiedAt, file.SourceId);
}

/// <summary>The start of a file, read as delimited text, for someone who is about to make a data source of such files.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Delimiter">The character between the cells of a row: the one that was said, or the one that was found.</param>
/// <param name="Quote">The character a cell is put in to hold what it otherwise could not, or null for none.</param>
/// <param name="HasHeader">Whether the first line was taken to name the columns.</param>
/// <param name="Columns">The columns of the file, in the order they stand.</param>
/// <param name="Rows">The first rows, each with a cell for each column as the file writes it, or null where a cell holds nothing.</param>
/// <param name="HasMoreRows">Whether the file holds more rows than these.</param>
/// <param name="Problems">What is wrong with the start of the file as it is written, each with its line. Empty when nothing is.</param>
public sealed record FilePreviewDto(
    string Name,
    string Delimiter,
    string? Quote,
    bool HasHeader,
    IReadOnlyList<FilePreviewColumnDto> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    bool HasMoreRows,
    IReadOnlyList<string> Problems)
{
    public static FilePreviewDto From(FilePreview preview) => new(
        preview.Name,
        preview.Delimiter.ToString(),
        preview.Quote?.ToString(),
        preview.HasHeader,
        preview.Columns.Select(column => new FilePreviewColumnDto(column.Position, column.Header, column.Name, column.DataKind)).ToArray(),
        preview.Rows,
        preview.HasMoreRows,
        preview.Problems);
}

/// <summary>A column of a file as its start shows it.</summary>
/// <param name="Position">Its place in a row, counted from 1.</param>
/// <param name="Header">What the first line calls it, or null when the first line names no columns or has nothing here.</param>
/// <param name="Name">The name it could have in a dataset, in lower case with underscores, told apart from the others.</param>
/// <param name="DataKind">The kind of value every cell of it among the first rows can be read as: a proposal, since a later row can hold something else.</param>
public sealed record FilePreviewColumnDto(int Position, string? Header, string Name, SqlDataKind DataKind);

/// <summary>A column of a dataset of files, and where it is found in a file.</summary>
/// <param name="Name">The name of the column in the dataset.</param>
/// <param name="DataKind">The kind of value it holds.</param>
/// <param name="IsNullable">Whether a row may have no value in it. True when left out.</param>
/// <param name="MaxLength">The most characters a String column holds, or null for text of any length.</param>
/// <param name="Precision">How many digits a Decimal column holds in all. Given with <paramref name="Scale"/>, or not at all.</param>
/// <param name="Scale">How many of those digits are after the decimal point.</param>
/// <param name="Header">The name the first line of a file gives the column, for a dataset whose files name their columns.</param>
/// <param name="Position">The place of the column in a row of a file, counted from 1, for a dataset whose files do not.</param>
public sealed record FileSourceColumnDto(
    string? Name,
    SqlDataKind? DataKind,
    bool? IsNullable = null,
    int? MaxLength = null,
    int? Precision = null,
    int? Scale = null,
    string? Header = null,
    int? Position = null)
{
    public static FileSourceColumnDto From(FileSourceColumn column) => new(
        column.Column.Name.Name,
        column.Column.DataKind,
        column.Column.IsNullable,
        column.Column.MaxLength,
        column.Column.Precision,
        column.Column.Scale,
        column.Header,
        column.Position);

    public FileSourceColumn ToColumn() => new(
        new SqlColumn
        {
            Name = new SqlColumnName(Name ?? ""),
            DataKind = DataKind ?? throw new ArgumentException($"Column '{Name}' does not say which kind of value it holds."),
            IsNullable = IsNullable ?? true,
            MaxLength = MaxLength,
            Precision = Precision,
            Scale = Scale,
        },
        string.IsNullOrWhiteSpace(Header) ? null : Header,
        Position);
}

/// <summary>Which files of its directory a data source of files reads, and how: the <c>files</c> of the request that makes one.</summary>
/// <param name="Pattern">The name of its file, or a pattern for the names of its files, in which <c>*</c> stands for any characters and <c>?</c> for any one.</param>
/// <param name="Delimiter">The character between the cells of a row. A comma when left out.</param>
/// <param name="Quote">The character a cell is put in to hold what it otherwise could not. A double quote when left out, and none when empty.</param>
/// <param name="HasHeader">Whether the first line of each file names its columns. True when left out.</param>
/// <param name="Columns">The columns of the files that the source's table is to have, in order.</param>
/// <param name="Archive">
/// The folder a file is moved to once a load has copied it: a directory under the connection's,
/// written as the source's <c>directory</c> is, where a part can be an environment variable,
/// as <c>{env:name}</c>. Left out or empty, a copied file stays where it arrived.
/// </param>
/// <param name="Rejected">The folder a file is moved to when a load rejected it for what it holds, written the same way. Left out or empty, it stays.</param>
public sealed record FileSourceRequest(
    string? Pattern,
    string? Delimiter = null,
    string? Quote = null,
    bool? HasHeader = null,
    IReadOnlyList<FileSourceColumnDto?>? Columns = null,
    string? Archive = null,
    string? Rejected = null)
{
    /// <summary>
    /// What the request asks for, for the data source of an ID. What was left out is left for
    /// the rules to refuse.
    /// </summary>
    /// <exception cref="ArgumentException">The delimiter or the quote is more than one character, or a column says nothing.</exception>
    public FileSource ToFileSource(string sourceId) => new()
    {
        SourceId = sourceId,
        Pattern = Pattern ?? "",
        Delimiter = FileText.DelimiterOf(Delimiter) ?? ',',
        Quote = FileText.QuoteOf(Quote),
        HasHeader = HasHeader ?? true,
        Columns = (Columns ?? [])
            .Select(column => (column ?? throw new ArgumentException("A column of the files is missing.")).ToColumn())
            .ToArray(),
        Folders = SetFileSourceFoldersRequest.FoldersOf(Archive, Rejected),
    };
}

/// <summary>How a request writes the delimiter and the quote of a file: each as text of one character.</summary>
internal static class FileText
{
    /// <summary>The delimiter a request gives, or null when it gives none.</summary>
    /// <exception cref="ArgumentException">It is more than one character.</exception>
    public static char? DelimiterOf(string? delimiter) => delimiter switch
    {
        null or "" => null,
        { Length: 1 } => delimiter[0],
        _ => throw new ArgumentException($"The delimiter is one character, such as a comma or a tab, and not '{delimiter}'."),
    };

    /// <summary>The quote a request gives: a double quote when it says nothing, and none when it gives empty text.</summary>
    /// <exception cref="ArgumentException">It is more than one character.</exception>
    public static char? QuoteOf(string? quote) => quote switch
    {
        null => '"',
        "" => null,
        { Length: 1 } => quote[0],
        _ => throw new ArgumentException($"The quote is one character, and not '{quote}'."),
    };
}

/// <summary>How the files of a dataset are read, and its files as they are now.</summary>
/// <param name="Pattern">Which files of the source's directory are the dataset's.</param>
/// <param name="Delimiter">The character between the cells of a row.</param>
/// <param name="Quote">The character a cell is put in to hold what it otherwise could not, or null for none.</param>
/// <param name="HasHeader">Whether the first line of each file names its columns.</param>
/// <param name="Columns">The columns of the files that the dataset has, each with where it is found in a file.</param>
/// <param name="Archive">The folder a file is moved to once a load has copied it, under the connection's directory, or null when it stays where it arrived.</param>
/// <param name="Rejected">The folder a file is moved to when a load rejected it for what it holds, or null when it stays.</param>
/// <param name="DirectoryNow">
/// The directory the files arrive in as it is now, from the connection's: as the source's
/// <c>directory</c> is written, with the value of each environment variable it names in place
/// of the tag. Null when that cannot be said, such as when it names a variable there is none of.
/// </param>
/// <param name="ArchiveNow">The archive folder as it is now, the same way, or null when there is none or it cannot be said.</param>
/// <param name="RejectedNow">The rejected folder as it is now, the same way, or null when there is none or it cannot be said.</param>
/// <param name="Files">
/// The files, by name in order: those in the directory that the pattern takes, each <c>New</c>,
/// <c>Loaded</c>, <c>Changed</c> since it was copied, or <c>Arriving</c>, which is written so
/// lately that a source with a folder leaves it for the next load; and those a load copied
/// that are no longer there, each <c>Loaded</c> with where it is in the archive folder, or
/// <c>Gone</c>. When the directory could not be read, the files the loads
/// copied, each as it was then.
/// </param>
/// <param name="Error">Why the directory could not be read, or null when it was.</param>
public sealed record DatasetFilesDto(
    string Pattern,
    string Delimiter,
    string? Quote,
    bool HasHeader,
    IReadOnlyList<FileSourceColumnDto> Columns,
    string? Archive,
    string? Rejected,
    string? DirectoryNow,
    string? ArchiveNow,
    string? RejectedNow,
    IReadOnlyList<DatasetFileDto> Files,
    string? Error)
{
    public static DatasetFilesDto From(
        FileSource dataset, IReadOnlyList<DatasetFile> files, string? error, FileSourcePlaces? now) => new(
        dataset.Pattern,
        dataset.Delimiter.ToString(),
        dataset.Quote?.ToString(),
        dataset.HasHeader,
        dataset.Columns.Select(FileSourceColumnDto.From).ToArray(),
        dataset.Folders.Archive,
        dataset.Folders.Rejected,
        now?.Directory,
        now?.Archive,
        now?.Rejected,
        files.Select(DatasetFileDto.From).ToArray(),
        error);
}

/// <summary>The request to give a data source of files the folders its files are moved to, in place of those it had.</summary>
/// <param name="Archive">
/// The folder a file is moved to once a load has copied it: a directory under the connection's
/// that is there, written as the source's <c>directory</c> is, such as <c>exports/archive</c>.
/// Left out or empty, a copied file stays where it arrived.
/// </param>
/// <param name="Rejected">The folder a file is moved to when a load rejected it for what it holds, written the same way. Left out or empty, it stays.</param>
public sealed record SetFileSourceFoldersRequest(string? Archive = null, string? Rejected = null)
{
    /// <summary>The folders as the core has them: a folder that is left out or empty is none.</summary>
    public static FileSourceFolders FoldersOf(string? archive, string? rejected) => new(
        string.IsNullOrWhiteSpace(archive) ? null : archive.Trim(),
        string.IsNullOrWhiteSpace(rejected) ? null : rejected.Trim());
}

/// <summary>The folders the files of a data source are moved to.</summary>
/// <param name="Archive">Where a file goes once a load has copied it, or null when it stays where it arrived.</param>
/// <param name="Rejected">Where a file goes when a load rejected it for what it holds, or null when it stays.</param>
public sealed record FileSourceFoldersDto(string? Archive, string? Rejected);

/// <summary>A file of a dataset.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="State"><c>New</c>, <c>Loaded</c>, <c>Changed</c>, or <c>Gone</c>.</param>
/// <param name="Size">How many bytes it holds now, or held when it was copied for one that is gone.</param>
/// <param name="ModifiedAt">When it was last written, or had been when it was copied for one that is gone.</param>
/// <param name="Rows">How many rows the load that copied it read from it, or null when none has.</param>
/// <param name="LoadedAt">When the load that copied it started, or null when none has.</param>
/// <param name="Load">The number of the load that copied it, or null when none has.</param>
/// <param name="Rejection">
/// The latest load that rejected the file as it is now, with why, or null when none has. A
/// rejected file was not copied, and the source holds of it what it held before.
/// </param>
/// <param name="ArchivedAs">
/// Where the file is now, when a load moved it to the archive folder: the folder and the name it
/// has there, from the connection's directory. Null for a file that is where it arrived.
/// </param>
public sealed record DatasetFileDto(
    string Name,
    DatasetFileState State,
    long Size,
    DateTimeOffset ModifiedAt,
    long? Rows,
    DateTimeOffset? LoadedAt,
    int? Load,
    DatasetFileRejectionDto? Rejection,
    string? ArchivedAs)
{
    public static DatasetFileDto From(DatasetFile file) => new(
        file.Name,
        file.State,
        file.Size,
        file.ModifiedAt,
        file.Rows,
        file.LoadedAt,
        file.Load,
        file.Rejection is { } rejection ? new(rejection.Load, rejection.Reason) : null,
        file.ArchivedAs);
}

/// <summary>That a load rejected a file.</summary>
/// <param name="Load">The number of the load.</param>
/// <param name="Reason">Why, with the line where it is about one.</param>
public sealed record DatasetFileRejectionDto(int Load, string Reason);

/// <summary>A file that a load rejected.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Reason">Why: the first thing that was wrong with it, with the line where it is about one.</param>
public sealed record RejectedFileDto(string Name, string Reason);

/// <summary>What reading a file of a data source whole, without loading it, came to.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="State"><c>New</c>, <c>Loaded</c>, or <c>Changed</c>: what the file is to the source.</param>
/// <param name="Size">How many bytes it holds.</param>
/// <param name="ModifiedAt">When it was last written.</param>
/// <param name="Rows">How many rows of it read as rows of the source's table.</param>
/// <param name="ProblemCount">How many things are wrong with it. Zero says a load would copy it.</param>
/// <param name="Problems">What is wrong with it, in the order of its lines: the first 100 when there are more.</param>
public sealed record FileCheckDto(
    string Name,
    DatasetFileState State,
    long Size,
    DateTimeOffset ModifiedAt,
    long Rows,
    long ProblemCount,
    IReadOnlyList<FileProblemDto> Problems)
{
    public static FileCheckDto From(FileCheck check) => new(
        check.File.Name,
        check.File.State,
        check.File.Size,
        check.File.ModifiedAt,
        check.Rows,
        check.ProblemCount,
        check.Problems.Select(problem => new FileProblemDto(problem.Line, problem.Message)).ToArray());
}

/// <summary>Something that is wrong with a file.</summary>
/// <param name="Line">The line of the file it is on, counted from 1, or null when it is about the file as a whole.</param>
/// <param name="Message">What is wrong.</param>
public sealed record FileProblemDto(int? Line, string Message);

/// <summary>The request to load a dataset from its files.</summary>
/// <param name="Type"><c>Incremental</c>, which it is when left out, or <c>Reload</c>.</param>
/// <param name="Comment">Why the load is started, or null when that is not said.</param>
public sealed record StartDatasetLoadRequest(DatasetLoadType? Type = null, string? Comment = null);

/// <summary>One load of a dataset of files, as it was recorded.</summary>
/// <param name="Number">Which load of the dataset it is, counted from 1.</param>
/// <param name="Type"><c>Incremental</c> or <c>Reload</c>.</param>
/// <param name="Status">
/// <c>Succeeded</c>; <c>Incomplete</c>, when it rejected one file or more and copied the others; or
/// <c>Failed</c>, in which case nothing was copied and the dataset holds what it held.
/// </param>
/// <param name="StartedAt">When it started, which is what the column <c>_loaded_at</c> holds for its rows.</param>
/// <param name="EndedAt">When it ended.</param>
/// <param name="FilesLoaded">How many files it copied.</param>
/// <param name="FilesRemoved">How many files that are gone from the directory it took the rows of, which only a reload does.</param>
/// <param name="RowsAdded">How many rows it added.</param>
/// <param name="RowsRemoved">How many rows it removed: those of the files it copied again, and for a reload all there were.</param>
/// <param name="Error">
/// Why it failed, or null when it did not. For a load that did not fail, what could not be done
/// once it was kept: a file that could not be moved to a folder, and why.
/// </param>
/// <param name="StartedBy">Who started it.</param>
/// <param name="Comment">Why it was started, when that was said.</param>
/// <param name="Rejected">
/// The files it rejected, each with why. A rejected file was not copied and changed nothing:
/// the dataset holds of it what it held before, and the next load tries it again.
/// </param>
public sealed record DatasetLoadDto(
    int Number,
    DatasetLoadType Type,
    DatasetLoadStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    int FilesLoaded,
    int FilesRemoved,
    long RowsAdded,
    long RowsRemoved,
    string? Error,
    string? StartedBy,
    string? Comment,
    IReadOnlyList<RejectedFileDto> Rejected)
{
    public static DatasetLoadDto From(DatasetLoad load) => new(
        load.Number,
        load.Type,
        load.Status,
        load.StartedAt,
        load.EndedAt,
        load.FilesLoaded,
        load.FilesRemoved,
        load.RowsAdded,
        load.RowsRemoved,
        load.Error,
        load.StartedBy,
        load.Comment,
        load.Rejected.Select(file => new RejectedFileDto(file.Name, file.Reason)).ToArray());
}
