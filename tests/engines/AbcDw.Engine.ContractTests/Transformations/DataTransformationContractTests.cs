using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Transformations: what the database makes of SQL that is to be an input, registering a
/// transformation, which is a record and five SQL objects, removing it, and telling when the
/// database no longer agrees with what was registered.
/// </summary>
public abstract class DataTransformationContractTests(SqlEngineFixture engine) : TransformationContractTests(engine)
{
    /// <summary>The five objects of a transformation, each with its kind, in the order they are named in the README.</summary>
    private static (SqlObjectName Name, SqlObjectKind Kind)[] ObjectsOf(string id) =>
    [
        (DataTransformationInternalDefinition.InputViewOf(id), SqlObjectKind.View),
        (DataTransformationInternalDefinition.CreateProcedureOf(id), SqlObjectKind.Procedure),
        (DataTransformationInternalDefinition.LoadProcedureOf(id), SqlObjectKind.Procedure),
        (DataTransformationInternalDefinition.DeleteProcedureOf(id), SqlObjectKind.Procedure),
        (DataTransformationInternalDefinition.OutputTableOf(id), SqlObjectKind.Table),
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

    /// <summary>
    /// The view of the validation a transformation is given when it is registered, which reads
    /// its table. What is tested of that validation is in <see cref="DataValidationAggregateContractTests"/>.
    /// </summary>
    private static SqlObjectName GivenValidationViewOf(string id) =>
        DataValidationView.NameOf(DataValidationSubject.Transformation(id), DataValidationLevel.Aggregate, 1);

    private static readonly bool[] AllFive = [true, true, true, true, true];

    private static readonly bool[] NoneOfTheFive = [false, false, false, false, false];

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
            MergeKeyColumns = [new("order_id")],
        };

