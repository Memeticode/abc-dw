namespace AbcDw;

/// <summary>One page of rows read from a table or view.</summary>
/// <remarks>
/// Each value is null or the .NET type for its column's data kind:
/// <list type="table">
/// <item><term><see cref="SqlDataKind.Boolean"/></term><description><see cref="bool"/></description></item>
/// <item><term><see cref="SqlDataKind.Int16"/></term><description><see cref="short"/></description></item>
/// <item><term><see cref="SqlDataKind.Int32"/></term><description><see cref="int"/></description></item>
/// <item><term><see cref="SqlDataKind.Int64"/></term><description><see cref="long"/></description></item>
/// <item><term><see cref="SqlDataKind.Float32"/></term><description><see cref="float"/></description></item>
/// <item><term><see cref="SqlDataKind.Float64"/></term><description><see cref="double"/></description></item>
/// <item><term><see cref="SqlDataKind.Decimal"/></term><description><see cref="decimal"/></description></item>
/// <item><term><see cref="SqlDataKind.String"/></term><description><see cref="string"/></description></item>
/// <item><term><see cref="SqlDataKind.Uuid"/></term><description><see cref="Guid"/></description></item>
/// <item><term><see cref="SqlDataKind.Binary"/></term><description><see cref="byte"/> array</description></item>
/// <item><term><see cref="SqlDataKind.Date"/></term><description><see cref="DateOnly"/></description></item>
/// <item><term><see cref="SqlDataKind.Time"/></term><description><see cref="TimeOnly"/></description></item>
/// <item><term><see cref="SqlDataKind.DateTime"/></term><description><see cref="System.DateTime"/> with an unspecified kind</description></item>
/// <item><term><see cref="SqlDataKind.DateTimeOffset"/></term><description><see cref="System.DateTimeOffset"/> in UTC</description></item>
/// <item><term><see cref="SqlDataKind.JSON"/></term><description><see cref="string"/> holding the JSON text</description></item>
/// <item><term><see cref="SqlDataKind.Geography"/></term><description><see cref="string"/> holding the shape as <see cref="SqlShapeText"/> writes it</description></item>
/// <item><term><see cref="SqlDataKind.Geometry"/></term><description><see cref="string"/> holding the shape as <see cref="SqlShapeText"/> writes it</description></item>
/// </list>
/// </remarks>
public sealed class SqlRowSet
{
    /// <summary>The returned columns, in the order their values appear in each row.</summary>
    public required IReadOnlyList<SqlColumn> Columns { get; init; }

    /// <summary>The rows on this page. Each row has one value per column.</summary>
    public required IReadOnlyList<IReadOnlyList<object?>> Rows { get; init; }

    /// <summary>
    /// How many rows match the query's filters in total, before the limit and offset are applied.
    /// </summary>
    public required long TotalRowCount { get; init; }
}
