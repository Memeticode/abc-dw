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
public sealed record ColumnDto(
    string Name,
    [property: JsonRequired] SqlDataKind DataKind,
    bool IsNullable = true,
    bool IsIdentity = false,
    [property: JsonNumberHandling(ColumnDto.DigitsAsText)] long? IdentitySeed = null,
    [property: JsonNumberHandling(ColumnDto.DigitsAsText)] long? IdentityIncrement = null,
    int? MaxLength = null,
    int? Precision = null,
    int? Scale = null)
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
        column.Scale);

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
    };
}

/// <summary>A reference: its ID, its columns in table order, and the columns of its key.</summary>
public sealed record ReferenceDto(string Id, IReadOnlyList<ColumnDto> Columns, IReadOnlyList<string> KeyColumns)
{
    public static ReferenceDto From(ReferenceData reference) => new(
        reference.Id,
        reference.Columns.Select(ColumnDto.From).ToArray(),
        reference.KeyColumns.Select(column => column.Name).ToArray());

    public ReferenceData ToReference() => new()
    {
        Id = Id,
        Columns = (Columns ?? []).Select(column => column.ToColumn()).ToArray(),
        KeyColumns = (KeyColumns ?? []).Select(name => new SqlColumnName(name)).ToArray(),
    };
}

/// <summary>One entry in the list of references.</summary>
public sealed record ReferenceSummaryDto(string Id);

/// <summary>Columns to add to a reference, columns to drop from it, and columns to change.</summary>
/// <param name="Add">Columns to add, after the existing ones.</param>
/// <param name="Drop">The names of the columns to drop.</param>
/// <param name="Change">Columns to rename, to give another kind or size, or to make allow null or stop allowing it.</param>
/// <param name="LoseHistory">
/// True to make a change that the rows of the reference allow but its history does not. The
/// values in the history that the changed column could not hold are then cleared. Without it,
/// such a change is refused.
/// </param>
public sealed record AlterReferenceRequest(
    IReadOnlyList<ColumnDto>? Add,
    IReadOnlyList<string>? Drop,
    IReadOnlyList<ColumnChangeDto>? Change = null,
    bool LoseHistory = false);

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

/// <summary>What a change to a reference would do, worked out without making it.</summary>
/// <param name="WouldSucceed">Whether every step would succeed.</param>
/// <param name="Steps">The steps the change is made of, in order, up to the one that would fail.</param>
/// <param name="FailureReason">Why the last step would fail, or null when the change would succeed.</param>
/// <param name="Warnings">
/// What the change would cost beyond what was asked for, in words, such as values in the
/// history that would be cleared. Empty when it costs nothing more.
/// </param>
public sealed record PreviewDto(
    bool WouldSucceed, IReadOnlyList<PreviewStepDto> Steps, string? FailureReason, IReadOnlyList<string> Warnings)
{
    public static PreviewDto From(SqlBatchPreview preview, IReadOnlyList<string>? warnings = null) => new(
        preview.WouldSucceed,
        preview.Steps.Select(step => new PreviewStepDto(step.Description, step.Statements)).ToArray(),
        preview.Failure?.Reason,
        warnings ?? []);
}

/// <summary>One step of a change: what it does in plain words, and the SQL it runs.</summary>
public sealed record PreviewStepDto(string Description, IReadOnlyList<string> Statements);
