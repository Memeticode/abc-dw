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

    // A whole number is written as a bigint whatever its size: SQL Server would take 365 for an
    // int and 3000000000 for a numeric. A negative decimal stands in brackets, so that a minus
    // sign before the tag does not make a comment of the two.
    public string Literal(object value) => value switch
    {
        string text => $"N'{text.Replace("'", "''", StringComparison.Ordinal)}'",
        bool flag => flag ? "CAST(1 AS bit)" : "CAST(0 AS bit)",
        long number => $"CAST({number.ToString(CultureInfo.InvariantCulture)} AS bigint)",
        decimal number when number < 0 => $"({number.ToString(CultureInfo.InvariantCulture)})",
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        DateOnly date => $"CAST('{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}' AS date)",
        _ => throw new NotSupportedException($"A value of type {value?.GetType().Name ?? "null"} cannot be written in SQL here."),
    };

    // SQL Server keeps every column that has a data kind as the type of that kind, and none
    // of its columns offers another way to be read.
    public string ReadAs(SqlColumn column, SqlColumnReading? reading = null) => reading is null
        ? Quote(column.Name)
        : throw new NotSupportedException($"A column of a SQL Server database cannot be read {SqlColumnReadings.Words(reading.Value)}.");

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
        SqlDataKind.Geography => "geography",
        SqlDataKind.Geometry => "geometry",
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

    // SQL Server cannot index its unbounded text and binary types, so a column that is part of
    // a key, an index's key, or a foreign key has a bounded size. A text column arrives with
    // its max length; a binary one gets the largest indexable size.
    public string ColumnSql(SqlColumn column, bool isKey, bool isIndexed) =>
        $"{Quote(column.Name)} {ColumnTypeName(column, isIndexed)} " +
        (column.IsIdentity ? $"{IdentitySql(column)} NOT NULL" : column.IsNullable && !isKey ? "NULL" : "NOT NULL");

    /// <summary>The number of the error with which the statements of <see cref="LoadSql"/> refuse rows.</summary>
    /// <remarks>SQL Server leaves the numbers from 50000 on to whoever raises the error.</remarks>
    internal const int LoadRefusedNumber = 51001;

    /// <summary>The table the statements of <see cref="LoadSql"/> read the rows into, which is gone when the procedure ends.</summary>
    private const string LoadStage = "#abcdw_load";

    // The values of the session's context in which the statements of LoadSql say how many rows
    // they read, added, changed, and deleted.
    internal const string LoadReadKey = "abcdw_load_rows_read";
    internal const string LoadAddedKey = "abcdw_load_rows_added";
    internal const string LoadChangedKey = "abcdw_load_rows_changed";
    internal const string LoadDeletedKey = "abcdw_load_rows_deleted";

    // SQL Server deletes the rows the input no longer returns in one statement, changes the
    // rows that are there in another, and adds the new ones in a third, so the three are made
    // one unit here. A transaction of the procedure's own inside
    // the caller's only counts along: the caller's is the one that is kept or undone.
    //
    // A load that only adds and changes is the same statements without the one that deletes.
    public string LoadSql(SqlObjectName from, SqlTable into) => LoadSql(from, into, deletes: true);

    public string UpsertSql(SqlObjectName from, SqlTable into) => LoadSql(from, into, deletes: false);

    /// <summary>The statements of a load, which deletes the rows the relation does not return only when it is told to.</summary>
    private string LoadSql(SqlObjectName from, SqlTable into, bool deletes)
    {
        var source = $"{from.Schema}.{from.Name}";
        var target = $"{into.Name.Schema}.{into.Name.Name}";
        var table = Quote(into.Name);
        var columns = into.Columns.Select(column => Quote(column.Name)).ToList();
        var keys = into.KeyColumns.Select(Quote).ToList();
        var others = into.Columns.Where(column => !into.KeyColumns.Contains(column.Name)).ToList();
        var columnList = string.Join(", ", columns);
        var keyList = string.Join(", ", keys);
        var sameKey = string.Join(" AND ", keys.Select(key => $"t.{key} = s.{key}"));
        var refuse = string.Create(
            CultureInfo.InvariantCulture, $"IF @refused IS NOT NULL THROW {LoadRefusedNumber}, @refused, 1;");

        // An error undoes everything, the caller's transaction included, and ends the
        // procedure. Every column of the stage allows null, so that a missing value is
        // counted and reported by these statements and not refused by the database in its
        // own words. The comments are for whoever reads the procedure in the database.
        var lines = new List<string>
        {
            "SET NOCOUNT ON;",
            "SET XACT_ABORT ON;",
            deletes
                ? "DECLARE @refused nvarchar(2048), @read bigint, @added bigint, @changed bigint = 0, @deleted bigint;"
                : "DECLARE @refused nvarchar(2048), @read bigint, @added bigint, @changed bigint = 0, @deleted bigint = 0;",
            "-- Read the input once, so that the rows that are checked are the rows that are loaded.",
            $"CREATE TABLE {LoadStage} ({string.Join(", ", into.Columns.Select(StageColumnSql))});",
            $"INSERT INTO {LoadStage} ({columnList}) SELECT {columnList} FROM {Quote(from)};",
            "SET @read = ROWCOUNT_BIG();",
        };

        lines.Add("-- Refuse rows that have no value in a column that needs one.");
        foreach (var column in into.Columns.Where(column => !column.IsNullable || into.KeyColumns.Contains(column.Name)))
        {
            lines.Add(
                $"SELECT @refused = CONCAT(CASE WHEN COUNT_BIG(*) = 1 THEN N'1 row of {source} has' " +
                $"ELSE CONCAT(COUNT_BIG(*), N' rows of {source} have') END, " +
                $"N' no value in ''{column.Name.Name}'', which {target} requires.') " +
                $"FROM {LoadStage} WHERE {Quote(column.Name)} IS NULL HAVING COUNT_BIG(*) > 0;");
            lines.Add(refuse);
        }

        // The first few keys that are repeated, in the order of the key, as an example. The
        // name the statement makes up for it ends in a dollar sign, which no column's name
        // can have, so that it is never the name of one of the key's columns as well.
        var example = string.Join(
            ", N', ', ",
            into.KeyColumns.Select(key => $"N'{key.Name} = ', {TextOf(into, key)}"));
        lines.Add("-- Refuse rows that have the same key.");
        lines.Add(
            $"SELECT @refused = CONCAT(N'{source} returns more than one row for the same " +
            $"{string.Join(", ", into.KeyColumns.Select(key => key.Name))}, for example ', " +
            $"STRING_AGG(example$, N'; ') WITHIN GROUP (ORDER BY {keyList}), N'.') " +
            $"FROM (SELECT TOP (3) {keyList}, " +
            $"CAST(CONCAT({example}, N' (', COUNT_BIG(*), N' rows)') AS nvarchar(max)) AS example$ " +
            $"FROM {LoadStage} GROUP BY {keyList} HAVING COUNT_BIG(*) > 1 ORDER BY {keyList}) AS repeated " +
            "HAVING COUNT_BIG(*) > 0;");
        lines.Add(refuse);

        lines.Add("BEGIN TRANSACTION;");
        if (deletes)
        {
            lines.Add("-- Delete the rows whose key the input no longer returns.");
            lines.Add($"DELETE t FROM {table} AS t WHERE NOT EXISTS (SELECT 1 FROM {LoadStage} AS s WHERE {sameKey});");
            lines.Add("SET @deleted = ROWCOUNT_BIG();");
        }
        else
        {
            lines.Add("-- No row is deleted: the rows whose key the input does not return stay as they are.");
        }

        if (others.Count > 0)
        {
            // EXCEPT tells two rows apart also where one of them holds null.
            lines.Add("-- Change the rows that are in the table and differ. Text is compared by its bytes, capitals and all.");
            lines.Add(
                $"UPDATE t SET {string.Join(", ", others.Select(column => $"{Quote(column.Name)} = s.{Quote(column.Name)}"))} " +
                $"FROM {table} AS t JOIN {LoadStage} AS s ON {sameKey} " +
                $"WHERE EXISTS (SELECT {string.Join(", ", others.Select(column => Comparable("s", column)))} " +
                $"EXCEPT SELECT {string.Join(", ", others.Select(column => Comparable("t", column)))});");
            lines.Add("SET @changed = ROWCOUNT_BIG();");
        }

        lines.Add("-- Add the rows whose key is not in the table yet.");
        lines.Add(
            $"INSERT INTO {table} ({columnList}) SELECT {string.Join(", ", columns.Select(column => $"s.{column}"))} " +
            $"FROM {LoadStage} AS s WHERE NOT EXISTS (SELECT 1 FROM {table} AS t WHERE {sameKey});");
        lines.Add("SET @added = ROWCOUNT_BIG();");
        lines.Add("COMMIT TRANSACTION;");
        lines.Add("-- Tell the session the procedure is run in how many rows it read, added, changed, and deleted.");
        lines.Add($"EXEC sys.sp_set_session_context @key = N'{LoadReadKey}', @value = @read;");
        lines.Add($"EXEC sys.sp_set_session_context @key = N'{LoadAddedKey}', @value = @added;");
        lines.Add($"EXEC sys.sp_set_session_context @key = N'{LoadChangedKey}', @value = @changed;");
        lines.Add($"EXEC sys.sp_set_session_context @key = N'{LoadDeletedKey}', @value = @deleted;");
        return string.Join("\n", lines);
    }

    // A temporary table would give its text columns the collation of the server's own
    // database for such tables, which need not be this database's.
    private string StageColumnSql(SqlColumn column) =>
        $"{Quote(column.Name)} {ColumnTypeName(column, isIndexed: false)}" +
        (column.DataKind is SqlDataKind.String ? " COLLATE DATABASE_DEFAULT" : "") + " NULL";

    /// <summary>
    /// The expression for a column of a row as a value that tells whether the column changed.
    /// </summary>
    /// <remarks>
    /// SQL Server takes two texts for the same when they differ only in the spaces at their
    /// end, and, as most databases are set up, when they differ only in their capitals. Such a
    /// change is a change all the same, so text is compared by its bytes. JSON cannot be
    /// compared at all, so its text is, and neither can a shape, so what SQL Server keeps it
    /// as is.
    /// </remarks>
    private string Comparable(string row, SqlColumn column)
    {
        var value = $"{row}.{Quote(column.Name)}";
        return column.DataKind switch
        {
            SqlDataKind.String => $"CAST({value} AS varbinary(max))",
            SqlDataKind.JSON => $"CAST(CAST({value} AS nvarchar(max)) AS varbinary(max))",
            SqlDataKind.Geography or SqlDataKind.Geometry => $"CAST({value} AS varbinary(max))",
            _ => value,
        };
    }

    /// <summary>The expression for a key column's value as text, for a message.</summary>
    private string TextOf(SqlTable table, SqlColumnName key)
    {
        var column = table.Columns.First(column => column.Name == key);
        return column.DataKind is SqlDataKind.Binary ? $"CONVERT(varchar(max), {Quote(key)}, 1)" : Quote(key);
    }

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
        "geography" => SqlDataKind.Geography,
        "geometry" => SqlDataKind.Geometry,
        _ => throw new NotSupportedException(
            $"{owner} has SQL Server type '{typeName}', which has no matching data kind."),
    };

    // The context of a command is kept in two values of the session's context.
    internal const string ContextUserKey = "abcdw_context_user";
    internal const string ContextCommentKey = "abcdw_context_comment";

    // SQL Server runs a statement as a user, not as a role, so a role that statements are
    // run as has a user of its own, which nobody signs in as and which has the role and
    // nothing else.
    public bool RunsAsRoles => true;

    // SQL Server tells names apart without their capitals in most databases, so neither is told by them here.
    public bool IsSystemSchema(string schema) =>
        string.Equals(schema, "sys", StringComparison.OrdinalIgnoreCase)
        || string.Equals(schema, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase);

    public bool IsSameObject(SqlObjectName one, SqlObjectName other) =>
        string.Equals(one.Schema, other.Schema, StringComparison.OrdinalIgnoreCase)
        && string.Equals(one.Name, other.Name, StringComparison.OrdinalIgnoreCase);

    // Not written with AT TIME ZONE. SQL Server answers that with the .NET runtime it carries,
    // which it starts the first time it is needed, and whoever asked first waits meanwhile:
    // seconds on an idle server, and longer than a statement is given on a busy one.
    public string CurrentTimestamp => "TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00')";

    public string ContextUser =>
        $"CAST(SESSION_CONTEXT(N'{ContextUserKey}') AS nvarchar({SqlContext.MaxUserLength}))";

    public string ContextComment =>
        $"CAST(SESSION_CONTEXT(N'{ContextCommentKey}') AS nvarchar({SqlContext.MaxCommentLength}))";
}
