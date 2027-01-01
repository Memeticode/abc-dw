using System.Text;

namespace AbcDw;

/// <summary>
/// Which files a data source of files reads, and how: the files of the source's directory that
/// a pattern takes, each read as delimited text, as a CSV file is, and the columns of them
/// that the source's table has.
/// </summary>
/// <remarks>
/// <para>
/// A data source of files is one feed, with one table. The table is a
/// <see cref="SourceDataset"/> like any other, of the source's own ID: a view in the schema of
/// the source, with columns that stay the same. What supplies its rows is a table that AbcDw
/// keeps for it and that a load fills from the files, managed by
/// <see cref="FileSourceController"/>. Making the source copies nothing: the first load does.
/// </para>
/// <para>
/// Besides the columns its files have, the table has two of its own, which say of each row
/// where it came from: <see cref="SourceFileColumn"/>, the name of its file, and
/// <see cref="LoadedAtColumn"/>, when the load that copied it started. SQL that reads the
/// source can tell by them which rows are new.
/// </para>
/// <para>
/// A value is written in a file in the one way <see cref="SqlValueText"/> reads it, so a date
/// or a number in a file is never taken for another. A cell with nothing in it holds no value.
/// </para>
/// </remarks>
public sealed class FileSource
{
    /// <summary>The column of the table that holds the name of the file a row came from.</summary>
    public const string SourceFileColumn = "_source_file";

    /// <summary>The column of the table that holds when the load that copied a row started.</summary>
    public const string LoadedAtColumn = "_loaded_at";

    /// <summary>The longest name a file of a source can have, and the longest pattern.</summary>
    public const int MaxFileNameLength = 255;

    /// <summary>The longest text the first line of a file can name a column with.</summary>
    public const int MaxHeaderLength = 400;

    /// <summary>
    /// The ID of the data source, which names a connection to a directory and a directory under
    /// it. Its table has the same ID, so the ID is held to the rules of both.
    /// </summary>
    public required string SourceId { get; init; }

    /// <summary>
    /// Which files of the source's directory are the source's: the name of one file, or a
    /// pattern in which <c>*</c> stands for any characters and <c>?</c> for any one, such as
    /// <c>orders_*.csv</c>. Capitals do not matter. Only files in the directory itself are
    /// looked at, not those in directories under it.
    /// </summary>
    public required string Pattern { get; init; }

    /// <summary>The character between the cells of a row.</summary>
    public char Delimiter { get; init; } = ',';

    /// <summary>The character a cell is put in to hold what it otherwise could not, or null when the files use none.</summary>
    public char? Quote { get; init; } = '"';

    /// <summary>
    /// Whether the first line of each file names its columns. When it does, a column is found
    /// in a file by its name there, wherever it stands. When it does not, a column is found by
    /// its place.
    /// </summary>
    public bool HasHeader { get; init; } = true;

    /// <summary>The columns of the files that the table has, in the order its view has them. At least one is needed.</summary>
    public required IReadOnlyList<FileSourceColumn> Columns { get; init; }

    /// <summary>Where the source's files are moved once a load has dealt with them. Nowhere unless it is said.</summary>
    public FileSourceFolders Folders { get; init; } = FileSourceFolders.None;

    /// <summary>
    /// The name of the note that is written beside a file in the rejected folder, which says
    /// what is wrong with it: the name the file has there, and <c>.problems.txt</c>.
    /// </summary>
    /// <param name="movedName">The name the file has in the rejected folder, as <see cref="MovedName"/> gives it.</param>
    public static string NoteName(string movedName) => $"{movedName}.problems.txt";

    /// <summary>
    /// How long a file is left alone after it was last written, by a source that moves its
    /// files: one that is still being written is not to be copied, and not to be moved away
    /// from whoever is writing it.
    /// </summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The name a file is given as it is moved: its own, with a mark and the moment before
    /// its extension, such as <c>orders_01.archived.20270102-060012.csv</c>, so that no two
    /// files that are moved have one name, and the name says which load moved it.
    /// </summary>
    /// <param name="name">The file's name.</param>
    /// <param name="mark">What became of it: <c>archived</c> or <c>rejected</c>.</param>
    /// <param name="at">When the load that moves it started.</param>
    /// <param name="copy">Which file of that name and moment it is, counted from 1, for the rare case that one is there already.</param>
    public static string MovedName(string name, string mark, DateTimeOffset at, int copy = 1)
    {
        var dot = name.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        var moment = at.UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return $"{stem}.{mark}.{moment}{(copy > 1 ? $"-{copy}" : "")}{extension}";
    }

