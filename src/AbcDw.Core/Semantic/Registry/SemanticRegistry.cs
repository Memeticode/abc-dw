namespace AbcDw.Semantic;

/// <summary>
/// The tables that keep the semantic layer, in the <see cref="Schema"/> schema: every
/// population and mapping there is, as the text <see cref="SemanticDocument"/> writes, and
/// every revision of each with who made it, when, and why. And how a row of each is written
/// and read.
/// </summary>
/// <remarks>
/// <para>
/// A definition is kept whole, as text, and not column by column. So the tables keep their
/// shape when a definition comes to say more, and a database that was set up before goes on
/// holding what it held.
/// </para>
/// <para>
/// A database that was set up while a definition was kept as an entity, under one ID, may
/// still hold rows of that kind, and of the mappings they had. They are of no kind the layer
/// keeps, and are passed over when it is read: see <see cref="IsKept"/>.
/// </para>
/// </remarks>
internal static class SemanticRegistry
{
    public const string Schema = "semantic_registry";

    public static readonly SqlObjectName Objects = new(Schema, "object");
    public static readonly SqlObjectName Revisions = new(Schema, "object_revision");

    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName Document = new("document");
    private static readonly SqlColumnName Change = new("change");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");

    /// <summary>The longest name of a kind or of a change that is kept, which leaves room for more to come.</summary>
    private const int MaxWordLength = 30;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What there is now: one row for each population and each mapping, with the number of
        // its latest revision. A row goes when its object is removed.
        new SqlTable
        {
            Name = Objects,
            Columns =
            [
                Text(Kind, MaxWordLength),
                Text(Id, DefinitionRules.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Document, DataKind = SqlDataKind.String, IsNullable = false },
            ],
            KeyColumns = [Kind, Id],
        },

        // What each object said after each time it was registered or changed, and that it was
        // removed. The rows of an object stay when it is removed, and are gone on with when an
        // object of its kind and ID is registered again.
        new SqlTable
        {
            Name = Revisions,
            Columns =
            [
                Text(Kind, MaxWordLength),
                Text(Id, DefinitionRules.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Change, MaxWordLength),
                new SqlColumn { Name = Document, DataKind = SqlDataKind.String },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [Kind, Id, Revision],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>How a kind is written in the tables.</summary>
    public static string WordOf(SemanticObjectKind kind) => kind switch
    {
        SemanticObjectKind.Population => "population",
        SemanticObjectKind.PopulationMapping => "population_mapping",
        _ => throw new ArgumentException("There is no such kind of object in the semantic layer."),
    };

    private static SemanticObjectKind KindOf(string word) =>
        Enum.GetValues<SemanticObjectKind>().First(kind => WordOf(kind) == word);

    /// <summary>Whether a row of the objects' table is of a kind the layer keeps. One of a kind that is kept no longer is no part of the layer.</summary>
    public static bool IsKept(RegistryRow row) => Enum.GetValues<SemanticObjectKind>().Any(kind => WordOf(kind) == row.Text(Kind));

    /// <summary>The command that keeps an object as its latest revision says it, in place of what was kept of it.</summary>
    public static UpsertRowsCommand Keep(SemanticRevision revision) => new(
        Objects, [Kind, Id, Revision, Document], [[WordOf(revision.Kind), revision.Id, revision.Revision, revision.Document]]);

    /// <summary>The command that stops keeping an object.</summary>
    public static DeleteRowsCommand Forget(SemanticObjectKind kind, string id) =>
        new(Objects) { Filters = Is(kind, id), ExpectedRowCount = 1 };

    /// <summary>
    /// The command that records a revision. It fails when the object has a revision of that
    /// number already, which keeps two changes made at the same moment from both being
    /// recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(SemanticRevision revision) => new(
        Revisions,
        [Kind, Id, Revision, Change, Document, ChangedAt, ChangedBy, Comment],
        [[
            WordOf(revision.Kind), revision.Id, revision.Revision, revision.Change.ToString(), revision.Document,
            revision.ChangedAt, revision.ChangedBy, revision.Comment,
        ]]);

    /// <summary>The filter that finds one object, or its revisions.</summary>
    public static SqlFilter[] Is(SemanticObjectKind kind, string id) =>
        [new(Kind, SqlFilterOperator.Equal, WordOf(kind)), new(Id, SqlFilterOperator.Equal, id)];

    /// <summary>The order the revisions of an object are listed in: the latest first.</summary>
    public static SqlSort[] LatestFirst { get; } = [new(Revision, Descending: true)];

    /// <summary>The kind, the ID, and the text of the object a row of the objects' table keeps.</summary>
    public static (SemanticObjectKind Kind, string Id, string Document) ToObject(RegistryRow row) =>
        (KindOf(row.Text(Kind)), row.Text(Id), row.Text(Document));

    /// <summary>The revision a row of the revisions' table records.</summary>
    public static SemanticRevision ToRevision(RegistryRow row) => new(
        KindOf(row.Text(Kind)),
        row.Text(Id),
        (int)row[Revision]!,
        Enum.Parse<SemanticChange>(row.Text(Change)),
        (string?)row[Document],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);
}
