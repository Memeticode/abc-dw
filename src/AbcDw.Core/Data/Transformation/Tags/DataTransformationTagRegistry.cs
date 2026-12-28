namespace AbcDw;

/// <summary>
/// The tables that record the tags transformations can be marked with, in the schema of the
/// transformations: the tags, which transformation is marked with which, and which tags each
/// entry of a transformation's changes gave it or took from it. And how a row of each is
/// written and read.
/// </summary>
/// <remarks>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what they hold.
/// </remarks>
internal static class DataTransformationTagRegistry
{
    public static readonly SqlObjectName Tags = new(DataTransformationRegistry.Schema, "transformation_tag");
    public static readonly SqlObjectName Assignments = new(DataTransformationRegistry.Schema, "transformation_tag_assignment");
    public static readonly SqlObjectName ChangeTags = new(DataTransformationRegistry.Schema, "transformation_change_tag");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName NameKey = new("name_key");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName Color = new("color");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName TransformationId = new("transformation_id");
    private static readonly SqlColumnName TagId = new("tag_id");
    private static readonly SqlColumnName Sequence = new("sequence");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName IsAdded = new("is_added");

    /// <summary>The longest name of a colour that is kept, which leaves room for colours to come.</summary>
    private const int MaxColorLength = 20;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // The tags as they are now. A tag is kept under the number that stands for it, so that
        // it can be given another name. Beside its name is the name without its capitals, which
        // no two tags may share: that keeps two tags that are created at the same moment from
        // both getting a name that counts as the same.
        new SqlTable
        {
            Name = Tags,
            Columns =
            [
                new SqlColumn { Name = Id, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, DataTransformationTag.MaxNameLength),
                Text(NameKey, DataTransformationTag.MaxNameLength),
                Text(Description, DescriptionRules.MaxLength, isNullable: true),
                Text(Color, MaxColorLength, isNullable: true),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
            Indexes = [new SqlIndex { Name = "ux_transformation_tag_name_key", KeyColumns = [new SqlSort(NameKey)], IsUnique = true }],
        },

        // Which transformation is marked with which tag, now. A row goes when the transformation
        // is removed, when the tag is deleted, and when the tag is taken from the transformation.
        new SqlTable
        {
            Name = Assignments,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = TagId, DataKind = SqlDataKind.Int32, IsNullable = false },
            ],
            KeyColumns = [TransformationId, TagId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_tag_assignment_transformation",
                    Columns = [TransformationId],
                    ReferencedTable = DataTransformationRegistry.Transformations,
                    ReferencedColumns = [new SqlColumnName("id")],
                },
                new SqlForeignKey
                {
                    Name = "fk_transformation_tag_assignment_tag",
                    Columns = [TagId],
                    ReferencedTable = Tags,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // The tags an entry of a transformation's changes gave it and took from it, each by the
        // name it had then, so that the entry says the same once the tag has another name or is
        // deleted. Those it gave come first, then those it took, each in order of their names.
        new SqlTable
        {
            Name = ChangeTags,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, DataTransformationTag.MaxNameLength),
                new SqlColumn { Name = IsAdded, DataKind = SqlDataKind.Boolean, IsNullable = false },
            ],
            KeyColumns = [TransformationId, Sequence, Position],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_change_tag_change",
                    Columns = [TransformationId, Sequence],
                    ReferencedTable = DataTransformationRegistry.Changes,
                    ReferencedColumns = [TransformationId, Sequence],
                },
            ],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">A table is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name).ToArray(), context, cancellationToken);

    /// <summary>
    /// The command that records a tag that is new, under the number it is given. It fails when
    /// there is a tag of that number already, or one whose name counts as the same.
    /// </summary>
    public static InsertRowsCommand Create(DataTransformationTag tag, DateTimeOffset at, string? by) => new(
        Tags,
        [Id, Name, NameKey, Description, Color, CreatedAt, CreatedBy, ChangedAt, ChangedBy],
        [[
            tag.Id, tag.Name, DataTransformationTag.KeyOf(tag.Name), tag.Description, tag.Color?.ToString(), at, by, at, by,
        ]]);

    /// <summary>
    /// The command that makes a tag what it is said to be now. It fails when the tag is no
    /// longer there, or when another has a name that counts as the same.
    /// </summary>
    public static UpdateRowsCommand Change(DataTransformationTag tag, DateTimeOffset at, string? by) => new(
        Tags,
        [
            new(Name, tag.Name), new(NameKey, DataTransformationTag.KeyOf(tag.Name)), new(Description, tag.Description),
            new(Color, tag.Color?.ToString()), new(ChangedAt, at), new(ChangedBy, by),
        ])
    {
        Filters = TagIs(tag.Id),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that deletes a tag. It fails when the tag is no longer there.</summary>
    public static DeleteRowsCommand Delete(int id) => new(Tags) { Filters = TagIs(id), ExpectedRowCount = 1 };

    /// <summary>The filter that finds one tag.</summary>
    public static SqlFilter[] TagIs(int id) => [new(Id, SqlFilterOperator.Equal, id)];

    // Which transformation is marked with which tag

    /// <summary>The command that marks a transformation with tags. It fails when it is marked with one of them already.</summary>
    public static InsertRowsCommand Assign(string transformationId, IReadOnlyList<int> tagIds) => new(
        Assignments,
        [TransformationId, TagId],
        tagIds.Select(tag => (IReadOnlyList<object?>)[transformationId, tag]).ToArray());

    /// <summary>The command that takes one tag from a transformation. It fails when the transformation is not marked with it.</summary>
    public static DeleteRowsCommand Unassign(string transformationId, int tagId) => new(Assignments)
    {
        Filters = [.. OfTransformation(transformationId), new SqlFilter(TagId, SqlFilterOperator.Equal, tagId)],
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The commands that remove what is recorded of the tags of a transformation that is
    /// removed: which it is marked with, and which its changes gave it and took from it.
    /// </summary>
    public static IEnumerable<ISqlCommand> DeleteOf(string transformationId)
    {
        yield return new DeleteRowsCommand(ChangeTags) { Filters = OfTransformation(transformationId) };
        yield return new DeleteRowsCommand(Assignments) { Filters = OfTransformation(transformationId) };
    }

    /// <summary>The filter that finds the rows of one transformation, in the table of what is marked and in that of what its changes did.</summary>
    public static SqlFilter[] OfTransformation(string transformationId) =>
        [new(TransformationId, SqlFilterOperator.Equal, transformationId)];

    /// <summary>The transformation and the tag that a row of the table of what is marked names.</summary>
    public static (string TransformationId, int TagId) ToAssignment(RegistryRow row) =>
        (row.Text(TransformationId), (int)row[TagId]!);

    // The tags an entry of a transformation's changes gave and took

    /// <summary>
    /// The command that records which tags an entry of a transformation's changes gave it and
    /// took from it, by their names as they are now.
    /// </summary>
    public static InsertRowsCommand RecordChange(
        string transformationId, int sequence, IReadOnlyList<string> added, IReadOnlyList<string> removed) => new(
        ChangeTags,
        [TransformationId, Sequence, Position, Name, IsAdded],
        added.Select(name => (name, true))
            .Concat(removed.Select(name => (name, false)))
            .Select((tag, position) => (IReadOnlyList<object?>)[transformationId, sequence, position, tag.name, tag.Item2])
            .ToArray());

    /// <summary>The tags each entry of a transformation's changes gave it and took from it, by the entry.</summary>
    public static IReadOnlyDictionary<int, (IReadOnlyList<string> Added, IReadOnlyList<string> Removed)> ToChanges(
        IEnumerable<RegistryRow> rows) => rows
        .GroupBy(row => (int)row[Sequence]!)
        .ToDictionary(
            group => group.Key,
            group =>
            {
                var tags = group.OrderBy(row => (int)row[Position]!).ToArray();
                return (
                    (IReadOnlyList<string>)tags.Where(row => (bool)row[IsAdded]!).Select(row => row.Text(Name)).ToArray(),
                    (IReadOnlyList<string>)tags.Where(row => !(bool)row[IsAdded]!).Select(row => row.Text(Name)).ToArray());
            });

    /// <summary>
    /// The tag a row of the table records. A colour that is not one this version knows, which a
    /// later one may have kept, is read as none.
    /// </summary>
    public static DataTransformationTag ToTag(RegistryRow row) => new()
    {
        Id = (int)row[Id]!,
        Name = row.Text(Name),
        Description = (string?)row[Description],
        Color = Enum.TryParse<DataTransformationTagColor>((string?)row[Color], out var color) && Enum.IsDefined(color)
            ? color
            : null,
        ChangedAt = (DateTimeOffset)row[ChangedAt]!,
        ChangedBy = (string?)row[ChangedBy],
    };
}
