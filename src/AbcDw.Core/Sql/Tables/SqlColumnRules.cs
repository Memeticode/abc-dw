namespace AbcDw;

/// <summary>
/// The rules every database engine applies to what a column of a table says about itself
/// beyond its kind: whether it is an identity column and how it counts, how long its text can
/// be, and how many digits its numbers have. They make a table accepted or rejected the same
/// way whichever engine creates it. <see cref="SqlColumnChangeRules"/> has the rules for
/// changing a column that is already there.
/// </summary>
public static class SqlColumnRules
{
    /// <summary>The longest <see cref="SqlColumn.MaxLength"/> a text column can be given.</summary>
    public const int LongestMaxLength = 4000;

    /// <summary>
    /// The most characters a text column can hold when it is part of a table's key, of an
    /// index's key, or of a foreign key.
    /// </summary>
    public const int MaxIndexedLength = 450;

    /// <summary>The largest <see cref="SqlColumn.Precision"/> a decimal column can be given.</summary>
    public const int MaxPrecision = 38;

    /// <summary>The precision of a decimal column that is created without one.</summary>
    public const int DefaultPrecision = 38;

    /// <summary>The scale of a decimal column that is created without one.</summary>
    public const int DefaultScale = 10;

    /// <summary>The number the first row gets in an identity column that is created without a seed.</summary>
    public const long DefaultIdentitySeed = 1;

    /// <summary>
    /// How much further on each row's number is in an identity column that is created without
    /// an increment.
    /// </summary>
    public const long DefaultIdentityIncrement = 1;

    /// <summary>
    /// The longest <see cref="SqlColumn.Comment"/> a column can be given, and the longest
    /// <see cref="SqlTable.Comment"/> a table can, in characters as .NET counts them. Every
    /// engine can keep that much.
    /// </summary>
    public const int MaxCommentLength = 2000;

    /// <summary>Whether a column of the kind holds whole numbers, as an identity column must.</summary>
    public static bool HoldsWholeNumbers(SqlDataKind kind) =>
        kind is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64;

    /// <summary>The smallest and the largest whole number a column of the kind holds.</summary>
    /// <exception cref="ArgumentException">The kind does not hold whole numbers.</exception>
    public static (long Min, long Max) WholeNumberRange(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Int16 => (short.MinValue, short.MaxValue),
        SqlDataKind.Int32 => (int.MinValue, int.MaxValue),
        SqlDataKind.Int64 => (long.MinValue, long.MaxValue),
        _ => throw new ArgumentException($"A column of {kind} values does not hold whole numbers."),
    };

    /// <summary>
    /// A column's kind with its size, as it is written in messages: <c>String(20)</c>,
    /// <c>Decimal(10, 2)</c>, <c>Int64</c>. A decimal column with no precision and scale is
    /// shown with the ones it is created with.
    /// </summary>
    public static string KindAndSize(SqlColumn column) => column.DataKind switch
    {
        SqlDataKind.String when column.MaxLength is { } maxLength => $"String({maxLength})",
        SqlDataKind.Decimal => $"Decimal({column.Precision ?? DefaultPrecision}, {column.Scale ?? DefaultScale})",
        _ => column.DataKind.ToString(),
    };

    /// <summary>Checks the columns of a table that is about to be created.</summary>
    /// <exception cref="ArgumentException">
    /// A column breaks a rule that <see cref="CheckColumn"/> checks, the table has more than
    /// one identity column, a column of the key holds shapes, or a text column that is part of
    /// the key, of an index's key, or of a foreign key is given a max length over
    /// <see cref="MaxIndexedLength"/>.
    /// </exception>
    public static void Check(SqlTable table)
    {
        foreach (var column in table.Columns)
        {
            CheckColumn(table.Name, column);

            // A key tells rows apart by comparing, and not every engine compares shapes.
            if (SqlShapeText.IsShape(column.DataKind) && table.KeyColumns.Contains(column.Name))
            {
                throw new ArgumentException(
                    $"Column '{column.Name.Name}' of {Label(table.Name)} cannot be part of the key because it holds " +
                    $"{column.DataKind} values, which are not compared.");
            }
        }

        var identities = table.Columns.Where(column => column.IsIdentity).ToList();
        if (identities.Count > 1)
        {
            throw new ArgumentException(
                $"{Label(table.Name)} has {identities.Count} identity columns: " +
                $"{string.Join(", ", identities.Select(column => column.Name.Name))}. A table can have one.");
        }

        CheckIndexedSizes(table);
    }