        var refusals = new[]
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.ListAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetChangesAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetDependenciesAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => transformations.GetGraphAsync()),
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

    // Each of these makes a view in a transaction of its own and asks the database about it.
    // On an engine that keeps what every view reads in one place, they must not end up
    // waiting for each other.
    [Fact]
    public async Task SeveralInputsCanBeLookedAtRegisteredAndComparedAtTheSameTime()
    {
        var orders = await CreateOrdersAsync();
        var sql = SalesSql(orders);

        var inspections = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Transformations.InspectAsync(sql)));
        var registered = Enumerable.Range(0, 4).Select(_ => Sales(orders)).ToArray();
        await Task.WhenAll(registered.Select(sales => Transformations.RegisterAsync(sales)));
        var problems = await Task.WhenAll(
            registered.Concat(registered).Select(sales => Transformations.GetProblemsAsync(sales.Id)));

        Assert.All(inspections, inspection => Assert.Equal(orders.Dataset, Assert.Single(inspection.Dependencies).Relation));
        Assert.All(problems, Assert.Empty);
        foreach (var sales in registered)
        {
            Assert.Equal(AllFive, await ExistAsync(sales.Id));
        }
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

        var refusal = await Assert.ThrowsAsync<SqlStatementException>(
            () => Transformations.InspectAsync($"SELECT no_such_column FROM {Dialect.Quote(orders.Dataset)}"));

        Assert.StartsWith("The query is not valid: ", refusal.Message);
        Assert.Contains("no_such_column", refusal.Message);
    }

    [Fact]
    public async Task SqlThatIsNotValidIsRefusedWithThePlaceOfTheFault()
    {
        var orders = await CreateOrdersAsync();
        var dataset = Dialect.Quote(orders.Dataset);
        var missing = $"warehouse.{Unique("no_such_table")}";
        string Faulty(SqlStatementException refusal, string sql) => sql.Substring(refusal.Position!.Value, refusal.Length!.Value);

        // A column that is not there, on the third line after blanks that are not sent to the database.
        var unknownColumn = string.Join('\n', "", "  SELECT order_id,", "  customer, no_such_column,", "  amount", $"FROM {dataset}");
        // Not SQL from the second line on.
        var notSql = string.Join('\n', "SELECT order_id", $"FROM {dataset} WHERE WHERE");
        var unknownTable = string.Join('\n', "SELECT 1 AS one", $"FROM {missing}");

        var column = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(unknownColumn));
        var syntax = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(notSql));
        var table = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(unknownTable));

        Assert.Equal("no_such_column", Faulty(column, unknownColumn));
        Assert.Equal(missing, Faulty(table, unknownTable));

        // The engines do not stumble over the same word, but both do on the second line.
        Assert.True(syntax.Position >= notSql.IndexOf('\n'), $"The fault is said to be at {syntax.Position}.");
        Assert.NotEqual("", Faulty(syntax, notSql).Trim());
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

        var plain = $"SELECT order_id FROM {Label(orders.Table)} WHERE order_id > 0";
        var quoted = $"SELECT order_id FROM {Dialect.Quote(orders.Table)}";
        var written = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(plain));
        var one = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(quoted));
        var two = await Assert.ThrowsAsync<SqlStatementException>(() => Transformations.InspectAsync(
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

        // The place is where the first of them is named, however it was written.
        Assert.Equal(Label(orders.Table), plain.Substring(written.Position!.Value, written.Length!.Value));
        Assert.Equal(Dialect.Quote(orders.Table), quoted.Substring(one.Position!.Value, one.Length!.Value));
        Assert.NotNull(two.Position);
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
            var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(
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

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Transformations.InspectAsync(sql));
        var transformation = Sales(orders);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Transformations.RegisterAsync(new DataTransformation
        {
            Id = transformation.Id,
            InputSql = sql,
            Columns = transformation.Columns,
            MergeKeyColumns = transformation.MergeKeyColumns,
        }));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(victim, SqlObjectKind.Table)));
        Assert.Equal(NoneOfTheFive, await ExistAsync(transformation.Id));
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

        Assert.Equal(AllFive, await ExistAsync(sales.Id));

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
        Assert.Equal(["order_id"], read.MergeKeyColumns.Select(column => column.Name));
        Assert.Equal(DataTransformationLoadStrategy.KeyedMerge, read.LoadStrategy);
        Assert.Equal(1, read.Revision);

        // A merge key column always has a value, whatever the definition said.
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
            MergeKeyColumns = named.MergeKeyColumns,
        });
        await Transformations.RegisterAsync(new DataTransformation
        {
            Id = blank.Id,
            Name = "   ",
            Description = "",
            InputSql = blank.InputSql,
            Columns = blank.Columns,
            MergeKeyColumns = blank.MergeKeyColumns,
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
            MergeKeyColumns = [new("customer")],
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

        // The first step keeps a refresh from starting until the transformation is registered,
        // and fails while one runs. The procedure that creates the table creates the view of its
        // first validation, that its table has rows, and the last two record that validation.
        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                $"Create or replace view transform.v_input_{sales.Id}",
                "Insert 1 row into table transformation_registry.transformation",
                "Insert 1 row into table transformation_registry.transformation_change",
                "Insert 1 row into table transformation_registry.transformation_revision",
                "Insert 3 rows into table transformation_registry.transformation_column",
                "Insert 3 rows into table transformation_registry.transformation_revision_column",
                "Insert 1 row into table transformation_registry.transformation_dependency",
                $"Create or replace procedure transform.up_create_{sales.Id}",
                $"Create or replace procedure transform.up_load_{sales.Id}",
                $"Create or replace procedure transform.up_delete_{sales.Id}",
                $"Run procedure transform.up_create_{sales.Id}",
                "Insert 1 row into table validation_registry.validation",
                "Insert 1 row into table validation_registry.validation_change",
            ],
            steps);
        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(GivenValidationViewOf(sales.Id), SqlObjectKind.View)));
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
    }

    [Theory]
    [InlineData(Taken.Table)]
    [InlineData(Taken.ViewWhereTheTableWouldBe)]
    [InlineData(Taken.View)]
    [InlineData(Taken.Procedure)]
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
            default:
                (name, kind) = (DataTransformationInternalDefinition.LoadProcedureOf(sales.Id), SqlObjectKind.Procedure);
                await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(
                    new SqlProcedure { Name = name, Definition = $"DELETE FROM {Dialect.Quote(orders.Table)} WHERE order_id < 0;" }));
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
            MergeKeyColumns = sales.MergeKeyColumns,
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
        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task SqlThatReadsSomethingThatIsNotManagedCannotBeRegistered()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);

        var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Transformations.RegisterAsync(new DataTransformation
        {
            Id = sales.Id,
            InputSql = $"SELECT order_id, customer, amount FROM {Dialect.Quote(orders.Table)}",
            Columns = sales.Columns,
            MergeKeyColumns = sales.MergeKeyColumns,
        }));

        Assert.StartsWith($"The input reads {Label(orders.Table)}, which is not a registered dataset", refusal.Message);
        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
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
        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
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
            MergeKeyColumns = [new("customer")],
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

    // Transformations that read transformations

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
        Assert.Equal(AllFive, await ExistAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        await Transformations.RemoveAsync(activity.Id);
        await Transformations.RemoveAsync(sales.Id);

        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
        Assert.Equal(NoneOfTheFive, await ExistAsync(activity.Id));
    }

    // The graph of what is registered

    [Fact]
    public async Task TheGraphHoldsWhatEachTransformationWasRegisteredAsReading()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var regions = new ReferenceData
        {
            Id = Unique("region"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String, maxLength: 20)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(regions);
        var byRegion = new DataTransformation
        {
            Id = Unique("by_region"),
            InputSql =
                $"SELECT o.order_id, r.region FROM {Dialect.Quote(orders.Dataset)} o " +
                $"LEFT JOIN {Dialect.Quote(regions.Table)} r ON r.customer = o.customer",
            Columns = [Column("order_id", SqlDataKind.Int64), Column("region", SqlDataKind.String, maxLength: 20)],
            MergeKeyColumns = [new("order_id")],
        };
        await Transformations.RegisterAsync(byRegion);
        var dataset = new DataTransformationDependency(DataTransformationDependencyKind.SourceDataset, orders.Dataset);
        var reference = new DataTransformationDependency(DataTransformationDependencyKind.Reference, regions.Table);
        var published = new DataTransformationDependency(
            DataTransformationDependencyKind.Transformation, DataTransformationInternalDefinition.OutputTableOf(sales.Id));

        var graph = await Transformations.GetGraphAsync();

        Assert.Equal([dataset], graph.GetUpstream(sales.Id));
        Assert.Equal([reference, dataset], graph.GetUpstream(byRegion.Id));
        Assert.Equal([published, dataset], graph.GetUpstream(activity.Id, transitive: true));
        Assert.Equal([activity.Id], graph.GetDownstream(sales.Id));
        Assert.Equal([byRegion.Id], graph.GetDownstream(regions.Table, transitive: true));
        Assert.Equal([byRegion.Id, sales.Id, activity.Id], graph.GetDownstream(orders.Dataset, transitive: true));

        // Other tests register transformations in this database meanwhile, so of the order
        // only the places of these are looked at. Their IDs alone would put the activity first.
        var order = graph.GetOrder().ToList();
        Assert.True(string.CompareOrdinal(activity.Id, sales.Id) < 0);
        Assert.True(order.IndexOf(sales.Id) < order.IndexOf(activity.Id));
        Assert.Contains(byRegion.Id, order);

        // A transformation that is removed is gone from the graph that is read next.
        await Transformations.RemoveAsync(activity.Id);
        var after = await Transformations.GetGraphAsync();
        Assert.True(graph.Contains(activity.Id));
        Assert.False(after.Contains(activity.Id));
        Assert.Empty(after.GetDownstream(sales.Id));
    }

    // A circle cannot come about by registering alone, because an input can only read the
    // table of a transformation that is registered already. So the record of what one reads
    // is changed by hand here, to the table of a transformation that is yet to be registered.
    [Fact]
    public async Task ADefinitionThatWouldCloseACircleIsRefusedBeforeAnythingIsCreated()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await ActivityAsync(sales);
        await Engine.InsertRowsAsync(
            new SqlObjectName("transformation_registry", "transformation_dependency"),
            ["transformation_id", "relation_schema", "relation_name", "kind"],
            [sales.Id, DataTransformationInternalDefinition.OutputSchema, activity.Id, "Transformation"]);

        var planned = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.PlanRegisterAsync(activity));
        var registered = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(activity));

        Assert.Equal(
            $"Transformation '{activity.Id}' cannot be registered because transformations would then read each other " +
            $"in a circle: '{activity.Id}' reads '{sales.Id}', which reads '{activity.Id}'.",
            planned.Message);
        Assert.Equal(planned.Message, registered.Message);
        Assert.Equal(NoneOfTheFive, await ExistAsync(activity.Id));
        Assert.Null(await Transformations.GetAsync(activity.Id));
    }

    // Rows

    [Fact]
    public async Task TheRowsOfSqlAreLookedAtWithoutAnythingBeingKept()
    {
        var orders = await CreateOrdersAsync();
        var sql = $"SELECT order_id, UPPER(customer) AS customer FROM {Dialect.Quote(orders.Dataset)} WHERE order_id <> 2";

        var first = await Transformations.PreviewRowsAsync(sql, 1);
        var all = await Transformations.PreviewRowsAsync(sql, 10);
        var refusal = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => Transformations.PreviewRowsAsync($"SELECT order_id FROM {Dialect.Quote(orders.Table)}", 10));

        // The first rows, and how many there are in all.
        Assert.Single(first.Rows);
        Assert.Equal(2, first.TotalRowCount);
        Assert.Equal(["order_id", "customer"], ColumnNames(all.Columns));
        Assert.Equal(
            new object?[][] { [1L, "ACME"], [3L, "ACME"] }, all.Rows.Select(row => row.ToArray()).OrderBy(row => (long)row[0]!).ToArray());

        // SQL that cannot be an input is not run.
        Assert.StartsWith($"The input reads {Label(orders.Table)}, which is not a registered dataset", refusal.Message);
        var relations = await Controller.QueryAsync(new GetRelationsQuery());
        Assert.DoesNotContain(relations, relation => relation.Name.Name.StartsWith("v_inspect_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheRevisionsOfATransformationAreKeptWithTheirSqlAndColumns()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        var withDate = $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)}";
        await Transformations.RegisterAsync(sales, new SqlContext { User = "ada", Comment = "first" });

        // A new name makes no revision. Other SQL makes one, and so does a column more.
        await Transformations.ChangeAsync(
            new DataTransformation
            {
                Id = sales.Id, Name = "Sales", InputSql = sales.InputSql, Columns = sales.Columns, MergeKeyColumns = sales.MergeKeyColumns,
            },
            new SqlContext { User = "bob", Comment = "a name" });
        await Transformations.ChangeAsync(
            Changed(sales, sql: sales.InputSql + " WHERE order_id <> 2"), new SqlContext { User = "bob", Comment = "without the second" });
        await Transformations.ChangeAsync(
            Changed(sales, sql: withDate, columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)]),
            new SqlContext { User = "cy" });

        var revisions = await Transformations.GetRevisionsAsync(sales.Id);

        // The newest first, each as it was made.
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal(
            [("cy", null), ("bob", "without the second"), ("ada", "first")],
            revisions.Select(revision => (revision.CreatedBy!, revision.Comment)));
        Assert.Equal(withDate, revisions[0].InputSql);
        Assert.EndsWith(" WHERE order_id <> 2", revisions[1].InputSql);
        Assert.Equal(sales.InputSql, revisions[2].InputSql);
        Assert.True(revisions[0].CreatedAt >= revisions[1].CreatedAt && revisions[1].CreatedAt >= revisions[2].CreatedAt);

        // The columns of each are its own, though the table has those of the last by now.
        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], ColumnNames(revisions[0].Columns!));
        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(revisions[2].Columns!));
        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(revisions[1].Columns!));
        Assert.Equal((SqlDataKind.String, 40), (revisions[1].Columns![1].DataKind, revisions[1].Columns![1].MaxLength));
        Assert.All(revisions, revision => Assert.Equal(sales.MergeKeyColumns, revision.MergeKeyColumns));

        // None of it is left of a transformation that is removed, and there is none of one that never was.
        await Transformations.RemoveAsync(sales.Id);
        Assert.Empty(await Transformations.GetRevisionsAsync(sales.Id));
        Assert.Equal(0, (await Controller.QueryAsync(
            new GetRowsQuery(new SqlObjectName("transformation_registry", "transformation_revision_column"), 1)
            {
                Filters = [new SqlFilter(new("transformation_id"), SqlFilterOperator.Equal, sales.Id)],
            })).TotalRowCount);
    }

    [Fact]
    public async Task WhatAnInputMayReadIsListedWithItsColumns()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var regions = new ReferenceData
        {
            Id = Unique("region"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String, maxLength: 20)],
            KeyColumns = [new("customer")],
        };
        await new ReferenceDataController(Controller).CreateAsync(regions);

        var readable = await Transformations.GetReadableAsync();

        // Others share the database, so only what was made here is looked for.
        IReadOnlyList<string> ColumnsOf(SqlObjectName relation) =>
            ColumnNames(Assert.Single(readable, each => each.Dependency.Relation == relation).Columns);
        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], ColumnsOf(orders.Dataset));
        Assert.Equal(["order_id", "customer", "amount"], ColumnsOf(DataTransformationInternalDefinition.OutputTableOf(sales.Id)));
        Assert.Equal(["customer", "region"], ColumnsOf(regions.Table));
        Assert.Contains("region", ColumnsOf(regions.AuditTable));
        Assert.Equal(
            DataTransformationDependencyKind.SourceDataset,
            readable.Single(each => each.Dependency.Relation == orders.Dataset).Dependency.Kind);

        // What stands behind a dataset, and the views and procedures of a transformation, cannot be read.
        Assert.DoesNotContain(readable, each => each.Dependency.Relation == orders.Table);
        Assert.DoesNotContain(readable, each => each.Dependency.Relation.Schema == DataTransformationInternalDefinition.InputSchema);
        Assert.Equal(
            readable.Select(each => Label(each.Dependency.Relation)).Order(StringComparer.Ordinal),
            readable.Select(each => Label(each.Dependency.Relation)));
    }

    [Fact]
    public async Task TheRowsOfATransformationAreReadAPageAtATimeInTheOrderOfItsId()
    {
        var (_, sales) = await RegisterSalesAsync();
        var empty = await Transformations.GetRowsAsync(sales.Id, 10);
        await LoadAsync(sales);

        var page = await Transformations.GetRowsAsync(sales.Id, 2, 1);
        var sorted = await Transformations.GetRowsAsync(sales.Id, 10, sorts: [new SqlSort(new("customer"), Descending: true)]);
        var unknownColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.GetRowsAsync(sales.Id, 10, sorts: [new SqlSort(new("nothing"))]));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.GetRowsAsync(Unique("missing"), 10));

        Assert.Equal(0, empty.TotalRowCount);
        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(page.Columns));
        Assert.Equal(3, page.TotalRowCount);
        Assert.Equal(new long[] { 2, 3 }, page.Rows.Select(row => (long)row[0]!));
        Assert.Equal("globex", sorted.Rows[0][1]);
        Assert.Equal($"Transformation '{sales.Id}' has no column named 'nothing'.", unknownColumn.Message);
        Assert.EndsWith("is not registered.", unknown.Message);
    }

    [Fact]
    public async Task TheRowsOfATransformationAreFilteredByItsColumns()
    {
        var (_, sales) = await RegisterSalesAsync();
        await LoadAsync(sales);
        static SqlFilter Filter(string column, SqlFilterOperator comparison, object? value = null) =>
            new(new SqlColumnName(column), comparison, value);
        static long[] Orders(SqlRowSet rows) => rows.Rows.Select(row => (long)row[0]!).ToArray();

        var ofAcme = await Transformations.GetRowsAsync(sales.Id, 10, filters: [Filter("customer", SqlFilterOperator.Equal, "acme")]);
        var starting = await Transformations.GetRowsAsync(
            sales.Id, 10, filters: [Filter("customer", SqlFilterOperator.StartsWith, "glo")]);
        var withoutAmount = await Transformations.GetRowsAsync(sales.Id, 10, filters: [Filter("amount", SqlFilterOperator.IsNull)]);
        var ofAcmeWithAmount = await Transformations.GetRowsAsync(
            sales.Id,
            10,
            filters: [Filter("customer", SqlFilterOperator.Equal, "acme"), Filter("amount", SqlFilterOperator.IsNotNull)]);
        var secondOfTheFirstThree = await Transformations.GetRowsAsync(
            sales.Id,
            1,
            1,
            sorts: [new SqlSort(new("order_id"), Descending: true)],
            filters: [Filter("order_id", SqlFilterOperator.LessThanOrEqual, 3L)]);

        // Every filter has to be met, the rows come in the order of the ID unless another is
        // asked for, and the total is of the rows that meet the filters.
        Assert.Equal(2, ofAcme.TotalRowCount);
        Assert.Equal(new long[] { 1, 3 }, Orders(ofAcme));
        Assert.Equal(new long[] { 2 }, Orders(starting));
        Assert.Equal(new long[] { 3 }, Orders(withoutAmount));
        Assert.Equal(1, ofAcmeWithAmount.TotalRowCount);
        Assert.Equal(new long[] { 1 }, Orders(ofAcmeWithAmount));
        Assert.Equal(3, secondOfTheFirstThree.TotalRowCount);
        Assert.Equal(new long[] { 2 }, Orders(secondOfTheFirstThree));

        // A filter that cannot be applied is refused for what it is, before the database is asked.
        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.GetRowsAsync(sales.Id, 10, filters: [Filter("nothing", SqlFilterOperator.IsNull)]));
        var unfit = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.GetRowsAsync(sales.Id, 10, filters: [Filter("amount", SqlFilterOperator.Contains, "1")]));
        Assert.Equal($"Transformation '{sales.Id}' has no column named 'nothing'.", unknown.Message);
        Assert.Equal(
            "The filter operator Contains cannot be used on column 'amount', which holds Decimal values.", unfit.Message);
    }

    // Changing

    private async Task<long> RevisionsOfAsync(string id) => (await Controller.QueryAsync(
        new GetRowsQuery(new SqlObjectName("transformation_registry", "transformation_revision"), 1)
        {
            Filters = [new SqlFilter(new("transformation_id"), SqlFilterOperator.Equal, id)],
        })).TotalRowCount;

    private Task LoadAsync(DataTransformation transformation) => Controller.ExecuteAsync(
        new ExecuteProcedureCommand(DataTransformationInternalDefinition.LoadProcedureOf(transformation.Id)));

    [Fact]
    public async Task TheNameAndDescriptionAreChangedWithoutANewRevisionAndWhatReadsTheTableIsUntouched()
    {
        var (_, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var renamed = new DataTransformation
        {
            Id = sales.Id,
            Name = "Sales by order",
            Description = "One row for each order.",
            InputSql = sales.InputSql,
            Columns = sales.Columns,
            MergeKeyColumns = sales.MergeKeyColumns,
        };

        var steps = await DescribeAsync(await Transformations.PlanChangeAsync(renamed));
        await Transformations.ChangeAsync(renamed);

        // The lock is shared, one row is changed, and that it was is recorded. No object is changed.
        Assert.Equal(3, steps.Length);
        Assert.Equal("Share lock abcdw_refresh until the batch ends", steps[0]);
        Assert.Equal("Insert 1 row into table transformation_registry.transformation_change", steps[2]);
        var read = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(("Sales by order", "One row for each order.", 1), (read.Name, read.Description, read.Revision));
        Assert.Equal(1, await RevisionsOfAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(activity.Id));

        // The ID is what the table is called and what the other one reads. Under another ID
        // there is nothing to change.
        var other = Changed(renamed, id: Unique("sales"));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(other));
        Assert.Equal($"Transformation '{other.Id}' is not registered.", refusal.Message);
    }

    [Fact]
    public async Task ChangedSqlMakesANewRevisionAndWhatItReadsIsRecordedAgain()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var others = await CreateOrdersAsync();
        await LoadAsync(sales);
        var changed = Changed(sales, sql: SalesSql(others) + " WHERE order_id <> 2");

        await Transformations.ChangeAsync(changed);

        var read = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(2, read.Revision);
        Assert.Equal(changed.InputSql, read.InputSql);
        Assert.Equal(2, await RevisionsOfAsync(sales.Id));
        Assert.Equal(others.Dataset, Assert.Single(await Transformations.GetDependenciesAsync(sales.Id)).Relation);
        Assert.Equal(AllFive, await ExistAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal([sales.Id], (await Transformations.GetGraphAsync()).GetDownstream(others.Dataset));
        Assert.Empty((await Transformations.GetGraphAsync()).GetDownstream(orders.Dataset));

        // The rows that were loaded stay until the table is loaded again.
        Assert.Equal(3, (await RowsAsync(DataTransformationInternalDefinition.OutputTableOf(sales.Id), "order_id")).Length);
    }

    [Fact]
    public async Task AColumnIsAddedAfterTheOnesThereAreAndTheRowsStay()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        var table = DataTransformationInternalDefinition.OutputTableOf(sales.Id);
        await LoadAsync(sales);
        var widened = Changed(
            sales,
            sql: $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)}",
            columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)]);

        await Transformations.ChangeAsync(widened);
        var kept = await RowsAsync(table, "order_id", "ordered_on");
        await LoadAsync(sales);
        var filled = await RowsAsync(table, "order_id", "ordered_on");

        Assert.Equal(2, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Equal(
            ["order_id", "customer", "amount", "ordered_on"],
            ColumnNames((await Controller.QueryAsync(new GetTableQuery(table)))!.Columns));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(activity.Id));
        Assert.Equal(3, kept.Length);
        Assert.All(kept, row => Assert.Null(row[1]));
        Assert.Contains(filled, row => (long)row[0]! == 1 && Equals(row[1], new DateOnly(2026, 1, 2)));
    }

    [Fact]
    public async Task AColumnThatNeedsAValueIsAddedToATableThatHoldsRowsOnlyByClearingIt()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await LoadAsync(sales);
        var widened = Changed(
            sales,
            sql: $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)}",
            columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date, isNullable: false)]);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(widened));

        Assert.Equal(
            $"Transformation '{sales.Id}' can only be changed this way by clearing its table, because column 'ordered_on' " +
            "must have a value, and the rows it holds have none for it. Allow its table to be cleared to make the change.",
            refusal.Message);
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // With no rows in the table there is nothing to make a value up for.
        await Controller.ExecuteAsync(
            new DeleteRowsCommand(DataTransformationInternalDefinition.OutputTableOf(sales.Id)) { AllRows = true });
        await Transformations.ChangeAsync(widened);
        Assert.Equal(2, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task AColumnThatIsChangedMovedOrLeftOutOrAnotherMergeKeyIsRefusedUnlessTheTableMayBeCleared()
    {
        var (_, sales) = await RegisterSalesAsync();
        var cleared = $"Transformation '{sales.Id}' can only be changed this way by clearing its table, because ";
        const string allow = ". Allow its table to be cleared to make the change.";
        async Task<string> RefusalAsync(DataTransformation changed) =>
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.PlanChangeAsync(changed))).Message;

        var leftOut = await RefusalAsync(Changed(sales, columns: [sales.Columns[0], sales.Columns[1]]));
        var moved = await RefusalAsync(Changed(sales, columns: [sales.Columns[0], sales.Columns[2], sales.Columns[1]]));
        var resized = await RefusalAsync(Changed(
            sales, columns: [sales.Columns[0], Column("customer", SqlDataKind.String, isNullable: false, maxLength: 60), sales.Columns[2]]));
        var otherId = await RefusalAsync(new DataTransformation
        {
            Id = sales.Id,
            InputSql = sales.InputSql,
            Columns = sales.Columns,
            MergeKeyColumns = [new("order_id"), new("customer")],
        });

        Assert.Equal($"{cleared}column 'amount' is taken away{allow}", leftOut);
        Assert.Equal($"{cleared}its columns are put in another order{allow}", moved);
        Assert.StartsWith($"{cleared}column 'customer' changes from ", resized);
        Assert.EndsWith($" to String(60), not null{allow}", resized);
        Assert.Equal($"{cleared}its merge key becomes order_id, customer{allow}", otherId);
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
    }

    [Fact]
    public async Task AChangeThatWouldCloseACircleIsRefusedAndNothingIsChanged()
    {
        var (_, sales) = await RegisterSalesAsync();
        var copy = await RegisterOverAsync("copy", $"SELECT order_id, customer, amount FROM {Published(sales)}", "order_id");
        var circular = Changed(sales, sql: $"SELECT order_id, customer, amount FROM {Published(copy)}");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(circular));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be changed because transformations would then read each other in a " +
            $"circle: '{sales.Id}' reads '{copy.Id}', which reads '{sales.Id}'.",
            refusal.Message);
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty((await Transformations.GetGraphAsync()).GetCycle());
    }

    // Removing

    [Fact]
    public async Task RemovingDropsTheSixObjectsAndTheRecordAndLeavesWhatWasRead()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Controller.ExecuteAsync(
            new ExecuteProcedureCommand(DataTransformationInternalDefinition.LoadProcedureOf(sales.Id)));

        await Transformations.RemoveAsync(sales.Id);

        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Empty(await Transformations.GetDependenciesAsync(sales.Id));
        Assert.DoesNotContain(await Transformations.ListAsync(), each => each.Id == sales.Id);

        // The dataset it read, and the rows behind it, are as they were.
        Assert.NotNull(await Sources.GetDatasetAsync(orders.Source.Id, "orders"));
        Assert.Equal(3, (await RowsAsync(orders.Dataset, "order_id")).Length);

        // And the ID can be used again.
        await Transformations.RegisterAsync(sales);
        Assert.Equal(AllFive, await ExistAsync(sales.Id));
    }

    [Fact]
    public async Task RemovalIsPreviewedAndThePreviewRemovesNothing()
    {
        var (_, sales) = await RegisterSalesAsync();

        var steps = await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id));

        // The view of the validation it was given reads its table, so it goes before the table does.
        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                $"Drop view validation.{sales.Id}__a0001 if it exists",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_result",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_check",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_change",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation",
                $"Run procedure transform.up_delete_{sales.Id}",
                $"Drop procedure transform.up_create_{sales.Id} if it exists",
                $"Drop procedure transform.up_load_{sales.Id} if it exists",
                $"Drop procedure transform.up_delete_{sales.Id} if it exists",
                $"Drop view transform.v_input_{sales.Id} if it exists",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_publication",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_earlier_value",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_change_tag",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_tag_assignment",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_change_clearing",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_constraint_target",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_constraint_column",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_constraint",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_index_column",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_index",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_change",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_dependency",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_column",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_revision_column",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_identity_column",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_incremental_fragment",
                "Delete the rows filtered on transformation_id of table transformation_registry.transformation_revision",
                "Delete the rows filtered on id of table transformation_registry.transformation",
            ],
            steps);
        Assert.Equal(AllFive, await ExistAsync(sales.Id));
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
        Assert.Equal(AllFive, await ExistAsync(sales.Id));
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
            $"{Label(notes)} refers to its table, {Label(table)}. Drop that foreign key first.",
            refusal.Message);
        Assert.Equal(AllFive, await ExistAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationThatLostSomeOfItsObjectsCanStillBeRemoved()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Controller.ExecuteAsync(new DropObjectCommand(
            DataTransformationInternalDefinition.DeleteProcedureOf(sales.Id), SqlObjectKind.Procedure));
        await Controller.ExecuteAsync(new DropObjectCommand(
            DataTransformationInternalDefinition.CreateProcedureOf(sales.Id), SqlObjectKind.Procedure));

        await Transformations.RemoveAsync(sales.Id);

        Assert.Equal(NoneOfTheFive, await ExistAsync(sales.Id));
        Assert.Null(await Transformations.GetAsync(sales.Id));
    }

    [Fact]
    public async Task ADatasetThatATransformationReadsCannotBeRemoved()
    {
        var (orders, sales) = await RegisterSalesAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RemoveAsync(orders.Source.Id, "orders"));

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

        // Not every engine lets a table go while a view reads it, and the view of its validation does.
        await Controller.ExecuteAsync(new DropObjectCommand(GivenValidationViewOf(id), SqlObjectKind.View));
        await Controller.ExecuteAsync(new DropObjectCommand(
            DataTransformationInternalDefinition.OutputTableOf(id), SqlObjectKind.Table));

        const string again = "Setting up the database on the Administration page makes it again.";
        Assert.Equal(
            [
                $"Its input view, transform.v_input_{id}, is missing.",
                $"Its table, warehouse.{id}, is missing.",
                $"The procedure that creates its table, transform.up_create_{id}, is missing. {again}",
                $"The procedure that loads its table, transform.up_load_{id}, is missing. {again}",
                $"The procedure that deletes its table, transform.up_delete_{id}, is missing. {again}",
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

    /// <summary>
    /// What is said of an input view that was made again outside AbcDw with other columns,
    /// where there are roles and such a view is its maker's from then on: it is no longer
    /// the engineer's, so it reads with the rights of another.
    /// </summary>
    private string[] NoLongerTheEngineers(SqlObjectName view) =>
        Dialect.RunsAsRoles && Engine.GivesAViewMadeWithOtherColumnsToItsMaker
            ? [$"Its input view, {Label(view)}, does not belong to role abcdw_engineer, so it reads with the rights of another."]
            : [];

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
                .. NoLongerTheEngineers(view),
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
                .. NoLongerTheEngineers(view),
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

        // Not every engine lets a table go while a view reads it, and the view of its validation does.
        await Controller.ExecuteAsync(new DropObjectCommand(GivenValidationViewOf(sales.Id), SqlObjectKind.View));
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

        Assert.Equal([$"The key of its table, {Label(table)}, is missing. Its registered merge key columns are order_id."], problems);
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
            [
                $"The procedure that loads its table, {Label(load)}, is not the one AbcDw generates for what is " +
                "registered. Setting up the database on the Administration page makes it again.",
            ],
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
            MergeKeyColumns = [new("order_id")],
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
