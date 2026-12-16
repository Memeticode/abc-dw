namespace AbcDw;

/// <summary>
/// The tables that record the transformations, in the <see cref="Schema"/> schema: each
/// transformation, every change that was made to it, the SQL of each revision of its
/// definition, the columns of its table, and what its input reads. And how a row of each is
/// written and read.
/// </summary>
/// <remarks>
/// <para>
/// What is recorded here is what a transformation is meant to be. The SQL objects in the
/// database are what it is, and the two are compared to tell whether they still agree.
/// </para>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to registering something.
/// </para>
/// </remarks>
internal static class DataTransformationRegistry
{
    public const string Schema = "transformation_registry";

    public static readonly SqlObjectName Transformations = new(Schema, "transformation");
    public static readonly SqlObjectName Changes = new(Schema, "transformation_change");
    public static readonly SqlObjectName Revisions = new(Schema, "transformation_revision");
    public static readonly SqlObjectName RevisionColumns = new(Schema, "transformation_revision_column");
    public static readonly SqlObjectName Columns = new(Schema, "transformation_column");
    public static readonly SqlObjectName Dependencies = new(Schema, "transformation_dependency");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName LoadStrategy = new("load_strategy");
    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName TransformationId = new("transformation_id");
    private static readonly SqlColumnName InputSql = new("input_sql");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName DataKind = new("data_kind");
    private static readonly SqlColumnName IsNullable = new("is_nullable");
    private static readonly SqlColumnName MaxLength = new("max_length");
    private static readonly SqlColumnName Precision = new("precision");
    private static readonly SqlColumnName Scale = new("scale");
    private static readonly SqlColumnName MergeKeyPosition = new("merge_key_position");
    private static readonly SqlColumnName RelationSchema = new("relation_schema");
    private static readonly SqlColumnName RelationName = new("relation_name");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Sequence = new("sequence");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");

    /// <summary>The columns of an entry in the record of a transformation's changes, in order.</summary>
    private static readonly SqlColumnName[] ChangeColumns =
        [TransformationId, Sequence, Kind, Name, Description, Revision, ChangedAt, ChangedBy, Comment];

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What a transformation is called, and which revision of its definition is the current one.
        new SqlTable
        {
            Name = Transformations,
            Columns =
            [
                Text(Id, DataTransformation.MaxIdLength),
                Text(Name, DataTransformation.MaxNameLength, isNullable: true),
                Text(Description, DataTransformation.MaxDescriptionLength, isNullable: true),
                Text(LoadStrategy, 40),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },

        // What was done to a transformation, an entry for each time: that it was registered
        // or changed, by whom, when, and why, with what it was called and which revision it
        // was at from then on. The SQL and the columns of that revision are with the revision.
        new SqlTable
        {
            Name = Changes,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Kind, 40),
                Text(Name, DataTransformation.MaxNameLength, isNullable: true),
                Text(Description, DataTransformation.MaxDescriptionLength, isNullable: true),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [TransformationId, Sequence],
            ForeignKeys = [ToTransformation("fk_transformation_change_transformation")],
        },

        // The SQL of each revision, with who wrote it, when, and why. A revision is never
        // changed, so the one that produced what a table holds can always be read again.
        new SqlTable
        {
            Name = Revisions,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = InputSql, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [TransformationId, Revision],
            ForeignKeys = [ToTransformation("fk_transformation_revision_transformation")],
        },