    /// <summary>Checks the columns that are about to be added to an existing table.</summary>
    /// <exception cref="ArgumentException">
    /// One of the columns is an identity column, or breaks a rule that <see cref="CheckColumn"/> checks.
    /// </exception>
    public static void CheckAdded(SqlObjectName table, IReadOnlyList<SqlColumn> columns)
    {
        foreach (var column in columns)
        {
            if (column.IsIdentity)
            {
                throw new ArgumentException(
                    $"Column '{column.Name.Name}' cannot be added to {Label(table)} as an identity column. " +
                    "An identity column can only be created with its table.");
            }

            CheckColumn(table, column);
        }
    }

    /// <summary>Checks what one column of a table says about itself.</summary>
    /// <exception cref="ArgumentException">
    /// An identity column does not hold whole numbers, its seed is not a number its kind holds,
    /// or its increment is 0 or not a number its kind holds; a seed or an increment is given to
    /// a column that is not an identity column; a max length is given to a column that does
    /// not hold text, or is not from 1 to <see cref="LongestMaxLength"/>; a precision is given
    /// without a scale or a scale without a precision, either is given to a column that does
    /// not hold decimal numbers, the precision is not from 1 to <see cref="MaxPrecision"/>, or
    /// the scale is not from 0 to the precision; or a comment is empty, only spaces, longer than
    /// <see cref="MaxCommentLength"/>, or holds a null character.
    /// </exception>
    public static void CheckColumn(SqlObjectName table, SqlColumn column)
    {
        var label = $"Column '{column.Name.Name}' of {Label(table)}";
        CheckIdentity(label, column);
        CheckComment(label, column.Comment);

        if (column.MaxLength is { } maxLength)
        {
            if (column.DataKind is not SqlDataKind.String)
            {
                throw new ArgumentException(
                    $"{label} cannot have a max length because it holds {column.DataKind} values. " +
                    "Only a column of text can.");
            }

            if (maxLength is < 1 or > LongestMaxLength)
            {
                throw new ArgumentException(
                    $"{label} has a max length of {maxLength}. It must be from 1 to {LongestMaxLength}, " +
                    "or left out for text of any length.");
            }
        }

        if (column.Precision is null && column.Scale is null)
        {
            return;
        }

        if (column.DataKind is not SqlDataKind.Decimal)
        {
            throw new ArgumentException(
                $"{label} cannot have a precision or a scale because it holds {column.DataKind} values. " +
                "Only a column of decimal numbers can.");
        }

        if (column.Precision is not { } precision || column.Scale is not { } scale)
        {
            throw new ArgumentException($"{label} needs both a precision and a scale, or neither.");
        }

        if (precision is < 1 or > MaxPrecision)
        {
            throw new ArgumentException(
                $"{label} has a precision of {precision}. It must be from 1 to {MaxPrecision}.");
        }

        if (scale < 0 || scale > precision)
        {
            throw new ArgumentException(
                $"{label} has a scale of {scale}. It must be from 0 to its precision, {precision}.");
        }
    }

    /// <summary>
    /// Checks the comment of a column, or of a table, which keeps to the same rules and is held
    /// to the same length.
    /// </summary>
    /// <param name="label">
    /// The column or the table, as messages name it, such as <c>Column 'code' of reference.items</c>
    /// or <c>Table reference.items</c>.
    /// </param>
    /// <param name="comment">The comment, or null for none.</param>
    /// <remarks>
    /// A comment that says nothing is left out rather than kept: not every engine can tell an
    /// empty one from none. No engine can keep a null character in it.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The comment is empty, only spaces, longer than <see cref="MaxCommentLength"/>, or holds a
    /// null character.
    /// </exception>
    internal static void CheckComment(string label, string? comment)
    {
        if (comment is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(comment))
        {
            throw new ArgumentException($"{label} has a comment that says nothing. Leave it out instead.");
        }

        if (comment.Length > MaxCommentLength)
        {
            throw new ArgumentException(
                $"{label} has a comment of {comment.Length} characters. It can have at most {MaxCommentLength}.");
        }

        if (comment.Contains('\0'))
        {
            throw new ArgumentException($"{label} has a comment that holds a null character, which cannot be kept.");
        }
    }

    /// <summary>Checks what a column says about being an identity column.</summary>
    /// <remarks>
    /// Every engine counts within the whole range of the column's kind and refuses an
    /// increment that the kind cannot hold, so the seed and the increment are held to that range.
    /// </remarks>
    private static void CheckIdentity(string label, SqlColumn column)
    {
        if (!column.IsIdentity)
        {
            if (column.IdentitySeed is not null || column.IdentityIncrement is not null)
            {
                throw new ArgumentException(
                    $"{label} cannot have an identity seed or increment because it is not an identity column.");
            }

            return;
        }

        if (!HoldsWholeNumbers(column.DataKind))
        {
            throw new ArgumentException(
                $"{label} cannot be an identity column because it holds {column.DataKind} values. " +
                "Only a column of whole numbers can.");
        }

        var (min, max) = WholeNumberRange(column.DataKind);
        if (column.IdentitySeed is { } seed && (seed < min || seed > max))
        {
            throw new ArgumentException(
                $"{label} has an identity seed of {seed}. A column of {column.DataKind} values holds " +
                $"whole numbers from {min} to {max}.");
        }

        if (column.IdentityIncrement is { } increment && (increment == 0 || increment < min || increment > max))
        {
            throw new ArgumentException(
                $"{label} has an identity increment of {increment}. It must be a whole number from " +
                $"{min} to {max}, other than 0.");
        }
    }

