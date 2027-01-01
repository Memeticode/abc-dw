using System.Text.Json;

namespace AbcDw;

/// <summary>
/// The tables that record the transformations, in the <see cref="Schema"/> schema: each
/// transformation, every change that was made to it, the SQL of each revision of its
/// definition with its incremental SQL, the columns of its table, and what its input reads. And how a row of each is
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
    public static readonly SqlObjectName IdentityColumns = new(Schema, "transformation_identity_column");
    public static readonly SqlObjectName IncrementalFragments = new(Schema, "transformation_incremental_fragment");
    public static readonly SqlObjectName Indexes = new(Schema, "transformation_index");
    public static readonly SqlObjectName IndexColumns = new(Schema, "transformation_index_column");
    public static readonly SqlObjectName Constraints = new(Schema, "transformation_constraint");
    public static readonly SqlObjectName ConstraintColumns = new(Schema, "transformation_constraint_column");
    public static readonly SqlObjectName ConstraintTargets = new(Schema, "transformation_constraint_target");
    public static readonly SqlObjectName Clearings = new(Schema, "transformation_change_clearing");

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
    private static readonly SqlColumnName IndexName = new("index_name");
    private static readonly SqlColumnName AddedSequence = new("added_sequence");
    private static readonly SqlColumnName DroppedSequence = new("dropped_sequence");
    private static readonly SqlColumnName ColumnName = new("column_name");
    private static readonly SqlColumnName IsDescending = new("is_descending");
    private static readonly SqlColumnName IsIncluded = new("is_included");
    private static readonly SqlColumnName ConstraintName = new("constraint_name");
    private static readonly SqlColumnName CheckKind = new("check_kind");
    private static readonly SqlColumnName Comparison = new("comparison");
    private static readonly SqlColumnName CheckValues = new("check_values");
    private static readonly SqlColumnName Length = new("length");
    private static readonly SqlColumnName OtherColumn = new("other_column");
    private static readonly SqlColumnName ClearedTransformationId = new("cleared_transformation_id");
    private static readonly SqlColumnName FragmentSql = new("fragment_sql");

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

        // The identity key of a transformation that has one: the name of the column, for each
        // revision from the one that gave it on. A revision without a row here had none. It is
        // a table of its own because it came later than the others, and setting a database up
        // creates a table that is missing and never changes one that is there.
        new SqlTable
        {
            Name = IdentityColumns,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, SqlIdentifier.MaxLength),
            ],
            KeyColumns = [TransformationId, Revision],
            ForeignKeys = [ToTransformation("fk_transformation_identity_column_transformation")],
        },

        // The incremental SQL of a transformation that is refreshed incrementally: for each
        // revision that had any, the piece that stands for each tag of its SQL, in the order
        // the tags first stand there. The tag without a name has no name here. A revision
        // without rows here had none. A table of its own, as the one of the identity key is.
        new SqlTable
        {
            Name = IncrementalFragments,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, DataTransformationIncrementalFragment.MaxNameLength, isNullable: true),
                new SqlColumn { Name = FragmentSql, DataKind = SqlDataKind.String, IsNullable = false },
            ],
            KeyColumns = [TransformationId, Revision, Position],
            ForeignKeys = [ToTransformation("fk_transformation_incremental_fragment_transformation")],
        },

        // The indexes a transformation's table was given, each under the name AbcDw made up for
        // it, with the entry of the transformation's changes that added it and, once it was
        // dropped, the one that dropped it. A dropped index stays here, so that the entry that
        // added it and the one that dropped it can still say what it was.
        new SqlTable
        {
            Name = Indexes,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(Name, SqlIdentifier.MaxLength),
                new SqlColumn { Name = AddedSequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = DroppedSequence, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [TransformationId, Name],
            ForeignKeys = [ToTransformation("fk_transformation_index_transformation")],
        },

        // The columns of each of those indexes, in order: those it is ordered by, each from the
        // smallest value up or from the largest down, and then those it only holds.
        new SqlTable
        {
            Name = IndexColumns,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(IndexName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(ColumnName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = IsDescending, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = IsIncluded, DataKind = SqlDataKind.Boolean, IsNullable = false },
            ],
            KeyColumns = [TransformationId, IndexName, Position],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_index_column_index",
                    Columns = [TransformationId, IndexName],
                    ReferencedTable = Indexes,
                    ReferencedColumns = [TransformationId, Name],
                },
            ],
        },

        // The constraints a transformation's table was given, each under the name AbcDw made up
        // for it, with the entry of the transformation's changes that added it and, once it was
        // dropped, the one that dropped it. A check has what it asks here, in the form it was
        // asked in, so that it can be told in words. A dropped constraint stays, so that the
        // entries about it can still say what it was.
        new SqlTable
        {
            Name = Constraints,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(Name, SqlIdentifier.MaxLength),
                Text(Kind, 40),
                new SqlColumn { Name = AddedSequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = DroppedSequence, DataKind = SqlDataKind.Int32 },
                Text(CheckKind, 40, isNullable: true),
                Text(ColumnName, SqlIdentifier.MaxLength, isNullable: true),
                Text(Comparison, 40, isNullable: true),
                new SqlColumn { Name = CheckValues, DataKind = SqlDataKind.JSON },
                new SqlColumn { Name = Length, DataKind = SqlDataKind.Int32 },
                Text(OtherColumn, SqlIdentifier.MaxLength, isNullable: true),
            ],
            KeyColumns = [TransformationId, Name],
            ForeignKeys = [ToTransformation("fk_transformation_constraint_transformation")],
        },

        // The columns that each unique constraint keeps unique together, in the order they were
        // given, and the columns of a foreign key that refer to another table.
        new SqlTable
        {
            Name = ConstraintColumns,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(ConstraintName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(ColumnName, SqlIdentifier.MaxLength),
            ],
            KeyColumns = [TransformationId, ConstraintName, Position],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_constraint_column_constraint",
                    Columns = [TransformationId, ConstraintName],
                    ReferencedTable = Constraints,
                    ReferencedColumns = [TransformationId, Name],
                },
            ],
        },

        // What each foreign key refers to: the table of a reference or of another
        // transformation, and the column of its key that each column of the foreign key, at the
        // same position, refers to. Kept for a dropped foreign key too, as its columns are.
        new SqlTable
        {
            Name = ConstraintTargets,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                Text(ConstraintName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(RelationSchema, SqlIdentifier.MaxLength),
                Text(RelationName, SqlIdentifier.MaxLength),
                Text(ColumnName, SqlIdentifier.MaxLength),
            ],
            KeyColumns = [TransformationId, ConstraintName, Position],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_constraint_target_constraint",
                    Columns = [TransformationId, ConstraintName],
                    ReferencedTable = Constraints,
                    ReferencedColumns = [TransformationId, Name],
                },
            ],
        },

        // The tables that an entry of a transformation's changes cleared: its own, which it
        // could not change with its rows in it, and those of the transformations whose rows
        // referred to it. A transformation named here may have been removed since.
        new SqlTable
        {
            Name = Clearings,
            Columns =
            [
                Text(TransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(ClearedTransformationId, DataTransformation.MaxIdLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
            ],
            KeyColumns = [TransformationId, Sequence, ClearedTransformationId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_transformation_change_clearing_change",
                    Columns = [TransformationId, Sequence],
                    ReferencedTable = Changes,
                    ReferencedColumns = [TransformationId, Sequence],
                },
            ],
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
        if (transformation.IdentityColumn is { } identity)
        {
            yield return new InsertRowsCommand(
                IdentityColumns, [TransformationId, Revision, Name], [[transformation.Id, transformation.Revision, identity.Name]]);
        }

        if (transformation.IsIncremental)
        {
            yield return new InsertRowsCommand(
                IncrementalFragments,
                [TransformationId, Revision, Position, Name, FragmentSql],
                transformation.IncrementalFragments
                    .Select((fragment, position) => (IReadOnlyList<object?>)
                    [
                        transformation.Id,
                        transformation.Revision,
                        position,
                        fragment.Name.Length == 0 ? null : fragment.Name,
                        fragment.Sql,
                    ])
                    .ToArray());
        }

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
    /// The commands that record an index a transformation's table is given: the index, with
    /// the entry of the transformation's changes that adds it, and its columns.
    /// </summary>
    public static IEnumerable<ISqlCommand> InsertIndex(string id, DataTransformationIndex index, int addedSequence)
    {
        yield return new InsertRowsCommand(
            Indexes, [TransformationId, Name, AddedSequence, DroppedSequence], [[id, index.Name, addedSequence, null]]);
        var columns = index.KeyColumns
            .Select(key => (key.Column.Name, key.Descending, IsIncluded: false))
            .Concat(index.IncludedColumns.Select(column => (column.Name, Descending: false, IsIncluded: true)))
            .Select((column, position) => (IReadOnlyList<object?>)
                [id, index.Name, position, column.Name, column.Descending, column.IsIncluded])
            .ToArray();
        yield return new InsertRowsCommand(
            IndexColumns, [TransformationId, IndexName, Position, ColumnName, IsDescending, IsIncluded], columns);
    }

    /// <summary>
    /// The command that records that an index was dropped, by the entry of the
    /// transformation's changes that drops it. It fails when the index is not recorded as one
    /// the table has, which it is not once another change has dropped it.
    /// </summary>
    public static UpdateRowsCommand DropIndex(string id, string name, int droppedSequence) => new(
        Indexes, [new SqlColumnValue(DroppedSequence, droppedSequence)])
    {
        Filters = [Is(TransformationId, id), Is(Name, name), new SqlFilter(DroppedSequence, SqlFilterOperator.IsNull)],
        ExpectedRowCount = 1,
    };

    /// <summary>An index a transformation's table has or had, with the entries that added and dropped it.</summary>
    /// <param name="Index">The index.</param>
    /// <param name="AddedSequence">The entry of the transformation's changes that added it.</param>
    /// <param name="DroppedSequence">The entry that dropped it, or null for an index the table has.</param>
    public sealed record RecordedIndex(DataTransformationIndex Index, int AddedSequence, int? DroppedSequence);

    /// <summary>
    /// The indexes that rows of the index table record, each with the rows of the index column
    /// table that belong to it, in the order they were added.
    /// </summary>
    public static IReadOnlyList<RecordedIndex> ToIndexes(IEnumerable<RegistryRow> indexes, IEnumerable<RegistryRow> columns)
    {
        var columnsOf = columns.ToLookup(column => column.Text(IndexName));
        return indexes
            .Select(row =>
            {
                var own = columnsOf[row.Text(Name)].OrderBy(column => (int)column[Position]!).ToArray();
                return new RecordedIndex(
                    new DataTransformationIndex(
                        row.Text(Name),
                        own.Where(column => !(bool)column[IsIncluded]!)
                            .Select(column => new SqlSort(new SqlColumnName(column.Text(ColumnName)), (bool)column[IsDescending]!))
                            .ToArray(),
                        own.Where(column => (bool)column[IsIncluded]!)
                            .Select(column => new SqlColumnName(column.Text(ColumnName)))
                            .ToArray()),
                    (int)row[AddedSequence]!,
                    (int?)row[DroppedSequence]);
            })
            .OrderBy(index => index.AddedSequence)
            .ToArray();
    }

    /// <summary>
    /// The commands that record a constraint a transformation's table is given: the constraint,
    /// with the entry of the transformation's changes that adds it and what a check asks, the
    /// columns of a unique one or of a foreign key, and what a foreign key refers to.
    /// </summary>
    public static IEnumerable<ISqlCommand> InsertConstraint(string id, DataTransformationConstraint constraint, int addedSequence)
    {
        var condition = constraint.Condition;
        yield return new InsertRowsCommand(
            Constraints,
            [
                TransformationId, Name, Kind, AddedSequence, DroppedSequence, CheckKind, ColumnName, Comparison,
                CheckValues, Length, OtherColumn,
            ],
            [[
                id,
                constraint.Name,
                constraint.Kind.ToString(),
                addedSequence,
                null,
                condition?.Kind.ToString(),
                condition?.Column.Name,
                condition?.Comparison?.ToString(),
                condition is null ? null : JsonSerializer.Serialize(condition.Values),
                condition?.Length,
                condition?.OtherColumn?.Name,
            ]]);
        if (constraint.Kind is DataTransformationConstraintKind.Unique or DataTransformationConstraintKind.ForeignKey)
        {
            yield return new InsertRowsCommand(
                ConstraintColumns,
                [TransformationId, ConstraintName, Position, ColumnName],
                constraint.Columns
                    .Select((column, position) => (IReadOnlyList<object?>)[id, constraint.Name, position, column.Name])
                    .ToArray());
        }

        if (constraint.Target is { } target)
        {
            yield return new InsertRowsCommand(
                ConstraintTargets,
                [TransformationId, ConstraintName, Position, RelationSchema, RelationName, ColumnName],
                target.Columns
                    .Select((column, position) => (IReadOnlyList<object?>)
                        [id, constraint.Name, position, target.Table.Schema, target.Table.Name, column.Name])
                    .ToArray());
        }
    }

    /// <summary>
    /// The command that records that a constraint was dropped, by the entry of the
    /// transformation's changes that drops it. It fails when the constraint is not recorded as
    /// one the table has, which it is not once another change has dropped it.
    /// </summary>
    public static UpdateRowsCommand DropConstraint(string id, string name, int droppedSequence) => new(
        Constraints, [new SqlColumnValue(DroppedSequence, droppedSequence)])
    {
        Filters = [Is(TransformationId, id), Is(Name, name), new SqlFilter(DroppedSequence, SqlFilterOperator.IsNull)],
        ExpectedRowCount = 1,
    };

    /// <summary>A constraint a transformation's table has or had, with the entries that added and dropped it.</summary>
    /// <param name="TransformationId">The transformation whose table it is a constraint of.</param>
    /// <param name="Constraint">The constraint.</param>
    /// <param name="AddedSequence">The entry of the transformation's changes that added it.</param>
    /// <param name="DroppedSequence">The entry that dropped it, or null for a constraint the table has.</param>
    public sealed record RecordedConstraint(
        string TransformationId, DataTransformationConstraint Constraint, int AddedSequence, int? DroppedSequence);

    /// <summary>
    /// The constraints that rows of the constraint table record, each with the rows of the
    /// constraint column table and the constraint target table that belong to it, in the order
    /// they were added. The rows may be of several transformations: a constraint's name is not
    /// given to another.
    /// </summary>
    public static IReadOnlyList<RecordedConstraint> ToConstraints(
        IEnumerable<RegistryRow> constraints, IEnumerable<RegistryRow> columns, IEnumerable<RegistryRow> targets)
    {
        var columnsOf = columns.ToLookup(column => column.Text(ConstraintName));
        var targetsOf = targets.ToLookup(target => target.Text(ConstraintName));
        return constraints
            .Select(row =>
            {
                var kind = Enum.Parse<DataTransformationConstraintKind>(row.Text(Kind));
                var condition = kind is DataTransformationConstraintKind.Check
                    ? new SqlCheckCondition
                    {
                        Kind = Enum.Parse<SqlCheckKind>(row.Text(CheckKind)),
                        Column = new SqlColumnName(row.Text(ColumnName)),
                        Comparison = row[Comparison] is string comparison ? Enum.Parse<SqlComparison>(comparison) : null,
                        Values = row[CheckValues] is string values ? JsonSerializer.Deserialize<string[]>(values) ?? [] : [],
                        Length = (int?)row[Length],
                        OtherColumn = row[OtherColumn] is string other ? new SqlColumnName(other) : null,
                    }
                    : null;
                IReadOnlyList<SqlColumnName> given = columnsOf[row.Text(Name)]
                    .OrderBy(column => (int)column[Position]!)
                    .Select(column => new SqlColumnName(column.Text(ColumnName)))
                    .ToArray();
                var to = targetsOf[row.Text(Name)].OrderBy(target => (int)target[Position]!).ToArray();
                var target = kind is DataTransformationConstraintKind.ForeignKey && to.Length > 0
                    ? new DataTransformationForeignKeyTarget(
                        new SqlObjectName(to[0].Text(RelationSchema), to[0].Text(RelationName)),
                        to.Select(each => new SqlColumnName(each.Text(ColumnName))).ToArray())
                    : null;
                return new RecordedConstraint(
                    row.Text(TransformationId),
                    new DataTransformationConstraint(row.Text(Name), kind, condition?.Columns ?? given, condition, target),
                    (int)row[AddedSequence]!,
                    (int?)row[DroppedSequence]);
            })
            .OrderBy(constraint => constraint.TransformationId, StringComparer.Ordinal)
            .ThenBy(constraint => constraint.AddedSequence)
            .ToArray();
    }

    /// <summary>
    /// The command that records which tables an entry of a transformation's changes cleared:
    /// its own first, then those of the transformations whose rows referred to it.
    /// </summary>
    public static InsertRowsCommand RecordClearing(string id, int sequence, IReadOnlyList<string> cleared) => new(
        Clearings,
        [TransformationId, Sequence, ClearedTransformationId, Position],
        cleared.Select((each, position) => (IReadOnlyList<object?>)[id, sequence, each, position]).ToArray());

    /// <summary>The filter that finds the rows of the clearing table that say a transformation's table was cleared.</summary>
    public static SqlFilter[] ClearingOf(string id) => [Is(ClearedTransformationId, id)];

    /// <summary>The entry of changes that a row of the clearing table belongs to: the transformation changed, and which entry.</summary>
    public static (string TransformationId, int Sequence) ClearedBy(RegistryRow row) =>
        (row.Text(TransformationId), (int)row[Sequence]!);

    /// <summary>The filter that finds one entry of a transformation's changes.</summary>
    public static SqlFilter[] ChangeIs(string id, int sequence) =>
        [Is(TransformationId, id), new SqlFilter(Sequence, SqlFilterOperator.Equal, sequence)];

    /// <summary>The tables each entry of a transformation's changes cleared, in the order they were recorded, by the entry.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<string>> ToClearings(IEnumerable<RegistryRow> rows) => rows
        .GroupBy(row => (int)row[Sequence]!)
        .ToDictionary(
            group => group.Key,
            group => (IReadOnlyList<string>)group
                .OrderBy(row => (int)row[Position]!)
                .Select(row => row.Text(ClearedTransformationId))
                .ToArray());

    /// <summary>The filter that finds the rows of the constraint target table that refer to a table.</summary>
    public static SqlFilter[] TargetIs(SqlObjectName table) =>
        [Is(RelationSchema, table.Schema), Is(RelationName, table.Name)];

    /// <summary>The filter that finds the constraints of one kind, of every transformation.</summary>
    public static SqlFilter[] ConstraintKindIs(DataTransformationConstraintKind kind) => [Is(Kind, kind.ToString())];


    /// <summary>
    /// The commands that remove the record of a transformation: what its input reads, its
    /// columns, the SQL of its revisions, its indexes, its constraints, and its changes first.
    /// </summary>
    public static IEnumerable<ISqlCommand> Delete(string id)
    {
        // What is recorded of its tags refers to its changes and to itself, so it goes first.
        foreach (var command in DataTransformationTagRegistry.DeleteOf(id))
        {
            yield return command;
        }

        yield return new DeleteRowsCommand(Clearings) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(ConstraintTargets) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(ConstraintColumns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Constraints) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(IndexColumns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Indexes) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Changes) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Dependencies) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(Columns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(RevisionColumns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(IdentityColumns) { Filters = OfTransformation(id) };
        yield return new DeleteRowsCommand(IncrementalFragments) { Filters = OfTransformation(id) };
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

    /// <summary>
    /// The entry with the highest number among those that commands record, or null when they
    /// record none: what a change that was planned already, and has not been made, adds to the
    /// record of a transformation's changes last.
    /// </summary>
    public static DataTransformationChange? LastRecorded(IEnumerable<ISqlCommand> commands) => commands
        .OfType<InsertRowsCommand>()
        .Where(command => command.Table == Changes)
        .SelectMany(command => command.Rows.Select(row => ToChange(new RegistryRow(
            ChangeColumns.Select(column => new SqlColumn { Name = column, DataKind = SqlDataKind.String }).ToArray(), row))))
        .MaxBy(change => change.Sequence);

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
    /// current revision, its columns, the identity key that revision has, when it has one,
    /// its incremental SQL, when it has any, and the tags it is marked with.
    /// </summary>
    public static DataTransformation ToTransformation(
        RegistryRow row,
        RegistryRow revision,
        IReadOnlyList<RegistryRow> columns,
        SqlColumnName? identityColumn,
        IReadOnlyList<RegistryRow> fragments,
        IReadOnlyList<int> tagIds) => new()
    {
        TagIds = tagIds,
        IdentityColumn = identityColumn,
        IncrementalFragments = ToFragments(fragments),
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
    public static DataTransformationRevision ToRevision(
        RegistryRow row,
        IReadOnlyList<RegistryRow> columns,
        SqlColumnName? identityColumn = null,
        IReadOnlyList<RegistryRow>? fragments = null) => new(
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
            .ToArray(),
        identityColumn)
    {
        IncrementalFragments = ToFragments(fragments ?? []),
    };

    /// <summary>The name of the identity key a row of the identity column table records.</summary>
    public static SqlColumnName IdentityColumnOf(RegistryRow row) => new(row.Text(Name));

    /// <summary>
    /// The incremental SQL that rows of the incremental fragment table record of one revision,
    /// in the order the tags first stand in the revision's SQL.
    /// </summary>
    public static IReadOnlyList<DataTransformationIncrementalFragment> ToFragments(IEnumerable<RegistryRow> rows) => rows
        .OrderBy(row => (int)row[Position]!)
        .Select(row => new DataTransformationIncrementalFragment((string?)row[Name] ?? "", row.Text(FragmentSql)))
        .ToArray();

    /// <summary>
    /// The revision a row of the revision table, the revision column table, the identity column
    /// table, or the incremental fragment table belongs to.
    /// </summary>
    public static int RevisionOf(RegistryRow row) => (int)row[Revision]!;

    /// <summary>When the transformation that a row of the transformation table records was registered.</summary>
    public static DateTimeOffset RegisteredAt(RegistryRow row) => (DateTimeOffset)row[CreatedAt]!;

    /// <summary>The transformation a row of the dependency table belongs to.</summary>
    public static string TransformationOf(RegistryRow dependency) => dependency.Text(TransformationId);

    /// <summary>The filter that finds the revisions whose SQL may name an environment variable.</summary>
    public static SqlFilter[] SqlMayNameAVariable { get; } = [new SqlFilter(InputSql, SqlFilterOperator.Contains, "{env")];

    /// <summary>The filter that finds the pieces of incremental SQL that may name an environment variable.</summary>
    public static SqlFilter[] FragmentMayNameAVariable { get; } = [new SqlFilter(FragmentSql, SqlFilterOperator.Contains, "{env")];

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
