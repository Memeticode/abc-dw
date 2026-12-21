using Npgsql;
using NpgsqlTypes;

namespace AbcDw.Engine.Postgres;

// Shapes: values of the kinds Geography and Geometry, which PostgreSQL holds with the
// extension PostGIS, in its types geography and geometry.
//
// PostGIS can be installed in any schema, and its types, functions, and operators are found
// only where the search path leads. So nothing here calls one of its functions by name. A
// shape is read as the text PostgreSQL writes a value of its type as, which is its extended
// well-known binary in hexadecimal, and it is sent as its well-known text, which PostgreSQL
// reads as the type of the column it is for. Only the name of a type has to be said, when a
// column is made, and it is said with the schema.
public sealed partial class PostgresSqlDbController
{
    private string? _shapeSchema;

    /// <summary>
    /// The schema the extension PostGIS is installed in, quoted. Once found it is taken to
    /// stay there: the extension cannot be moved, and cannot be dropped while a column of a
    /// shape is left.
    /// </summary>
    /// <exception cref="NotSupportedException">The database has no PostGIS.</exception>
    private string ShapeSchema() => FindShapeSchema()
        ?? throw new NotSupportedException(
            "This database cannot hold shapes: the extension PostGIS is not installed in it. An administrator " +
            "of the database can install it with: CREATE EXTENSION postgis");

    /// <summary>The schema the extension PostGIS is installed in, quoted, or null when the database has none.</summary>
    private string? FindShapeSchema()
    {
        if (_shapeSchema is { } known)
        {
            return known;
        }

        // Asked on a connection of its own, also inside a batch: the answer is the same, and
        // what writes the name of a type cannot wait for an answer.
        using var connection = _dataSource.OpenConnection();
        using var command = new NpgsqlCommand(
            """
            SELECT quote_ident(n.nspname) FROM pg_extension e
            JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'postgis'
            """,
            connection);
        return _shapeSchema = command.ExecuteScalar() as string;
    }

    /// <summary>Why a column of a type that is a shape cannot be used in a database without PostGIS.</summary>
    private static string ShapesNeedPostGis(string type) =>
        $"Its type, {type}, is a shape, and this database cannot hold shapes: the extension PostGIS is not installed in it.";

    /// <summary>
    /// The other ways a flat shape can be read that the database keeps as a type PostgreSQL has
    /// by itself, whose numbers say nothing of what they measure.
    /// </summary>
    private static readonly SqlColumnReading[] ReadingsOfOwnShapes =
        [SqlColumnReading.OnTheEarth, SqlColumnReading.OnTheEarthLatitudeFirst];

    /// <summary>
    /// Runs a read and, when the database refuses it, says why in plainer words where there
    /// are some: a refusal of AbcDw's own that an expression carried, or what a SQL Server at
    /// the other end of a link said, which arrives beside the error and not in it.
    /// </summary>
    private static async Task<T> ReadPlainlyAsync<T>(NpgsqlConnection connection, Func<Task<T>> read)
    {
        var said = new List<string>();
        void Heard(object sender, NpgsqlNoticeEventArgs args)
        {
            if (ServerMessageOf(args.Notice.MessageText) is { } message && !said.Contains(message))
            {
                said.Add(message);
            }
        }

        connection.Notice += Heard;
        try
        {
            return await read();
        }
        catch (PostgresException error) when (PlainReasonOf(error, said) is { } reason)
        {
            throw new PostgresException(reason, error.Severity, error.InvariantSeverity, error.SqlState);
        }
        finally
        {
            connection.Notice -= Heard;
        }
    }

    private static string? PlainReasonOf(PostgresException error, List<string> said)
    {
        const string carried = $"invalid input syntax for type integer: \"{PostgresSqlDialect.RefusalMark}";
        if (error.SqlState == PostgresErrorCodes.InvalidTextRepresentation
            && error.MessageText.StartsWith(carried, StringComparison.Ordinal)
            && error.MessageText.EndsWith('"'))
        {
            return error.MessageText[carried.Length..^1];
        }

        return said.Count > 0 && error.MessageText.StartsWith("DB-Library error", StringComparison.Ordinal)
            ? string.Join(" ", said)
            : null;
    }

    /// <summary>The types of shapes PostgreSQL has by itself that PostGIS turns into a flat shape of its own.</summary>
    private const string OwnShapeTypes = "'point', 'path', 'polygon'";

    /// <summary>
    /// The expression that reads a column of a relation as what <see cref="ReadValue"/> takes. A
    /// flat shape is read as the type of PostGIS first, since a relation can keep one as a type
    /// PostgreSQL has by itself.
    /// </summary>
    private string ReadSql(SqlColumn column) => column.DataKind switch
    {
        SqlDataKind.Geometry => $"{Quote(column.Name)}::{_dialect.TypeName(SqlDataKind.Geometry)}::text",
        SqlDataKind.Geography => $"{Quote(column.Name)}::text",
        _ => Quote(column.Name),
    };

    /// <summary>The type a column arrives as when it is read with <see cref="ReadSql"/>.</summary>
    private string ReadTypeName(SqlDataKind kind) => SqlShapeText.IsShape(kind) ? "text" : _dialect.TypeName(kind);

    /// <summary>A shape, as it is written, from the text PostgreSQL writes a value of its type as.</summary>
    private static string ReadShape(string hexadecimal, SqlDataKind kind) =>
        SqlShapeText.FromExtendedBinary(Convert.FromHexString(hexadecimal), kind);

    // Sent as text with no type said, so that PostgreSQL reads it as the type of the column it
    // is for, wherever PostGIS is.
    private static NpgsqlParameter ShapeParameter(SqlParameterValue value)
    {
        if (value is { Kind: SqlDataKind.Geography, Value: string shape } && SqlShapeText.HoldsCurve(shape))
        {
            throw new ArgumentException(
                "PostgreSQL cannot hold a shape on the earth that has an arc in it, such as a CIRCULARSTRING. " +
                "Only a flat shape, a Geometry value, can have one here.");
        }

        return new NpgsqlParameter(value.Name, NpgsqlDbType.Unknown) { Value = value.Value };
    }
}
