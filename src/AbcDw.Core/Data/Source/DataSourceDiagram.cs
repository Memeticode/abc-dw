namespace AbcDw;

/// <summary>
/// The datasets of a data source and how the relations behind them refer to one another, as
/// the database that holds them has it now: what a diagram of the source is drawn from.
/// </summary>
/// <param name="Datasets">The datasets, in order of their IDs, each with the columns it was registered with.</param>
/// <param name="Keys">
/// The primary keys and foreign keys of the relations behind the datasets and of
/// <paramref name="OtherRelations"/>, as <see cref="GetRelationKeysQuery"/> reads them. Empty
/// when they could not be read.
/// </param>
/// <param name="OtherRelations">
/// The relations that a foreign key of a relation behind a dataset refers to and that no
/// dataset of the source reads, in order of their schemas and names. They could be registered.
/// </param>
/// <param name="KeysError">Why the keys could not be read, or null when they were.</param>
public sealed record DataSourceDiagram(
    IReadOnlyList<SourceDataset> Datasets,
    IReadOnlyList<SqlRelationKeys> Keys,
    IReadOnlyList<DataSourceDiagramRelation> OtherRelations,
    string? KeysError);

/// <summary>A relation in the diagram of a source that no dataset of the source reads.</summary>
/// <param name="Relation">The relation.</param>
/// <param name="Columns">Its columns as they are now, or null when they could not be read.</param>
public sealed record DataSourceDiagramRelation(SqlObjectName Relation, IReadOnlyList<SqlRelationColumn>? Columns);
