using System.Text.Json.Serialization;

namespace AbcDw.Server;

// The JSON documents the data source endpoints take and return.

/// <summary>A data source as it is listed.</summary>
/// <param name="Id">The data source's ID.</param>
/// <param name="Type">How the data of the source is reached.</param>
/// <param name="Schema">The schema that holds the view of each of its datasets.</param>
/// <param name="ConnectionId">The connection it is read through, to a server or to a directory, or null when it reads this database.</param>
/// <param name="Database">The database on the connection's server that it reads, or null when it reads this database or is a directory.</param>
/// <param name="Directory">
/// For a source that is a directory, where its files are from its connection's directory: the
/// names of the directories on the way with a <c>/</c> between them, or nothing for the
/// connection's directory itself. Null for every other source.
/// </param>
/// <param name="Description">What it is and what it holds, or null when it has not been described.</param>
/// <param name="DatasetCount">How many datasets are registered under it.</param>
/// <param name="Datasets">Those datasets, in order of their IDs, each with the relation it reads and its description.</param>
public sealed record DataSourceSummaryDto(
    string Id,
    DataSourceType Type,
    string Schema,
    string? ConnectionId,
    string? Database,
    string? Directory,
    string? Description,
    int DatasetCount,
    IReadOnlyList<DatasetNameDto> Datasets);

/// <summary>
/// A dataset as it is listed with every data source: its ID, the relation that supplies its
/// rows, and its description, or null when it has none.
/// </summary>
public sealed record DatasetNameDto(string Id, RelationNameDto BackingRelation, string? Description)
{
    public static DatasetNameDto From(SourceDatasetName dataset) =>
        new(dataset.Id, RelationNameDto.From(dataset.BackingRelation), dataset.Description);
}

/// <summary>A data source with its datasets, in order of their IDs.</summary>
/// <param name="Id">The data source's ID.</param>
/// <param name="Type">How the data of the source is reached.</param>
/// <param name="Schema">The schema that holds the view of each of its datasets.</param>
/// <param name="ConnectionId">The connection it is read through, to a server or to a directory, or null when it reads this database.</param>
/// <param name="Database">The database on the connection's server that it reads, or null when it reads this database or is a directory.</param>
/// <param name="Directory">
/// For a source that is a directory, where its files are from its connection's directory, or
/// nothing for the connection's directory itself. Null for every other source.
/// </param>
/// <param name="Description">What it is and what it holds, or null when it has not been described.</param>
/// <param name="Datasets">Its datasets.</param>
public sealed record DataSourceDto(
    string Id,
    DataSourceType Type,
    string Schema,
    string? ConnectionId,
    string? Database,
    string? Directory,
    string? Description,
    IReadOnlyList<DatasetSummaryDto> Datasets)
{
    public static DataSourceDto From(DataSource source, IReadOnlyList<SourceDataset> datasets) => new(
        source.Id,
        source.Type,
        source.Schema,
        source.ConnectionId ?? source.DirectoryConnectionId,
        source.Database,
        source.Directory,
        source.Description,
        datasets.Select(DatasetSummaryDto.From).ToArray());
}

/// <summary>The request to create a data source.</summary>
/// <param name="Id">The ID the data source is to have.</param>
/// <param name="ConnectionId">The connection it is to be read through, or null for a source that reads this database.</param>
/// <param name="Database">The database on the connection's server that it is to read, when a connection to a server is given.</param>
/// <param name="Description">
/// What it is and what it holds, in plain text, or null for none. Text that is empty or only
/// spaces counts as none.
/// </param>
/// <param name="Directory">
/// For a source that is a directory, where its files are from the directory of its connection,
/// which is then a connection to a directory: the names of the directories on the way with a
/// <c>/</c> between them, such as <c>exports/2026</c>, or empty text for the connection's
/// directory itself. Left out for every other source.
/// </param>
/// <param name="Files">
/// For a source of files, which files of the directory it reads and how. A source that names a
/// directory is a source of files, and is made with this or not at all. Left out for every
/// other source.
/// </param>
public sealed record CreateDataSourceRequest(
    string? Id,
    string? ConnectionId = null,
    string? Database = null,
    string? Description = null,
    string? Directory = null,
    FileSourceRequest? Files = null);

