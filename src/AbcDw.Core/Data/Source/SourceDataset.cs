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
/// The columns are the contract: each has a name of its own and the data kind that was
/// registered for it. Registering a dataset copies no rows.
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

    /// <summary>The columns of the dataset, in the order its view has them. At least one is needed.</summary>
    public required IReadOnlyList<SourceDatasetColumn> Columns { get; init; }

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

    /// <summary>Checks that the dataset can be registered.</summary>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, there are no columns, or two columns have the same name. Names that
    /// differ only in their capitals count as the same, because not every engine tells them apart.
    /// </exception>
    public void Check()
    {
        DataSource.CheckId(SourceId);
        CheckId(Id);
        var label = $"Dataset '{Id}' of data source '{SourceId}'";

        if (Columns.Count == 0)
        {
            throw new ArgumentException($"{label} has no columns.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in Columns)
        {
            if (!names.Add(column.Column.Name.Name))
            {
                throw new ArgumentException($"{label} lists column '{column.Column.Name.Name}' more than once.");
            }
        }
    }
}

/// <summary>A dataset as it is listed: what it is called and what it reads, without its columns.</summary>
/// <param name="SourceId">The ID of the data source the dataset belongs to.</param>
/// <param name="Id">The dataset's ID.</param>
/// <param name="BackingRelation">The relation that supplies the rows.</param>
public sealed record SourceDatasetName(string SourceId, string Id, SqlObjectName BackingRelation);

/// <summary>A column of a dataset.</summary>
/// <param name="Column">The column as the dataset's view has it: its name, and the kind of value that was registered for it.</param>
/// <param name="BackingColumn">The column of the backing relation it reads.</param>
public sealed record SourceDatasetColumn(SqlColumn Column, SqlColumnName BackingColumn);

/// <summary>Which column of a backing relation a dataset is to have, and under which name.</summary>
/// <param name="Name">The name of the column in the dataset.</param>
/// <param name="BackingColumn">The column of the backing relation it reads.</param>
public sealed record SourceDatasetColumnChoice(SqlColumnName Name, SqlColumnName BackingColumn);
