namespace AbcDw;

/// <summary>
/// One entry in the record of what was done to the definition of a reference: that it was
/// created, that columns were added, dropped, or changed, that an index, a foreign key, or a
/// check was added or dropped, or that it was described otherwise, by whom, when, and why,
/// with the columns and the description the reference had from then on.
/// </summary>
/// <param name="ReferenceId">The reference's ID.</param>
/// <param name="Sequence">
/// Which entry of the reference this is: 1 for its first, and one more for each that followed.
/// </param>
/// <param name="Kind">What was done.</param>
/// <param name="Detail">
/// For an index, a foreign key, or a check that was added or dropped, which one, in words:
/// what the index is ordered by and whether it is unique, which columns refer to which
/// reference, or what the check asks. It is told by what it is and never by its name, which
/// AbcDw made and nobody has seen.
/// For the entry of a reference that was created with indexes, foreign keys, or checks, all
/// of them, one on each line as <see cref="CreatedWith"/> writes it: creating a reference with
/// what it is to have is one thing done, and so one entry.
/// Null for every other entry.
/// </param>
/// <param name="Columns">The columns of the reference from then on, in table order.</param>
/// <param name="Description">
/// What the reference was described as from then on, or null when it had no description.
/// </param>
/// <param name="ChangedAt">
/// When it was done. Null for an entry of <see cref="ReferenceDataChangeKind.Existing"/>,
/// since when the reference came to be as it was then is not known.
/// </param>
/// <param name="ChangedBy">Who did it, when that was known.</param>
/// <param name="Comment">Why, as whoever did it said. Null when nothing was said.</param>
/// <remarks>
/// <para>
/// Every entry holds all the columns and not only those that changed, and the description
/// whether it changed or not, so that each can be read by itself, and what a change did is
/// told by setting its entry against the one before it. Each column says the name it had in
/// the entry before, so a column that was renamed is told apart from one that was dropped and
/// another that was added.
/// </para>
/// <para>
/// An entry is never changed. The entries of a reference go when it is dropped.
/// </para>
/// </remarks>
public sealed record ReferenceDataChange(
    string ReferenceId,
    int Sequence,
    ReferenceDataChangeKind Kind,
    string? Detail,
    IReadOnlyList<ReferenceDataChangeColumn> Columns,
    string? Description,
    DateTimeOffset? ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    /// <summary>
    /// The entry that stands for a reference none were recorded of, because it was created
    /// before its definition was kept: its columns and its description as they are now, with
    /// no time and nobody who made it.
    /// </summary>
    /// <param name="reference">The reference as it is in the database.</param>
    public static ReferenceDataChange Unrecorded(ReferenceData reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return new ReferenceDataChange(
            reference.Id,
            1,
            ReferenceDataChangeKind.Existing,
            null,
            ReferenceDataChangeColumn.AllOf(reference, _ => null),
            reference.Description,
            null,
            null,
            null);
    }

    /// <summary>
    /// Whether two lists of the columns of one reference say the same: the same columns in the
    /// same order, each with the same kind, size, key place, whether it allows null, and comment.
    /// The names the columns had before are not compared.
    /// </summary>
    public static bool SameColumns(IReadOnlyList<ReferenceDataChangeColumn> one, IReadOnlyList<ReferenceDataChangeColumn> other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return one.Count == other.Count && one.Zip(other).All(pair => pair.First.SameAs(pair.Second));
    }

    /// <summary>
    /// One line of what a reference was created with, in the detail of the entry of its
    /// creation: what kind of thing it is, <c>Index</c>, <c>Foreign key</c>, or <c>Check</c>,
    /// a colon, and which one, in the words the entry of adding it later would have.
    /// </summary>
    /// <param name="kind">The kind of thing, as it is to be read.</param>
    /// <param name="words">Which one, in words. A line break in them is written as a space.</param>
    public static string CreatedWith(string kind, string words)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(words);
        return $"{kind}: {words.ReplaceLineEndings(" ")}";
    }

    /// <summary>What an index is, in the words of an entry: whether it is unique, and what it is ordered by.</summary>
    public static string Describe(SqlIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        return $"{(index.IsUnique ? "unique, ordered by" : "ordered by")} {SqlCommandDescriptions.OrderedBy(index)}";
    }

    /// <summary>
    /// What a foreign key of a reference is, in the words of an entry: its columns, and the
    /// reference, or for one made by other means the table, and the columns they refer to.
    /// </summary>
    public static string Describe(SqlForeignKey foreignKey)
    {
        ArgumentNullException.ThrowIfNull(foreignKey);
        var target = ReferenceData.ReferenceOf(foreignKey.ReferencedTable) is { } reference
            ? $"reference '{reference}'"
            : $"table {foreignKey.ReferencedTable.Schema}.{foreignKey.ReferencedTable.Name}";
        return $"{string.Join(", ", foreignKey.Columns.Select(column => column.Name))} to {target} " +
            $"({string.Join(", ", foreignKey.ReferencedColumns.Select(column => column.Name))})";
    }
}

