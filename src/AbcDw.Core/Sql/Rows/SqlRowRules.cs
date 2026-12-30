using System.Globalization;

namespace AbcDw;

/// <summary>
/// The rules every database engine applies to the filters and sorts of a <see cref="GetRowsQuery"/>
/// and to the values and filters of the commands that add, change, and remove rows, so each is
/// accepted or rejected the same way whichever engine runs it.
/// </summary>
public static class SqlRowRules
{
    /// <summary>
    /// Checks that a filter fits its column and returns the value to compare with, converted to
    /// the .NET type listed on <see cref="SqlRowSet"/> for the column's data kind.
    /// </summary>
    /// <returns>
    /// The converted value, or null for <see cref="SqlFilterOperator.IsNull"/> and
    /// <see cref="SqlFilterOperator.IsNotNull"/>, which compare with nothing.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The operator cannot be used on the column, the value is missing, or the value has the wrong type.
    /// </exception>
    public static object? CheckFilter(SqlFilter filter, SqlColumn column)
    {
        var kind = column.DataKind;
        if (filter.Operator is SqlFilterOperator.IsNull or SqlFilterOperator.IsNotNull)
        {
            return null;
        }

        var supported = filter.Operator switch
        {
            SqlFilterOperator.Equal or SqlFilterOperator.NotEqual => CanCompare(kind),
            SqlFilterOperator.LessThan or SqlFilterOperator.LessThanOrEqual
                or SqlFilterOperator.GreaterThan or SqlFilterOperator.GreaterThanOrEqual =>
                CanCompare(kind) && kind is not (SqlDataKind.Boolean or SqlDataKind.Uuid),
            SqlFilterOperator.Contains or SqlFilterOperator.StartsWith => kind is SqlDataKind.String,
            _ => throw new ArgumentException($"'{filter.Operator}' is not a known filter operator."),
        };

        if (!supported)
        {
            throw new ArgumentException(
                $"The filter operator {filter.Operator} cannot be used on column '{column.Name.Name}', " +
                $"which holds {kind} values.");
        }

        if (filter.Value is null)
        {
            throw new ArgumentException(
                $"The {filter.Operator} filter on column '{column.Name.Name}' needs a value. " +
                $"Use {nameof(SqlFilterOperator.IsNull)} or {nameof(SqlFilterOperator.IsNotNull)} to test for null.");
        }

        return ConvertValue(filter.Value, column);
    }

    /// <summary>
    /// Whether two values of a data kind can be compared, so that rows can be found by one and
    /// sorted on it: they can unless they are JSON, binary values, or shapes. Not every engine
    /// compares those, and a column of them is kept and shown and nothing more.
    /// </summary>
    public static bool CanCompare(SqlDataKind kind) =>
        kind is not (SqlDataKind.JSON or SqlDataKind.Binary) && !SqlShapeText.IsShape(kind);

    /// <summary>Whether rows can be sorted on the column: they can unless it holds JSON, binary values, or shapes.</summary>
    public static bool CanSort(SqlColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return CanCompare(column.DataKind);
    }

    /// <summary>Checks that rows can be sorted on the column.</summary>
    /// <exception cref="ArgumentException">The column holds JSON, binary values, or shapes.</exception>
    public static void CheckSort(SqlColumn column)
    {
        if (!CanSort(column))
        {
            throw new ArgumentException(
                $"Column '{column.Name.Name}' cannot be sorted because it holds {column.DataKind} values.");
        }
    }

