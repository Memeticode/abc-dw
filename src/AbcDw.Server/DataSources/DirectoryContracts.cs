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
public sealed record FileSourceRequest(
    string? Pattern,
    string? Delimiter = null,
    string? Quote = null,
    bool? HasHeader = null,
    IReadOnlyList<FileSourceColumnDto?>? Columns = null)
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
/// <param name="Files">
/// The files, by name in order: those in the directory that the pattern takes, each <c>New</c>,
/// <c>Loaded</c>, or <c>Changed</c> since it was copied, and those a load copied that are
/// <c>Gone</c> from the directory. When the directory could not be read, the files the loads
/// copied, each as it was then.
/// </param>
/// <param name="Error">Why the directory could not be read, or null when it was.</param>
public sealed record DatasetFilesDto(
    string Pattern,
    string Delimiter,
    string? Quote,
    bool HasHeader,
    IReadOnlyList<FileSourceColumnDto> Columns,
    IReadOnlyList<DatasetFileDto> Files,
    string? Error)
{
    public static DatasetFilesDto From(FileSource dataset, IReadOnlyList<DatasetFile> files, string? error) => new(
        dataset.Pattern,
        dataset.Delimiter.ToString(),
        dataset.Quote?.ToString(),
        dataset.HasHeader,
        dataset.Columns.Select(FileSourceColumnDto.From).ToArray(),
        files.Select(DatasetFileDto.From).ToArray(),
        error);
}

/// <summary>A file of a dataset.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="State"><c>New</c>, <c>Loaded</c>, <c>Changed</c>, or <c>Gone</c>.</param>
/// <param name="Size">How many bytes it holds now, or held when it was copied for one that is gone.</param>
/// <param name="ModifiedAt">When it was last written, or had been when it was copied for one that is gone.</param>
/// <param name="Rows">How many rows the load that copied it read from it, or null when none has.</param>
/// <param name="LoadedAt">When the load that copied it started, or null when none has.</param>
/// <param name="Load">The number of the load that copied it, or null when none has.</param>
public sealed record DatasetFileDto(
    string Name, DatasetFileState State, long Size, DateTimeOffset ModifiedAt, long? Rows, DateTimeOffset? LoadedAt, int? Load)
{
    public static DatasetFileDto From(DatasetFile file) =>
        new(file.Name, file.State, file.Size, file.ModifiedAt, file.Rows, file.LoadedAt, file.Load);
}

/// <summary>The request to load a dataset from its files.</summary>
/// <param name="Type"><c>Incremental</c>, which it is when left out, or <c>Reload</c>.</param>
/// <param name="Comment">Why the load is started, or null when that is not said.</param>
public sealed record StartDatasetLoadRequest(DatasetLoadType? Type = null, string? Comment = null);

/// <summary>One load of a dataset of files, as it was recorded.</summary>
/// <param name="Number">Which load of the dataset it is, counted from 1.</param>
/// <param name="Type"><c>Incremental</c> or <c>Reload</c>.</param>
/// <param name="Status"><c>Succeeded</c>, or <c>Failed</c>, in which case nothing was copied and the dataset holds what it held.</param>
/// <param name="StartedAt">When it started, which is what the column <c>_loaded_at</c> holds for its rows.</param>
/// <param name="EndedAt">When it ended.</param>
/// <param name="FilesLoaded">How many files it copied.</param>
/// <param name="FilesRemoved">How many files that are gone from the directory it took the rows of, which only a reload does.</param>
/// <param name="RowsAdded">How many rows it added.</param>
/// <param name="RowsRemoved">How many rows it removed: those of the files it copied again, and for a reload all there were.</param>
/// <param name="Error">Why it failed, with the file and the line where it is about one, or null when it did not.</param>
/// <param name="StartedBy">Who started it.</param>
/// <param name="Comment">Why it was started, when that was said.</param>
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
    string? Comment)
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
        load.Comment);
}
