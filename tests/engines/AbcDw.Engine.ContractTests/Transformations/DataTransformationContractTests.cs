using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Transformations: what the database makes of SQL that is to be an input, registering a
/// transformation, which is a record and six SQL objects, removing it, and telling when the
/// database no longer agrees with what was registered.
/// </summary>
public abstract class DataTransformationContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private DataTransformationController Transformations => new(Controller);

    private DataSourceController Sources => new(Controller);

    private ISqlDialect Dialect => Controller.Dialect;

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";

    private static SqlColumn Column(
        string name, SqlDataKind kind, bool isNullable = true, int? maxLength = null, int? precision = null, int? scale = null) =>
        new() { Name = new(name), DataKind = kind, IsNullable = isNullable, MaxLength = maxLength, Precision = precision, Scale = scale };

    /// <summary>The orders an outside system holds, and the dataset they are registered as.</summary>
    /// <param name="Table">The table of the outside system, which no input may read.</param>
    /// <param name="Dataset">The view of the dataset, which an input reads.</param>
    private sealed record Orders(DataSource Source, SqlObjectName Table, SqlObjectName Dataset);

    /// <summary>
    /// A data source with one dataset, <c>orders</c>, over a table of three orders in a schema
    /// of its own that stands for an outside system.
    /// </summary>
    private async Task<Orders> CreateOrdersAsync()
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
        await Engine.InsertRowsAsync(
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
    private string SalesSql(Orders orders) => $"SELECT order_id, customer, amount FROM {Dialect.Quote(orders.Dataset)}";

    /// <summary>The definition of a transformation that keeps three columns of the orders, one row for each order.</summary>
    private DataTransformation Sales(Orders orders, string? id = null) => new()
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

    private async Task<(Orders Orders, DataTransformation Sales)> RegisterSalesAsync()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        await Transformations.RegisterAsync(sales);
        return (orders, sales);
    }

    /// <summary>The six objects of a transformation, each with its kind, in the order they are named in the README.</summary>
    private static (SqlObjectName Name, SqlObjectKind Kind)[] ObjectsOf(string id) =>
    [
        (DataTransformationInternalDefinition.InputViewOf(id), SqlObjectKind.View),
        (DataTransformationInternalDefinition.CreateProcedureOf(id), SqlObjectKind.Procedure),
        (DataTransformationInternalDefinition.LoadProcedureOf(id), SqlObjectKind.Procedure),
        (DataTransformationInternalDefinition.DeleteProcedureOf(id), SqlObjectKind.Procedure),
        (DataTransformationInternalDefinition.OutputTableOf(id), SqlObjectKind.Table),
        (DataTransformationInternalDefinition.ValidateFunctionOf(id), SqlObjectKind.Function),
    ];

    private async Task<bool[]> ExistAsync(string id)
    {
        var exist = new List<bool>();
        foreach (var (name, kind) in ObjectsOf(id))
        {
            exist.Add(await Controller.QueryAsync(new ObjectExistsQuery(name, kind)));
        }

        return exist.ToArray();
    }

    private static readonly bool[] AllSix = [true, true, true, true, true, true];

    private static readonly bool[] NoneOfTheSix = [false, false, false, false, false, false];

    private async Task<string[]> DescribeAsync(BatchCommand plan)
    {
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        return preview.Steps.Select(step => step.Description).ToArray();
    }

    [Fact]
    public async Task NothingCanBeDoneWithTransformationsUntilTheDatabaseIsSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var transformations = new DataTransformationController(empty);
        var sales = new DataTransformation
        {
            Id = "sales",
            InputSql = "SELECT 1 AS order_id",
            Columns = [Column("order_id", SqlDataKind.Int32)],
            IdColumns = [new("order_id")],
        };

        var refusals = new[]
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.ListAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetDependenciesAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.InspectAsync(sales.InputSql)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.RegisterAsync(sales)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.RemoveAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetProblemsAsync("sales")),
        };

        Assert.All(refusals, refusal => Assert.Equal("table 'transformation_registry.transformation'", refusal.Missing));

        // Nothing was created on the way, and once the database is set up a transformation can be registered.
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery("transformation_registry")));
        await new AbcDwDatabase(empty).SetUpAsync();
        Assert.Empty(await transformations.ListAsync());
        await transformations.RegisterAsync(sales);
        Assert.Equal(["sales"], (await transformations.ListAsync()).Select(each => each.Id));
        Assert.Empty(await transformations.GetProblemsAsync("sales"));
    }

    // Looking at SQL before it is registered

    [Fact]
    public async Task InspectingSaysWhatTheSqlReturnsAndWhatItReads()
    {
        var orders = await CreateOrdersAsync();

        var inspection = await Transformations.InspectAsync(
            $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)} WHERE amount > 1;");

        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], ColumnNames(inspection.Columns));
        Assert.Equal(
            [SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date], DataKinds(inspection.Columns));

        // The sizes of the columns that are passed on as they are come with them.
        Assert.Equal([null, 40, null, null], inspection.Columns.Select(column => column.MaxLength));
        Assert.Equal([null, null, 12, null], inspection.Columns.Select(column => column.Precision));
        Assert.Equal([null, null, 2, null], inspection.Columns.Select(column => column.Scale));

        var read = Assert.Single(inspection.Dependencies);
        Assert.Equal(DataTransformationDependencyKind.SourceDataset, read.Kind);
        Assert.Equal(orders.Dataset, read.Relation);
        Assert.Equal((orders.Source.Id, "orders"), (read.SourceId, read.Id));
    }

    [Fact]
    public async Task InspectingLeavesNothingBehind()
    {
        var orders = await CreateOrdersAsync();

        await Transformations.InspectAsync(SalesSql(orders));

        var relations = await Controller.QueryAsync(new GetRelationsQuery());
        Assert.DoesNotContain(relations, relation => relation.Name.Name.StartsWith("v_inspect_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnInputCanReadADatasetAReferenceAndTheTableOfATransformation()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var customers = new ReferenceData
        {
            Id = Unique("cust"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(customers);
        var published = DataTransformationInternalDefinition.OutputTableOf(sales.Id);

        var inspection = await Transformations.InspectAsync(
            $"""
            SELECT o.order_id, c.region, s.amount, h.customer AS was
            FROM {Dialect.Quote(orders.Dataset)} o
            JOIN {Dialect.Quote(customers.Table)} c ON c.customer = o.customer
            JOIN {Dialect.Quote(customers.AuditTable)} h ON h.customer = o.customer
            JOIN {Dialect.Quote(published)} s ON s.order_id = o.order_id
            """);

        Assert.Equal(
            [
                (DataTransformationDependencyKind.Reference, customers.Table, customers.Id),
                (DataTransformationDependencyKind.Reference, customers.AuditTable, customers.Id),
                (DataTransformationDependencyKind.SourceDataset, orders.Dataset, "orders"),
                (DataTransformationDependencyKind.Transformation, published, sales.Id),
            ],
            inspection.Dependencies.Select(read => (read.Kind, read.Relation, read.Id)));
    }

    [Fact]
    public async Task SqlThatIsNotValidIsRefusedWithTheReasonTheDatabaseGives()
    {
        var orders = await CreateOrdersAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT no_such_column FROM {Dialect.Quote(orders.Dataset)}"));

        Assert.StartsWith("The query is not valid: ", refusal.Message);
        Assert.Contains("no_such_column", refusal.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    public async Task ThereMustBeSqlToLookAt(string sql)
    {
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.InspectAsync(sql));

        Assert.Equal("There is no SQL to look at.", refusal.Message);
    }

    [Fact]
    public async Task SqlThatReadsSomethingThatIsNotManagedIsRefused()
    {
        var orders = await CreateOrdersAsync();
        var other = new SqlObjectName(orders.Table.Schema, "returns");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(other)));

        var one = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT order_id FROM {Dialect.Quote(orders.Table)}"));
        var two = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.InspectAsync(
            $"""
            SELECT d.order_id
            FROM {Dialect.Quote(orders.Dataset)} d
            JOIN {Dialect.Quote(orders.Table)} o ON o.order_id = d.order_id
            JOIN {Dialect.Quote(other)} r ON r.order_id = d.order_id
            """));

        Assert.Equal(
            $"The input reads {Label(orders.Table)}, which is not a registered dataset, a reference, or the table " +
            "of a transformation. An input can read nothing else.",
            one.Message);
        Assert.Equal(
            $"The input reads {Label(orders.Table)}, {Label(other)}, which are not a registered dataset, a " +
            "reference, or the table of a transformation. An input can read nothing else.",
            two.Message);
    }

    // A table of the warehouse that no transformation publishes, a view in the schema of a
    // data source that is no dataset, and a table that AbcDw keeps for itself.
    [Fact]
    public async Task WhatIsInASchemaOfAbcDwsOwnButIsNotManagedIsRefusedToo()
    {
        var orders = await CreateOrdersAsync();
        var stray = new SqlObjectName("warehouse", Unique("stray"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(stray)));
        var unregistered = new SqlObjectName(orders.Source.Schema, "not_a_dataset");
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = unregistered,
            Definition = $"SELECT order_id FROM {Dialect.Quote(orders.Table)}",
        }));
        var registry = new SqlObjectName("data_source_registry", "dataset");

        foreach (var relation in new[] { stray, unregistered, registry })
        {
            var column = relation == registry ? "id" : "order_id";
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Transformations.InspectAsync($"SELECT {column} FROM {Dialect.Quote(relation)}"));

            Assert.StartsWith($"The input reads {Label(relation)}, which is not a registered dataset", refusal.Message);
        }
    }

    [Fact]
    public async Task SqlThatHoldsMoreThanOneStatementIsRefusedAndNoneOfItIsRun()
    {
        var orders = await CreateOrdersAsync();
        var victim = new SqlObjectName(orders.Table.Schema, "victim");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(victim)));
        var sql = $"{SalesSql(orders)}; DROP TABLE {Dialect.Quote(victim)}";

        await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.InspectAsync(sql));
        var transformation = Sales(orders);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(new DataTransformation
        {
            Id = transformation.Id,
            InputSql = sql,
            Columns = transformation.Columns,
            IdColumns = transformation.IdColumns,
        }));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(victim, SqlObjectKind.Table)));
        Assert.Equal(NoneOfTheSix, await ExistAsync(transformation.Id));
        Assert.Null(await Transformations.GetAsync(transformation.Id));
    }

    [Fact]
    public async Task SqlWhoseColumnsCannotBeUsedIsRefused()
    {
        var orders = await CreateOrdersAsync();
        var odd = new SqlObjectName(orders.Table.Schema, "odd");
        await Engine.CreateTableWithUnsupportedColumnAsync(odd);
        var dataset = Dialect.Quote(orders.Dataset);

        var unnamed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT order_id, amount * 2 FROM {dataset}"));
        var repeated = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.InspectAsync($"SELECT order_id, amount AS order_id FROM {dataset}"));
        var untyped = await Assert.ThrowsAsync<NotSupportedException>(
            () => Transformations.InspectAsync($"SELECT id, outline FROM {Dialect.Quote(odd)}"));

        Assert.StartsWith("The query is not valid: ", unnamed.Message);
        Assert.Equal("The query is not valid: it returns more than one column named 'order_id'.", repeated.Message);
        Assert.Contains("Query column 'outline'", untyped.Message);
    }

    // Registering

    [Fact]
    public async Task RegisteringCreatesTheSixObjectsAndRecordsTheDefinition()
    {
        var (orders, sales) = await RegisterSalesAsync();

        Assert.Equal(AllSix, await ExistAsync(sales.Id));

        var read = await Transformations.GetAsync(sales.Id);
        Assert.NotNull(read);
        Assert.Equal(sales.Id, read.Id);
        Assert.Null(read.Name);
        Assert.Null(read.Description);
        Assert.Equal(sales.Id, read.Label);
        Assert.Equal(SalesSql(orders), read.InputSql);
        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(read.Columns));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal], DataKinds(read.Columns));
        Assert.Equal([null, 40, null], read.Columns.Select(column => column.MaxLength));
        Assert.Equal([null, null, 12], read.Columns.Select(column => column.Precision));
        Assert.Equal([null, null, 2], read.Columns.Select(column => column.Scale));
        Assert.Equal(["order_id"], read.IdColumns.Select(column => column.Name));
        Assert.Equal(DataTransformationLoadStrategy.KeyedUpsert, read.LoadStrategy);
        Assert.Equal(1, read.Revision);

        // An ID column always has a value, whatever the definition said.
        Assert.Equal([false, false, true], read.Columns.Select(column => column.IsNullable));

        var listed = await Transformations.ListAsync();
        Assert.Contains(new DataTransformationSummary(sales.Id, null, null, 1), listed);
        Assert.Equal(listed.Select(each => each.Id).Order(StringComparer.Ordinal), listed.Select(each => each.Id));

        var dependency = Assert.Single(await Transformations.GetDependenciesAsync(sales.Id));
        Assert.Equal((DataTransformationDependencyKind.SourceDataset, orders.Dataset), (dependency.Kind, dependency.Relation));

        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task TheTableIsCreatedWithTheRegisteredColumnsAndKeyAndHoldsNoRows()
    {
        var (_, sales) = await RegisterSalesAsync();
        var name = DataTransformationInternalDefinition.OutputTableOf(sales.Id);

        var table = await Controller.QueryAsync(new GetTableQuery(name));

        Assert.NotNull(table);
        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(table.Columns));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal], DataKinds(table.Columns));
        Assert.Equal([false, false, true], table.Columns.Select(column => column.IsNullable));
        Assert.Equal([null, 40, null], table.Columns.Select(column => column.MaxLength));
        Assert.Equal((12, 2), (table.Columns[2].Precision, table.Columns[2].Scale));
        Assert.Equal(["order_id"], table.KeyColumns.Select(key => key.Name));
        Assert.Empty(await RowsAsync(name, "order_id"));
    }

    [Fact]
    public async Task TheNameAndTheDescriptionAreKeptAndOnesThatSayNothingAreNot()
    {
        var orders = await CreateOrdersAsync();
        var named = Sales(orders);
        var blank = Sales(orders);
        await Transformations.RegisterAsync(new DataTransformation
        {
            Id = named.Id,
            Name = "  Sales orders ",
            Description = "One row for each order.",
            InputSql = named.InputSql,
            Columns = named.Columns,
            IdColumns = named.IdColumns,
        });
        await Transformations.RegisterAsync(new DataTransformation
        {
            Id = blank.Id,
            Name = "   ",
            Description = "",
            InputSql = blank.InputSql,
            Columns = blank.Columns,
            IdColumns = blank.IdColumns,
        });

        var first = await Transformations.GetAsync(named.Id);
        var second = await Transformations.GetAsync(blank.Id);

        Assert.Equal(("Sales orders", "One row for each order.", "Sales orders"), (first!.Name, first.Description, first.Label));
        Assert.Equal((null, null, blank.Id), (second!.Name, second.Description, second.Label));
        Assert.Contains(
            new DataTransformationSummary(named.Id, "Sales orders", "One row for each order.", 1),
            await Transformations.ListAsync());
    }

    [Fact]
    public async Task ATextIdColumnIsRegisteredWithTheSizeItsKeyHas()
    {
        var orders = await CreateOrdersAsync();
        var byCustomer = new DataTransformation
        {
            Id = Unique("customers"),
            InputSql = $"SELECT customer, COUNT(*) AS orders FROM {Dialect.Quote(orders.Dataset)} GROUP BY customer",
            Columns = [Column("customer", SqlDataKind.String), Column("orders", (await CountKindAsync(orders)))],
            IdColumns = [new("customer")],
        };

        await Transformations.RegisterAsync(byCustomer);

        var read = await Transformations.GetAsync(byCustomer.Id);
        Assert.Equal([SqlColumnRules.MaxIndexedLength, null], read!.Columns.Select(column => column.MaxLength));
        Assert.Equal([false, true], read.Columns.Select(column => column.IsNullable));
        Assert.Empty(await Transformations.GetProblemsAsync(byCustomer.Id));
    }

    /// <summary>The kind of number the engine counts rows with, which is not the same on every engine.</summary>
    private async Task<SqlDataKind> CountKindAsync(Orders orders)
    {
        var counted = await Transformations.InspectAsync(
            $"SELECT customer, COUNT(*) AS orders FROM {Dialect.Quote(orders.Dataset)} GROUP BY customer");
        return counted.Columns[1].DataKind;
    }

    [Fact]
    public async Task RegistrationIsPreviewedAndThePreviewLeavesNothingBehind()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);

        var steps = await DescribeAsync(await Transformations.PlanRegisterAsync(sales));

        Assert.Equal(
            [
                $"Create or replace view transform.v_input_{sales.Id}",
                "Insert 1 row into table transformation_registry.transformation",
                "Insert 1 row into table transformation_registry.transformation_revision",
                "Insert 3 rows into table transformation_registry.transformation_column",
                "Insert 1 row into table transformation_registry.transformation_dependency",
                $"Create or replace procedure transform.up_create_{sales.Id}",
                $"Create or replace procedure transform.up_load_{sales.Id}",
                $"Create or replace procedure transform.up_delete_{sales.Id}",
                $"Run procedure transform.up_create_{sales.Id}",
                $"Create or replace function warehouse.fn_validate_{sales.Id}",
            ],
            steps);
        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.DoesNotContain(await Transformations.ListAsync(), each => each.Id == sales.Id);
    }

    [Fact]
    public async Task ATransformationCannotBeRegisteredTwice()
    {
        var (_, sales) = await RegisterSalesAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(sales));

        Assert.Equal($"Transformation '{sales.Id}' is already registered.", refusal.Message);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sales")]
    [InlineData("sales-orders")]
    [InlineData("fn_validate_sales")]
    public async Task AnIdThatBreaksTheRulesIsRefused(string id)
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(Sales(orders, id)));
        await Assert.ThrowsAsync<ArgumentException>(() => Transformations.GetAsync(id));
        await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RemoveAsync(id));
    }

    /// <summary>Something that is not a transformation's and has a name one of a transformation's objects would have.</summary>
    public enum Taken
    {
        Table,
        ViewWhereTheTableWouldBe,
        View,
        Procedure,
        Function,
    }

    [Theory]
    [InlineData(Taken.Table)]
    [InlineData(Taken.ViewWhereTheTableWouldBe)]
    [InlineData(Taken.View)]
    [InlineData(Taken.Procedure)]
    [InlineData(Taken.Function)]
    public async Task ANameThatIsTakenIsRefusedAndWhatHasItIsLeftAsItIs(Taken taken)
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        var select = $"SELECT order_id FROM {Dialect.Quote(orders.Table)}";
        SqlObjectName name;
        SqlObjectKind kind;
        switch (taken)
        {
            case Taken.Table:
                (name, kind) = (DataTransformationInternalDefinition.OutputTableOf(sales.Id), SqlObjectKind.Table);
                await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(name)));
                await Engine.InsertRowsAsync(name, ["order_id"], [7L]);
                break;
            case Taken.ViewWhereTheTableWouldBe:
                (name, kind) = (DataTransformationInternalDefinition.OutputTableOf(sales.Id), SqlObjectKind.View);
                await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView { Name = name, Definition = select }));
                break;
            case Taken.View:
                (name, kind) = (DataTransformationInternalDefinition.InputViewOf(sales.Id), SqlObjectKind.View);
                await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView { Name = name, Definition = select }));
                break;
            case Taken.Procedure:
                (name, kind) = (DataTransformationInternalDefinition.LoadProcedureOf(sales.Id), SqlObjectKind.Procedure);
                await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(
                    new SqlProcedure { Name = name, Definition = $"DELETE FROM {Dialect.Quote(orders.Table)} WHERE order_id < 0;" }));
                break;
            default:
                (name, kind) = (DataTransformationInternalDefinition.ValidateFunctionOf(sales.Id), SqlObjectKind.Function);
                await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(
                    new SqlFunction { Name = name, ReturnKind = SqlDataKind.Int64, Definition = "SELECT CAST(42 AS bigint)" }));
                break;
        }

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(sales));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be registered because {Label(name)} already exists and is not part " +
            "of a transformation.",
            refusal.Message);
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(name, kind)));
        foreach (var (other, otherKind) in ObjectsOf(sales.Id).Where(each => each.Name != name))
        {
            Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(other, otherKind)), $"{Label(other)} was made.");
        }

        if (taken is Taken.Table)
        {
            Assert.Equal(new object?[][] { [7L] }, await RowsAsync(name, "order_id"));
        }
    }

    [Fact]
    public async Task ColumnsThatAreNotTheOnesTheSqlReturnsAreRefused()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        DataTransformation With(params SqlColumn[] columns) => new()
        {
            Id = sales.Id,
            InputSql = sales.InputSql,
            Columns = columns,
            IdColumns = sales.IdColumns,
        };

        var missing = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.RegisterAsync(With(sales.Columns[0], sales.Columns[1])));
        var reordered = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.RegisterAsync(With(sales.Columns[0], sales.Columns[2], sales.Columns[1])));
        var renamed = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(
            With(sales.Columns[0], sales.Columns[1], Column("total", SqlDataKind.Decimal))));
        var retyped = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(
            With(sales.Columns[0], sales.Columns[1], Column("amount", SqlDataKind.Int32))));

        var expected =
            $"The columns of transformation '{sales.Id}' must be the ones its SQL returns, in the same order: " +
            "order_id, customer, amount.";
        Assert.Equal(expected, missing.Message);
        Assert.Equal(expected, reordered.Message);
        Assert.Equal(expected, renamed.Message);
        Assert.Equal(
            $"Column 'amount' of transformation '{sales.Id}' is given as Int32, but its SQL returns Decimal values.",
            retyped.Message);
        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task SqlThatReadsSomethingThatIsNotManagedCannotBeRegistered()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(new DataTransformation
        {
            Id = sales.Id,
            InputSql = $"SELECT order_id, customer, amount FROM {Dialect.Quote(orders.Table)}",
            Columns = sales.Columns,
            IdColumns = sales.IdColumns,
        }));

        Assert.StartsWith($"The input reads {Label(orders.Table)}, which is not a registered dataset", refusal.Message);
        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    // Every engine refuses to make a procedure where a function of that name is, and nothing
    // looks for a function there beforehand. So the registration fails after its first steps.
    [Fact]
    public async Task ARegistrationThatFailsPartWayLeavesNothingBehind()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        var inTheWay = DataTransformationInternalDefinition.LoadProcedureOf(sales.Id);
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(
            new SqlFunction { Name = inTheWay, ReturnKind = SqlDataKind.Int64, Definition = "SELECT CAST(42 AS bigint)" }));

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.RegisterAsync(sales));

        Assert.IsType<CreateOrReplaceProcedureCommand>(failure.Failure.Command);
        Assert.True(failure.Failure.CommandIndex > 4, "The view and the record were made before the step that failed.");
        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Empty(await Transformations.GetDependenciesAsync(sales.Id));
        Assert.DoesNotContain(await Transformations.ListAsync(), each => each.Id == sales.Id);
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(inTheWay, SqlObjectKind.Function)));
    }

    // What the objects of a registered transformation do

    [Fact]
    public async Task TheLoadProcedureFillsTheTableFromTheInput()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);
        var load = new ExecuteProcedureCommand(DataTransformationInternalDefinition.LoadProcedureOf(sales.Id));

        await Controller.ExecuteAsync(load);
        await Controller.ExecuteAsync(new UpdateRowsCommand(orders.Table, [new SqlColumnValue(new("amount"), 99m)])
        {
            Filters = [new SqlFilter(new("order_id"), SqlFilterOperator.Equal, 3L)],
        });
        await Controller.ExecuteAsync(load);

        Assert.Equal(
            new object?[][] { [1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", 99m] },
            (await Controller.QueryAsync(new GetRowsQuery(table, 10) { Sorts = [new SqlSort(new("order_id"))] }))
                .Rows.Select(row => row.ToArray()).ToArray());
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task TheLoadProcedureRefusesInputThatBreaksWhatWasRegistered()
    {
        var orders = await CreateOrdersAsync();
        var perCustomer = new DataTransformation
        {
            Id = Unique("per_customer"),
            InputSql = $"SELECT customer, amount FROM {Dialect.Quote(orders.Dataset)}",
            Columns =
            [
                Column("customer", SqlDataKind.String, maxLength: 40),
                Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2),
            ],
            IdColumns = [new("customer")],
        };
        await Transformations.RegisterAsync(perCustomer);

        var refusal = await Assert.ThrowsAsync<SqlLoadException>(() => Controller.ExecuteAsync(
            new ExecuteProcedureCommand(DataTransformationInternalDefinition.LoadProcedureOf(perCustomer.Id))));

        Assert.Equal(
            $"transform.v_input_{perCustomer.Id} returns more than one row for the same customer, for example " +
            "customer = acme (2 rows).",
            refusal.Message);
        Assert.Empty(await RowsAsync(DataTransformationInternalDefinition.OutputTableOf(perCustomer.Id), "customer"));
    }

    [Fact]
    public async Task TheValidationFunctionReturnsNoRowsAsItIsGenerated()
    {
        var (_, sales) = await RegisterSalesAsync();
        var name = DataTransformationInternalDefinition.ValidateFunctionOf(sales.Id);

        var function = await Controller.QueryAsync(new GetFunctionQuery(name));

        Assert.NotNull(function);
        Assert.Empty(function.Parameters);
        Assert.Equal(["rule", "message", "row_count"], ColumnNames(function.ReturnColumns));
        Assert.Equal([SqlDataKind.String, SqlDataKind.String, SqlDataKind.Int64], DataKinds(function.ReturnColumns));

        // A function is read through a view, which every engine can do.
        var view = new SqlObjectName(Unique("check"), "broken_rules");
        await Controller.ExecuteAsync(new CreateSchemaCommand(view.Schema));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition =
                $"SELECT f.{Dialect.Quote("rule")}, f.{Dialect.Quote("message")}, f.{Dialect.Quote("row_count")} " +
                $"FROM {Dialect.Quote(name)}() f",
        }));
        Assert.Empty(await RowsAsync(view, "rule", "message", "row_count"));
    }

    // Transformations that read transformations

    /// <summary>A transformation that counts the orders of each customer in the table of another.</summary>
    private async Task<DataTransformation> RegisterActivityAsync(DataTransformation sales)
    {
        var published = Dialect.Quote(DataTransformationInternalDefinition.OutputTableOf(sales.Id));
        var sql = $"SELECT customer, SUM(amount) AS total FROM {published} GROUP BY customer";
        var returned = (await Transformations.InspectAsync(sql)).Columns;
        var activity = new DataTransformation
        {
            Id = Unique("activity"),
            InputSql = sql,
            Columns = returned,
            IdColumns = [new("customer")],
        };
        await Transformations.RegisterAsync(activity);
        return activity;
    }

    [Fact]
    public async Task ATransformationCanReadTheTableOfAnotherAndIsRecordedAsReadingIt()
    {
        var (_, sales) = await RegisterSalesAsync();

        var activity = await RegisterActivityAsync(sales);

        var dependency = Assert.Single(await Transformations.GetDependenciesAsync(activity.Id));
        Assert.Equal(DataTransformationDependencyKind.Transformation, dependency.Kind);
        Assert.Equal(sales.Id, dependency.Id);
        Assert.Null(dependency.SourceId);
        Assert.Equal(DataTransformationInternalDefinition.OutputTableOf(sales.Id), dependency.Relation);
        Assert.Empty(await Transformations.GetProblemsAsync(activity.Id));

        // What it was registered with is the columns the database described, sizes and all.
        var read = await Transformations.GetAsync(activity.Id);
        Assert.Equal(["customer", "total"], ColumnNames(read!.Columns));
    }

    [Fact]
    public async Task ATransformationThatAnotherReadsCannotBeRemovedUntilTheOtherIs()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because transformation '{activity.Id}' reads its table, " +
            $"{Label(table)}.",
            refusal.Message);
        Assert.Equal(AllSix, await ExistAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        await Transformations.RemoveAsync(activity.Id);
        await Transformations.RemoveAsync(sales.Id);

        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Equal(NoneOfTheSix, await ExistAsync(activity.Id));
    }

    // Removing

    [Fact]
    public async Task RemovingDropsTheSixObjectsAndTheRecordAndLeavesWhatWasRead()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Controller.ExecuteAsync(
            new ExecuteProcedureCommand(DataTransformationInternalDefinition.LoadProcedureOf(sales.Id)));

        await Transformations.RemoveAsync(sales.Id);

        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Empty(await Transformations.GetDependenciesAsync(sales.Id));
        Assert.DoesNotContain(await Transformations.ListAsync(), each => each.Id == sales.Id);

        // The dataset it read, and the rows behind it, are as they were.
        Assert.NotNull(await Sources.GetDatasetAsync(orders.Source.Id, "orders"));
        Assert.Equal(3, (await RowsAsync(orders.Dataset, "order_id")).Length);

        // And the ID can be used again.
        await Transformations.RegisterAsync(sales);
        Assert.Equal(AllSix, await ExistAsync(sales.Id));
    }

    [Fact]
    public async Task RemovalIsPreviewedAndThePreviewRemovesNothing()
    {
        var (_, sales) = await RegisterSalesAsync();

        var steps = await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id));

        Assert.Equal(
            [
                $"Drop function warehouse.fn_validate_{sales.Id} if it exists",
                $"Run procedure transform.up_delete_{sales.Id}",
                $"Drop procedure transform.up_create_{sales.Id} if it exists",
                $"Drop procedure transform.up_load_{sales.Id} if it exists",
                $"Drop procedure transform.up_delete_{sales.Id} if it exists",
                $"Drop view transform.v_input_{sales.Id} if it exists",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_dependency",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_column",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_revision",
                "Delete the rows filtered on id of table transformation_registry.transformation",
            ],
            steps);
        Assert.Equal(AllSix, await ExistAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationThatIsNotRegisteredCannotBeRemovedOrCompared()
    {
        var id = Unique("missing");

        var removal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(id));
        var comparison = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.GetProblemsAsync(id));

        Assert.Equal($"Transformation '{id}' is not registered.", removal.Message);
        Assert.Equal($"Transformation '{id}' is not registered.", comparison.Message);
        Assert.Null(await Transformations.GetAsync(id));
        Assert.Empty(await Transformations.GetDependenciesAsync(id));
    }

    [Fact]
    public async Task ATransformationWhoseTableAViewReadsCannotBeRemoved()
    {
        var (_, sales) = await RegisterSalesAsync();
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);
        var report = new SqlObjectName(Unique("reporting"), "big_orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(report.Schema));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = report,
            Definition = $"SELECT order_id FROM {Dialect.Quote(table)} WHERE amount > 15",
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because view {Label(report)} reads its table, {Label(table)}.",
            refusal.Message);
        Assert.Equal(AllSix, await ExistAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationWhoseTableAForeignKeyRefersToCannotBeRemoved()
    {
        var (_, sales) = await RegisterSalesAsync();
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);
        var notes = new SqlObjectName(Unique("notes"), "order_notes");
        await Controller.ExecuteAsync(new CreateSchemaCommand(notes.Schema));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = notes,
            Columns = [Column("note_id", SqlDataKind.Int64, isNullable: false), Column("order_id", SqlDataKind.Int64)],
            KeyColumns = [new("note_id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_order_notes_order",
                    Columns = [new("order_id")],
                    ReferencedTable = table,
                    ReferencedColumns = [new("order_id")],
                },
            ],
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because foreign key 'fk_order_notes_order' of " +
            $"{Label(notes)} refers to its table, {Label(table)}.",
            refusal.Message);
        Assert.Equal(AllSix, await ExistAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationThatLostSomeOfItsObjectsCanStillBeRemoved()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Controller.ExecuteAsync(new DropObjectCommand(
            DataTransformationInternalDefinition.DeleteProcedureOf(sales.Id), SqlObjectKind.Procedure));
        await Controller.ExecuteAsync(new DropObjectCommand(
            DataTransformationInternalDefinition.ValidateFunctionOf(sales.Id), SqlObjectKind.Function));

        await Transformations.RemoveAsync(sales.Id);

        Assert.Equal(NoneOfTheSix, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task ADatasetThatATransformationReadsCannotBeRemoved()
    {
        var (orders, sales) = await RegisterSalesAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Sources.RemoveAsync(orders.Source.Id, "orders"));

        Assert.Contains($"view transform.v_input_{sales.Id} reads it", refusal.Message);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    // Telling when the database no longer agrees with what was registered

    [Fact]
    public async Task AnObjectThatIsMissingIsReported()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = sales.Id;
        foreach (var (name, kind) in ObjectsOf(id).Where(each => each.Kind is not SqlObjectKind.Table))
        {
            await Controller.ExecuteAsync(new DropObjectCommand(name, kind));
        }

        await Controller.ExecuteAsync(new DropObjectCommand(
            DataTransformationInternalDefinition.OutputTableOf(id), SqlObjectKind.Table));

        Assert.Equal(
            [
                $"Its input view, transform.v_input_{id}, is missing.",
                $"Its table, warehouse.{id}, is missing.",
                $"The procedure that creates its table, transform.up_create_{id}, is missing.",
                $"The procedure that loads its table, transform.up_load_{id}, is missing.",
                $"The procedure that deletes its table, transform.up_delete_{id}, is missing.",
                $"Its validation function, warehouse.fn_validate_{id}, is missing.",
            ],
            await Transformations.GetProblemsAsync(id));
    }

    [Fact]
    public async Task AViewThatWasGivenOtherSqlWithTheSameColumnsIsReported()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var view = DataTransformationInternalDefinition.InputViewOf(sales.Id);
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"{SalesSql(orders)} WHERE amount > 15",
        }));

        var problems = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [$"Its input view, {Label(view)}, is not the view its registered SQL defines. It was changed outside AbcDw."],
            problems);
    }

    [Fact]
    public async Task AViewThatReturnsOtherColumnsOrReadsSomethingElseIsReported()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var view = DataTransformationInternalDefinition.InputViewOf(sales.Id);
        var stray = new SqlObjectName("warehouse", Unique("stray"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(stray)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, amount FROM {Dialect.Quote(stray)}",
        }));

        var problems = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [
                $"Its input view, {Label(view)}, no longer returns the registered columns. It returns order_id, amount.",
                $"Its input view no longer reads {Label(orders.Dataset)}, which it did when it was registered.",
                $"Its input view now reads {Label(stray)}, which it did not when it was registered.",
                $"Its input view, {Label(view)}, is not the view its registered SQL defines. It was changed outside AbcDw.",
            ],
            problems);
    }

    [Fact]
    public async Task AViewWhoseColumnHoldsAnotherKindOfValueIsReported()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var view = DataTransformationInternalDefinition.InputViewOf(sales.Id);
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, customer, CAST(amount AS integer) AS amount FROM {Dialect.Quote(orders.Dataset)}",
        }));

        var problems = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [
                "Column 'amount' of its input view now holds Int32 values. It was registered as Decimal.",
                $"Its input view, {Label(view)}, is not the view its registered SQL defines. It was changed outside AbcDw.",
            ],
            problems);
    }

    [Fact]
    public async Task ATableWhoseColumnsOrKeyAreNotTheRegisteredOnesIsReported()
    {
        var (_, sales) = await RegisterSalesAsync();
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);

        await Controller.ExecuteAsync(new AlterTableCommand(table)
        {
            ChangeColumns =
            [
                new SqlColumnChange(new("customer"), Column("customer", SqlDataKind.String, maxLength: 60)),
                new SqlColumnChange(new("amount"), Column("amount", SqlDataKind.Decimal, precision: 14, scale: 4)),
            ],
        });
        var resized = await Transformations.GetProblemsAsync(sales.Id);
        await Controller.ExecuteAsync(new AlterTableCommand(table) { AddColumns = [Column("extra", SqlDataKind.String)] });
        var widened = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [
                "Column 'customer' of its table is String(60). It was registered as String(40), not null.",
                "Column 'amount' of its table is Decimal(14, 4). It was registered as Decimal(12, 2).",
            ],
            resized);
        Assert.Equal(
            [$"Its table, {Label(table)}, no longer has the registered columns. It has order_id, customer, amount, extra."],
            widened);
    }

    [Fact]
    public async Task ATableThatWasMadeAgainWithoutItsKeyIsReported()
    {
        var (_, sales) = await RegisterSalesAsync();
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);
        await Controller.ExecuteAsync(new DropObjectCommand(table, SqlObjectKind.Table));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                Column("order_id", SqlDataKind.Int64, isNullable: false),
                Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40),
                Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2),
            ],
        }));

        var problems = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal([$"The key of its table, {Label(table)}, is missing. Its registered ID columns are order_id."], problems);
    }

    [Fact]
    public async Task AProcedureThatIsNotTheOneAbcDwGeneratesIsReported()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var load = DataTransformationInternalDefinition.LoadProcedureOf(sales.Id);
        var table = Dialect.Quote(DataTransformationInternalDefinition.OutputTableOf(sales.Id));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = load,
            Definition =
                $"DELETE FROM {table}; " +
                $"INSERT INTO {table} (order_id, customer, amount) SELECT order_id, customer, amount FROM {Dialect.Quote(orders.Dataset)};",
        }));

        var problems = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [$"The procedure that loads its table, {Label(load)}, is not the one AbcDw generates for what is registered."],
            problems);
    }

    [Fact]
    public async Task AValidationFunctionThatReturnsSomethingElseIsReported()
    {
        var (_, sales) = await RegisterSalesAsync();
        var validate = DataTransformationInternalDefinition.ValidateFunctionOf(sales.Id);
        await Controller.ExecuteAsync(new CreateOrReplaceFunctionCommand(new SqlFunction
        {
            Name = validate,
            ReturnColumns = [Column("rule", SqlDataKind.String), Column("broken", SqlDataKind.Int32)],
            Definition = "SELECT CAST('none' AS varchar(20)) AS " + Dialect.Quote("rule") + ", CAST(0 AS integer) AS broken",
        }));

        var problems = await Transformations.GetProblemsAsync(sales.Id);

        Assert.Equal(
            [$"Its validation function, {Label(validate)}, does not return the columns rule, message, row_count."],
            problems);
    }

    [Fact]
    public async Task AReferenceThatATransformationReadsIsRecordedAndCannotBeDropped()
    {
        var orders = await CreateOrdersAsync();
        var regions = new ReferenceData
        {
            Id = Unique("region"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String, maxLength: 20)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(regions);
        var sql =
            $"SELECT o.order_id, r.region FROM {Dialect.Quote(orders.Dataset)} o " +
            $"LEFT JOIN {Dialect.Quote(regions.Table)} r ON r.customer = o.customer";
        var byRegion = new DataTransformation
        {
            Id = Unique("by_region"),
            InputSql = sql,
            Columns = [Column("order_id", SqlDataKind.Int64), Column("region", SqlDataKind.String, maxLength: 20)],
            IdColumns = [new("order_id")],
        };

        await Transformations.RegisterAsync(byRegion);

        Assert.Equal(
            [
                (DataTransformationDependencyKind.Reference, regions.Table),
                (DataTransformationDependencyKind.SourceDataset, orders.Dataset),
            ],
            (await Transformations.GetDependenciesAsync(byRegion.Id)).Select(read => (read.Kind, read.Relation)));
        Assert.Empty(await Transformations.GetProblemsAsync(byRegion.Id));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ReferenceDataController(Controller).DropAsync(regions.Id));

        Assert.Equal(
            $"Reference '{regions.Id}' cannot be dropped because view transform.v_input_{byRegion.Id} reads it.",
            refusal.Message);
        Assert.Empty(await Transformations.GetProblemsAsync(byRegion.Id));
    }
}