    /// <summary>
    /// Checks that no text column of a table's key, of its indexes' keys, or of its foreign
    /// keys is given a max length over <see cref="MaxIndexedLength"/>.
    /// </summary>
    /// <exception cref="ArgumentException">Such a column is given a longer max length.</exception>
    /// <remarks>
    /// SQL Server cannot index more. PostgreSQL could, so the rule is applied here to keep the
    /// engines the same.
    /// </remarks>
    public static void CheckIndexedSizes(SqlTable table)
    {
        var indexed = IndexedColumns(table);
        foreach (var column in table.Columns.Where(column => indexed.Contains(column.Name)))
        {
            CheckIndexedSize(table.Name, column);
        }
    }

    /// <summary>
    /// Checks that a text column that is part of its table's key, of an index's key, or of a
    /// foreign key is not given a max length over <see cref="MaxIndexedLength"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The column is given a longer max length.</exception>
    public static void CheckIndexedSize(SqlObjectName table, SqlColumn column)
    {
        if (column.MaxLength > MaxIndexedLength)
        {
            throw new ArgumentException(
                $"Column '{column.Name.Name}' of {Label(table)} holds up to {column.MaxLength} " +
                "characters, but it is part of the table's key, of an index's key, or of a foreign key, " +
                $"where a text column can hold at most {MaxIndexedLength}.");
        }
    }

    /// <summary>The columns that are part of a table's key, of its indexes' keys, or of its foreign keys.</summary>
    public static IReadOnlySet<SqlColumnName> IndexedColumns(SqlTable table) => table.KeyColumns
        .Concat(table.Indexes.SelectMany(index => index.KeyColumns.Select(key => key.Column)))
        .Concat(table.ForeignKeys.SelectMany(foreignKey => foreignKey.Columns))
        .ToHashSet();

    /// <summary>
    /// The columns of a table as they are created: a text column with no max length that is
    /// part of the key, of an index's key, or of a foreign key is given one.
    /// </summary>
    /// <param name="table">The table that is about to be created.</param>
    /// <param name="getReferenced">
    /// Returns a table that one of the table's foreign keys refers to, or null when there is
    /// no such table. It is not asked for the table itself.
    /// </param>
    /// <remarks>
    /// A column of a foreign key is given the max length of the column it refers to, because
    /// SQL Server wants the two to be the same size. Any other such column is given
    /// <see cref="MaxIndexedLength"/>, the most SQL Server can index.
    /// </remarks>
    public static IReadOnlyList<SqlColumn> Sized(SqlTable table, Func<SqlObjectName, SqlTable?> getReferenced)
    {
        var lengths = table.Columns
            .Where(column => column.DataKind is SqlDataKind.String)
            .ToDictionary(column => column.Name, column => column.MaxLength);

        // A foreign key can refer to a column of its own table that takes its size from yet
        // another foreign key. One pass for each column is enough to follow any such chain.
        for (var pass = 0; pass < table.Columns.Count; pass++)
        {
            foreach (var foreignKey in table.ForeignKeys)
            {
                for (var i = 0; i < foreignKey.Columns.Count && i < foreignKey.ReferencedColumns.Count; i++)
                {
                    var column = foreignKey.Columns[i];
                    if (!lengths.TryGetValue(column, out var length) || length is not null)
                    {
                        continue;
                    }

                    var target = foreignKey.ReferencedColumns[i];
                    if (foreignKey.ReferencedTable == table.Name)
                    {
                        lengths[column] = lengths.GetValueOrDefault(target);
                    }
                    else if (getReferenced(foreignKey.ReferencedTable)?.Columns
                        .FirstOrDefault(candidate => candidate.Name == target) is { DataKind: SqlDataKind.String } referenced)
                    {
                        lengths[column] = referenced.MaxLength ?? MaxIndexedLength;
                    }
                }
            }
        }

        var indexed = IndexedColumns(table);
        return table.Columns
            .Select(column =>
            {
                if (!lengths.TryGetValue(column.Name, out var length))
                {
                    return column;
                }

                length ??= indexed.Contains(column.Name) ? MaxIndexedLength : null;
                return length == column.MaxLength ? column : column.WithMaxLength(length);
            })
            .ToList();
    }

    private static string Label(SqlObjectName table) => $"{table.Schema}.{table.Name}";
}
