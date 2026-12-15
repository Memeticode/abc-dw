using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AbcDw.Server;

// The JSON documents the reference endpoints take and return.

/// <summary>A column of a reference.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="DataKind">The kind of value the column holds. A request must say it: there is no kind to fall back on.</param>
/// <param name="IsNullable">Whether the column allows null.</param>
/// <param name="IsIdentity">
/// Whether the column is an identity column, which the database fills in with a whole number
/// of its own for each new row.
/// </param>
/// <param name="IdentitySeed">
/// The number the first row gets in an identity column, written as a string of digits because
/// a JSON number in a browser cannot hold every such value exactly. Left out when a reference
/// is created, it is 1. Null for a column that is not an identity column.
/// </param>
/// <param name="IdentityIncrement">
/// How much further on each row's number is than that of the row before it, written as a
/// string of digits. Left out when a reference is created, it is 1.
/// </param>
/// <param name="MaxLength">The most characters a String column holds, or null for text of any length.</param>
/// <param name="Precision">
/// How many digits a Decimal column holds in all. Given together with <paramref name="Scale"/>,
/// or not at all, in which case the column holds 38 digits, 10 of them after the decimal point.
/// </param>
/// <param name="Scale">How many of a Decimal column's digits are after the decimal point.</param>
/// <param name="Comment">
/// What the column holds, in the words of whoever made it, kept in the database with the
/// column. At most 2,000 characters. Text that is empty or only spaces counts as none. In a
/// change, leaving it out takes the column's comment away.
/// </param>
public sealed record ColumnDto(
    string Name,
    [property: JsonRequired] SqlDataKind DataKind,
    bool IsNullable = true,
    bool IsIdentity = false,
    [property: JsonNumberHandling(ColumnDto.DigitsAsText)] long? IdentitySeed = null,
    [property: JsonNumberHandling(ColumnDto.DigitsAsText)] long? IdentityIncrement = null,
    int? MaxLength = null,
    int? Precision = null,
    int? Scale = null,
    string? Comment = null)
{
    /// <summary>A whole number that is written as a string of digits, and read from a string or a number.</summary>
    private const JsonNumberHandling DigitsAsText =
        JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString;

    public static ColumnDto From(SqlColumn column) => new(
        column.Name.Name,
        column.DataKind,
        column.IsNullable,
        column.IsIdentity,
        column.IdentitySeed,
        column.IdentityIncrement,
        column.MaxLength,
        column.Precision,
        column.Scale,
        column.Comment);

    public SqlColumn ToColumn() => new()
    {
        Name = new SqlColumnName(Name),
        DataKind = DataKind,
        IsNullable = IsNullable,
        IsIdentity = IsIdentity,
        IdentitySeed = IdentitySeed,
        IdentityIncrement = IdentityIncrement,
        MaxLength = MaxLength,
        Precision = Precision,
        Scale = Scale,
        Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment,
    };
}

