using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A dataset of a data source: one collection of rows that transformations can read, under a
/// name and with columns that stay the same whatever supplies the rows.
/// </summary>
/// <remarks>
/// <para>
/// The dataset is a view, <see cref="Relation"/>, over the <see cref="BackingRelation"/>. A
/// transformation names the view. So what supplies the rows can be replaced later without
/// the transformation changing, as long as the view keeps its columns.
/// </para>
/// <para>
/// The columns are the contract: each has the name it has in the backing relation and the
/// data kind that was registered for it. Registering a dataset copies no rows.
/// </para>
/// </remarks>
public sealed class SourceDataset
{
    /// <summary>The longest dataset ID allowed, which is the longest name PostgreSQL gives a view.</summary>
    public const int MaxIdLength = 63;

    /// <summary>The ID of the data source the dataset belongs to.</summary>
    public required string SourceId { get; init; }

    /// <summary>
    /// A stable ID, which is also the name of the dataset's view. It must be at most
    /// <see cref="MaxIdLength"/> characters, start with a lower-case letter or underscore, and
    /// contain only lower-case ASCII letters, digits, and underscores. It need not be the
    /// name of the relation behind it.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The relation that supplies the rows: a table, a view, or anything else rows can be read from.</summary>
    public required SqlObjectName BackingRelation { get; init; }

    /// <summary>
    /// The columns of the dataset, in the order its view has them. At least one is needed.
    /// Each is a column of the backing relation, under the name it has there, with the kind
    /// of value that was registered for it.
    /// </summary>
    public required IReadOnlyList<SqlColumn> Columns { get; init; }

    /// <summary>
    /// What the dataset holds and what it is for, in a few sentences of plain text, or null when
    /// it has not been described. It keeps to <see cref="DescriptionRules"/>.
    /// </summary>
    /// <remarks>
    /// It is the users' own, and is kept in the registry, with every revision of it, as a
    /// <see cref="DataSourceDescriptionRevision"/> each. The comment the database that supplies
    /// the rows may keep with the backing relation is the source's: it is read there, as
    /// <see cref="DatabaseSourceController.GetRelationCommentAsync"/> reads it, and never written.
    /// A dataset can be registered with a description, and
    /// <see cref="DataSourceController.SetDatasetDescriptionAsync"/> gives one that is
    /// registered another.
    /// </remarks>
    public string? Description { get; init; }

    /// <summary>The view that transformations read: the dataset's ID in the schema of its data source.</summary>
    public SqlObjectName Relation => RelationOf(SourceId, Id);

    /// <summary>The view of the dataset with the given ID in the data source with the given ID.</summary>
    public static SqlObjectName RelationOf(string sourceId, string id) => new(DataSource.SchemaOf(sourceId), id);

    /// <summary>Checks that an ID can name a dataset.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="Id"/>.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, DataSource.IdPattern))
        {
            throw new ArgumentException(
                $"The dataset ID '{id}' must be 1 to {MaxIdLength} characters, start with a lower-case letter or " +
                "underscore, and contain only lower-case ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>
    /// How the dataset reads each column that it does not read as what the relation keeps it
    /// as, such as a flat shape that it reads as a place on the earth. Most datasets have none.
    /// </summary>
    public IReadOnlyDictionary<SqlColumnName, SqlColumnReading> Readings { get; init; } =
        new Dictionary<SqlColumnName, SqlColumnReading>();

    /// <summary>Checks that the dataset can be registered.</summary>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, the description breaks a rule of <see cref="DescriptionRules"/>,
    /// there are no columns, two columns have the same name, or a reading is of something that
    /// is not a column of the dataset or gives another kind than the column has. Names that
    /// differ only in their capitals count as the same, because not every engine tells them apart.
    /// </exception>
    public void Check()
    {
        DataSource.CheckId(SourceId);
        CheckId(Id);
        DescriptionRules.Check($"dataset '{Id}' of data source '{SourceId}'", Description);
        var label = $"Dataset '{Id}' of data source '{SourceId}'";

        if (Columns.Count == 0)
        {
            throw new ArgumentException($"{label} has no columns.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in Columns)
        {
            if (!names.Add(column.Name.Name))
            {
                throw new ArgumentException($"{label} lists column '{column.Name.Name}' more than once.");
            }
        }

        foreach (var (name, reading) in Readings)
        {
            var column = Columns.FirstOrDefault(each => each.Name == name)
                ?? throw new ArgumentException(
                    $"{label} says how to read column '{name.Name}', which is not one of its columns.");
            if (column.DataKind != SqlColumnReadings.KindOf(reading))
            {
                throw new ArgumentException(
                    $"{label} reads column '{name.Name}' {SqlColumnReadings.Words(reading)}, which makes it " +
                    $"{SqlColumnReadings.KindOf(reading)} and not {column.DataKind}.");
            }
        }
    }
}

/// <summary>A dataset as it is listed: what it is called and what it reads, without its columns.</summary>
/// <param name="SourceId">The ID of the data source the dataset belongs to.</param>
/// <param name="Id">The dataset's ID.</param>
/// <param name="BackingRelation">The relation that supplies the rows.</param>
/// <param name="Description">What it holds and what it is for, or null when it has not been described.</param>
public sealed record SourceDatasetName(string SourceId, string Id, SqlObjectName BackingRelation, string? Description = null);