    /// <summary>
    /// Checks that a value can be stored in a column and returns it converted to the .NET type
    /// listed on <see cref="SqlRowSet"/> for the column's data kind.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The value is null and the column does not allow null, the value has the wrong type or
    /// does not fit, text is longer than the column's <see cref="SqlColumn.MaxLength"/>, or a
    /// decimal number has more digits before or after the decimal point than the column's
    /// <see cref="SqlColumn.Precision"/> and <see cref="SqlColumn.Scale"/> leave room for, or
    /// text for a column of shapes is not a shape as <see cref="SqlShapeText"/> reads one.
    /// </exception>
    /// <remarks>
    /// The database would refuse text that is too long, and would round a number with too
    /// many decimal places without saying so. Both are refused here, in the same words on
    /// every engine.
    /// </remarks>
    public static object? CheckValue(object? value, SqlColumn column)
    {
        if (value is null)
        {
            return column.IsNullable
                ? null
                : throw new ArgumentException($"Column '{column.Name.Name}' does not allow null.");
        }

        var converted = ConvertValue(value, column, forStorage: true);
        if (converted is string text && column.MaxLength is { } maxLength && text.Length > maxLength)
        {
            throw new ArgumentException(
                $"The value for column '{column.Name.Name}' has {text.Length} characters, " +
                $"but the column holds at most {maxLength}.");
        }

        if (converted is decimal number && column is { Precision: { } precision, Scale: { } scale })
        {
            CheckDigits(number, precision, scale, column);
        }

        return converted;
    }

    /// <summary>Checks that a number has no more digits on either side of the decimal point than a column holds.</summary>
    private static void CheckDigits(decimal number, int precision, int scale, SqlColumn column)
    {
        // Written without zeros that carry no value, so 1.50 counts as having one decimal place.
        var digits = Math.Abs(number).ToString("0.############################", CultureInfo.InvariantCulture);
        var point = digits.IndexOf('.');
        var whole = (point < 0 ? digits : digits[..point]).TrimStart('0').Length;
        var decimals = point < 0 ? 0 : digits.Length - point - 1;
        var shown = number.ToString(CultureInfo.InvariantCulture);

        if (decimals > scale)
        {
            throw new ArgumentException(
                $"The value {shown} for column '{column.Name.Name}' has {decimals} decimal places, " +
                $"but the column holds at most {scale}.");
        }

        if (whole > precision - scale)
        {
            throw new ArgumentException(
                $"The value {shown} for column '{column.Name.Name}' has {whole} digits before the decimal point, " +
                $"but the column holds at most {precision - scale}.");
        }
    }

    /// <summary>
    /// Checks the rows of an <see cref="InsertRowsCommand"/> against the table and returns them
    /// with every value converted as <see cref="CheckValue"/> does.
    /// </summary>
    /// <param name="table">The table to add rows to, with its columns as they are in the database.</param>
    /// <param name="columns">The columns that values are given for.</param>
    /// <param name="rows">The rows to add.</param>
    /// <exception cref="ArgumentException">
    /// No column is named, a column is named twice, is not in the table, or is an identity
    /// column, a column that does not allow null is left out, there are no rows or more than
    /// <see cref="InsertRowsCommand.MaxRows"/>, a row has the wrong number of values, or a
    /// value cannot be stored in its column.
    /// </exception>
    public static IReadOnlyList<IReadOnlyList<object?>> CheckInsert(
        SqlTable table, IReadOnlyList<SqlColumnName> columns, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var label = Label(table);
        var targets = CheckInsertColumns(table, columns);

        if (rows.Count is 0 or > InsertRowsCommand.MaxRows)
        {
            throw new ArgumentException(
                $"{rows.Count} rows were given for {label}. One command takes from 1 to {InsertRowsCommand.MaxRows} rows.");
        }

        var converted = new List<IReadOnlyList<object?>>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i] ?? throw new ArgumentException($"Row {i + 1} for {label} is missing.");
            if (row.Count != targets.Count)
            {
                throw new ArgumentException(
                    $"Row {i + 1} for {label} has {row.Count} values, but {targets.Count} columns were named.");
            }

