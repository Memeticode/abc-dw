namespace AbcDw.Reporting;

/// <summary>
/// The tables that keep the reports, in the <see cref="Schema"/> schema: every report there
/// is, as the text <see cref="ReportDocument"/> writes, and every revision of each with who
/// made it, when, and why. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// A report is kept whole, as text, and not column by column. So the tables keep their shape
/// when a report comes to say more, and a database that was set up before goes on holding
/// what it held.
/// </remarks>
internal static class ReportRegistry
{
    public const string Schema = "report_registry";

    public static readonly SqlObjectName Reports = new(Schema, "report");
    public static readonly SqlObjectName Revisions = new(Schema, "report_revision");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName Document = new("document");
    private static readonly SqlColumnName Change = new("change");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");

    /// <summary>The longest name of a change that is kept, which leaves room for more to come.</summary>
    private const int MaxWordLength = 30;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What there is now: one row for each report, with the number of its latest revision.
        // A row goes when its report is removed.
        new SqlTable
        {
            Name = Reports,
            Columns =
            [
                Text(Id, Semantic.DefinitionRules.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Document, DataKind = SqlDataKind.String, IsNullable = false },
            ],
            KeyColumns = [Id],
        },

        // What each report said after each time it was registered or changed, and that it was
        // removed. The rows of a report stay when it is removed, and are gone on with when a
        // report of its ID is registered again.
        new SqlTable
        {
            Name = Revisions,
            Columns =
            [
                Text(Id, Semantic.DefinitionRules.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Change, MaxWordLength),
                new SqlColumn { Name = Document, DataKind = SqlDataKind.String },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [Id, Revision],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>The command that keeps a report as its latest revision says it, in place of what was kept of it.</summary>
    public static UpsertRowsCommand Keep(ReportRevision revision) => new(
        Reports, [Id, Revision, Document], [[revision.Id, revision.Revision, revision.Document]]);

    /// <summary>The command that stops keeping a report.</summary>
    public static DeleteRowsCommand Forget(string id) => new(Reports) { Filters = Is(id), ExpectedRowCount = 1 };

    /// <summary>
    /// The command that records a revision. It fails when the report has a revision of that
    /// number already, so that no two changes are ever both recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(ReportRevision revision) => new(
        Revisions,
        [Id, Revision, Change, Document, ChangedAt, ChangedBy, Comment],
        [[
            revision.Id, revision.Revision, revision.Change.ToString(), revision.Document, revision.ChangedAt, revision.ChangedBy,
            revision.Comment,
        ]]);

    /// <summary>The filter that finds one report, or its revisions.</summary>
    public static SqlFilter[] Is(string id) => [new(Id, SqlFilterOperator.Equal, id)];

    /// <summary>The order the revisions of a report are listed in: the latest first.</summary>
    public static SqlSort[] LatestFirst { get; } = [new(Revision, Descending: true)];

    /// <summary>The ID, the number of the latest revision, and the text of the report a row of the reports' table keeps.</summary>
    public static (string Id, int Revision, string Document) ToReport(RegistryRow row) =>
        (row.Text(Id), (int)row[Revision]!, row.Text(Document));

    /// <summary>The revision a row of the revisions' table records.</summary>
    public static ReportRevision ToRevision(RegistryRow row) => new(
        row.Text(Id),
        (int)row[Revision]!,
        Enum.Parse<ReportChange>(row.Text(Change)),
        (string?)row[Document],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);
}