/// <summary>The request to register several relations of a data source at once.</summary>
/// <param name="Relations">
/// The relations. Each becomes a dataset with its name in lower case as its ID and every
/// column of it that can be part of one.
/// </param>
public sealed record RegisterDatasetsRequest(IReadOnlyList<RelationNameDto>? Relations);

/// <summary>What a data source looks like at the moment it was asked.</summary>
/// <param name="Reached">Whether its database answered. Always true for a source that reads this database.</param>
/// <param name="Error">Why its database was not reached, or null when it was.</param>
/// <param name="Problems">What no longer agrees between the source as it was recorded and its link, in words.</param>
public sealed record DataSourceStateDto(bool Reached, string? Error, IReadOnlyList<string> Problems)
{
    public static DataSourceStateDto From(DataSourceState state) => new(state.Reached, state.Error, state.Problems);
}

/// <summary>The schema and name of a relation.</summary>
public sealed record RelationNameDto([property: JsonRequired] string Schema, [property: JsonRequired] string Name)
{
    public static RelationNameDto From(SqlObjectName name) => new(name.Schema, name.Name);

    public SqlObjectName ToName() => new(Schema, Name);
}

/// <summary>A dataset as it is listed with its data source.</summary>
/// <param name="Id">The dataset's ID.</param>
/// <param name="Relation">The view that transformations read.</param>
/// <param name="BackingRelation">The relation that supplies the rows.</param>
/// <param name="ColumnCount">How many columns the dataset has.</param>
/// <param name="Description">What it holds and what it is for, or null when it has not been described.</param>
public sealed record DatasetSummaryDto(
    string Id, RelationNameDto Relation, RelationNameDto BackingRelation, int ColumnCount, string? Description)
{
    public static DatasetSummaryDto From(SourceDataset dataset) => new(
        dataset.Id,
        RelationNameDto.From(dataset.Relation),
        RelationNameDto.From(dataset.BackingRelation),
        dataset.Columns.Count,
        dataset.Description);
}

/// <summary>A relation in the database that can be registered as a dataset.</summary>
public sealed record RelationDto(string Schema, string Name, SqlRelationKind Kind)
{
    public static RelationDto From(SqlRelation relation) => new(relation.Name.Schema, relation.Name.Name, relation.Kind);
}

/// <summary>A column of a relation that can be registered.</summary>
/// <param name="Name">The column's name in the relation.</param>
/// <param name="TypeName">The engine's name for the column's type.</param>
/// <param name="DataKind">The kind of value the column would have in a dataset, or null when it cannot be part of one.</param>
/// <param name="IsNullable">Whether the column allows null, or null when it cannot be part of a dataset.</param>
/// <param name="MaxLength">The most characters a String column holds, or null when it has no limit or is not one.</param>
/// <param name="Precision">How many digits a Decimal column holds in all, or null when that is not set or it is not one.</param>
/// <param name="Scale">How many of those digits are after the decimal point.</param>
/// <param name="Unusable">Why the column cannot be part of a dataset, or null when it can.</param>
/// <param name="Comment">
/// The comment the database that holds the relation keeps with the column, as it is now, or
/// null when it has none. It is the source's, and AbcDw never changes it.
/// </param>
public sealed record RelationColumnDto(
    string Name,
    string TypeName,
    SqlDataKind? DataKind,
    bool? IsNullable,
    int? MaxLength,
    int? Precision,
    int? Scale,
    string? Unusable,
    string? Comment,
    IReadOnlyList<SqlColumnReading> Readings)
{
    public static RelationColumnDto From(SqlRelationColumn column) => new(
        column.Name,
        column.TypeName,
        column.Column?.DataKind,
        column.Column?.IsNullable,
        column.Column?.MaxLength,
        column.Column?.Precision,
        column.Column?.Scale,
        column.Unusable,
        column.Comment,
        column.Readings ?? []);
}

