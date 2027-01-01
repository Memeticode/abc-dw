namespace AbcDw;

/// <summary>
/// The five SQL objects a transformation is in the database, worked out from its definition:
/// the view that is its input, the procedures that create, load, and delete its table, and
/// the table itself, with its identity key when it has one. A transformation that can be
/// refreshed incrementally has two more: the view of its incremental query, and the procedure
/// that adds and changes the rows of its table from that view.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here is written by hand. The names follow from the transformation's ID alone, and
/// what each object is follows from the <see cref="DataTransformation"/>, so the two cannot
/// say different things. What the objects are is also what the database is compared with to
/// tell whether it still agrees with what was registered.
/// </para>
/// <para>
/// The table is the one of the five that others depend on: downstream transformations read
/// it, not the procedure that loads it, and so do the views of the transformation's
/// validations, which <see cref="DataValidationView"/> names.
/// </para>
/// </remarks>
public sealed class DataTransformationInternalDefinition
{
    /// <summary>The schema that holds every transformation's input view and its three procedures.</summary>
    public const string InputSchema = "transform";

    /// <summary>The schema that holds every transformation's table.</summary>
    public const string OutputSchema = "warehouse";

    private const string InputViewPrefix = "v_input_";

    private const string IncrementalViewPrefix = "v_increment_";

    /// <param name="transformation">The definition. It passes <see cref="DataTransformation.Check"/>.</param>
    /// <param name="dialect">The pieces of SQL text of the database engine the objects are for.</param>
    /// <param name="values">
    /// The environment variables the transformation's SQL names, whose values stand in its
    /// views in place of the tags that name them. <see cref="EnvironmentValues.None"/> for SQL
    /// that names none.
    /// </param>
    /// <param name="afterCreate">
    /// The statements that the procedure that creates the table runs once the table is there:
    /// those that give it its constraints and indexes, and create the views of its validations.
    /// None when left out.
    /// </param>
    /// <param name="beforeDelete">
    /// The statements that the procedure that deletes the table runs first: those that drop the
    /// views of its validations, which read the table. None when left out.
    /// </param>
    public DataTransformationInternalDefinition(
        DataTransformation transformation,
        ISqlDialect dialect,
        EnvironmentValues values,
        IReadOnlyList<string>? afterCreate = null,
        IReadOnlyList<string>? beforeDelete = null)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(values);
        var id = transformation.Id;

        // A merge key column always has a value, and a text column of the key gets the size a key
        // can have, as it would in any table that is created.
        var ids = transformation.MergeKeyColumns.ToHashSet();
        var asGiven = new SqlTable
        {
            Name = OutputTableOf(id),
            Columns = transformation.Columns
                .Select(column => new SqlColumn
                {
                    Name = column.Name,
                    DataKind = column.DataKind,
                    IsNullable = column.IsNullable && !ids.Contains(column.Name),
                    MaxLength = column.MaxLength,
                    Precision = column.Precision,
                    Scale = column.Scale,
                })
                .ToArray(),
            KeyColumns = transformation.MergeKeyColumns,
        };

        // The table as a load sees it: the columns the input returns, matched on the merge key.
        var loaded = new SqlTable
        {
            Name = asGiven.Name,
            Columns = SqlColumnRules.Sized(asGiven, _ => null),
            KeyColumns = asGiven.KeyColumns,
        };
        Columns = loaded.Columns;
        MergeKeyColumns = loaded.KeyColumns;
        IdentityColumn = transformation.IdentityColumn is { } identity
            ? new SqlColumn { Name = identity, DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = true }
            : null;

        // With an identity key the table has that column before the others, and it is the key.
        OutputTable = IdentityColumn is null
            ? loaded
            : new SqlTable { Name = loaded.Name, Columns = [IdentityColumn, .. loaded.Columns], KeyColumns = [IdentityColumn.Name] };

