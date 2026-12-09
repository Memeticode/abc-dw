namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What the contract tests of transformations and of refreshing them share: a dataset of
/// orders for an input to read, and a transformation over it.
/// </summary>
public abstract class TransformationContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    protected DataTransformationController Transformations => new(Controller);

    protected DataSourceController Sources => new(Controller);

    protected ISqlDialect Dialect => Controller.Dialect;

    protected static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";

    protected static SqlColumn Column(
        string name, SqlDataKind kind, bool isNullable = true, int? maxLength = null, int? precision = null, int? scale = null) =>
        new() { Name = new(name), DataKind = kind, IsNullable = isNullable, MaxLength = maxLength, Precision = precision, Scale = scale };

    /// <summary>
    /// Adds rows to a table of the database these tests use, which for some classes is not
    /// the one the fixture's own helpers reach.
    /// </summary>
    protected Task InsertRowsAsync(SqlObjectName table, IReadOnlyList<string> columns, params object?[][] rows) =>
        Controller.ExecuteAsync(
            new InsertRowsCommand(table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    /// <summary>The orders an outside system holds, and the dataset they are registered as.</summary>
    /// <param name="Table">The table of the outside system, which no input may read.</param>
    /// <param name="Dataset">The view of the dataset, which an input reads.</param>
    protected sealed record Orders(DataSource Source, SqlObjectName Table, SqlObjectName Dataset);

    /// <summary>
    /// A data source with one dataset, <c>orders</c>, over a table of three orders in a schema
    /// of its own that stands for an outside system.
    /// </summary>
    protected async Task<Orders> CreateOrdersAsync()
    {
        var source = new DataSource { Id = Unique("erp") };
        await Sources.CreateAsync(source);
        var schema = Unique("landed");
        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                Column("order_id", SqlDataKind.Int64, isNullable: false),
                Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40),
                Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2),
                Column("ordered_on", SqlDataKind.Date),
            ],
            KeyColumns = [new("order_id")],
        }));
        await InsertRowsAsync(
            table,
            ["order_id", "customer", "amount", "ordered_on"],
            [1L, "acme", 10.5m, new DateOnly(2026, 1, 2)],
            [2L, "globex", 20m, new DateOnly(2026, 1, 3)],
            [3L, "acme", null, new DateOnly(2026, 1, 4)]);
        await Sources.RegisterAsync(
            source.Id,
            "orders",
            table,
            new[] { "order_id", "customer", "amount", "ordered_on" }
                .Select(column => new SourceDatasetColumnChoice(new SqlColumnName(column), new SqlColumnName(column)))
                .ToArray());
        return new Orders(source, table, SourceDataset.RelationOf(source.Id, "orders"));
    }

    /// <summary>The SQL of a transformation that keeps three columns of the orders.</summary>
    protected string SalesSql(Orders orders) => $"SELECT order_id, customer, amount FROM {Dialect.Quote(orders.Dataset)}";

    /// <summary>The definition of a transformation that keeps three columns of the orders, one row for each order.</summary>
    protected DataTransformation Sales(Orders orders, string? id = null) => new()
    {
        Id = id ?? Unique("sales"),
        InputSql = SalesSql(orders),
        Columns =
        [
            Column("order_id", SqlDataKind.Int64),
            Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40),
            Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2),
        ],
        IdColumns = [new("order_id")],
    };

    /// <summary>A definition as it is to be after a change: the same but for what is given.</summary>
    protected static DataTransformation Changed(
        DataTransformation transformation, string? sql = null, IReadOnlyList<SqlColumn>? columns = null, string? id = null) => new()
    {
        Id = id ?? transformation.Id,
        Name = transformation.Name,
        Description = transformation.Description,
        InputSql = sql ?? transformation.InputSql,
        Columns = columns ?? transformation.Columns,
        IdColumns = transformation.IdColumns,
    };

    protected async Task<(Orders Orders, DataTransformation Sales)> RegisterSalesAsync()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        await Transformations.RegisterAsync(sales);
        return (orders, sales);
    }

    /// <summary>
    /// The definition of a transformation that adds up the amounts of each customer in the
    /// table of another, which is registered already.
    /// </summary>
    protected async Task<DataTransformation> ActivityAsync(DataTransformation sales)
    {
        var published = Dialect.Quote(DataTransformationInternalDefinition.OutputTableOf(sales.Id));
        var sql = $"SELECT customer, SUM(amount) AS total FROM {published} GROUP BY customer";
        return new DataTransformation
        {
            Id = Unique("activity"),
            InputSql = sql,
            Columns = (await Transformations.InspectAsync(sql)).Columns,
            IdColumns = [new("customer")],
        };
    }

    protected async Task<DataTransformation> RegisterActivityAsync(DataTransformation sales)
    {
        var activity = await ActivityAsync(sales);
        await Transformations.RegisterAsync(activity);
        return activity;
    }

    /// <summary>
    /// Registers a transformation whose input is the given SQL, which reads the tables of
    /// transformations that are registered already, with the columns the database says the
    /// SQL returns.
    /// </summary>
    /// <param name="prefix">What the ID starts with. The rest makes it one no other test uses.</param>
    /// <param name="sql">The SELECT statement.</param>
    /// <param name="idColumn">The column that tells one row from another.</param>
    protected async Task<DataTransformation> RegisterOverAsync(string prefix, string sql, string idColumn)
    {
        var transformation = new DataTransformation
        {
            Id = Unique(prefix),
            InputSql = sql,
            Columns = (await Transformations.InspectAsync(sql)).Columns,
            IdColumns = [new(idColumn)],
        };
        await Transformations.RegisterAsync(transformation);
        return transformation;
    }

    /// <summary>The table a transformation publishes, as its name is written in SQL.</summary>
    protected string Published(DataTransformation transformation) =>
        Dialect.Quote(DataTransformationInternalDefinition.OutputTableOf(transformation.Id));
}