        // The columns each revision gave the transformation's table, kept so that an earlier
        // revision can be read again whole. A revision recorded before this table was kept
        // has no rows in it.
        new SqlTable
        {
            Name = RevisionColumns,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(DataKind, 40),
                new SqlColumn { Name = IsNullable, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = MaxLength, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Precision, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Scale, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = MergeKeyPosition, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [TransformationId, Revision, Name],
            ForeignKeys = [ToTransformation("fk_transformation_revision_column_transformation")],
        },

        // The columns of the transformation's table as the current revision has them. A column
        // of the merge key has its place in it, and the others have none.
        new SqlTable
        {
            Name = Columns,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(Name, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(DataKind, 40),
                new SqlColumn { Name = IsNullable, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = MaxLength, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Precision, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Scale, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = MergeKeyPosition, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [TransformationId, Name],
            ForeignKeys = [ToTransformation("fk_transformation_column_transformation")],
        },

        // What the input of the current revision reads, as it was found when the revision was
        // registered.
        new SqlTable
        {
            Name = Dependencies,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(RelationSchema, SqlIdentifier.MaxLength),
                Text(RelationName, SqlIdentifier.MaxLength),
                Text(Kind, 40),
            ],
            KeyColumns = [TransformationId, RelationSchema, RelationName],
            ForeignKeys = [ToTransformation("fk_transformation_dependency_transformation")],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    private static SqlForeignKey ToTransformation(string name) => new()
    {
        Name = name,
        Columns = [TransformationId],
        ReferencedTable = Transformations,
        ReferencedColumns = [Id],
    };

    // Writing rows

    /// <summary>
    /// The commands that record a transformation: the transformation, that it was
    /// registered, as the first entry of its changes, the SQL of its revision, its columns,
    /// and what its input reads.
    /// </summary>
    /// <param name="transformation">The definition, with the revision it is recorded as.</param>
    /// <param name="dependencies">What its input reads.</param>
    /// <param name="context">Who is registering it and why.</param>
    public static IEnumerable<ISqlCommand> Insert(
        DataTransformation transformation, IReadOnlyList<DataTransformationDependency> dependencies, SqlContext? context)
    {
        var now = DateTimeOffset.UtcNow;
        yield return new InsertRowsCommand(
            Transformations,
            [Id, Name, Description, LoadStrategy, Revision, CreatedAt, CreatedBy],
            [[
                transformation.Id,
                transformation.Name,
                transformation.Description,
                transformation.LoadStrategy.ToString(),
                transformation.Revision,
                now,
                context?.User,
            ]]);
        yield return Record(DataTransformationChange.Of(
            transformation, 1, DataTransformationChangeKind.Registered, now, context));

        foreach (var command in InsertRevision(transformation, dependencies, now, context))
        {
            yield return command;
        }
    }

    /// <summary>
    /// The commands that record a change to a transformation that is registered: its name and
    /// description, and, when what produces its rows changed, the SQL of the new revision,
    /// its columns, and what its input reads, in place of what was recorded of those.
    /// </summary>
    /// <param name="transformation">The definition as it is to be, with the revision it is then at.</param>
    /// <param name="dependencies">What its input reads. Not used when the revision stays.</param>
    /// <param name="isNewRevision">Whether the revision is one that was not recorded before.</param>
    /// <param name="at">When it is changed, which is when a new revision is made.</param>
    /// <param name="context">Who is changing it and why.</param>
    public static IEnumerable<ISqlCommand> Change(
        DataTransformation transformation,
        IReadOnlyList<DataTransformationDependency> dependencies,
        bool isNewRevision,
        DateTimeOffset at,
        SqlContext? context)
    {
        yield return new UpdateRowsCommand(
            Transformations,
            [
                new SqlColumnValue(Name, transformation.Name),
                new SqlColumnValue(Description, transformation.Description),
                new SqlColumnValue(Revision, transformation.Revision),
            ])
        {
            Filters = TransformationIs(transformation.Id),
            ExpectedRowCount = 1,
        };
        if (!isNewRevision)
        {
            yield break;
        }

        yield return new DeleteRowsCommand(Dependencies) { Filters = OfTransformation(transformation.Id) };
        yield return new DeleteRowsCommand(Columns) { Filters = OfTransformation(transformation.Id) };
        foreach (var command in InsertRevision(transformation, dependencies, at, context))
        {
            yield return command;
        }
    }

    /// <summary>
    /// The command that adds an entry to the record of a transformation's changes. It fails
    /// when the transformation has an entry of that sequence already, which is what keeps two
    /// changes that are made at the same moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(DataTransformationChange change) => new(
        Changes,
        ChangeColumns,
        [[
            change.TransformationId,
            change.Sequence,
            change.Kind.ToString(),
            change.Name,
            change.Description,
            change.Revision,
            change.ChangedAt,
            change.ChangedBy,
            change.Comment,
        ]]);

    /// <summary>The commands that record the SQL of a revision, the columns, and what the input reads.</summary>
    private static IEnumerable<ISqlCommand> InsertRevision(
        DataTransformation transformation,
        IReadOnlyList<DataTransformationDependency> dependencies,
        DateTimeOffset now,
        SqlContext? context)
    {
        yield return new InsertRowsCommand(
            Revisions,
            [TransformationId, Revision, InputSql, CreatedAt, CreatedBy, Comment],
            [[transformation.Id, transformation.Revision, transformation.InputSql, now, context?.User, context?.Comment]]);

        var ids = transformation.MergeKeyColumns.ToList();
        var columns = transformation.Columns
            .Select((column, position) => (IReadOnlyList<object?>)
            [
                transformation.Id,
                column.Name.Name,
                position,
                column.DataKind.ToString(),
                column.IsNullable,
                column.MaxLength,
                column.Precision,
                column.Scale,
                ids.IndexOf(column.Name) is >= 0 and var place ? place : null,
            ])
            .ToArray();

        // One command takes a limited number of rows, and a query can return more columns than that.
        foreach (var chunk in columns.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                Columns,
                [TransformationId, Name, Position, DataKind, IsNullable, MaxLength, Precision, Scale, MergeKeyPosition],
                chunk);
        }

        // The same columns again as those of this revision, which stay when a later revision replaces the ones above.
        foreach (var chunk in columns.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                RevisionColumns,
                [TransformationId, Revision, Name, Position, DataKind, IsNullable, MaxLength, Precision, Scale, MergeKeyPosition],
                chunk.Select(row => (IReadOnlyList<object?>)[row[0], transformation.Revision, .. row.Skip(1)]).ToArray());
        }

        var reads = dependencies
            .Select(dependency => (IReadOnlyList<object?>)
            [
                transformation.Id,
                dependency.Relation.Schema,
                dependency.Relation.Name,
                dependency.Kind.ToString(),
            ])
            .ToArray();
        foreach (var chunk in reads.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(Dependencies, [TransformationId, RelationSchema, RelationName, Kind], chunk);
        }
    }

