namespace AbcDw;

/// <summary>
/// The six SQL objects a transformation is in the database, worked out from its definition:
/// the view that is its input, the procedures that create, load, and delete its table, the
/// table itself, and the function that validates it.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here is written by hand. The names follow from the transformation's ID alone, and
/// what each object is follows from the <see cref="DataTransformation"/>, so the two cannot
/// say different things. What the objects are is also what the database is compared with to
/// tell whether it still agrees with what was registered.
/// </para>
/// <para>
/// The table is the one of the six that others depend on: downstream transformations read
/// it, not the procedure that loads it.
/// </para>
/// </remarks>
public sealed class DataTransformationInternalDefinition
{
    /// <summary>The schema that holds every transformation's input view and its three procedures.</summary>
    public const string InputSchema = "transform";

    /// <summary>The schema that holds every transformation's table and its validation function.</summary>
    public const string OutputSchema = "warehouse";

    private const string InputViewPrefix = "v_input_";

    /// <summary>What the name of every validation function starts with. No transformation ID can start with it.</summary>
    internal const string ValidateFunctionPrefix = "fn_validate_";

    /// <summary>
    /// What a validation function returns: one row for each rule the transformation's table
    /// breaks, and no rows when it breaks none.
    /// </summary>
    /// <remarks>
    /// <c>rule</c> is a short name for the rule, <c>message</c> says what is wrong in a
    /// sentence, and <c>row_count</c> is how many rows break the rule, or null when that does
    /// not apply.
    /// </remarks>
    public static IReadOnlyList<SqlColumn> ValidationColumns { get; } =
    [
        new SqlColumn { Name = new("rule"), DataKind = SqlDataKind.String },
        new SqlColumn { Name = new("message"), DataKind = SqlDataKind.String },
        new SqlColumn { Name = new("row_count"), DataKind = SqlDataKind.Int64 },
    ];

    /// <param name="transformation">The definition. It passes <see cref="DataTransformation.Check"/>.</param>
    /// <param name="dialect">The pieces of SQL text of the database engine the objects are for.</param>
    public DataTransformationInternalDefinition(DataTransformation transformation, ISqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        ArgumentNullException.ThrowIfNull(dialect);
        var id = transformation.Id;

        // An ID column always has a value, and a text column of the key gets the size a key
        // can have, as it would in any table that is created.
        var ids = transformation.IdColumns.ToHashSet();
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
            KeyColumns = transformation.IdColumns,
        };
        OutputTable = new SqlTable
        {
            Name = asGiven.Name,
            Columns = SqlColumnRules.Sized(asGiven, _ => null),
            KeyColumns = asGiven.KeyColumns,
        };

        InputView = new SqlView { Name = InputViewOf(id), Definition = transformation.InputSql.Trim() };
        CreateProcedure = new SqlProcedure
        {
            Name = CreateProcedureOf(id),
            Definition = CreateTableSql(OutputTable, dialect),
        };
        LoadProcedure = new SqlProcedure
        {
            Name = LoadProcedureOf(id),
            Definition = dialect.LoadSql(InputView.Name, OutputTable),
        };
        DeleteProcedure = new SqlProcedure
        {
            Name = DeleteProcedureOf(id),
            Definition = $"DROP TABLE IF EXISTS {dialect.Quote(OutputTable.Name)};",
        };

        // What holds for every transformation, such as that each row has its ID, is checked by
        // the load and kept by the table. So the function that is generated finds nothing
        // wrong: it is where rules of a transformation's own will go. The casts give its
        // columns their types on every engine.
        ValidateFunction = new SqlFunction
        {
            Name = ValidateFunctionOf(id),
            ReturnColumns = ValidationColumns,
            Definition =
                $"SELECT CAST(NULL AS varchar(200)) AS {dialect.Quote(ValidationColumns[0].Name)}, " +
                $"CAST(NULL AS varchar(2000)) AS {dialect.Quote(ValidationColumns[1].Name)}, " +
                $"CAST(NULL AS bigint) AS {dialect.Quote(ValidationColumns[2].Name)} WHERE 1 = 0",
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
    /// definition, with the ID columns as its key.
    /// </summary>
    public SqlTable OutputTable { get; }

    /// <summary>The function that validates the transformation's table, which returns <see cref="ValidationColumns"/>.</summary>
    public SqlFunction ValidateFunction { get; }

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

    /// <summary>The validation function of the transformation with the given ID.</summary>
    public static SqlObjectName ValidateFunctionOf(string id) => new(OutputSchema, ValidateFunctionPrefix + id);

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
