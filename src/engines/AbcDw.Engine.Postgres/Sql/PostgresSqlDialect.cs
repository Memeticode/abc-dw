using System.Globalization;
using System.Text.RegularExpressions;

namespace AbcDw.Engine.Postgres;

/// <summary>
/// The pieces of SQL text that are particular to PostgreSQL: how names are quoted, the
/// expressions an engine-neutral definition needs, and how data kinds map to column types.
/// </summary>
internal sealed partial class PostgresSqlDialect : ISqlDialect
{
    /// <summary>PostgreSQL silently truncates identifiers longer than this many bytes.</summary>
    public const int MaxIdentifierLength = 63;

    [GeneratedRegex(SqlIdentifier.Pattern)]
    private static partial Regex SafeIdentifier();

    /// <summary>Returns the identifier in double quotes, after checking that it is safe to use.</summary>
    /// <exception cref="ArgumentException">
    /// The identifier is missing, has unsafe characters, or is longer than PostgreSQL allows.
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
                $"'{identifier}' is {identifier.Length} characters long. PostgreSQL identifiers can be at most " +
                $"{MaxIdentifierLength} characters; longer names are silently truncated.");
        }

        return $"\"{identifier}\"";
    }

    public string Quote(SqlObjectName name) => $"{Quote(name.Schema)}.{Quote(name.Name)}";

    public string Quote(SqlColumnName name) => Quote(name.Name);

    /// <summary>
    /// The type used for a value of the given kind where a size does not apply, such as a
    /// parameter of a routine.
    /// </summary>
    public static string TypeName(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => "boolean",
        SqlDataKind.Int16 => "smallint",
        SqlDataKind.Int32 => "integer",
        SqlDataKind.Int64 => "bigint",
        SqlDataKind.Float32 => "real",
        SqlDataKind.Float64 => "double precision",
        SqlDataKind.Decimal => "numeric",
        SqlDataKind.String => "text",
        SqlDataKind.Uuid => "uuid",
        SqlDataKind.Binary => "bytea",
        SqlDataKind.Date => "date",
        SqlDataKind.Time => "time",
        SqlDataKind.DateTime => "timestamp",
        SqlDataKind.DateTimeOffset => "timestamptz",
        SqlDataKind.JSON => "jsonb",
        _ => throw new NotSupportedException($"PostgreSQL has no column type mapped for data kind '{kind}'."),
    };

    /// <summary>
    /// The type of a column of a table: the type for its kind, with the column's max length
    /// or its precision and scale.
    /// </summary>
    public static string ColumnTypeName(SqlColumn column) => column.DataKind switch
    {
        SqlDataKind.String when column.MaxLength is { } maxLength => $"varchar({maxLength})",
        // A numeric with no precision would hold any number of digits, which other engines cannot.
        SqlDataKind.Decimal =>
            $"numeric({column.Precision ?? SqlColumnRules.DefaultPrecision}, {column.Scale ?? SqlColumnRules.DefaultScale})",
        _ => TypeName(column.DataKind),
    };

    /// <summary>What makes a column of a table an identity column, with its seed and increment.</summary>
    /// <remarks>
    /// ALWAYS makes PostgreSQL refuse a value given for the column. Left to itself, PostgreSQL
    /// would not count below 1, or above -1 when counting down. So it is told the whole range
    /// of the column's kind, which is where the other engines count.
    /// </remarks>
    public static string IdentitySql(SqlColumn column)
    {
        var (min, max) = SqlColumnRules.WholeNumberRange(column.DataKind);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"GENERATED ALWAYS AS IDENTITY (START WITH {column.IdentitySeed ?? SqlColumnRules.DefaultIdentitySeed} INCREMENT BY {column.IdentityIncrement ?? SqlColumnRules.DefaultIdentityIncrement} MINVALUE {min} MAXVALUE {max})");
    }

    /// <summary>Maps a PostgreSQL type name from <c>pg_type.typname</c> to a data kind.</summary>
    /// <param name="typeName">The type name as stored in the system catalog, for example <c>int4</c>.</param>
    /// <param name="owner">What has this type, for the error message.</param>
    /// <exception cref="NotSupportedException">No data kind represents the type.</exception>
    public static SqlDataKind DataKindOf(string typeName, string owner) => typeName switch
    {
        "bool" => SqlDataKind.Boolean,
        "int2" => SqlDataKind.Int16,
        "int4" => SqlDataKind.Int32,
        "int8" => SqlDataKind.Int64,
        "float4" => SqlDataKind.Float32,
        "float8" => SqlDataKind.Float64,
        "numeric" => SqlDataKind.Decimal,
        "text" or "varchar" or "bpchar" or "name" => SqlDataKind.String,
        "uuid" => SqlDataKind.Uuid,
        "bytea" => SqlDataKind.Binary,
        "date" => SqlDataKind.Date,
        "time" => SqlDataKind.Time,
        "timestamp" => SqlDataKind.DateTime,
        "timestamptz" => SqlDataKind.DateTimeOffset,
        "json" or "jsonb" => SqlDataKind.JSON,
        _ => throw new NotSupportedException(
            $"{owner} has PostgreSQL type '{typeName}', which has no matching data kind."),
    };

    /// <summary>Returns a dollar-quote tag that does not occur in the given text.</summary>
    public static string DollarTag(string text)
    {
        var tag = "$abcdw$";
        for (var i = 1; text.Contains(tag, StringComparison.Ordinal); i++)
        {
            tag = $"$abcdw{i}$";
        }

        return tag;
    }

    // The context of a command is kept in two settings of the session.
    internal const string ContextUserSetting = "abcdw.context_user";
    internal const string ContextCommentSetting = "abcdw.context_comment";

    // now() is the time the transaction started, so it would give every change in a
    // transaction the same time.
    public string CurrentTimestamp => "clock_timestamp()";

    // A setting cannot hold null, so a context that says nothing is stored as empty text.
    public string ContextUser => $"NULLIF(current_setting('{ContextUserSetting}', true), '')";

    public string ContextComment => $"NULLIF(current_setting('{ContextCommentSetting}', true), '')";
}