/// <summary>
/// A reference: its ID, its columns in table order, the columns of its key, its indexes, its
/// foreign keys, its checks, and its description.
/// </summary>
/// <param name="Id">The reference's ID.</param>
/// <param name="Columns">Its columns in table order.</param>
/// <param name="KeyColumns">The names of the columns of its key, in key order.</param>
/// <param name="Indexes">
/// The indexes of its table beyond the one that keeps its key, in the order they were given
/// to it. A request to create a reference can list some, each by its columns and whether it
/// is unique: the reference is created with them, and AbcDw names them, whatever name the
/// request gives.
/// </param>
/// <param name="ForeignKeys">
/// The foreign keys of its table, in the order they were given to it. A request to create a
/// reference can list some, each by its columns and the reference they refer to, with the
/// columns of that reference's key or without, for its key in key order.
/// </param>
/// <param name="Comment">
/// Why the reference is created, on a request to create one: recorded with the first entry of
/// its definition. Null in a response.
/// </param>
/// <param name="Checks">
/// The checks of its table, in the order they were given to it. A request to create a
/// reference can list some, each by its condition: its name, its SQL, and its description
/// are not read.
/// </param>
/// <param name="Description">
/// What the reference holds and what it is for, in plain text, or null when it has not been
/// described. It is kept as the comment of the reference's table. At most 2,000 characters.
/// Text that is empty or only spaces counts as none.
/// </param>
public sealed record ReferenceDto(
    string Id,
    IReadOnlyList<ColumnDto> Columns,
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<ReferenceIndexDto>? Indexes = null,
    IReadOnlyList<ReferenceForeignKeyDto>? ForeignKeys = null,
    string? Comment = null,
    IReadOnlyList<ReferenceCheckDto>? Checks = null,
    string? Description = null)
{
    public static ReferenceDto From(ReferenceData reference) => new(
        reference.Id,
        reference.Columns.Select(ColumnDto.From).ToArray(),
        reference.KeyColumns.Select(column => column.Name).ToArray(),
        reference.Indexes.Select(ReferenceIndexDto.From).ToArray(),
        reference.ForeignKeys.Select(ReferenceForeignKeyDto.From).ToArray(),
        Checks: reference.Checks.Select(check => ReferenceCheckDto.From(check, reference.Columns)).ToArray(),
        Description: reference.Description);

    public ReferenceData ToReference() => new()
    {
        Id = Id,
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
        Columns = (Columns ?? []).Select(column => column.ToColumn()).ToArray(),
        KeyColumns = (KeyColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
        Indexes = (Indexes ?? []).Select(index => index.ToIndex()).ToArray(),
        ForeignKeys = (ForeignKeys ?? []).Select(foreignKey => foreignKey.ToForeignKey()).ToArray(),

        // A check is created from its condition. One that has none is kept as it was given, so
        // that it is refused in words, and not left out.
        Checks = (Checks ?? [])
            .Select(check => new ReferenceDataCheck(
                new SqlCheck(check.Name ?? "", [], check.Definition ?? ""), check.Condition?.ToCondition()))
            .ToArray(),
    };
}

/// <summary>An index of a reference's table.</summary>
/// <param name="Name">
/// The name the index has in the database, which AbcDw made from the reference's ID and a
/// number. It says nothing of the index: it is what the index is dropped by.
/// </param>
/// <param name="Columns">What the index is ordered by, most significant first.</param>
/// <param name="IsUnique">
/// Whether no two rows may hold the same values in those columns. Null counts as a value.
/// </param>
/// <param name="IncludedColumns">
/// The columns kept in the index without being part of its order. An index that was added
/// through AbcDw has none.
/// </param>
public sealed record ReferenceIndexDto(
    string? Name,
    IReadOnlyList<ReferenceIndexColumnDto>? Columns,
    bool IsUnique = false,
    IReadOnlyList<string>? IncludedColumns = null)
{
    public static ReferenceIndexDto From(SqlIndex index) => new(
        index.Name,
        index.KeyColumns.Select(key => new ReferenceIndexColumnDto(key.Column.Name, key.Descending)).ToArray(),
        index.IsUnique,
        index.IncludedColumns.Select(column => column.Name).ToArray());

    public SqlIndex ToIndex() => new()
    {
        Name = Name ?? "",
        KeyColumns = (Columns ?? []).Select(column => column.ToSort()).ToArray(),
        IncludedColumns = (IncludedColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
        IsUnique = IsUnique,
    };
}

/// <summary>One of the columns an index is ordered by.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="IsDescending">Whether the index runs from the largest value to the smallest in this column.</param>
public sealed record ReferenceIndexColumnDto([property: JsonRequired] string Name, bool IsDescending = false)
{
    public SqlSort ToSort() => new(new SqlColumnName(Name), IsDescending);
}

/// <summary>The request to give a reference an index. The index gets its name from AbcDw.</summary>
/// <param name="Columns">The columns the index is to be ordered by, most significant first.</param>
/// <param name="IsUnique">
/// True when no two rows may hold the same values in those columns. Null counts as a value.
/// </param>
/// <param name="Comment">Why the index is added. Recorded in the history of the reference's definition.</param>
public sealed record AddReferenceIndexRequest(
    IReadOnlyList<ReferenceIndexColumnDto>? Columns, bool IsUnique = false, string? Comment = null);

/// <summary>A foreign key of a reference's table.</summary>
/// <param name="Name">
/// The name the foreign key has in the database, which AbcDw made from the reference's ID and
/// a number. It says nothing of the foreign key: it is what the foreign key is dropped by.
/// </param>
/// <param name="Columns">The columns of the reference that refer to the other table.</param>
/// <param name="ReferencedReference">
/// The ID of the reference referred to. Null for a foreign key that was made by other means
/// and refers to a table that is not a reference's.
/// </param>
/// <param name="ReferencedTable">The table referred to, as its schema and its name with a dot between them.</param>
/// <param name="ReferencedColumns">
/// The column of the other table that each of <paramref name="Columns"/> refers to, in the
/// same order. For a foreign key that was added through AbcDw they are the other reference's key.
/// </param>
/// <param name="CascadesDeletes">
/// Whether removing a row that is referred to removes the rows that refer to it. A foreign
/// key that was added through AbcDw does not: it keeps such a row from being removed.
/// </param>
public sealed record ReferenceForeignKeyDto(
    string? Name,
    IReadOnlyList<string>? Columns,
    string? ReferencedReference,
    string? ReferencedTable = null,
    IReadOnlyList<string>? ReferencedColumns = null,
    bool CascadesDeletes = false)
{
    public static ReferenceForeignKeyDto From(SqlForeignKey foreignKey) => new(
        foreignKey.Name,
        foreignKey.Columns.Select(column => column.Name).ToArray(),
        ReferenceData.ReferenceOf(foreignKey.ReferencedTable),
        $"{foreignKey.ReferencedTable.Schema}.{foreignKey.ReferencedTable.Name}",
        foreignKey.ReferencedColumns.Select(column => column.Name).ToArray(),
        foreignKey.OnDelete is SqlForeignKeyAction.Cascade);

    public SqlForeignKey ToForeignKey() => new()
    {
        Name = Name ?? "",
        Columns = (Columns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
        ReferencedTable = ReferenceData.TableOf(ReferencedReference ?? ""),
        ReferencedColumns = (ReferencedColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),

        // Kept as it was asked for, so that a foreign key a reference cannot have is refused
        // and not made as another.
        OnDelete = CascadesDeletes ? SqlForeignKeyAction.Cascade : SqlForeignKeyAction.NoAction,
    };
}

/// <summary>
/// The request to give a reference a foreign key to another reference. The foreign key gets
/// its name from AbcDw.
/// </summary>
/// <param name="Columns">
/// The columns of the reference that are to refer to the other one: one for each column of
/// the other one's key.
/// </param>
/// <param name="ReferencedReference">The ID of the reference to refer to.</param>
/// <param name="ReferencedColumns">
/// The key column of the other reference that each of <paramref name="Columns"/> is to refer
/// to, in the same order. Left out, they are the columns of its key in key order.
/// </param>
/// <param name="Comment">Why the foreign key is added. Recorded in the history of the reference's definition.</param>
public sealed record AddReferenceForeignKeyRequest(
    IReadOnlyList<string>? Columns,
    string? ReferencedReference,
    IReadOnlyList<string>? ReferencedColumns = null,
    string? Comment = null);

/// <summary>A check of a reference's table: a condition every row meets, or holds null in a column it reads.</summary>
/// <param name="Name">
/// The name the check has in the database, which AbcDw made from the reference's ID and a
/// number. It says nothing of the check: it is what the check is dropped by.
/// </param>
/// <param name="Columns">The columns the check reads, in table order.</param>
/// <param name="Definition">The check's condition in the database's own SQL.</param>
/// <param name="Description">
/// What the check asks, in words, such as <c>price is at least 0</c>. For a check that was made
/// by other means, which says nothing of what it asks but its SQL, it is the definition.
/// </param>
/// <param name="Condition">The condition the check was given through AbcDw, or null for one that was made by other means.</param>
public sealed record ReferenceCheckDto(
    string? Name,
    IReadOnlyList<string>? Columns,
    string? Definition,
    string? Description,
    ReferenceCheckConditionDto? Condition)
{
    public static ReferenceCheckDto From(ReferenceDataCheck check, IReadOnlyList<SqlColumn> columns) => new(
        check.Check.Name,
        check.Check.Columns.Select(column => column.Name).ToArray(),
        check.Check.Definition,
        check.Describe(columns),
        check.Condition is null ? null : ReferenceCheckConditionDto.From(check.Condition));
}

/// <summary>What a check asks of the rows of a reference.</summary>
/// <param name="Kind">
/// What the check asks of the column: <c>Compare</c> it to a value, that it is <c>Between</c>
/// two values, that it is <c>OneOf</c> some values, that its text is <c>NotBlank</c>, that its
/// text has a <c>MinLength</c>, that its text matches a pattern (<c>Like</c>), or that it
/// compares to another column (<c>CompareColumns</c>).
/// </param>
/// <param name="Column">The column the check is about.</param>
/// <param name="Comparison">
/// How the column compares, for <c>Compare</c> and <c>CompareColumns</c>: <c>Equal</c>,
/// <c>NotEqual</c>, <c>LessThan</c>, <c>LessThanOrEqual</c>, <c>GreaterThan</c>, or
/// <c>GreaterThanOrEqual</c>.
/// </param>
/// <param name="Values">
/// The values, written as text as a cell of an import is: one for <c>Compare</c>, the smallest
/// and the largest for <c>Between</c>, one or more for <c>OneOf</c>, and the pattern for
/// <c>Like</c>, in which <c>%</c> stands for any text and <c>_</c> for any one character.
/// </param>
/// <param name="Length">The fewest characters the text has, for <c>MinLength</c>.</param>
/// <param name="OtherColumn">The column to compare to, for <c>CompareColumns</c>.</param>
public sealed record ReferenceCheckConditionDto(
    [property: JsonRequired] SqlCheckKind Kind,
    string? Column,
    SqlComparison? Comparison = null,
    IReadOnlyList<string>? Values = null,
    int? Length = null,
    string? OtherColumn = null)
{
    public static ReferenceCheckConditionDto From(SqlCheckCondition condition) => new(
        condition.Kind,
        condition.Column.Name,
        condition.Comparison,
        condition.Values,
        condition.Length,
        condition.OtherColumn?.Name);

    public SqlCheckCondition ToCondition() => new()
    {
        Kind = Kind,
        Column = new SqlColumnName(Column ?? throw new ArgumentException("A check needs the column it is about.")),
        Comparison = Comparison,
        Values = Values ?? [],
        Length = Length,
        OtherColumn = OtherColumn is null ? null : new SqlColumnName(OtherColumn),
    };
}

/// <summary>The request to give a reference a check. The check gets its name from AbcDw.</summary>
/// <param name="Condition">What the check is to ask of the rows.</param>
/// <param name="Comment">Why the check is added. Recorded in the history of the reference's definition.</param>
public sealed record AddReferenceCheckRequest([property: JsonRequired] ReferenceCheckConditionDto Condition, string? Comment = null);

/// <summary>
/// One entry in the history of a reference's definition: what was done, by whom, when, and
/// why, with the columns and the description the reference had from then on.
/// </summary>
/// <param name="Sequence">Which entry of the reference this is: 1 for its first, and one more for each that followed.</param>
/// <param name="Kind">
/// What was done: <c>Existing</c> for a reference that was there before its definition was
/// kept, <c>Created</c>, <c>ColumnsChanged</c>, <c>IndexAdded</c>, <c>IndexDropped</c>,
/// <c>ForeignKeyAdded</c>, <c>ForeignKeyDropped</c>, <c>CheckAdded</c>, <c>CheckDropped</c>,
/// or <c>DescriptionChanged</c>.
/// </param>
/// <param name="Detail">
/// Which index, foreign key, or check was added or dropped, in words: an index or a foreign
/// key told by its columns, and a check by what it asks. For <c>Created</c>, the indexes,
/// foreign keys, and checks the reference was created with, one on each line as
/// <c>Index: </c>, <c>Foreign key: </c>, or <c>Check: </c> and then the same words, or null
/// when it was created with none. Null for the other kinds.
/// </param>
/// <param name="Columns">The columns of the reference from then on, in table order.</param>
/// <param name="Description">What the reference was described as from then on, or null when it had no description.</param>
/// <param name="ChangedAt">When it was done. Null for <c>Existing</c>, which was not done at a known time.</param>
/// <param name="ChangedBy">Who did it, when that was known.</param>
/// <param name="Comment">Why, when whoever did it said so.</param>
public sealed record ReferenceDefinitionChangeDto(
    int Sequence,
    string Kind,
    string? Detail,
    IReadOnlyList<ReferenceDefinitionColumnDto> Columns,
    string? Description,
    DateTimeOffset? ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    public static ReferenceDefinitionChangeDto From(ReferenceDataChange change) => new(
        change.Sequence,
        change.Kind.ToString(),
        change.Detail,
        change.Columns
            .Select(column => new ReferenceDefinitionColumnDto(
                ColumnDto.From(column.Column), column.PreviousName?.Name, column.KeyPosition))
            .ToArray(),
        change.Description,
        change.ChangedAt,
        change.ChangedBy,
        change.Comment);
}

/// <summary>A column of a reference as an entry of its definition's history has it.</summary>
/// <param name="Column">The column. An identity column's seed and increment are not kept.</param>
/// <param name="PreviousName">
/// The name the column had in the entry before, which differs when it was renamed. Null when
/// it was not there before: in the first entry, and for a column that the entry added.
/// </param>
/// <param name="KeyPosition">The column's place in the key, counted from 0, or null when it is not a key column.</param>
public sealed record ReferenceDefinitionColumnDto(ColumnDto Column, string? PreviousName, int? KeyPosition);

/// <summary>One entry in the list of references.</summary>
/// <param name="Id">The reference's ID.</param>
/// <param name="Description">What the reference holds and what it is for, or null when it has not been described.</param>
public sealed record ReferenceSummaryDto(string Id, string? Description)
{
    public static ReferenceSummaryDto From(ReferenceDataSummary reference) => new(reference.Id, reference.Description);
}

/// <summary>Columns to add to a reference, columns to drop from it, and columns to change.</summary>
/// <param name="Add">Columns to add, after the existing ones.</param>
/// <param name="Drop">The names of the columns to drop.</param>
/// <param name="Change">
/// Columns to rename, to give another kind or size, to make allow null or stop allowing it, or
/// to give another comment.
/// </param>
/// <param name="LoseHistory">
/// True to make a change that the rows of the reference allow but its history does not. The
/// values in the history that the changed column could not hold are then cleared. Without it,
/// such a change is refused.
/// </param>
/// <param name="Comment">Why the change is made. Recorded in the history of the reference's definition.</param>
public sealed record AlterReferenceRequest(
    IReadOnlyList<ColumnDto>? Add,
    IReadOnlyList<string>? Drop,
    IReadOnlyList<ColumnChangeDto>? Change = null,
    bool LoseHistory = false,
    string? Comment = null);

/// <summary>A change to one column of a reference.</summary>
/// <param name="Column">The name the column has now.</param>
/// <param name="To">
/// The column as it is to be. All of it counts: another name renames the column, and a size
/// that is left out means what it means for a new column.
/// </param>
public sealed record ColumnChangeDto(string Column, [property: JsonRequired] ColumnDto To)
{
    public SqlColumnChange ToChange() => new(new SqlColumnName(Column), To.ToColumn());
}

/// <summary>
/// A page of rows. Each row has one value per column, written as <see cref="SqlValueJson"/> describes.
/// </summary>
/// <param name="Columns">The columns, in the order their values appear in each row.</param>
/// <param name="Rows">The rows on this page.</param>
/// <param name="TotalRowCount">How many rows match in total, before the limit and offset.</param>
public sealed record RowSetDto(
    IReadOnlyList<ColumnDto> Columns, IReadOnlyList<IReadOnlyList<JsonNode?>> Rows, long TotalRowCount)
{
    public static RowSetDto From(SqlRowSet rows) => new(
        rows.Columns.Select(ColumnDto.From).ToArray(),
        rows.Rows.Select(row => (IReadOnlyList<JsonNode?>)row.Select(SqlValueJson.ToJson).ToArray()).ToArray(),
        rows.TotalRowCount);
}

/// <summary>Rows to add to a reference, or to add or change by key.</summary>
/// <param name="Rows">The rows, each as an object of column name to value. Every row names the same columns.</param>
/// <param name="Comment">Why the change is made. Recorded in the audit table.</param>
public sealed record WriteRowsRequest(IReadOnlyList<Dictionary<string, JsonElement>>? Rows, string? Comment);

/// <summary>A change to one row of a reference.</summary>
/// <param name="Key">The key of the row to change, as an object of key column name to value.</param>
/// <param name="Values">The columns to change, as an object of column name to new value.</param>
/// <param name="Comment">Why the change is made. Recorded in the audit table.</param>
public sealed record UpdateRowRequest(
    Dictionary<string, JsonElement>? Key, Dictionary<string, JsonElement>? Values, string? Comment);

/// <summary>The removal of one row of a reference.</summary>
/// <param name="Key">The key of the row to remove, as an object of key column name to value.</param>
/// <param name="Comment">Why the row is removed. Recorded in the audit table.</param>
public sealed record DeleteRowRequest(Dictionary<string, JsonElement>? Key, string? Comment);

/// <summary>How many rows a change touched.</summary>
public sealed record RowsChangedDto(int Rows);

/// <summary>
/// Rows to bring into a reference in one go, given either as the text of a file or as rows of cells.
/// </summary>
/// <param name="Mode">
/// What to do about the rows the reference already holds: <c>Add</c> to add every row given
/// and refuse one whose key is there, <c>AddOrChange</c> to change the rows whose key is there
/// where their values differ, or <c>Replace</c> to do that and remove the rows that are not given.
/// </param>
/// <param name="Comment">
/// Why the import is made. Recorded in the audit table with every row it adds, changes, or removes.
/// </param>
/// <param name="Csv">The text of a file and how it is to be read. Given in place of <paramref name="Rows"/>.</param>
/// <param name="Columns">
/// The columns the cells are for, in order. Given with <paramref name="Rows"/>, and with
/// <paramref name="Csv"/> only when its first line does not name them.
/// </param>
/// <param name="Rows">
/// The rows, each as the cells of its columns, in order: text as <see cref="SqlValueText"/>
/// writes a value, or null for no value. A row whose cells are all null is no row and is passed
/// over, and the other rows keep their places. Given in place of <paramref name="Csv"/>.
/// </param>
public sealed record ImportRowsRequest(
    [property: JsonRequired] ReferenceDataImportMode Mode,
    string? Comment,
    CsvDto? Csv,
    IReadOnlyList<string>? Columns,
    IReadOnlyList<IReadOnlyList<string?>>? Rows)
{
    /// <summary>Reads the request as an import.</summary>
    /// <exception cref="ArgumentException">
    /// The request gives neither text nor rows, or both, does not say which columns the cells
    /// are for, or says it twice, or a delimiter or quote is not one character.
    /// </exception>
    public ReferenceDataImport ToImport()
    {
        if (Csv is null && Rows is null)
        {
            throw new ArgumentException(
                "The request gives no rows. It has to give either the text of a file, as csv, or rows.");
        }

        if (Csv is not null && Rows is not null)
        {
            throw new ArgumentException(
                "The request gives the text of a file, as csv, and rows as well. It has to give one of the two.");
        }

        if (Csv is null)
        {
            return ReferenceDataImport.FromCells(
                Mode,
                Columns ?? throw new ArgumentException(
                    "The request gives rows but does not name the columns their cells are for, as columns."),
                Rows!);
        }

        if (Csv.HasHeader == Columns is not null)
        {
            throw new ArgumentException(Csv.HasHeader
                ? "The request names the columns, and says that the first line of the csv names them as well. " +
                  "It has to be one of the two."
                : "The request says that the first line of the csv does not name the columns, so it has to name " +
                  "them itself, as columns.");
        }

        return ReferenceDataImport.FromText(
            Mode,
            Csv.Text ?? throw new ArgumentException("The csv of the request has no text."),
            OneCharacter(Csv.Delimiter, "delimiter"),
            Csv.Quote is null ? '"' : OneCharacter(Csv.Quote, "quote"),
            Columns);
    }

    /// <summary>The one character of an option, or null when the option is empty or was left out.</summary>
    private static char? OneCharacter(string? text, string what) => text switch
    {
        null or "" => null,
        { Length: 1 } => text[0],
        _ => throw new ArgumentException($"The {what} has to be one character, but it is '{text}'."),
    };
}

/// <summary>The text of a file of rows, and how it is to be read.</summary>
/// <param name="Text">The text, as <see cref="DelimitedText"/> describes it.</param>
/// <param name="Delimiter">
/// The one character between the cells of a row. Left out, it is found: the one of comma,
/// semicolon, tab, and bar that the first line holds most of.
/// </param>
/// <param name="Quote">
/// The one character a cell is put in to hold what it otherwise could not. Left out, it is the
/// double quote. Empty when the text uses none.
/// </param>
/// <param name="HasHeader">Whether the first line names the columns. Left out, it does.</param>
public sealed record CsvDto(string? Text, string? Delimiter = null, string? Quote = null, bool HasHeader = true);

/// <summary>What an import did, or, for a preview, what it would do.</summary>
/// <param name="Imported">True when the rows were brought in. Always false for a preview.</param>
/// <param name="Rows">How many rows were given.</param>
/// <param name="Added">How many of them the reference did not hold.</param>
/// <param name="Changed">How many of them the reference holds with other values.</param>
/// <param name="Unchanged">How many of them the reference holds with the same values. They are left alone, and nothing is recorded for them.</param>
/// <param name="Removed">How many rows of the reference were not given and are removed. Always 0 unless everything is replaced.</param>
/// <param name="Problems">
/// What keeps the import from being made, in the order of the rows. Empty when it can be made.
/// The four counts are 0 when it cannot.
/// </param>
/// <param name="HasMoreProblems">True when the list of problems is full, so that there may be more.</param>
/// <param name="Columns">The columns the cells were read for, as they were named.</param>
/// <param name="Delimiter">The delimiter the text was read with, or null when rows were given.</param>
/// <param name="Sample">
/// The first rows as they were read from the text, at most <see cref="SampleRows"/>, so that
/// it can be seen whether the text was taken apart as it was meant. Empty when rows were given.
/// </param>
public sealed record ImportRowsResultDto(
    bool Imported,
    int Rows,
    int Added,
    int Changed,
    int Unchanged,
    int Removed,
    IReadOnlyList<ImportProblemDto> Problems,
    bool HasMoreProblems,
    IReadOnlyList<string> Columns,
    string? Delimiter,
    IReadOnlyList<IReadOnlyList<string?>> Sample)
{
    /// <summary>The most rows a sample holds.</summary>
    public const int SampleRows = 10;

    public static ImportRowsResultDto From(ReferenceDataImport import, ReferenceDataImportResult result) => new(
        result.Imported,
        result.Rows,
        result.Added,
        result.Changed,
        result.Unchanged,
        result.Removed,
        result.Problems.Select(problem => new ImportProblemDto(problem.Line, problem.Column, problem.Message)).ToArray(),
        result.HasMoreProblems,
        import.Columns,
        import.Delimiter?.ToString(),
        import.Delimiter is null ? [] : import.Rows.Take(SampleRows).Select(row => row.Cells).ToArray());
}

/// <summary>Something that keeps an import from being made.</summary>
/// <param name="Line">
/// The line of the text the row it is about was read from, or that row's place among the rows
/// given, counted from 1. Null when it is about no one row.
/// </param>
/// <param name="Column">The column it is about, or null when it is about no one column.</param>
/// <param name="Message">What is wrong, as a sentence.</param>
public sealed record ImportProblemDto(int? Line, string? Column, string Message);
