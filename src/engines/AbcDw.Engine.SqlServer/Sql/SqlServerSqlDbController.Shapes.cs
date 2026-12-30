using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Shapes: values of the kinds Geography and Geometry, which SQL Server holds in its own types
// geography and geometry.
//
// Those types are made in .NET, and the driver hands a value of one over only to a program
// that has SQL Server's own library for them. So a shape is read as text, which SQL Server
// writes, and is sent as text, which SQL Server reads: its well-known text without the words
// Z, M, and ZM, with the number of its coordinate system before it.
//
// An area on the earth is the smaller side of its ring in AbcDw, whichever way round the
// ring is written. SQL Server tells the two sides apart by the way round, so an area that is
// sent is turned where it would be the larger side, and one that is found to be the larger
// side, in a table something else filled, is refused when it is read.
public sealed partial class SqlServerSqlDbController
{
    // SQL Server comes with its types of shapes: there is nothing to install.
    protected override Task<SqlShapeSupport> GetShapeSupportAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SqlShapeSupport(SqlLinkAvailability.Available, null));

    protected override Task InstallShapesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// What a refusal of AbcDw's own starts with where it is carried inside an error of the
    /// database: SQL has no way to refuse a row in an expression but to fail on purpose, and
    /// the sentence travels in what it fails on.
    /// </summary>
    private const string RefusalMark = "AbcDw: ";

    /// <summary>The database's refusal of a read, in the words AbcDw gave it to carry.</summary>
    private sealed class ReadRefusedException(string message, Exception inner) : DbException(message, inner);

    /// <summary>
    /// The expression that reads a column as what <see cref="ReadValue"/> takes.
    /// </summary>
    /// <param name="value">The column, as the statement names it.</param>
    /// <param name="column">The column.</param>
    private static string ReadSql(string value, SqlColumn column) => column.DataKind switch
    {
        SqlDataKind.JSON => $"CAST({value} AS nvarchar(max))",
        SqlDataKind.Geometry => $"CASE WHEN {value} IS NOT NULL THEN CONCAT({value}.STSrid, N';', {value}.AsTextZM()) END",

        // An area of more than half the earth turns what is read into a number it is not, with the reason in it.
        SqlDataKind.Geography =>
            $"CASE WHEN {value} IS NOT NULL THEN CONCAT({value}.STSrid, N';', {value}.AsTextZM(), " +
            $"CASE WHEN {value}.EnvelopeAngle() > 90 THEN CAST(CAST(N'{RefusalMark}A shape of column " +
            $"{column.Name.Name} covers more than half the earth. An area on the earth is the smaller side of its " +
            "ring here, whichever way round the ring is written.' AS int) AS nvarchar(1)) END) END",
        _ => value,
    };

    /// <summary>A shape, as it is written, from what <see cref="ReadSql"/> asked for: the number of its coordinate system, a semicolon, and its text.</summary>
    private static string ReadShape(string read, SqlDataKind kind)
    {
        var at = read.IndexOf(';');
        return SqlShapeText.FromUnworded(read[(at + 1)..], int.Parse(read.AsSpan(0, at), CultureInfo.InvariantCulture), kind);
    }

    /// <summary>
    /// The sentence a failure carries when it is a refusal of AbcDw's own, which
    /// <see cref="ReadSql"/> made SQL Server fail on, or null for any other failure.
    /// </summary>
    internal static string? RefusalIn(string message)
    {
        var carried = Regex.Match(
            message,
            $"Conversion failed when converting the n?varchar value '{Regex.Escape(RefusalMark)}(?<said>[^']*)' to data type int\\.");
        return carried.Success ? carried.Groups["said"].Value : null;
    }

    // SQL Server makes a shape of its text and the number of its coordinate system, which
    // arrive in one value. A shape on the earth that comes out as the larger side of its ring
    // is turned into the smaller.
    protected override string StoredValueSql(string parameter, SqlColumn column) =>
        SqlShapeText.IsShape(column.DataKind)
            ? MadeShapeSql($"@{parameter}", column)
            : base.StoredValueSql(parameter, column);

    /// <summary>The expression that makes the shape a column holds of what the shape was sent as.</summary>
    /// <param name="sent">What holds the shape as it was sent, as a statement names it: a parameter, or a column of text.</param>
    /// <param name="column">The column the shape is stored in.</param>
    private static string MadeShapeSql(string sent, SqlColumn column)
    {
        // SQL Server does not make a shape of nothing: it fails on a number of a coordinate
        // system that is not there.
        var made =
            $"{SqlServerSqlDialect.TypeName(column.DataKind)}::STGeomFromText(SUBSTRING({sent}, CHARINDEX(N';', {sent}) + 1, LEN({sent})), " +
            $"CAST(LEFT({sent}, CHARINDEX(N';', {sent}) - 1) AS int))";
        return column.DataKind is SqlDataKind.Geography
            ? $"CASE WHEN {sent} IS NULL THEN NULL WHEN {made}.EnvelopeAngle() > 90 THEN {made}.ReorientObject() ELSE {made} END"
            : $"CASE WHEN {sent} IS NOT NULL THEN {made} END";
    }

    /// <summary>The forms of shapes SQL Server has, by the names they are written with.</summary>
    private static readonly string[] FormsHeld =
    [
        "POINT", "LINESTRING", "POLYGON", "MULTIPOINT", "MULTILINESTRING", "MULTIPOLYGON", "GEOMETRYCOLLECTION",
        "CIRCULARSTRING", "COMPOUNDCURVE", "CURVEPOLYGON",
    ];

    /// <summary>A shape as it is sent: the number of its coordinate system, a semicolon, and its text as SQL Server reads it.</summary>
    private static SqlParameter ShapeParameter(SqlParameterValue value) => new($"@{value.Name}", SqlDbType.NVarChar)
    {
        Value = value.Value is string written ? SentShape(written, value.Kind) : value.Value,
    };

    /// <summary>A shape as it is sent, from the shape as it is written.</summary>
    /// <exception cref="ArgumentException">The shape is of a form SQL Server does not have.</exception>
    private static string SentShape(string written, SqlDataKind kind)
    {
        var lacking = SqlShapeText.FormsOf(written).Except(FormsHeld).ToArray();
        if (lacking.Length > 0)
        {
            throw new ArgumentException(
                $"SQL Server cannot hold a shape of the form {string.Join(" or ", lacking)}. The forms it has are " +
                $"{string.Join(", ", FormsHeld)}. A PostgreSQL database holds the others as well.");
        }

        var (text, srid) = SqlShapeText.ToUnworded(written, kind);
        return string.Create(CultureInfo.InvariantCulture, $"{srid};{text}");
    }
}