            converted.Add(row.Select((value, index) => CheckValue(value, targets[index])).ToArray());
        }

        return converted;
    }

    /// <summary>
    /// Checks the columns that an <see cref="InsertRowsCommand"/> or a
    /// <see cref="BulkInsertRowsCommand"/> gives values for against the table, and returns them
    /// as the table has them, in the order they were named.
    /// </summary>
    /// <param name="table">The table to add rows to, with its columns as they are in the database.</param>
    /// <param name="columns">The columns that values are given for.</param>
    /// <exception cref="ArgumentException">
    /// No column is named, a column is named twice, is not in the table, or is an identity
    /// column, or a column that does not allow null is left out.
    /// </exception>
    public static IReadOnlyList<SqlColumn> CheckInsertColumns(SqlTable table, IReadOnlyList<SqlColumnName> columns)
    {
        var targets = ResolveColumns(table, columns);

        var missing = table.Columns
            .Where(column => !column.IsNullable && !column.IsIdentity && !columns.Contains(column.Name))
            .Select(column => column.Name.Name)
            .ToList();
        if (missing.Count > 0)
        {
            throw new ArgumentException(
                $"Rows for {Label(table)} need a value for every column that does not allow null: " +
                $"{string.Join(", ", missing)}.");
        }

        return targets;
    }

    /// <summary>
    /// Checks one row of a <see cref="BulkInsertRowsCommand"/> against the columns it gives
    /// values for, and returns it with every value converted as <see cref="CheckValue"/> does.
    /// </summary>
    /// <param name="table">The table to add rows to.</param>
    /// <param name="columns">The columns that values are given for, as <see cref="CheckInsertColumns"/> returned them.</param>
    /// <param name="row">The row.</param>
    /// <param name="number">Which row it is of the rows that arrive, counted from 1.</param>
    /// <exception cref="ArgumentException">
    /// The row is missing, has the wrong number of values, or holds a value that cannot be
    /// stored in its column. The message says which row it was.
    /// </exception>
    public static IReadOnlyList<object?> CheckBulkRow(
        SqlTable table, IReadOnlyList<SqlColumn> columns, IReadOnlyList<object?>? row, long number)
    {
        var label = Label(table);
        if (row is null)
        {
            throw new ArgumentException($"Row {number} for {label} is missing.");
        }

        if (row.Count != columns.Count)
        {
            throw new ArgumentException(
                $"Row {number} for {label} has {row.Count} values, but {columns.Count} columns were named.");
        }

        var converted = new object?[columns.Count];
        for (var i = 0; i < converted.Length; i++)
        {
            try
            {
                converted[i] = CheckValue(row[i], columns[i]);
            }
            catch (ArgumentException refusal)
            {
                throw new ArgumentException($"Row {number} for {label} was refused. {refusal.Message}", refusal);
            }
        }

        return converted;
    }

    /// <summary>
    /// Checks the rows of an <see cref="UpsertRowsCommand"/> against the table and returns them
    /// with every value converted as <see cref="CheckValue"/> does.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The table has no key, a key column is not named or is an identity column, two
    /// rows have the same key, or the
    /// rows break a rule that <see cref="CheckInsert"/> checks.
    /// </exception>
    public static IReadOnlyList<IReadOnlyList<object?>> CheckUpsert(
        SqlTable table, IReadOnlyList<SqlColumnName> columns, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var label = Label(table);
        if (table.KeyColumns.Count == 0)
        {
            throw new ArgumentException(
                $"Rows cannot be matched to the rows of {label} because the table has no key.");
        }

        var identity = table.Columns
            .FirstOrDefault(column => column.IsIdentity && table.KeyColumns.Contains(column.Name));
        if (identity is not null)
        {
            throw new ArgumentException(
                $"Rows cannot be matched to the rows of {label} because its key column '{identity.Name.Name}' " +
                "is an identity column, so a new row's key is not known beforehand.");
        }

        var converted = CheckInsert(table, columns, rows);

        // CheckInsert has made sure every key column is named, because a key column never allows null.
        var keyPositions = table.KeyColumns.Select(key => columns.ToList().IndexOf(key)).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < converted.Count; i++)
        {
            var key = string.Join("\u001f", keyPositions.Select(position => KeyText(converted[i][position]!)));
            if (!seen.Add(key))
            {
                throw new ArgumentException($"Row {i + 1} for {label} has the same key as an earlier row.");
            }
        }

        return converted;
    }

    /// <summary>
    /// Checks the values of an <see cref="UpdateRowsCommand"/> against the table and returns
    /// them converted as <see cref="CheckValue"/> does.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// No value is given, a column is set twice, is not in the table, or is an identity
    /// column, or a value cannot be stored in its column.
    /// </exception>
    public static IReadOnlyList<SqlColumnValue> CheckUpdate(SqlTable table, IReadOnlyList<SqlColumnValue> values)
    {
        var targets = ResolveColumns(table, values.Select(value => value.Column).ToArray());
        return values
            .Select((value, index) => new SqlColumnValue(value.Column, CheckValue(value.Value, targets[index])))
            .ToArray();
    }

    /// <summary>
    /// Checks which rows an <see cref="UpdateRowsCommand"/> or <see cref="DeleteRowsCommand"/> is aimed at.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// There are no filters and all rows were not asked for, there are filters and all rows
    /// were asked for, or the expected row count is negative.
    /// </exception>
    public static void CheckTarget(IReadOnlyList<SqlFilter> filters, bool allRows, int? expectedRowCount)
    {
        if (filters.Count == 0 && !allRows)
        {
            throw new ArgumentException(
                "The command has no filters, so it would apply to every row. Add a filter, or ask for all rows outright.");
        }

        if (filters.Count > 0 && allRows)
        {
            throw new ArgumentException("The command asks for all rows but also has filters. Use one or the other.");
        }

        if (expectedRowCount < 0)
        {
            throw new ArgumentException($"The expected row count cannot be negative, but it is {expectedRowCount}.");
        }
    }

    /// <summary>
    /// Checks the keys of a <see cref="GetRowsByKeyQuery"/> or a <see cref="DeleteRowsByKeyCommand"/>
    /// against the table and returns them with every value converted to the .NET type listed
    /// on <see cref="SqlRowSet"/> for its column's data kind.
    /// </summary>
    /// <param name="table">The table whose rows are looked for, with its columns and key as they are in the database.</param>
    /// <param name="keys">The keys, each with one value for each key column, in key order.</param>
    /// <exception cref="ArgumentException">
    /// The table has no key, there are no keys or more than <see cref="GetRowsByKeyQuery.MaxKeys"/>,
    /// a key does not have one value for each key column, or a value is missing or cannot be
    /// compared to its column.
    /// </exception>
    public static IReadOnlyList<IReadOnlyList<object>> CheckKeys(
        SqlTable table, IReadOnlyList<IReadOnlyList<object?>> keys)
    {
        var label = Label(table);
        if (table.KeyColumns.Count == 0)
        {
            throw new ArgumentException($"Rows of {label} cannot be found by key because the table has no key.");
        }

        if (keys.Count is 0 or > GetRowsByKeyQuery.MaxKeys)
        {
            throw new ArgumentException(
                $"{keys.Count} keys were given for {label}. One query or command takes from 1 to " +
                $"{GetRowsByKeyQuery.MaxKeys} keys.");
        }

        var byName = table.Columns.ToDictionary(column => column.Name);
        var columns = table.KeyColumns.Select(key => byName[key]).ToList();
        var converted = new List<IReadOnlyList<object>>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i] ?? throw new ArgumentException($"Key {i + 1} for {label} is missing.");
            if (key.Count != columns.Count)
            {
                throw new ArgumentException(
                    $"Key {i + 1} for {label} has {key.Count} values, but the table's key has {columns.Count} " +
                    $"{(columns.Count == 1 ? "column" : "columns")}.");
            }

            var values = new object[columns.Count];
            for (var c = 0; c < columns.Count; c++)
            {
                values[c] = ConvertValue(
                    key[c] ?? throw new ArgumentException(
                        $"Key {i + 1} for {label} has no value for key column '{columns[c].Name.Name}'."),
                    columns[c]);
            }

            converted.Add(values);
        }

        return converted;
    }

    private static string Label(SqlTable table) => $"{table.Name.Schema}.{table.Name.Name}";

    /// <summary>Finds each named column in the table, refusing an empty list, repeats, and unknown names.</summary>
    private static List<SqlColumn> ResolveColumns(SqlTable table, IReadOnlyList<SqlColumnName> names)
    {
        var label = Label(table);
        if (names.Count == 0)
        {
            throw new ArgumentException($"No columns of {label} were named.");
        }

        var byName = table.Columns.ToDictionary(column => column.Name);
        var seen = new HashSet<SqlColumnName>();
        var columns = new List<SqlColumn>(names.Count);
        foreach (var name in names)
        {
            if (!byName.TryGetValue(name, out var column))
            {
                throw new ArgumentException($"{label} has no column named '{name.Name}'.");
            }

            if (!seen.Add(name))
            {
                throw new ArgumentException($"Column '{name.Name}' of {label} is named more than once.");
            }

            if (column.IsIdentity)
            {
                throw new ArgumentException(
                    $"Column '{name.Name}' of {label} cannot be given a value because it is an identity column, " +
                    "which the database fills in.");
            }

            columns.Add(column);
        }

        return columns;
    }

    /// <summary>Text that is the same for two key values exactly when the values are the same.</summary>
    private static string KeyText(object value) => value switch
    {
        byte[] bytes => Convert.ToHexString(bytes),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static object ConvertValue(object value, SqlColumn column, bool forStorage = false)
    {
        try
        {
            object? converted = column.DataKind switch
            {
                SqlDataKind.Boolean => value as bool?,
                SqlDataKind.Int16 when IsInteger(value) => Convert.ToInt16(value, CultureInfo.InvariantCulture),
                SqlDataKind.Int32 when IsInteger(value) => Convert.ToInt32(value, CultureInfo.InvariantCulture),
                SqlDataKind.Int64 when IsInteger(value) => Convert.ToInt64(value, CultureInfo.InvariantCulture),
                SqlDataKind.Float32 when IsNumber(value) => Convert.ToSingle(value, CultureInfo.InvariantCulture),
                SqlDataKind.Float64 when IsNumber(value) => Convert.ToDouble(value, CultureInfo.InvariantCulture),
                SqlDataKind.Decimal when IsNumber(value) => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
                SqlDataKind.String => value as string,
                SqlDataKind.Uuid => value as Guid?,
                SqlDataKind.Date => value as DateOnly?,
                SqlDataKind.Time => value as TimeOnly?,
                // The column has no time zone, so the value is compared exactly as written.
                SqlDataKind.DateTime when value is DateTime dateTime =>
                    DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified),
                SqlDataKind.DateTimeOffset when value is DateTimeOffset instant => instant.ToUniversalTime(),
                // Binary values, JSON, and shapes can be stored but not compared, so a filter never
                // gets here with one. A shape is stored as it is written, whatever way it was given.
                SqlDataKind.Binary when forStorage => value as byte[],
                SqlDataKind.JSON when forStorage => value as string,
                SqlDataKind.Geography or SqlDataKind.Geometry when forStorage && value is string shape =>
                    SqlValueText.Read(shape, column),
                _ => null,
            };

            if (converted is not null)
            {
                return converted;
            }
        }
        catch (Exception e) when (e is OverflowException or InvalidCastException)
        {
            throw new ArgumentException(
                $"The value {value} does not fit column '{column.Name.Name}', " +
                $"which holds {column.DataKind} values.",
                e);
        }

        throw new ArgumentException(
            $"A value of type {value.GetType().Name} cannot be {(forStorage ? "stored in" : "compared to")} column " +
            $"'{column.Name.Name}', which holds {column.DataKind} values.");
    }

    private static bool IsInteger(object value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong;

    private static bool IsNumber(object value) => IsInteger(value) || value is float or double or decimal;
}
