#nullable enable

namespace AbcDw;

/// <summary>What an import does about the rows a reference already holds.</summary>
public enum ReferenceDataImportMode
{
    /// <summary>
    /// Every row given is added. A row whose key the reference already holds makes the import
    /// one that cannot be made.
    /// </summary>
    Add,

    /// <summary>
    /// A row whose key the reference does not hold is added. A row whose key it holds is given
    /// the values that differ, and is left alone when none does. The rows that are not given stay.
    /// </summary>
    AddOrChange,

    /// <summary>
    /// As <see cref="AddOrChange"/>, and every row of the reference whose key is not given is
    /// removed, so that the reference then holds a row for each row given and no other.
    /// </summary>
    Replace,
}

/// <summary>
/// Rows to bring into a reference in one go, as text: typed into a grid, or read from a file.
/// </summary>
/// <remarks>
/// <para>
/// Each row has a cell for each column that is named, in the same order. A cell holds a value
/// as <see cref="SqlValueText"/> writes it, or nothing, which stands for null. For a column
/// that holds anything but text, a cell of nothing but spaces stands for null as well.
/// </para>
/// <para>
/// The columns are named as the reference names them. A name that differs from a column's
/// only in its capitals is taken for that column when it is the only one so close. A column
/// that is not named keeps its value in a row that is changed and holds null in a row that is
/// added, so the columns named have to include the key and every other column that does not
/// allow null. An identity column is filled in by the database and cannot be named.
/// </para>
/// </remarks>
public sealed class ReferenceDataImport
{
    /// <summary>The most rows one import can bring in.</summary>
    public const int MaxRows = 100_000;

    /// <summary>What the import does about the rows the reference already holds.</summary>
    public required ReferenceDataImportMode Mode { get; init; }

    /// <summary>The columns the cells of each row are for, in the order of the cells.</summary>
    public required IReadOnlyList<string> Columns { get; init; }

    /// <summary>The rows, in the order they were given.</summary>
    public required IReadOnlyList<ReferenceDataImportRow> Rows { get; init; }

    /// <summary>
    /// What was found wrong with the rows before they got here, such as text of a file that
    /// could not be read as rows. An import that comes with a problem is not made.
    /// </summary>
    public IReadOnlyList<ReferenceDataImportProblem> Problems { get; init; } = [];

    /// <summary>
    /// True when there were more rows than <see cref="MaxRows"/> where these came from and the
    /// others were left behind. Such an import is not made.
    /// </summary>
    public bool HasMoreRows { get; init; }

    /// <summary>The delimiter the rows were read with, when they were read from text. Null for rows that were typed.</summary>
    public char? Delimiter { get; init; }

    /// <summary>Rows of cells that were typed, as an import.</summary>
    /// <param name="mode">What the import does about the rows the reference already holds.</param>
    /// <param name="columns">The columns the cells of each row are for, in the order of the cells.</param>
    /// <param name="rows">
    /// The rows, each as its cells. A row with nothing in any of its cells is no row and is
    /// passed over, as a line that holds nothing is in the text of a file. The other rows
    /// keep their places, so what is said of a row is said of the place it was given at.
    /// </param>
    public static ReferenceDataImport FromCells(
        ReferenceDataImportMode mode, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string?>?> rows) => new()
    {
        Mode = mode,
        Columns = columns,
        Rows = rows
            .Select((cells, index) => new ReferenceDataImportRow(index + 1, cells ?? []))
            .Where(row => row.Cells.Any(cell => cell is not null))
            .ToArray(),
    };

    /// <summary>Reads delimited text, such as that of a CSV file, as an import.</summary>
    /// <param name="mode">What the import does about the rows the reference already holds.</param>
    /// <param name="text">The text, as <see cref="DelimitedText"/> describes it.</param>
    /// <param name="delimiter">The character between the cells of a row, or null to find it.</param>
    /// <param name="quote">The character a cell is put in to hold what it otherwise could not, or null when the text uses none.</param>
    /// <param name="columns">
    /// The columns the cells are for, in order, when the text does not say. Null when the
    /// first row of the text names them.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The delimiter or the quote is a character that ends a line, or they are the same character.
    /// </exception>
    public static ReferenceDataImport FromText(
        ReferenceDataImportMode mode,
        string text,
        char? delimiter = null,
        char? quote = '"',
        IReadOnlyList<string>? columns = null)
    {
        // A first row that names the columns is no row to bring in.
        var read = DelimitedText.Read(text, delimiter, quote, MaxRows + (columns is null ? 1 : 0));
        var named = columns is null && read.Rows.Count > 0;
        return new ReferenceDataImport
        {
            Mode = mode,
            Columns = named ? read.Rows[0].Cells.Select(cell => cell ?? "").ToArray() : columns ?? [],
            Rows = read.Rows
                .Skip(named ? 1 : 0)
                .Select(row => new ReferenceDataImportRow(row.Line, row.Cells))
                .ToArray(),
            Problems = read.Problems
                .Select(problem => new ReferenceDataImportProblem(problem.Line, null, problem.Message))
                .ToArray(),
            HasMoreRows = read.HasMoreRows,
            Delimiter = read.Delimiter,
        };
    }
}

/// <summary>One row of an import.</summary>
/// <param name="Line">
/// Where the row was given: the line of the text it was read from, or its place among the rows
/// that were typed, counted from 1.
/// </param>
/// <param name="Cells">The cells of the row, one for each column named. A cell that holds no value is null.</param>
public sealed record ReferenceDataImportRow(int Line, IReadOnlyList<string?> Cells);

/// <summary>Something that keeps an import from being made.</summary>
/// <param name="Line">
/// The line of the row it is about, as <see cref="ReferenceDataImportRow.Line"/> counts it, or
/// null when it is about no one row.
/// </param>
/// <param name="Column">The column it is about, or null when it is about no one column.</param>
/// <param name="Message">What is wrong, as a sentence.</param>
public sealed record ReferenceDataImportProblem(int? Line, string? Column, string Message);

/// <summary>What an import did, or what it would do.</summary>
public sealed class ReferenceDataImportResult
{
    /// <summary>The most problems that are listed. An import with more says that there are more.</summary>
    public const int MaxProblems = 100;

    /// <summary>True when the rows were brought in. False for a check, and for an import that could not be made.</summary>
    public required bool Imported { get; init; }

    /// <summary>How many rows were given.</summary>
    public required int Rows { get; init; }

    /// <summary>How many of them the reference did not hold, which are added.</summary>
    public int Added { get; init; }

    /// <summary>How many of them the reference holds with other values, which are changed.</summary>
    public int Changed { get; init; }

    /// <summary>How many of them the reference holds with the same values, which are left alone.</summary>
    public int Unchanged { get; init; }

    /// <summary>How many rows of the reference were not given and are removed. Always 0 unless everything is replaced.</summary>
    public int Removed { get; init; }

    /// <summary>
    /// What keeps the import from being made, in the order of the rows. Empty when it can be
    /// made. The four counts are 0 when it cannot, since they would not be of all the rows.
    /// </summary>
    public IReadOnlyList<ReferenceDataImportProblem> Problems { get; init; } = [];

    /// <summary>
    /// True when <see cref="MaxProblems"/> problems were found and the looking stopped there,
    /// so that there may be more.
    /// </summary>
    public bool HasMoreProblems { get; init; }
}