/// <summary>A constraint of a relation, as the database that holds the relation has it.</summary>
/// <param name="Name">The constraint's name.</param>
/// <param name="Kind">What kind of rule it is.</param>
/// <param name="Columns">The columns the rule is about, in the order the constraint has them. For a check, the columns its condition names.</param>
/// <param name="ReferencedRelation">The relation the rows of a foreign key refer to, or null for every other kind.</param>
/// <param name="ReferencedColumns">The columns of that relation that <paramref name="Columns"/> match, one for each. Empty for every other kind.</param>
/// <param name="Definition">The whole rule in the SQL of the database that holds the relation.</param>
/// <param name="IsValidated">
/// Whether that database vouches that every row keeps the rule. False when the constraint was
/// added without the rows that were there being checked, or is switched off.
/// </param>
public sealed record RelationConstraintDto(
    string Name,
    SqlRelationConstraintKind Kind,
    IReadOnlyList<string> Columns,
    RelationNameDto? ReferencedRelation,
    IReadOnlyList<string> ReferencedColumns,
    string Definition,
    bool IsValidated)
{
    public static RelationConstraintDto From(SqlRelationConstraint constraint) => new(
        constraint.Name,
        constraint.Kind,
        constraint.Columns,
        constraint.ReferencedRelation is { } referenced ? RelationNameDto.From(referenced) : null,
        constraint.ReferencedColumns,
        constraint.Definition,
        constraint.IsValidated);
}

/// <summary>An index of a relation, as the database that holds the relation has it.</summary>
/// <param name="Name">The index's name.</param>
/// <param name="Method">How the index is built, in that database's own word, such as <c>btree</c> or <c>nonclustered</c>.</param>
/// <param name="IsUnique">Whether no two rows may hold the same values in what the index is ordered by.</param>
/// <param name="KeyColumns">What the index is ordered by, most significant first.</param>
/// <param name="IncludedColumns">The columns kept in the index without being part of its order.</param>
/// <param name="Filter">The condition a row meets to be in the index, or null when every row is in it.</param>
/// <param name="Constraint">The name of the constraint the index is there to enforce, or null when it enforces none.</param>
public sealed record RelationIndexDto(
    string Name,
    string Method,
    bool IsUnique,
    IReadOnlyList<RelationIndexColumnDto> KeyColumns,
    IReadOnlyList<string> IncludedColumns,
    string? Filter,
    string? Constraint)
{
    public static RelationIndexDto From(SqlRelationIndex index) => new(
        index.Name,
        index.Method,
        index.IsUnique,
        index.KeyColumns.Select(column => new RelationIndexColumnDto(column.Expression, column.IsDescending)).ToArray(),
        index.IncludedColumns,
        index.Filter,
        index.Constraint);
}

/// <summary>One of the things an index is ordered by.</summary>
/// <param name="Expression">The name of a column, or the expression the index is on.</param>
/// <param name="IsDescending">Whether the index runs from the largest value to the smallest.</param>
public sealed record RelationIndexColumnDto(string Expression, bool IsDescending);

/// <summary>The request to register a relation as a dataset.</summary>
/// <param name="Id">The ID the dataset is to have, which is also the name of its view.</param>
/// <param name="BackingRelation">The relation that supplies the rows.</param>
/// <param name="Columns">
/// The names of the columns of the relation that the dataset is to have, in order. Each keeps
/// its name in the dataset.
/// </param>
/// <param name="Description">
/// What the dataset holds and what it is for, in plain text, or null for none. Text that is
/// empty or only spaces counts as none.
/// </param>
public sealed record RegisterDatasetRequest(
    string? Id,
    RelationNameDto? BackingRelation,
    IReadOnlyList<string>? Columns,
    string? Description = null,
    IReadOnlyDictionary<string, SqlColumnReading>? Readings = null);

