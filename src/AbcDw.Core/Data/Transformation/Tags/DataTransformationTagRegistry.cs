namespace AbcDw;

/// <summary>
/// The table that records the tags transformations can be marked with, in the schema of the
/// transformations. And how a row of it is written and read.
/// </summary>
/// <remarks>
/// The table is AbcDw's own. It is created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what it holds.
/// </remarks>
internal static class DataTransformationTagRegistry
{
    public static readonly SqlObjectName Tags = new(DataTransformationRegistry.Schema, "transformation_tag");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName NameKey = new("name_key");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName Color = new("color");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");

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
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>Checks that the database has the registry's table, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">The table is missing.</exception>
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