    /// <summary>The two columns the table of every such source has after those of its files.</summary>
    public static IReadOnlyList<SqlColumn> OwnColumns { get; } =
    [
        new SqlColumn
        {
            Name = new(SourceFileColumn),
            DataKind = SqlDataKind.String,
            MaxLength = MaxFileNameLength,
            IsNullable = false,
        },
        new SqlColumn { Name = new(LoadedAtColumn), DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
    ];

    /// <summary>Whether a column of a source's table is one of the two it has of its own, going by its name.</summary>
    public static bool IsOwnColumn(SqlColumnName column) =>
        OwnColumns.Any(own => string.Equals(own.Name.Name, column.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The table of the source as a dataset: of the source's ID, with the columns of the files
    /// first and then the two of its own. What the source is for is said of the source, so the
    /// dataset has no description of its own.
    /// </summary>
    /// <param name="source">The data source.</param>
    public SourceDataset ToDataset(DataSource source) => new()
    {
        SourceId = SourceId,
        Id = SourceId,
        BackingRelation = source.IngestTableOf(SourceId),
        Columns = [.. Columns.Select(column => column.Column), .. OwnColumns],
    };

    /// <summary>Whether a file of the name is one of the source's.</summary>
    public bool Takes(string fileName) => Matches(Pattern, fileName);

    /// <summary>Whether a pattern, as <see cref="Pattern"/> describes one, takes a file of the name.</summary>
    public static bool Matches(string pattern, string fileName) =>
        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true);

    /// <summary>Checks that a source can be made with it, as far as that can be told without looking at a file.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not one a data source and its table can both have, the pattern is empty, too
    /// long, or names a directory, the delimiter or the quote is a character that ends a line
    /// or they are the same, there are no columns, a column has a name the table keeps for its
    /// own, is identity, or does not say where it is found in a file, or two columns have the
    /// same name or are found in the same place.
    /// </exception>
    public void Check()
    {
        ArgumentNullException.ThrowIfNull(Folders);

        DataSource.CheckId(SourceId);
        SourceDataset.CheckId(SourceId);
        var lower = $"data source '{SourceId}'";
        var label = $"D{lower[1..]}";

        if (string.IsNullOrWhiteSpace(Pattern) || Pattern.Length > MaxFileNameLength)
        {
            throw new ArgumentException(
                $"{label} needs the name of its file, or a pattern for the names of its files, of at most " +
                $"{MaxFileNameLength} characters.");
        }

        if (Pattern.IndexOfAny(['/', '\\', ':', '"', '<', '>', '|', '\0']) >= 0 || Pattern.Trim() != Pattern)
        {
            throw new ArgumentException(
                $"'{Pattern}' cannot be the pattern of {lower}. It is the name of a " +
                "file in the directory of the data source, in which * stands for any characters and ? for any one, " +
                "such as orders_*.csv, and names no directory.");
        }

        if (Delimiter is '\r' or '\n' || Quote is '\r' or '\n')
        {
            throw new ArgumentException("Neither the delimiter nor the quote can be a character that ends a line.");
        }

        if (Delimiter == Quote)
        {
            throw new ArgumentException("The delimiter and the quote cannot be the same character.");
        }

        if (Columns.Count == 0)
        {
            throw new ArgumentException($"{label} has no columns.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var places = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in Columns)
        {
            var name = column.Column.Name.Name;
            if (IsOwnColumn(column.Column.Name))
            {
                throw new ArgumentException(
                    $"{label} cannot have a column named '{name}' from its files. Every data source of files has the " +
                    $"columns {SourceFileColumn} and {LoadedAtColumn} of its own. Give the column of the files another name.");
            }

            if (!names.Add(name))
            {
                throw new ArgumentException($"{label} lists column '{name}' more than once.");
            }

            if (column.Column.IsIdentity)
            {
                throw new ArgumentException($"Column '{name}' of {lower} cannot be an identity column.");
            }

            string place;
            if (HasHeader)
            {
                if (string.IsNullOrWhiteSpace(column.Header) || column.Header.Length > MaxHeaderLength)
                {
                    throw new ArgumentException(
                        $"Column '{name}' of {lower} needs the name the first line of a " +
                        $"file gives it, of at most {MaxHeaderLength} characters.");
                }

                place = column.Header.Trim();
            }
            else
            {
                if (column.Position is not >= 1)
                {
                    throw new ArgumentException(
                        $"Column '{name}' of {lower} needs its place in a row of a " +
                        "file, counted from 1, since the files do not name their columns.");
                }

                place = column.Position.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (!places.Add(place))
            {
                throw new ArgumentException(
                    $"{label} reads {(HasHeader ? $"the column '{place}'" : $"column {place}")} of its files more than once.");
            }
        }

        // The columns are those of a table, which is held to the rules of one.
        SqlColumnRules.Check(IngestTable());
    }

    /// <summary>The table the rows of the dataset's files are copied into, as it is created.</summary>
    internal SqlTable IngestTable() => new()
    {
        Name = new SqlObjectName(DataSource.IngestSchemaPrefix + SourceId, SourceId),
        Columns = [.. Columns.Select(column => column.Column), .. OwnColumns],
    };

    /// <summary>
    /// The name a column of a dataset gets when the first line of a file names it otherwise
    /// than a column can be named: in lower case, with an underscore for every run of
    /// characters that are no letter of a to z and no digit, and an underscore before a digit
    /// that would come first. <c>Order ID</c> becomes <c>order_id</c>.
    /// </summary>
    /// <param name="header">The name the first line of a file gives the column.</param>
    /// <returns>The name, or null when nothing of the header can be part of one.</returns>
    public static string? ColumnNameOf(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var name = new StringBuilder();
        foreach (var character in header.Trim().ToLowerInvariant())
        {
            if (character is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                name.Append(character);
            }
            else if (name.Length > 0 && name[^1] != '_')
            {
                name.Append('_');
            }
        }

        while (name.Length > 0 && name[^1] == '_')
        {
            name.Length--;
        }

        if (name.Length == 0)
        {
            return null;
        }

        if (char.IsAsciiDigit(name[0]))
        {
            name.Insert(0, '_');
        }

        return name.Length > SqlIdentifier.MaxLength ? name.ToString(0, SqlIdentifier.MaxLength) : name.ToString();
    }
}

/// <summary>A column of a <see cref="FileSource"/>, and where it is found in a file.</summary>
/// <param name="Column">
/// The column as the dataset has it: its name, the kind of value it holds, its size where it
/// has one, and whether a row may have no value in it.
/// </param>
/// <param name="Header">
/// The name the first line of a file gives the column, for a dataset whose files name their
/// columns, and null otherwise. It is compared without the spaces around it, capitals counting.
/// </param>
/// <param name="Position">
/// The place of the column in a row of a file, counted from 1, for a dataset whose files do
/// not name their columns, and null otherwise.
/// </param>
public sealed record FileSourceColumn(SqlColumn Column, string? Header = null, int? Position = null);

/// <summary>
/// The start of a file of a data source's directory, read as delimited text, for someone who is
/// about to register it: what its columns are, what each could be called and seems to hold,
/// and its first rows as the file writes them.
/// </summary>
/// <param name="Name">The file's name.</param>
/// <param name="Delimiter">The character between the cells of a row: the one that was said, or the one that was found.</param>
/// <param name="Quote">The character a cell is put in to hold what it otherwise could not, or null for none.</param>
/// <param name="HasHeader">Whether the first line was taken to name the columns.</param>
/// <param name="Columns">The columns of the file, in the order they stand.</param>
/// <param name="Rows">The first rows, each with a cell for each column as text, or null where a cell holds nothing.</param>
/// <param name="HasMoreRows">Whether the file holds more rows than these.</param>
/// <param name="Problems">What is wrong with the start of the file as it is written, each with its line. Empty when nothing is.</param>
public sealed record FilePreview(
    string Name,
    char Delimiter,
    char? Quote,
    bool HasHeader,
    IReadOnlyList<FilePreviewColumn> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    bool HasMoreRows,
    IReadOnlyList<string> Problems);

/// <summary>A column of a file as its start shows it.</summary>
/// <param name="Position">Its place in a row, counted from 1.</param>
/// <param name="Header">What the first line calls it, or null when the first line names no columns or has nothing here.</param>
/// <param name="Name">The name it could have in a dataset, as <see cref="FileSource.ColumnNameOf"/> makes one, told apart from the others.</param>
/// <param name="DataKind">
/// The kind of value every cell of it among the first rows can be read as, which is a
/// proposal and no more: a later row can hold something else. Text when they agree on nothing
/// else, or hold nothing.
/// </param>
public sealed record FilePreviewColumn(int Position, string? Header, string Name, SqlDataKind DataKind);

/// <summary>A file of a directory of a connection, as it is now.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Size">How many bytes it holds.</param>
/// <param name="ModifiedAt">When it was last written, to the millisecond.</param>
/// <param name="SourceId">The data source whose pattern takes the file, or null when none does.</param>
public sealed record DirectoryFile(string Name, long Size, DateTimeOffset ModifiedAt, string? SourceId);

/// <summary>
/// Where the files of a data source of files are moved once a load has dealt with them: each
/// a directory under the directory of the source's connection, written as
/// <see cref="DataSource.Directory"/> is, or null for files that stay where they arrived.
/// </summary>
/// <param name="Archive">Where a file goes once a load has copied it.</param>
/// <param name="Rejected">Where a file goes when a load rejected it for what it holds.</param>
public sealed record FileSourceFolders(string? Archive = null, string? Rejected = null)
{
    /// <summary>No folders: every file stays where it arrived.</summary>
    public static FileSourceFolders None { get; } = new();

    /// <summary>Whether a load moves files at all.</summary>
    public bool Any => Archive is not null || Rejected is not null;

    /// <summary>Checks the folders against the directory the source's files arrive in.</summary>
    /// <param name="arrivals">The directory the files arrive in, as <see cref="DataSource.Directory"/> has it.</param>
    /// <exception cref="ArgumentException">
    /// A folder is not written as a directory under a connection's is, is the directory the
    /// files arrive in, or the two folders are one.
    /// </exception>
    public void Check(string arrivals)
    {
        ArgumentNullException.ThrowIfNull(arrivals);
        foreach (var (folder, what) in new[] { (Archive, "archive"), (Rejected, "rejected") })
        {
            if (folder is null)
            {
                continue;
            }

            AllowedDirectories.CheckWritten(folder);
            if (string.Equals(folder, arrivals, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"The {what} folder is the directory the files arrive in. A file is moved out of that directory, " +
                    "so the folder is another one.");
            }
        }

        if (Archive is not null && string.Equals(Archive, Rejected, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The archive folder and the rejected folder are the same directory. They are two, so that a file that " +
                "was copied is told from one that was not.");
        }
    }
}

/// <summary>
/// Where a data source of files reads and moves its files as it is now: each path from the
/// directory of its connection, with the value of each environment variable it names in place
/// of the tag.
/// </summary>
/// <param name="Directory">The directory its files arrive in.</param>
/// <param name="Archive">Its archive folder, or null when it has none.</param>
/// <param name="Rejected">Its rejected folder, or null when it has none.</param>
public sealed record FileSourcePlaces(string Directory, string? Archive, string? Rejected);

/// <summary>What a file is to the dataset whose pattern takes it.</summary>
public enum DatasetFileState
{
    /// <summary>The file is in the directory and no load has copied it.</summary>
    New,

    /// <summary>The file was copied, and is in the directory as it was then.</summary>
    Loaded,

    /// <summary>The file was copied, and has another size or was written at another time since.</summary>
    Changed,

    /// <summary>The file was copied, and is no longer in the directory. Its rows are in the dataset until a reload.</summary>
    Gone,

    /// <summary>
    /// The file is in the directory and was written within <see cref="FileSource.SettleTime"/>,
    /// so it may still be being written. A source that moves its files leaves it for the next load.
    /// </summary>
    Arriving,
}

/// <summary>A file of a dataset: one in the directory that its pattern takes, or one a load copied.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="State">What the file is to the dataset.</param>
/// <param name="Size">How many bytes it holds now, or held when it was copied for one that is gone.</param>
/// <param name="ModifiedAt">When it was last written, or had been when it was copied for one that is gone.</param>
/// <param name="Rows">How many rows the load that copied it read from it, or null when none has.</param>
/// <param name="LoadedAt">When the load that copied it started, or null when none has.</param>
/// <param name="Load">The number of the load that copied it, or null when none has.</param>
public sealed record DatasetFile(
    string Name, DatasetFileState State, long Size, DateTimeOffset ModifiedAt, long? Rows, DateTimeOffset? LoadedAt, int? Load)
{
    /// <summary>
    /// The latest load that rejected the file as it is now, with why, or null when none has:
    /// the file has been written since, was copied since, or was never rejected.
    /// </summary>
    public DatasetFileRejection? Rejection { get; init; }

    /// <summary>
    /// Where the file is now, when a load moved it to the source's archive folder: the folder
    /// and the name it has there, from the directory of the source's connection, with a
    /// <c>/</c> between the parts. Null for a file that is where it arrived.
    /// </summary>
    public string? ArchivedAs { get; init; }
}

/// <summary>That a load rejected a file: it copied nothing of it, and left what the dataset held of it.</summary>
/// <param name="Load">The number of the load.</param>
/// <param name="Reason">Why, with the line where it is about one.</param>
public sealed record DatasetFileRejection(int Load, string Reason);

/// <summary>A file that a load rejected, as it was then.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Size">How many bytes it held.</param>
/// <param name="ModifiedAt">When it had last been written.</param>
/// <param name="Reason">Why it was rejected: the first thing that was wrong with it, with the line where it is about one.</param>
public sealed record RejectedFile(string Name, long Size, DateTimeOffset ModifiedAt, string Reason);

/// <summary>Something that is wrong with a file, which keeps a load from copying it.</summary>
/// <param name="Line">The line of the file it is on, counted from 1, or null when it is about the file as a whole.</param>
/// <param name="Message">What is wrong. One about the file as a whole names the file.</param>
public sealed record FileProblem(int? Line, string Message);

/// <summary>What reading a file whole, without loading it, came to.</summary>
/// <param name="File">The file, as it was when it was checked.</param>
/// <param name="Rows">How many rows of it read as rows of the dataset.</param>
/// <param name="ProblemCount">How many things are wrong with it. Zero says a load would copy it.</param>
/// <param name="Problems">What is wrong with it, in the order of its lines: the first <see cref="MaxProblemsKept"/> when there are more.</param>
public sealed record FileCheck(DatasetFile File, long Rows, long ProblemCount, IReadOnlyList<FileProblem> Problems)
{
    /// <summary>The most problems that are kept of one file. The others are counted.</summary>
    public const int MaxProblemsKept = 100;
}

/// <summary>What a load copies.</summary>
public enum DatasetLoadType
{
    /// <summary>
    /// The files that are new, and those that have changed since they were copied, whose rows
    /// are replaced. Nothing else is touched: the rows of a file that is gone stay.
    /// </summary>
    Incremental,

    /// <summary>
    /// Every file that is in the directory now, in place of everything the dataset held, so
    /// that it holds what the directory holds and nothing else.
    /// </summary>
    Reload,
}

/// <summary>How a load ended.</summary>
public enum DatasetLoadStatus
{
    /// <summary>Everything it was to copy was copied.</summary>
    Succeeded,

    /// <summary>
    /// One file or more was rejected, and the others were copied. A rejected file changed
    /// nothing: the dataset holds of it what it held before.
    /// </summary>
    Incomplete,

    /// <summary>Something was refused or could not be read, and the dataset holds what it held before.</summary>
    Failed,
}

/// <summary>One load of a dataset of files, as it was recorded.</summary>
/// <param name="SourceId">The ID of the data source.</param>
/// <param name="DatasetId">The ID of the dataset.</param>
/// <param name="Number">Which load of the dataset it is, counted from 1.</param>
/// <param name="Type">What it was to copy.</param>
/// <param name="Status">How it ended.</param>
/// <param name="StartedAt">When it started, which is what <see cref="FileSource.LoadedAtColumn"/> holds for its rows.</param>
/// <param name="EndedAt">When it ended.</param>
/// <param name="FilesLoaded">How many files it copied. Zero for a load that failed.</param>
/// <param name="FilesRemoved">How many files that are gone from the directory it took the rows of, which only a reload does.</param>
/// <param name="RowsAdded">How many rows it added. Zero for a load that failed.</param>
/// <param name="RowsRemoved">How many rows it removed: those of the files it copied again, and for a reload all there were.</param>
/// <param name="Error">Why it failed, or null when it did not.</param>
/// <param name="StartedBy">Who started it, or null when that is not known.</param>
/// <param name="Comment">Why it was started, or null when that was not said.</param>
public sealed record DatasetLoad(
    string SourceId,
    string DatasetId,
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
    /// <summary>The longest reason that is kept of why a load failed, or of why it rejected a file.</summary>
    public const int MaxErrorLength = 2000;

    /// <summary>The files the load rejected, by name in order. Empty when it rejected none.</summary>
    public IReadOnlyList<RejectedFile> Rejected { get; init; } = [];
}
