using System.Globalization;
using System.Text.RegularExpressions;

namespace AbcDw.Engine.Postgres;

/// <summary>
/// The pieces of SQL text that are particular to PostgreSQL: how names are quoted, the
/// expressions an engine-neutral definition needs, and how data kinds map to column types.
/// </summary>
/// <param name="shapeSchema">
/// Returns the schema the extension PostGIS is installed in, quoted, which is where the types
/// of shapes are. It is asked only when a type of shapes has to be named, and throws
/// <see cref="NotSupportedException"/> when the database has no PostGIS.
/// </param>
internal sealed partial class PostgresSqlDialect(Func<string> shapeSchema) : ISqlDialect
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
    /// What a refusal of AbcDw's own starts with where it is carried inside an error of the
    /// database: SQL has no way to refuse a row in an expression but to fail on purpose, and
    /// the sentence travels in what it fails on.
    /// </summary>
    internal const string RefusalMark = "AbcDw: ";

    // A whole number is written as a bigint whatever its size: PostgreSQL would take 365 for an
    // integer and 3000000000 for a bigint, and a view cannot be given a column of another type.
    // A negative decimal stands in brackets, so that a minus sign before the tag does not make
    // a comment of the two.
    public string Literal(object value) => value switch
    {
        string text => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'",
        bool flag => flag ? "TRUE" : "FALSE",
        long number => $"CAST({number.ToString(CultureInfo.InvariantCulture)} AS bigint)",
        decimal number when number < 0 => $"({number.ToString(CultureInfo.InvariantCulture)})",
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        DateOnly date => $"CAST('{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}' AS date)",
        _ => throw new NotSupportedException($"A value of type {value?.GetType().Name ?? "null"} cannot be written in SQL here."),
    };

    // A flat shape can be kept as one of the types of shapes PostgreSQL has by itself, point,
    // path, or polygon, which PostGIS turns into its own, and a shape on the earth can arrive
    // from a SQL Server as a flat one. For a column that is of the type of its kind already
    // this changes nothing.
    public string ReadAs(SqlColumn column, SqlColumnReading? reading = null)
    {
        var name = Quote(column.Name);
        if (reading is { } way)
        {
            return $"{OnTheEarthSql(column.Name, way)} AS {name}";
        }

        return column.DataKind switch
        {
            SqlDataKind.Geography => $"{FromFlatSql(column.Name)} AS {name}",
            SqlDataKind.Geometry => $"{name}::{TypeName(column.DataKind)} AS {name}",
            _ => name,
        };
    }

    /// <summary>
    /// The expression that reads a column as a shape on the earth, whether the relation keeps it
    /// as one or hands it over flat, as the linked table of a SQL Server does.
    /// </summary>
    /// <remarks>
    /// A flat shape is held to the earth before it is made one on it, as in
    /// <see cref="OnTheEarthSql"/>: SQL Server takes a longitude beyond 180, which PostGIS
    /// would move. One that the relation keeps as a shape on the earth is on it already.
    /// </remarks>
    private string FromFlatSql(SqlColumnName column)
    {
        var schema = shapeSchema();
        var name = Quote(column);
        var flat = $"{name}::{schema}.geometry";
        return
            $"CASE WHEN {name} IS NULL THEN NULL " +
            $"WHEN pg_catalog.pg_typeof({name}) = '{schema}.geometry'::pg_catalog.regtype AND ({OffTheEarthSql(schema, flat)}) " +
            $"THEN ('{RefusalMark}The shape ' || {schema}.ST_AsText({flat}) || ' of column ''{column.Name}'' is not on the " +
            $"earth: a longitude is from -180 to 180 and a latitude from -90 to 90.')::integer::text::{schema}.geography " +
            $"ELSE {name}::{schema}.geography END";
    }

    /// <summary>The condition that a flat shape has a point outside the numbers a place on the earth has.</summary>
    private static string OffTheEarthSql(string schema, string flat) =>
        $"{schema}.ST_XMin({flat}) < -180 OR {schema}.ST_XMax({flat}) > 180 " +
        $"OR {schema}.ST_YMin({flat}) < -90 OR {schema}.ST_YMax({flat}) > 90";

    /// <summary>
    /// The expression that reads a flat shape of a column as a place on the earth, in the usual
    /// coordinate system, and fails on a shape that is not on the earth when it is read so.
    /// </summary>
    /// <remarks>
    /// PostGIS moves a point that is off the earth onto it and says so in a notice nobody
    /// reads, which would put a place where it is not. So the shape's bounds are looked at
    /// first, and one that is out of them is turned into a number it is not, with the reason
    /// in it: the one way an expression has to refuse. What fails names the shape, so that
    /// PostgreSQL does not work it out before it has a row.
    /// </remarks>
    private string OnTheEarthSql(SqlColumnName column, SqlColumnReading reading)
    {
        var schema = shapeSchema();
        var flat = $"{Quote(column)}::{schema}.geometry";
        var latitudeFirst = reading is SqlColumnReading.OnTheEarthLatitudeFirst;
        var placed = latitudeFirst ? $"{schema}.ST_FlipCoordinates({flat})" : flat;
        var order = latitudeFirst ? "latitude then longitude" : "longitude then latitude";
        return
            $"CASE WHEN {Quote(column)} IS NULL THEN NULL " +
            $"WHEN {OffTheEarthSql(schema, placed)} " +
            $"THEN ('{RefusalMark}The shape ' || {schema}.ST_AsText({flat}) || ' of column ''{column.Name}'' is not on the " +
            $"earth when its points are read as {order}.')::integer::text::{schema}.geography " +
            $"ELSE {schema}.ST_SetSRID({placed}, {SqlShapeText.EarthSrid})::{schema}.geography END";
    }

    /// <summary>
    /// The type used for a value of the given kind where a size does not apply, such as a
    /// parameter of a routine.
    /// </summary>
    /// <remarks>
    /// A type of shapes is named with the schema PostGIS is in, because not everything that
    /// names one looks for it there: a routine that runs as a role looks in PostgreSQL's own
    /// schema and nowhere else.
    /// </remarks>
    public string TypeName(SqlDataKind kind) => kind switch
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
        SqlDataKind.Geography => $"{shapeSchema()}.geography",
        SqlDataKind.Geometry => $"{shapeSchema()}.geometry",
        _ => throw new NotSupportedException($"PostgreSQL has no column type mapped for data kind '{kind}'."),
    };

    /// <summary>
    /// The type of a column of a table: the type for its kind, with the column's max length
    /// or its precision and scale.
    /// </summary>
    public string ColumnTypeName(SqlColumn column) => column.DataKind switch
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

    // An identity column never allows null, and neither does a column of the key, which
    // PostgreSQL knows from the key itself.
    public string ColumnSql(SqlColumn column, bool isKey, bool isIndexed) =>
        $"{Quote(column.Name)} {ColumnTypeName(column)}" +
        (column.IsIdentity ? $" {IdentitySql(column)}" : column.IsNullable ? "" : " NOT NULL");

    /// <summary>The error code with which the statements of <see cref="LoadSql"/> refuse rows.</summary>
    /// <remarks>
    /// PostgreSQL leaves the codes whose first character is a letter from I to Z, or a digit
    /// from 5 to 9, to whoever raises the error.
    /// </remarks>
    internal const string LoadRefusedState = "ZW001";

    /// <summary>The table the statements of <see cref="LoadSql"/> read the rows into, which only their own session sees.</summary>
    private const string LoadStage = "pg_temp.abcdw_load";

    // The settings in which the statements of LoadSql say how many rows they read, added,
    // changed, and deleted. Each is set for the transaction the procedure is run in, and gone with it.
    internal const string LoadReadSetting = "abcdw.load_rows_read";
    internal const string LoadAddedSetting = "abcdw.load_rows_added";
    internal const string LoadChangedSetting = "abcdw.load_rows_changed";
    internal const string LoadDeletedSetting = "abcdw.load_rows_deleted";

    // PostgreSQL adds, changes, and deletes rows in one statement, which leaves a row alone
    // when it is told to and says of each row it wrote whether it added, changed, or deleted it. That is how the
    // rows are counted, so the counts are what the statement did, also when another load of
    // the table runs beside it. A statement can say so from PostgreSQL 17 on.
    //
    // The procedure runs as one statement, so it is one unit by itself.
    //
    // A load that only adds and changes is the same statement without the part that deletes.
    public string LoadSql(SqlObjectName from, SqlTable into) => LoadSql(from, into, deletes: true);

    public string UpsertSql(SqlObjectName from, SqlTable into) => LoadSql(from, into, deletes: false);

    /// <summary>The statements of a load, which deletes the rows the relation does not return only when it is told to.</summary>
    private string LoadSql(SqlObjectName from, SqlTable into, bool deletes)
    {
        var source = $"{from.Schema}.{from.Name}";
        var target = $"{into.Name.Schema}.{into.Name.Name}";
        var columns = into.Columns.Select(column => Quote(column.Name)).ToList();
        var keys = into.KeyColumns.Select(Quote).ToList();
        var others = columns.Except(keys).ToList();

        // A shape is compared by what it is kept as, written as text. PostgreSQL finds how two
        // values are compared by looking for an operator, and the one for shapes is in the
        // schema of PostGIS, where a procedure that runs as a role does not look.
        var shapes = into.Columns
            .Where(column => SqlShapeText.IsShape(column.DataKind))
            .Select(column => Quote(column.Name))
            .ToHashSet();
        string Compared(string row, string column) => shapes.Contains(column) ? $"{row}.{column}::text" : $"{row}.{column}";
        var columnList = string.Join(", ", columns);
        var keyList = string.Join(", ", keys);

        // Every column of the stage allows null, so that a missing value is counted and
        // reported by these statements and not refused by the database in its own words. The
        // comments are for whoever reads the procedure in the database.
        //
        // Each name the statements make up for themselves ends in a dollar sign, which no
        // column's name can have. PostgreSQL would otherwise not know a column from a variable
        // of the same name, and refuse the statement that names it.
        var lines = new List<string>
        {
            "DECLARE",
            "  refused$ text;",
            "  read$ bigint;",
            "  added$ bigint;",
            "  changed$ bigint;",
            deletes ? "  deleted$ bigint;" : "  deleted$ bigint := 0;",
            "BEGIN",
            "  -- Read the input once, so that the rows that are checked are the rows that are loaded.",
            $"  CREATE TEMPORARY TABLE {LoadStage} (" +
            string.Join(", ", into.Columns.Select(column => $"{Quote(column.Name)} {ColumnTypeName(column)}")) +
            ") ON COMMIT DROP;",
            $"  INSERT INTO {LoadStage} ({columnList}) SELECT {columnList} FROM {Quote(from)};",
            "  GET DIAGNOSTICS read$ = ROW_COUNT;",
        };

        const string refuse =
            $"  IF refused$ IS NOT NULL THEN RAISE EXCEPTION '%', refused$ USING ERRCODE = '{LoadRefusedState}'; END IF;";
        lines.Add("  -- Refuse rows that have no value in a column that needs one.");
        foreach (var column in into.Columns.Where(column => !column.IsNullable || into.KeyColumns.Contains(column.Name)))
        {
            lines.Add(
                $"  SELECT CASE WHEN count(*) = 1 THEN '1 row of {source} has' " +
                $"ELSE count(*) || ' rows of {source} have' END || " +
                $"' no value in ''{column.Name.Name}'', which {target} requires.' INTO refused$ " +
                $"FROM {LoadStage} WHERE {Quote(column.Name)} IS NULL HAVING count(*) > 0;");
            lines.Add(refuse);
        }

        // The first few keys that are repeated, in the order of the key, as an example.
        var example = string.Join(
            " || ', ' || ",
            into.KeyColumns.Select(key => $"'{key.Name} = ' || {TextOf(into, key)}"));
        lines.Add("  -- Refuse rows that have the same key.");
        lines.Add(
            $"  SELECT '{source} returns more than one row for the same " +
            $"{string.Join(", ", into.KeyColumns.Select(key => key.Name))}, for example ' || " +
            $"string_agg(example$, '; ' ORDER BY {keyList}) || '.' INTO refused$ " +
            $"FROM (SELECT {keyList}, {example} || ' (' || count(*) || ' rows)' AS example$ " +
            $"FROM {LoadStage} GROUP BY {keyList} HAVING count(*) > 1 ORDER BY {keyList} LIMIT 3) AS repeated$ " +
            "HAVING count(*) > 0;");
        lines.Add(refuse);

        // A row whose key is in the table is changed when it differs and left alone when it
        // does not, a row whose key is not there is added, and a row of the table whose key
        // the input does not return is deleted.
        var whenMatched = others.Count == 0
            ? ""
            : $"WHEN MATCHED AND ({string.Join(", ", others.Select(column => Compared("t$", column)))}) IS DISTINCT FROM " +
              $"({string.Join(", ", others.Select(column => Compared("s$", column)))}) " +
              $"THEN UPDATE SET {string.Join(", ", others.Select(column => $"{column} = s$.{column}"))} ";
        if (deletes)
        {
            lines.Add(others.Count == 0
                ? "  -- Add the rows whose key is not in the table yet, and delete the ones the input no longer returns."
                : "  -- Add the rows whose key is not in the table yet, change the ones that are there and differ, " +
                  "and delete the ones the input no longer returns.");
        }
        else
        {
            lines.Add(others.Count == 0
                ? "  -- Add the rows whose key is not in the table yet. No row is deleted."
                : "  -- Add the rows whose key is not in the table yet, and change the ones that are there and differ. " +
                  "No row is deleted.");
        }

        lines.Add(
            $"  WITH applied$ AS (MERGE INTO {Quote(into.Name)} AS t$ USING {LoadStage} AS s$ " +
            $"ON {string.Join(" AND ", keys.Select(key => $"t$.{key} = s$.{key}"))} " +
            whenMatched +
            $"WHEN NOT MATCHED THEN INSERT ({columnList}) " +
            $"VALUES ({string.Join(", ", columns.Select(column => $"s$.{column}"))}) " +
            (deletes ? "WHEN NOT MATCHED BY SOURCE THEN DELETE " : "") +
            "RETURNING merge_action() AS action$) " +
            "SELECT count(*) FILTER (WHERE action$ = 'INSERT'), count(*) FILTER (WHERE action$ = 'UPDATE')" +
            (deletes
                ? ", count(*) FILTER (WHERE action$ = 'DELETE') INTO added$, changed$, deleted$ FROM applied$;"
                : " INTO added$, changed$ FROM applied$;"));
        lines.Add($"  DROP TABLE {LoadStage};");
        lines.Add("  -- Tell the transaction the procedure is run in how many rows it read, added, changed, and deleted.");
        lines.Add(
            $"  PERFORM set_config('{LoadReadSetting}', read$::text, true), " +
            $"set_config('{LoadAddedSetting}', added$::text, true), " +
            $"set_config('{LoadChangedSetting}', changed$::text, true), " +
            $"set_config('{LoadDeletedSetting}', deleted$::text, true);");
        lines.Add("END;");
        return string.Join("\n", lines);
    }

    /// <summary>The expression for a key column's value as text, for a message.</summary>
    private string TextOf(SqlTable table, SqlColumnName key)
    {
        var column = table.Columns.First(column => column.Name == key);
        return column.DataKind is SqlDataKind.Binary ? $"encode({Quote(key)}, 'hex')" : $"{Quote(key)}::text";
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

        // The two types of shapes that the extension PostGIS adds.
        "geography" => SqlDataKind.Geography,
        "geometry" => SqlDataKind.Geometry,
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
    public bool RunsAsRoles => true;

    public bool IsSystemSchema(string schema) => SqlLinkRules.IsSystemSchema(SqlLinkKind.Postgres, schema);

    public bool IsSameObject(SqlObjectName one, SqlObjectName other) => one == other;

    public string CurrentTimestamp => "clock_timestamp()";

    // A setting cannot hold null, so a context that says nothing is stored as empty text.
    public string ContextUser => $"NULLIF(current_setting('{ContextUserSetting}', true), '')";

    public string ContextComment => $"NULLIF(current_setting('{ContextCommentSetting}', true), '')";
}
