using System.Text;

namespace AbcDw;

/// <summary>
/// A dataset whose rows come from files: the files of its data source's directory that its
/// pattern takes, each read as delimited text, as a CSV file is.
/// </summary>
/// <remarks>
/// <para>
/// It is a <see cref="SourceDataset"/> like any other: a view in the schema of its data source,
/// under a name and with columns that stay the same. What supplies the rows is a table that
/// AbcDw keeps for it and that a load fills from the files, managed by
/// <see cref="FileDatasetController"/>. Registering it copies nothing: the first load does.
/// </para>
/// <para>
/// Besides the columns its files have, the dataset has two of its own, which say of each row
/// where it came from: <see cref="SourceFileColumn"/>, the name of its file, and
/// <see cref="LoadedAtColumn"/>, when the load that copied it started. SQL that reads the
/// dataset can tell by them which rows are new.
/// </para>
/// <para>
/// A value is written in a file in the one way <see cref="SqlValueText"/> reads it, so a date
/// or a number in a file is never taken for another. A cell with nothing in it holds no value.
/// </para>
/// </remarks>
public sealed class FileDataset
{
    /// <summary>The column of the dataset that holds the name of the file a row came from.</summary>
    public const string SourceFileColumn = "_source_file";

    /// <summary>The column of the dataset that holds when the load that copied a row started.</summary>
    public const string LoadedAtColumn = "_loaded_at";

    /// <summary>The longest name a file of a dataset can have, and the longest pattern.</summary>
    public const int MaxFileNameLength = 255;

    /// <summary>The longest text the first line of a file can name a column with.</summary>
    public const int MaxHeaderLength = 400;

    /// <summary>The ID of the data source the dataset belongs to, which is a directory.</summary>
    public required string SourceId { get; init; }

    /// <summary>The ID of the dataset, held to the rules of <see cref="SourceDataset.Id"/>.</summary>
    public required string Id { get; init; }

    /// <summary>
    /// Which files of the source's directory are the dataset's: the name of one file, or a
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

    /// <summary>The columns of the files that the dataset has, in the order its view has them. At least one is needed.</summary>
    public required IReadOnlyList<FileDatasetColumn> Columns { get; init; }

    /// <summary>What the dataset holds and what it is for, or null when it has not been described.</summary>
    public string? Description { get; init; }

    /// <summary>The two columns every such dataset has after those of its files.</summary>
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

    /// <summary>Whether a column of a dataset is one of the two it has of its own, going by its name.</summary>
    public static bool IsOwnColumn(SqlColumnName column) =>
        OwnColumns.Any(own => string.Equals(own.Name.Name, column.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The dataset as it is registered: its columns, those of the files first and then the two of its own.</summary>
    /// <param name="source">Its data source.</param>
    public SourceDataset ToDataset(DataSource source) => new()
    {
        SourceId = SourceId,
        Id = Id,
        BackingRelation = source.IngestTableOf(Id),
        Columns = [.. Columns.Select(column => column.Column), .. OwnColumns],
        Description = Description,
    };

    /// <summary>Whether a file of the name is one of the dataset's.</summary>
    public bool Takes(string fileName) => Matches(Pattern, fileName);

    /// <summary>Whether a pattern, as <see cref="Pattern"/> describes one, takes a file of the name.</summary>
    public static bool Matches(string pattern, string fileName) =>
        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true);

    /// <summary>Checks that the dataset can be registered, as far as that can be told without looking at a file.</summary>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, the description breaks a rule of <see cref="DescriptionRules"/>, the
    /// pattern is empty, too long, or names a directory, the delimiter or the quote is a
    /// character that ends a line or they are the same, there are no columns, a column has a
    /// name the dataset keeps for its own, is identity, or does not say where it is found in a
    /// file, or two columns have the same name or are found in the same place.
    /// </exception>
    public void Check()
    {
        DataSource.CheckId(SourceId);
        SourceDataset.CheckId(Id);
        var lower = $"dataset '{Id}' of data source '{SourceId}'";
        var label = $"D{lower[1..]}";
        DescriptionRules.Check(lower, Description);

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
                    $"{label} cannot have a column named '{name}' from its files. Every dataset of files has the " +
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
        Name = new SqlObjectName(DataSource.IngestSchemaPrefix + SourceId, Id),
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

/// <summary>A column of a <see cref="FileDataset"/>, and where it is found in a file.</summary>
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
public sealed record FileDatasetColumn(SqlColumn Column, string? Header = null, int? Position = null);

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
/// <param name="Name">The name it could have in a dataset, as <see cref="FileDataset.ColumnNameOf"/> makes one, told apart from the others.</param>
/// <param name="DataKind">
/// The kind of value every cell of it among the first rows can be read as, which is a
/// proposal and no more: a later row can hold something else. Text when they agree on nothing
/// else, or hold nothing.
/// </param>
public sealed record FilePreviewColumn(int Position, string? Header, string Name, SqlDataKind DataKind);

/// <summary>A file of the directory of a data source, as it is now.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Size">How many bytes it holds.</param>
/// <param name="ModifiedAt">When it was last written, to the millisecond.</param>
/// <param name="DatasetId">The dataset whose pattern takes the file, or null when none does.</param>
public sealed record SourceFile(string Name, long Size, DateTimeOffset ModifiedAt, string? DatasetId);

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
    string Name, DatasetFileState State, long Size, DateTimeOffset ModifiedAt, long? Rows, DateTimeOffset? LoadedAt, int? Load);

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

    /// <summary>Something was refused or could not be read, and the dataset holds what it held before.</summary>
    Failed,
}

/// <summary>One load of a dataset of files, as it was recorded.</summary>
/// <param name="SourceId">The ID of the data source.</param>
/// <param name="DatasetId">The ID of the dataset.</param>
/// <param name="Number">Which load of the dataset it is, counted from 1.</param>
/// <param name="Type">What it was to copy.</param>
/// <param name="Status">How it ended.</param>
/// <param name="StartedAt">When it started, which is what <see cref="FileDataset.LoadedAtColumn"/> holds for its rows.</param>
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
    /// <summary>The longest reason that is kept of why a load failed.</summary>
    public const int MaxErrorLength = 2000;
}