/// <summary>A dataset as it was registered, and what no longer agrees with the database.</summary>
/// <param name="SourceId">The ID of the data source it belongs to.</param>
/// <param name="Id">The dataset's ID.</param>
/// <param name="Relation">The view that transformations read.</param>
/// <param name="BackingRelation">The relation that supplies the rows.</param>
/// <param name="Description">What it holds and what it is for, in the users' words, or null when it has not been described.</param>
/// <param name="SourceComment">
/// The comment the backing relation's database keeps with the relation itself, as it is now,
/// or null when it has none or could not be read. It is the source's, and AbcDw never changes it.
/// </param>
/// <param name="Columns">The columns of the dataset, in order.</param>
/// <param name="OtherColumns">
/// The columns of the backing relation that the dataset does not have, as they are now and in
/// the order the relation has them: those that were left out when it was registered, those
/// that cannot be part of a dataset, and those added to the relation since. Null when the
/// relation could not be read, or is gone.
/// </param>
/// <param name="Problems">
/// What no longer agrees between the registration and the database, in words, such as that
/// the relation it reads is gone. Empty when everything agrees.
/// </param>
/// <param name="ReadRefusal">
/// Why the SQL of a transformation or a validation cannot read the dataset, in words, or null
/// when it can. Such SQL runs as the role <c>abcdw_engineer</c>, and a dataset can agree with
/// the database and be looked at, as the login AbcDw connects with, while that role is refused
/// what it reads. It is not asked of a dataset that no longer agrees with the database.
/// </param>
public sealed record DatasetDto(
    string SourceId,
    string Id,
    RelationNameDto Relation,
    RelationNameDto BackingRelation,
    string? Description,
    string? SourceComment,
    IReadOnlyList<DatasetColumnDto> Columns,
    IReadOnlyList<RelationColumnDto>? OtherColumns,
    IReadOnlyList<string> Problems,
    string? ReadRefusal)
{
    /// <param name="dataset">The dataset as it was registered, with its description.</param>
    /// <param name="problems">What no longer agrees with the database.</param>
    /// <param name="readRefusal">Why SQL that users write cannot read it, or null when it can.</param>
    /// <param name="backing">The columns of the backing relation as they are now, or null when they could not be read.</param>
    /// <param name="sourceComment">The comment the backing relation keeps with itself now, or null.</param>
    /// <param name="comments">The comment users gave each column now, by the column's name.</param>
    public static DatasetDto From(
        SourceDataset dataset,
        IReadOnlyList<string> problems,
        string? readRefusal,
        IReadOnlyList<SqlRelationColumn>? backing,
        string? sourceComment,
        IReadOnlyDictionary<string, string> comments)
    {
        var registered = dataset.Columns.Select(column => column.Name.Name).ToHashSet(StringComparer.Ordinal);
        return new DatasetDto(
            dataset.SourceId,
            dataset.Id,
            RelationNameDto.From(dataset.Relation),
            RelationNameDto.From(dataset.BackingRelation),
            dataset.Description,
            sourceComment,
            dataset.Columns
                .Select(column => DatasetColumnDto.From(
                    column,
                    comments.GetValueOrDefault(column.Name.Name),
                    backing?.FirstOrDefault(there => there.Name == column.Name.Name)?.Comment,
                    dataset.Readings.TryGetValue(column.Name, out var reading) ? reading : null))
                .ToArray(),
            backing?.Where(column => !registered.Contains(column.Name)).Select(RelationColumnDto.From).ToArray(),
            problems,
            readRefusal);
    }
}

/// <summary>A column of a dataset.</summary>
/// <param name="Name">The column's name, which is the one it has in the backing relation.</param>
/// <param name="DataKind">The kind of value that was registered for it.</param>
/// <param name="IsNullable">Whether the column allowed null when it was registered.</param>
/// <param name="MaxLength">The most characters a String column held when it was registered, when that was known.</param>
/// <param name="Precision">How many digits a Decimal column held in all when it was registered, when that was known.</param>
/// <param name="Scale">How many of those digits were after the decimal point.</param>
/// <param name="Comment">The comment users gave the column, as it is now, or null when it has none.</param>
/// <param name="SourceComment">
/// The comment the backing relation's database keeps with the column, as it is now, or null
/// when it has none or could not be read. It is the source's, and AbcDw never changes it.
/// </param>
public sealed record DatasetColumnDto(
    string Name,
    SqlDataKind DataKind,
    bool IsNullable,
    int? MaxLength,
    int? Precision,
    int? Scale,
    string? Comment,
    string? SourceComment,
    SqlColumnReading? Reading)
{
    public static DatasetColumnDto From(SqlColumn column, string? comment, string? sourceComment, SqlColumnReading? reading) => new(
        column.Name.Name,
        column.DataKind,
        column.IsNullable,
        column.MaxLength,
        column.Precision,
        column.Scale,
        comment,
        sourceComment,
        reading);
}

/// <summary>The request to give a column of a dataset a comment of the users' own, or take it away.</summary>
/// <param name="Text">
/// What the column holds, in the users' words, at most 2,000 characters. Null, or text that
/// says nothing, takes the comment away.
/// </param>
/// <param name="Comment">Why the comment is changed. Kept with the revision.</param>
public sealed record SetDatasetColumnCommentRequest(string? Text, string? Comment = null);

