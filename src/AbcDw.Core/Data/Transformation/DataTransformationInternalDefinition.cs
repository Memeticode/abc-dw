namespace AbcDw;

/// <summary>
/// The five SQL objects a transformation is in the database, worked out from its definition:
/// the view that is its input, the procedures that create, load, and delete its table, and
/// the table itself.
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

    /// <param name="transformation">The definition. It passes <see cref="DataTransformation.Check"/>.</param>
    /// <param name="dialect">The pieces of SQL text of the database engine the objects are for.</param>
    public DataTransformationInternalDefinition(DataTransformation transformation, ISqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        ArgumentNullException.ThrowIfNull(dialect);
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
        OutputTable = new SqlTable
        {
            Name = asGiven.Name,
            Columns = SqlColumnRules.Sized(asGiven, _ => null),
            KeyColumns = asGiven.KeyColumns,
        };

        // The input was written by a user. Its view belongs to the engineer's role, so it reads
        // what that role may read, and the table is loaded from it as that role, so whatever
        // the input calls has the rights of that role and no others.
        InputView = new SqlView
        {
            Name = InputViewOf(id),
            Definition = transformation.InputSql.Trim(),
            Owner = AbcDwRoles.Engineer,
        };
        CreateProcedure = new SqlProcedure
        {
            Name = CreateProcedureOf(id),
            Definition = CreateTableSql(OutputTable, dialect),
        };
        LoadProcedure = new SqlProcedure
        {
            Name = LoadProcedureOf(id),
            Definition = dialect.LoadSql(InputView.Name, OutputTable),
            RunsAs = AbcDwRoles.Engineer,
        };
        DeleteProcedure = new SqlProcedure
        {
            Name = DeleteProcedureOf(id),
            Definition = $"DROP TABLE IF EXISTS {dialect.Quote(OutputTable.Name)};",
        };
    }

    /// <summary>The view whose SELECT statement is the transformation's input.</summary>
    public SqlView InputView { get; }

    /// <summary>The procedure that creates the transformation's table.</summary>
    public SqlProcedure CreateProcedure { get; }

    /// <summary>
    /// The procedure that loads the transformation's table from its input view, as
    /// <see cref="ISqlDialect.LoadSql"/> describes.
    /// </summary>
    public SqlProcedure LoadProcedure { get; }

    /// <summary>The procedure that deletes the transformation's table.</summary>
    public SqlProcedure DeleteProcedure { get; }

    /// <summary>
    /// The table that holds the transformation's rows, as it is created: the columns of the
    /// definition, with the merge key columns as its key.
    /// </summary>
    public SqlTable OutputTable { get; }

    /// <summary>The input view of the transformation with the given ID.</summary>
    public static SqlObjectName InputViewOf(string id) => new(InputSchema, InputViewPrefix + id);

    /// <summary>The procedure that creates the table of the transformation with the given ID.</summary>
    public static SqlObjectName CreateProcedureOf(string id) => new(InputSchema, $"up_create_{id}");

    /// <summary>The procedure that loads the table of the transformation with the given ID.</summary>
    public static SqlObjectName LoadProcedureOf(string id) => new(InputSchema, $"up_load_{id}");

    /// <summary>The procedure that deletes the table of the transformation with the given ID.</summary>
    public static SqlObjectName DeleteProcedureOf(string id) => new(InputSchema, $"up_delete_{id}");

    /// <summary>The table of the transformation with the given ID.</summary>
    public static SqlObjectName OutputTableOf(string id) => new(OutputSchema, id);

    /// <summary>
    /// The ID of the transformation whose input view has the given name, or null when the
    /// name is not that of an input view.
    /// </summary>
    internal static string? IdOfInputView(SqlObjectName view) =>
        view.Schema == InputSchema && view.Name.StartsWith(InputViewPrefix, StringComparison.Ordinal)
            ? view.Name[InputViewPrefix.Length..]
            : null;

    /// <summary>
    /// The statement that creates a table with its columns and its key. Apart from how a
    /// column is written, every engine understands it as it is.
    /// </summary>
    private static string CreateTableSql(SqlTable table, ISqlDialect dialect)
    {
        var indexed = SqlColumnRules.IndexedColumns(table);
        var columns = table.Columns.Select(column => dialect.ColumnSql(
            column, table.KeyColumns.Contains(column.Name), indexed.Contains(column.Name)));
        return
            $"CREATE TABLE {dialect.Quote(table.Name)} ({string.Join(", ", columns)}, " +
            $"PRIMARY KEY ({string.Join(", ", table.KeyColumns.Select(dialect.Quote))}));";
    }
}
