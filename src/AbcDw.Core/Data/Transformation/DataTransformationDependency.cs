namespace AbcDw;

/// <summary>Something the input of a transformation reads.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Relation">The relation the input names: a dataset's view, a reference's table, or a transformation's table.</param>
/// <remarks>
/// An input may read these three kinds and nothing else, so each thing it reads is something
/// AbcDw manages and can be found again by its ID.
/// </remarks>
public sealed record DataTransformationDependency(DataTransformationDependencyKind Kind, SqlObjectName Relation)
{
    /// <summary>The ID of the dataset, the reference, or the transformation.</summary>
    public string Id => Kind is DataTransformationDependencyKind.Reference ? ReferenceData.IdOf(Relation) : Relation.Name;

    /// <summary>The ID of the data source a dataset belongs to. Null for the other kinds.</summary>
    public string? SourceId => Kind is DataTransformationDependencyKind.SourceDataset
        ? Relation.Schema[DataSource.SchemaPrefix.Length..]
        : null;

    /// <summary>
    /// What a relation would be to an input that reads it, going by the schema it is in, or
    /// null when it is in a schema whose relations an input may not read. Whether there is
    /// such a dataset, reference, or transformation is not looked at.
    /// </summary>
    internal static DataTransformationDependency? Of(SqlObjectName relation)
    {
        DataTransformationDependencyKind? kind = relation.Schema switch
        {
            ReferenceData.Schema => DataTransformationDependencyKind.Reference,
            DataTransformationInternalDefinition.OutputSchema => DataTransformationDependencyKind.Transformation,
            _ when relation.Schema.StartsWith(DataSource.SchemaPrefix, StringComparison.Ordinal) =>
                DataTransformationDependencyKind.SourceDataset,
            _ => null,
        };
        return kind is null ? null : new DataTransformationDependency(kind.Value, relation);
    }
}

/// <summary>The kinds of thing the input of a transformation may read.</summary>
public enum DataTransformationDependencyKind
{
    /// <summary>A dataset of a data source, read through its view.</summary>
    SourceDataset,

    /// <summary>A reference, read from its table or from the table that records its changes.</summary>
    Reference,

    /// <summary>Another transformation, read from the table it publishes.</summary>
    Transformation,
}