/// <summary>A revision of the comment users gave a column of a dataset.</summary>
/// <param name="Column">The column of the dataset it is about.</param>
/// <param name="Revision">Which revision of the column's comment it is, from 1.</param>
/// <param name="Text">What the comment said from then on, or null when this revision took it away.</param>
/// <param name="ChangedAt">When the revision was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when whoever made it said so.</param>
public sealed record DatasetColumnCommentDto(
    string Column, int Revision, string? Text, DateTimeOffset ChangedAt, string? ChangedBy, string? Comment)
{
    public static DatasetColumnCommentDto From(SourceDatasetColumnComment revision) => new(
        revision.Column.Name, revision.Revision, revision.Text, revision.ChangedAt, revision.ChangedBy, revision.Comment);
}

/// <summary>A revision of the description of a data source or of a dataset.</summary>
/// <param name="Revision">Which revision of the description it is, from 1.</param>
/// <param name="Description">What the description said from then on, or null when this revision took it away.</param>
/// <param name="ChangedAt">When the revision was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when whoever made it said so.</param>
public sealed record DescriptionRevisionDto(
    int Revision, string? Description, DateTimeOffset ChangedAt, string? ChangedBy, string? Comment)
{
    public static DescriptionRevisionDto From(DataSourceDescriptionRevision revision) => new(
        revision.Revision, revision.Description, revision.ChangedAt, revision.ChangedBy, revision.Comment);
}

/// <summary>What a diagram of a data source is drawn from, as the database has it now.</summary>
/// <param name="Datasets">The datasets, in order of their IDs, each with the relation behind it and its columns.</param>
/// <param name="Keys">The primary keys and foreign keys of the relations behind the datasets and of the other relations, by relation.</param>
/// <param name="OtherRelations">The relations a foreign key refers to that no dataset of the source reads.</param>
/// <param name="KeysError">Why the keys could not be read, or null when they were.</param>
public sealed record DataSourceDiagramDto(
    IReadOnlyList<DiagramDatasetDto> Datasets,
    IReadOnlyList<RelationKeysDto> Keys,
    IReadOnlyList<DiagramRelationDto> OtherRelations,
    string? KeysError)
{
    public static DataSourceDiagramDto From(DataSourceDiagram diagram) => new(
        diagram.Datasets.Select(DiagramDatasetDto.From).ToArray(),
        diagram.Keys.Select(RelationKeysDto.From).ToArray(),
        diagram.OtherRelations.Select(DiagramRelationDto.From).ToArray(),
        diagram.KeysError);
}

/// <summary>A dataset in the diagram of its source.</summary>
/// <param name="Id">The dataset's ID.</param>
/// <param name="BackingRelation">The relation that supplies its rows, which the keys are of.</param>
/// <param name="Columns">Its columns, in the order of its view.</param>
public sealed record DiagramDatasetDto(string Id, RelationNameDto BackingRelation, IReadOnlyList<DiagramColumnDto> Columns)
{
    public static DiagramDatasetDto From(SourceDataset dataset) => new(
        dataset.Id,
        RelationNameDto.From(dataset.BackingRelation),
        dataset.Columns.Select(column => new DiagramColumnDto(column.Name.Name, column.DataKind, column.IsNullable)).ToArray());
}

/// <summary>A column of a dataset in a diagram.</summary>
/// <param name="Name">The column's name.</param>
/// <param name="DataKind">The kind of value that was registered for it.</param>
/// <param name="IsNullable">Whether it may hold no value.</param>
public sealed record DiagramColumnDto(string Name, SqlDataKind DataKind, bool IsNullable);

/// <summary>The keys of one relation.</summary>
/// <param name="Relation">The relation.</param>
/// <param name="Keys">Its primary key, when it has one, and its foreign keys, in order of their names.</param>
public sealed record RelationKeysDto(RelationNameDto Relation, IReadOnlyList<RelationConstraintDto> Keys)
{
    public static RelationKeysDto From(SqlRelationKeys keys) =>
        new(RelationNameDto.From(keys.Relation), keys.Keys.Select(RelationConstraintDto.From).ToArray());
}

/// <summary>A relation in a diagram that no dataset of the source reads.</summary>
/// <param name="Relation">The relation.</param>
/// <param name="Columns">Its columns as they are now, or null when they could not be read.</param>
public sealed record DiagramRelationDto(RelationNameDto Relation, IReadOnlyList<RelationColumnDto>? Columns)
{
    public static DiagramRelationDto From(DataSourceDiagramRelation relation) => new(
        RelationNameDto.From(relation.Relation), relation.Columns?.Select(RelationColumnDto.From).ToArray());
}