    /// <summary>
    /// The commands that remove the record of a transformation: what its input reads, its
    /// columns, the SQL of its revisions, and its changes first.
    /// </summary>
    public static IEnumerable<ISqlCommand> Delete(string id)
    {
        yield return new DeleteRowsCommand(Changes) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Dependencies) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Columns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(RevisionColumns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Revisions) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Transformations)
        {
            Filters = TransformationIs(id),
            ExpectedRowCount = 1,
        };
    }

    // Reading rows

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>The filter that finds one transformation.</summary>
    public static SqlFilter[] TransformationIs(string id) => [Is(Id, id)];

    /// <summary>The filter that finds the revisions, the columns, or what is read, of one transformation.</summary>
    public static SqlFilter[] OfTransformation(string id) => [Is(TransformationId, id)];

    /// <summary>The filter that finds one revision of one transformation.</summary>
    public static SqlFilter[] RevisionIs(string id, int revision) =>
        [Is(TransformationId, id), new SqlFilter(Revision, SqlFilterOperator.Equal, revision)];

    /// <summary>The filter that finds the records of the inputs that read one relation.</summary>
    public static SqlFilter[] Reading(SqlObjectName relation) =>
        [Is(RelationSchema, relation.Schema), Is(RelationName, relation.Name)];

    /// <summary>The order the changes of a transformation are listed in: the latest first.</summary>
    public static SqlSort[] LatestChangeFirst { get; } = [new(Sequence, Descending: true)];

    /// <summary>The one column of the change table that tells which entries a transformation has, without what they hold.</summary>
    public static SqlColumnName[] SequenceColumns { get; } = [Sequence];

    /// <summary>Which entry of its transformation a row of the change table is.</summary>
    public static int SequenceOf(RegistryRow row) => (int)row[Sequence]!;

    /// <summary>The entry a row of the change table records.</summary>
    public static DataTransformationChange ToChange(RegistryRow row) => new(
        row.Text(TransformationId),
        SequenceOf(row),
        Enum.Parse<DataTransformationChangeKind>(row.Text(Kind)),
        (string?)row[Name],
        (string?)row[Description],
        (int)row[Revision]!,
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The order the columns of a transformation are read in: as its table has them.</summary>
    public static SqlSort[] ColumnOrder { get; } = [new(Position)];

    /// <summary>The transformation a row of the transformation table records, as it is listed.</summary>
    public static DataTransformationSummary ToSummary(RegistryRow row) => new(
        row.Text(Id), (string?)row[Name], (string?)row[Description], (int)row[Revision]!);

    /// <summary>
    /// The definition that a row of the transformation table records, with the SQL of its
    /// current revision and its columns.
    /// </summary>
    public static DataTransformation ToTransformation(RegistryRow row, RegistryRow revision, IReadOnlyList<RegistryRow> columns) => new()
    {
        Id = row.Text(Id),
        Name = (string?)row[Name],
        Description = (string?)row[Description],
        InputSql = revision.Text(InputSql),
        Columns = columns.Select(ToColumn).ToArray(),
        MergeKeyColumns = columns
            .Where(column => column[MergeKeyPosition] is not null)
            .OrderBy(column => (int)column[MergeKeyPosition]!)
            .Select(column => new SqlColumnName(column.Text(Name)))
            .ToArray(),
        LoadStrategy = Enum.Parse<DataTransformationLoadStrategy>(row.Text(LoadStrategy)),
        Revision = (int)row[Revision]!,
    };

    /// <summary>
    /// The revision a row of the revision table records, with the rows of the revision column
    /// table that belong to it. Without such rows its columns are not known.
    /// </summary>
    public static DataTransformationRevision ToRevision(RegistryRow row, IReadOnlyList<RegistryRow> columns) => new(
        (int)row[Revision]!,
        row.Text(InputSql),
        (DateTimeOffset)row[CreatedAt]!,
        (string?)row[CreatedBy],
        (string?)row[Comment],
        columns.Count == 0 ? null : columns.OrderBy(column => (int)column[Position]!).Select(ToColumn).ToArray(),
        columns
            .Where(column => column[MergeKeyPosition] is not null)
            .OrderBy(column => (int)column[MergeKeyPosition]!)
            .Select(column => new SqlColumnName(column.Text(Name)))
            .ToArray());

    /// <summary>The revision a row of the revision table or of the revision column table belongs to.</summary>
    public static int RevisionOf(RegistryRow row) => (int)row[Revision]!;

    /// <summary>When the transformation that a row of the transformation table records was registered.</summary>
    public static DateTimeOffset RegisteredAt(RegistryRow row) => (DateTimeOffset)row[CreatedAt]!;

    /// <summary>The transformation a row of the dependency table belongs to.</summary>
    public static string TransformationOf(RegistryRow dependency) => dependency.Text(TransformationId);

    /// <summary>What a row of the dependency table says an input reads.</summary>
    public static DataTransformationDependency ToDependency(RegistryRow row) => new(
        Enum.Parse<DataTransformationDependencyKind>(row.Text(Kind)),
        new SqlObjectName(row.Text(RelationSchema), row.Text(RelationName)));

    /// <summary>The column a row of the column table records.</summary>
    public static SqlColumn ToColumn(RegistryRow row) => new()
    {
        Name = new SqlColumnName(row.Text(Name)),
        DataKind = Enum.Parse<SqlDataKind>(row.Text(DataKind)),
        IsNullable = (bool)row[IsNullable]!,
        MaxLength = (int?)row[MaxLength],
        Precision = (int?)row[Precision],
        Scale = (int?)row[Scale],
    };

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);
}
