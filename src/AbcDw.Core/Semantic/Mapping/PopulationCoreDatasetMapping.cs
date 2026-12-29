namespace AbcDw.Semantic;

/// <summary>
/// The dataset that holds the entities of a population themselves: one row for each, with
/// the columns their fields are read from.
/// </summary>
/// <remarks>
/// One row for each entity is what lets a row be read as the entity: its key fields tell the
/// rows apart, and nothing has to be added up or picked from several rows. A dataset that
/// holds an entity on many rows, such as a customer on each of its order lines, is no core
/// dataset of it: a transformation makes one first.
/// </remarks>
public sealed class PopulationCoreDatasetMapping
{
    /// <summary>The table or view to read: one of a transformation, a reference, or a dataset of a source.</summary>
    public required SqlObjectName Dataset { get; init; }

    /// <summary>
    /// The fields the dataset holds, each with its column. An attribute field is read from
    /// the column that holds its value, and a relation field from the column that holds the
    /// key of the entity it leads to.
    /// </summary>
    public required IReadOnlyList<FieldColumn> Fields { get; init; }
}

/// <summary>The column a dataset keeps a field of an entity in.</summary>
/// <param name="Field">The ID of the field.</param>
/// <param name="Column">The column.</param>
public sealed record FieldColumn(string Field, SqlColumnName Column);