        // The input was written by a user. Its view belongs to the engineer's role, so it reads
        // what that role may read, and the table is loaded from it as that role, so whatever
        // the input calls has the rights of that role and no others.
        InputView = new SqlView
        {
            Name = InputViewOf(id),
            Definition = values.Apply(transformation.FullSql.Trim()),
            Owner = AbcDwRoles.Engineer,
        };
        IncrementalView = transformation.IncrementalSql is { } incrementalSql
            ? new SqlView
            {
                Name = IncrementalViewOf(id),
                Definition = values.Apply(incrementalSql.Trim()),
                Owner = AbcDwRoles.Engineer,
            }
            : null;
        CreateProcedure = new SqlProcedure
        {
            Name = CreateProcedureOf(id),
            Definition = string.Join("\n", [CreateTableSql(loaded, IdentityColumn, dialect), .. Statements(afterCreate)]),
        };
        LoadProcedure = new SqlProcedure
        {
            Name = LoadProcedureOf(id),
            Definition = dialect.LoadSql(InputView.Name, loaded),
            RunsAs = AbcDwRoles.Engineer,
        };
        UpsertProcedure = IncrementalView is null
            ? null
            : new SqlProcedure
            {
                Name = UpsertProcedureOf(id),
                Definition = dialect.UpsertSql(IncrementalView.Name, loaded),
                RunsAs = AbcDwRoles.Engineer,
            };
        DeleteProcedure = new SqlProcedure
        {
            Name = DeleteProcedureOf(id),
            Definition = string.Join("\n", [.. Statements(beforeDelete), $"DROP TABLE IF EXISTS {dialect.Quote(OutputTable.Name)};"]),
        };
    }

    /// <summary>Statements as a procedure holds them: each on a line of its own, ended by a semicolon.</summary>
    private static IEnumerable<string> Statements(IReadOnlyList<string>? statements) =>
        (statements ?? []).Select(statement => statement.TrimEnd().EndsWith(';') ? statement.TrimEnd() : $"{statement.TrimEnd()};");

    /// <summary>
    /// The view whose SELECT statement is the transformation's input: its full query, which is
    /// its SQL with every tag of its incremental SQL left out.
    /// </summary>
    public SqlView InputView { get; }

    /// <summary>
    /// The view whose SELECT statement is the transformation's incremental query, or null for
    /// a transformation that is not refreshed incrementally. It returns the columns the input
    /// view returns, and may read the transformation's own table.
    /// </summary>
    /// <remarks>
    /// Because it may read the table, it is no part of what the procedures that create and
    /// delete the table do: it is dropped before the table is deleted and created once the
    /// table is there, by whatever registers, changes, or removes the transformation.
    /// </remarks>
    public SqlView? IncrementalView { get; }

    /// <summary>The procedure that creates the transformation's table.</summary>
    public SqlProcedure CreateProcedure { get; }

    /// <summary>
    /// The procedure that loads the transformation's table from its input view, as
    /// <see cref="ISqlDialect.LoadSql"/> describes.
    /// </summary>
    public SqlProcedure LoadProcedure { get; }

    /// <summary>
    /// The procedure that adds the rows of the incremental view to the transformation's table
    /// and changes the rows it has, as <see cref="ISqlDialect.UpsertSql"/> describes, and
    /// deletes none. Null for a transformation that is not refreshed incrementally.
    /// </summary>
    public SqlProcedure? UpsertProcedure { get; }

    /// <summary>The procedure that deletes the transformation's table.</summary>
    public SqlProcedure DeleteProcedure { get; }

    /// <summary>
    /// The table that holds the transformation's rows, as it is created. Without an identity
    /// key it has the columns of the definition, with the merge key as its key. With one it
    /// has the identity column before them, which is its key, and the merge key is kept unique.
    /// </summary>
    /// <remarks>
    /// A table that was given its identity key after it was created has that column where it
    /// was added, after the columns the table had then, and not before them.
    /// </remarks>
    public SqlTable OutputTable { get; }

    /// <summary>
    /// The columns the input returns, as the table has them: a column of the merge key always
    /// has a value, and a text column of it has the size a key can have. They are what is
    /// recorded of the transformation, and what a load writes.
    /// </summary>
    public IReadOnlyList<SqlColumn> Columns { get; }

    /// <summary>The merge key, which a load matches rows on. It is the table's key unless there is an identity key.</summary>
    public IReadOnlyList<SqlColumnName> MergeKeyColumns { get; }

    /// <summary>The identity key as a column of the table, or null for a transformation without one.</summary>
    public SqlColumn? IdentityColumn { get; }

    /// <summary>The input view of the transformation with the given ID.</summary>
    public static SqlObjectName InputViewOf(string id) => new(InputSchema, InputViewPrefix + id);

    /// <summary>The view of the incremental query of the transformation with the given ID, which it has when it is refreshed incrementally.</summary>
    public static SqlObjectName IncrementalViewOf(string id) => new(InputSchema, IncrementalViewPrefix + id);

    /// <summary>The procedure that creates the table of the transformation with the given ID.</summary>
    public static SqlObjectName CreateProcedureOf(string id) => new(InputSchema, $"up_create_{id}");

    /// <summary>The procedure that loads the table of the transformation with the given ID.</summary>
    public static SqlObjectName LoadProcedureOf(string id) => new(InputSchema, $"up_load_{id}");

    /// <summary>
    /// The procedure that adds and changes the rows of the table of the transformation with the
    /// given ID from its incremental view, which it has when it is refreshed incrementally.
    /// </summary>
    public static SqlObjectName UpsertProcedureOf(string id) => new(InputSchema, $"up_upsert_{id}");

    /// <summary>The procedure that deletes the table of the transformation with the given ID.</summary>
    public static SqlObjectName DeleteProcedureOf(string id) => new(InputSchema, $"up_delete_{id}");

    /// <summary>The table of the transformation with the given ID.</summary>
    public static SqlObjectName OutputTableOf(string id) => new(OutputSchema, id);

    /// <summary>
    /// The ID of the transformation whose input view or incremental view has the given name,
    /// or null when the name is that of neither.
    /// </summary>
    internal static string? IdOfInputView(SqlObjectName view) =>
        view.Schema != InputSchema ? null
        : view.Name.StartsWith(InputViewPrefix, StringComparison.Ordinal) ? view.Name[InputViewPrefix.Length..]
        : view.Name.StartsWith(IncrementalViewPrefix, StringComparison.Ordinal) ? view.Name[IncrementalViewPrefix.Length..]
        : null;

    /// <summary>
    /// The statement that creates a table with its columns and its key. Apart from how a
    /// column is written, every engine understands it as it is.
    /// </summary>
    /// <param name="table">The columns the input returns, with the merge key as their key.</param>
    /// <param name="identity">
    /// The identity key, or null for none. With one, it comes first and is the primary key,
    /// and the merge key is unique by a constraint the database names.
    /// </param>
    /// <param name="dialect">The pieces of SQL text of the database engine.</param>
    private static string CreateTableSql(SqlTable table, SqlColumn? identity, ISqlDialect dialect)
    {
        var indexed = SqlColumnRules.IndexedColumns(table);
        var columns = table.Columns.Select(column => dialect.ColumnSql(
            column, table.KeyColumns.Contains(column.Name), indexed.Contains(column.Name)));
        var mergeKey = string.Join(", ", table.KeyColumns.Select(dialect.Quote));
        return identity is null
            ? $"CREATE TABLE {dialect.Quote(table.Name)} ({string.Join(", ", columns)}, PRIMARY KEY ({mergeKey}));"
            : $"CREATE TABLE {dialect.Quote(table.Name)} (" +
              $"{dialect.ColumnSql(identity, isKey: true, isIndexed: true)}, {string.Join(", ", columns)}, " +
              $"PRIMARY KEY ({dialect.Quote(identity.Name)}), UNIQUE ({mergeKey}));";
    }
}