/// <summary>A column of a reference as an entry of its definition's record has it.</summary>
/// <param name="Column">
/// The column: its name, kind, size, whether it allows null, whether it is an identity
/// column, and its comment. Where the column was asked for without a size that the database
/// gives it one for, it has that size. An identity column's seed and increment are not kept.
/// </param>
/// <param name="PreviousName">
/// The name the column had in the entry before. Null when it was not there before: in the
/// first entry of a reference, and for a column that the entry added.
/// </param>
/// <param name="KeyPosition">The column's place in the key, counted from 0, or null when it is not a key column.</param>
public sealed record ReferenceDataChangeColumn(SqlColumn Column, SqlColumnName? PreviousName, int? KeyPosition)
{
    /// <summary>
    /// The columns of a reference as an entry has them, each as the database holds it: a
    /// decimal column with its precision and scale, and a column of the key or an identity
    /// column not allowing null, and a column added to a reference that was there allowing it.
    /// </summary>
    /// <param name="reference">The reference as it is to be.</param>
    /// <param name="previousName">The name each column had in the entry before, or null for one that was not there.</param>
    /// <param name="added">
    /// The columns that are added to the reference's table as it is, which allow null whatever
    /// they say, because the rows already there have no value for them. Not the columns of a
    /// reference that is created.
    /// </param>
    public static IReadOnlyList<ReferenceDataChangeColumn> AllOf(
        ReferenceData reference, Func<SqlColumnName, SqlColumnName?> previousName, IReadOnlySet<SqlColumnName>? added = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(previousName);
        var keys = reference.KeyColumns.ToList();
        return reference.Columns
            .Select(column =>
            {
                var key = keys.IndexOf(column.Name);
                var isDecimal = column.DataKind is SqlDataKind.Decimal;
                return new ReferenceDataChangeColumn(
                    new SqlColumn
                    {
                        Name = column.Name,
                        DataKind = column.DataKind,
                        IsNullable = added?.Contains(column.Name) == true
                            || (column.IsNullable && !column.IsIdentity && key < 0),
                        IsIdentity = column.IsIdentity,
                        MaxLength = column.MaxLength,
                        Precision = isDecimal ? column.Precision ?? SqlColumnRules.DefaultPrecision : null,
                        Scale = isDecimal ? column.Scale ?? SqlColumnRules.DefaultScale : null,
                        Comment = column.Comment,
                    },
                    previousName(column.Name),
                    key < 0 ? null : key);
            })
            .ToArray();
    }

    /// <summary>Whether the column says the same as another, the name it had before aside.</summary>
    public bool SameAs(ReferenceDataChangeColumn other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var (one, two) = (Column, other.Column);
        return one.Name == two.Name
            && one.DataKind == two.DataKind
            && one.IsNullable == two.IsNullable
            && one.IsIdentity == two.IsIdentity
            && one.MaxLength == two.MaxLength
            && one.Precision == two.Precision
            && one.Scale == two.Scale
            && one.Comment == two.Comment
            && KeyPosition == other.KeyPosition;
    }
}

/// <summary>What an entry in the record of a reference's definition says was done.</summary>
public enum ReferenceDataChangeKind
{
    /// <summary>
    /// Nothing was done: the reference was there already when its definition began to be
    /// kept, and the entry says what it was then. It is the first entry of such a reference.
    /// </summary>
    Existing,

    /// <summary>The reference was created. It is the first entry of a reference.</summary>
    Created,

    /// <summary>Columns were added, dropped, or changed, all in one go.</summary>
    ColumnsChanged,

    /// <summary>An index was added.</summary>
    IndexAdded,

    /// <summary>An index was dropped.</summary>
    IndexDropped,

    /// <summary>A foreign key to another reference was added.</summary>
    ForeignKeyAdded,

    /// <summary>A foreign key was dropped.</summary>
    ForeignKeyDropped,

    /// <summary>A check was added. Its detail is its condition in words.</summary>
    CheckAdded,

    /// <summary>A check was dropped. Its detail is its condition in words, or its SQL for one made by other means.</summary>
    CheckDropped,

    /// <summary>
    /// The reference was given a description, another one in place of the one it had, or none
    /// in place of one. The entry's description is the one it has from then on.
    /// </summary>
    DescriptionChanged,
}
