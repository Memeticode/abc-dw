using System.Globalization;
using System.Text.RegularExpressions;

namespace AbcDw.Engine.SqlServer;

/// <summary>
/// The pieces of SQL text that are particular to SQL Server: how names are quoted, the
/// expressions an engine-neutral definition needs, and how data kinds map to column types.
/// </summary>
internal sealed partial class SqlServerSqlDialect : ISqlDialect
{
    /// <summary>The longest identifier SQL Server allows, in characters.</summary>
    public const int MaxIdentifierLength = 128;

    [GeneratedRegex(SqlIdentifier.Pattern)]
    private static partial Regex SafeIdentifier();

    /// <summary>Returns the identifier in square brackets, after checking that it is safe to use.</summary>
    /// <exception cref="ArgumentException">
    /// The identifier is missing, has unsafe characters, or is longer than SQL Server allows.
    /// </exception>
    public string Quote(string identifier)
    {
        if (string.IsNullOrEmpty(identifier) || !SafeIdentifier().IsMatch(identifier))
        {
            throw new ArgumentException(
                $"'{identifier}' is not a safe SQL identifier. It must start with a letter or underscore " +
                "and contain only ASCII letters, digits, and underscores.");
        }

        if (identifier.Length > MaxIdentifierLength)
        {
            throw new ArgumentException(
                $"'{identifier}' is {identifier.Length} characters long. SQL Server identifiers can be at most " +
                $"{MaxIdentifierLength} characters.");
        }

        return $"[{identifier}]";
    }

    public string Quote(SqlObjectName name) => $"{Quote(name.Schema)}.{Quote(name.Name)}";

    public string Quote(SqlColumnName name) => Quote(name.Name);

    /// <summary>
    /// The type used for a value of the given kind where the size of a column of a table does
    /// not apply, such as a parameter of a routine.
    /// </summary>
    /// <param name="kind">The kind of value.</param>
    /// <param name="isKey">
    /// True for a column that is part of a key, of an index's key, or of a foreign key. SQL
    /// Server cannot index its unbounded string and binary types, so such a column gets the
    /// largest indexable size.
    /// </param>
    public static string TypeName(SqlDataKind kind, bool isKey = false) => kind switch
    {
        SqlDataKind.Boolean => "bit",
        SqlDataKind.Int16 => "smallint",
        SqlDataKind.Int32 => "int",
        SqlDataKind.Int64 => "bigint",
        SqlDataKind.Float32 => "real",
        SqlDataKind.Float64 => "float",
        SqlDataKind.Decimal => "decimal(38, 10)",
        SqlDataKind.String => isKey ? "nvarchar(450)" : "nvarchar(max)",
        SqlDataKind.Uuid => "uniqueidentifier",
        SqlDataKind.Binary => isKey ? "varbinary(900)" : "varbinary(max)",
        SqlDataKind.Date => "date",
        SqlDataKind.Time => "time",
        SqlDataKind.DateTime => "datetime2",
        SqlDataKind.DateTimeOffset => "datetimeoffset",
        SqlDataKind.JSON => "json",
        _ => throw new NotSupportedException($"SQL Server has no column type mapped for data kind '{kind}'."),
    };

    /// <summary>
    /// The type of a column of a table: the type for its kind, with the column's max length
    /// or its precision and scale.
    /// </summary>
    /// <param name="column">The column.</param>
    /// <param name="isIndexed">
    /// True when the column is part of a key, of an index's key, or of a foreign key, where a
    /// column cannot be unbounded.
    /// </param>
    public static string ColumnTypeName(SqlColumn column, bool isIndexed) => column.DataKind switch
    {
        SqlDataKind.String when column.MaxLength is { } maxLength => $"nvarchar({maxLength})",
        SqlDataKind.Decimal =>
            $"decimal({column.Precision ?? SqlColumnRules.DefaultPrecision}, {column.Scale ?? SqlColumnRules.DefaultScale})",
        _ => TypeName(column.DataKind, isIndexed),
    };

    /// <summary>What makes a column of a table an identity column, with its seed and increment.</summary>
    public static string IdentitySql(SqlColumn column) => string.Create(
        CultureInfo.InvariantCulture,
        $"IDENTITY({column.IdentitySeed ?? SqlColumnRules.DefaultIdentitySeed}, {column.IdentityIncrement ?? SqlColumnRules.DefaultIdentityIncrement})");

    /// <summary>Maps a SQL Server system type name to a data kind.</summary>
    /// <param name="typeName">The system type name, for example <c>nvarchar</c>.</param>
    /// <param name="owner">What has this type, for the error message.</param>
    /// <exception cref="NotSupportedException">No data kind represents the type.</exception>
    public static SqlDataKind DataKindOf(string typeName, string owner) => typeName switch
    {
        "bit" => SqlDataKind.Boolean,
        "tinyint" or "smallint" => SqlDataKind.Int16,
        "int" => SqlDataKind.Int32,
        "bigint" => SqlDataKind.Int64,
        "real" => SqlDataKind.Float32,
        "float" => SqlDataKind.Float64,
        "decimal" or "numeric" or "money" or "smallmoney" => SqlDataKind.Decimal,
        "nvarchar" or "varchar" or "nchar" or "char" => SqlDataKind.String,
        "uniqueidentifier" => SqlDataKind.Uuid,
        "varbinary" or "binary" => SqlDataKind.Binary,
        "date" => SqlDataKind.Date,
        "time" => SqlDataKind.Time,
        "datetime2" or "datetime" or "smalldatetime" => SqlDataKind.DateTime,
        "datetimeoffset" => SqlDataKind.DateTimeOffset,
        "json" => SqlDataKind.JSON,
        _ => throw new NotSupportedException(
            $"{owner} has SQL Server type '{typeName}', which has no matching data kind."),
    };

    // The context of a command is kept in two values of the session's context.
    internal const string ContextUserKey = "abcdw_context_user";
    internal const string ContextCommentKey = "abcdw_context_comment";

    public string CurrentTimestamp => "(SYSUTCDATETIME() AT TIME ZONE 'UTC')";

    public string ContextUser =>
        $"CAST(SESSION_CONTEXT(N'{ContextUserKey}') AS nvarchar({SqlContext.MaxUserLength}))";

    public string ContextComment =>
        $"CAST(SESSION_CONTEXT(N'{ContextCommentKey}') AS nvarchar({SqlContext.MaxCommentLength}))";
}
