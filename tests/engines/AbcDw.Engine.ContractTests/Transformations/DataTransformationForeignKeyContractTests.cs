using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The foreign keys of a transformation's table: to the key of a reference, or to the merge key
/// or identity key of another transformation, under a name AbcDw makes up. A row that rows refer
/// to cannot be deleted, so a refresh that would leave one out fails. A foreign key to another
/// transformation makes this one depend on it.
/// </summary>
public abstract class DataTransformationForeignKeyContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private static readonly SqlColumnName[] Customer = [new("customer")];

    private ReferenceDataController References => new(Controller);

    /// <summary>A transformation with one row for each customer the orders have, its merge key the customer.</summary>
    private async Task<DataTransformation> RegisterCustomersAsync(Orders orders, string? identity = null)
    {
        var sql = $"SELECT DISTINCT customer FROM {Dialect.Quote(orders.Dataset)}";
        var customers = new DataTransformation
        {
            Id = Unique("customers"),
            InputSql = sql,
            Columns = (await Transformations.InspectAsync(sql)).Columns,
            MergeKeyColumns = Customer,
            IdentityColumn = identity is null ? null : new SqlColumnName(identity),
        };
        await Transformations.RegisterAsync(customers);
        return customers;
    }

    private async Task<(Orders Orders, DataTransformation Sales, DataTransformation Customers)> RegisterSalesAndCustomersAsync()
    {
        var (orders, sales) = await RegisterSalesAsync();
        return (orders, sales, await RegisterCustomersAsync(orders));
    }

    private Task ReferToCustomersAsync(DataTransformation sales, DataTransformation customers, SqlContext? context = null) =>
        Transformations.AddForeignKeyAsync(
            sales.Id, Customer, DataTransformationDependencyKind.Transformation, customers.Id, context: context);

    /// <summary>The names of the foreign keys the table has.</summary>
    private async Task<string[]> ForeignKeysOfTableAsync(DataTransformation transformation) =>
        (await Controller.QueryAsync(new GetTableQuery(TableOf(transformation))))!.ForeignKeys
            .Select(foreignKey => foreignKey.Name)
            .Order()
            .ToArray();

    private async Task<string[]> CustomersOfAsync(DataTransformation customers) =>
        (await Controller.QueryAsync(new GetRowsQuery(TableOf(customers), GetRowsQuery.MaxLimit)
        {
            Columns = Customer,
            Sorts = [new SqlSort(Customer[0])],
        })).Rows.Select(row => (string)row[0]!).ToArray();

    // Adding

    [Fact]
    public async Task AForeignKeyToAnotherTransformationIsAddedUnderANameOfItsOwnAndMakesItDependOnIt()
    {
        var (_, sales, customers) = await RegisterSalesAndCustomersAsync();
        await Refreshes.RefreshAsync(customers.Id);
        await Refreshes.RefreshAsync(sales.Id);

        var steps = (await Transformations.PlanAddForeignKeyAsync(
                sales.Id, Customer, DataTransformationDependencyKind.Transformation, customers.Id))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await ReferToCustomersAsync(sales, customers, new SqlContext { User = "ada", Comment = "Every sale is of a customer" });

        // It is shown as what it does, and its name, which nobody chose, is in none of it.
        Assert.Equal(
            $"Create a foreign key from customer of table warehouse.{sales.Id} to customer of table warehouse.{customers.Id}",
            steps[^1]);
        Assert.DoesNotContain(steps, step => step.Contains("fk_", StringComparison.Ordinal));

        var foreignKey = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Matches("^fk_[0-9a-f]{32}$", foreignKey.Name);
        Assert.Equal(DataTransformationConstraintKind.ForeignKey, foreignKey.Kind);
        Assert.Equal(Customer, foreignKey.Columns);
        Assert.Null(foreignKey.Condition);
        Assert.Equal(TableOf(customers), foreignKey.Target!.Table);
        Assert.Equal(Customer, foreignKey.Target.Columns);
        Assert.Equal((DataTransformationDependencyKind.Transformation, customers.Id), (foreignKey.Target.Kind, foreignKey.Target.Id));
        Assert.Equal($"customer refers to customer of transformation '{customers.Id}'", foreignKey.Describe(sales.Columns));
        Assert.Equal([foreignKey.Name], await ForeignKeysOfTableAsync(sales));

        // No revision, and an entry in the history that says what it was.
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        var change = (await Transformations.GetChangesAsync(sales.Id))[0];
        Assert.Equal(
            (DataTransformationChangeKind.ConstraintAdded, "ada", "Every sale is of a customer"),
            (change.Kind, change.ChangedBy, change.Comment));
        Assert.Equal(TableOf(customers), change.Constraint!.Target!.Table);

        // The sales now depend on the customers, which are refreshed first, and are what refers to them.
        var graph = await Transformations.GetGraphAsync();
        Assert.Contains(graph.GetUpstream(sales.Id), read => read.Relation == TableOf(customers));
        Assert.Equal([sales.Id], graph.GetDownstream(customers.Id));
        Assert.Equal([customers.Id, sales.Id], graph.GetOrder([sales.Id, customers.Id]));
        Assert.Equal(
            [(sales.Id, foreignKey.Name)],
            (await Transformations.GetReferringAsync(customers.Id)).Select(each => (each.TransformationId, each.ForeignKey.Name)));

        // What its input reads is what it was.
        Assert.DoesNotContain(await Transformations.GetDependenciesAsync(sales.Id), read => read.Relation == TableOf(customers));

        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task AForeignKeyToTheKeyOfAReferenceKeepsTheRowsItRefersToFromBeingRemoved()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var customers = new ReferenceData
        {
            Id = Unique("cust"),
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40), Column("region", SqlDataKind.String)],
            KeyColumns = Customer,
        };
        await References.CreateAsync(customers);
        await InsertRowsAsync(customers.Table, ["customer"], ["acme"], ["globex"], ["initech"]);
        await Refreshes.RefreshAsync(sales.Id);

        await Transformations.AddForeignKeyAsync(sales.Id, Customer, DataTransformationDependencyKind.Reference, customers.Id);

        var foreignKey = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Equal($"customer refers to customer of reference '{customers.Id}'", foreignKey.Describe(sales.Columns));
        Assert.Contains((await Transformations.GetGraphAsync()).GetUpstream(sales.Id), read => read.Relation == customers.Table);

        // A row that nothing refers to can go. One that a sale refers to cannot, and neither can the reference.
        await Controller.ExecuteAsync(new DeleteRowsByKeyCommand(customers.Table, [["initech"]]));
        var removed = await AssertBreaksAsync(
            SqlConstraintKind.StillReferenced,
            () => Controller.ExecuteAsync(new DeleteRowsByKeyCommand(customers.Table, [["acme"]])));
        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(() => References.DropAsync(customers.Id));

        Assert.Equal(
            $"Cannot remove rows of reference.{customers.Id} because rows of warehouse.{sales.Id} refer to them through customer.",
            removed.Message);
        Assert.Equal(
            $"Reference '{customers.Id}' cannot be dropped because transformation '{sales.Id}' (through customer) refers to it. " +
            "Drop that foreign key first.",
            dropped.Message);

        // A refresh whose rows refer to a customer the reference does not have fails.
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(orders.Table, [new SqlColumnValue(Customer[0], "umbrella")]) { Filters = Order(2) });
        var failed = await Refreshes.RefreshAsync(sales.Id);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Equal(
            $"Its input was refused. It returns a row that refers to a row of reference '{customers.Id}' that is not there, and its " +
            $"table has the constraint that customer refers to customer of reference '{customers.Id}'.",
            ExecutionOf(failed).Reason);
    }

    [Fact]
    public async Task AForeignKeyRefersToTheIdentityKeyOfATransformationThatHasOneOrToItsMergeKey()
    {
        var orders = await CreateOrdersAsync();
        var customers = await RegisterCustomersAsync(orders, identity: "customer_key");
        await Refreshes.RefreshAsync(customers.Id);
        var accounts = await RegisterOverAsync(
            "accounts",
            $"SELECT customer_key, customer FROM {Dialect.Quote(TableOf(customers))}",
            "customer_key");
        await Refreshes.RefreshAsync(accounts.Id);

        // Left to itself, it refers to the key of the table, which is the identity key.
        await Transformations.AddForeignKeyAsync(
            accounts.Id, [new("customer_key")], DataTransformationDependencyKind.Transformation, customers.Id);
        await Transformations.AddForeignKeyAsync(
            accounts.Id, Customer, DataTransformationDependencyKind.Transformation, customers.Id, Customer);

        Assert.Equal(
            [
                $"customer_key refers to customer_key of transformation '{customers.Id}'",
                $"customer refers to customer of transformation '{customers.Id}'",
            ],
            (await Transformations.GetConstraintsAsync(accounts.Id)).Select(each => each.Describe(accounts.Columns)));
        Assert.Empty(await Transformations.GetProblemsAsync(accounts.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(accounts.Id)).Status);
    }

    [Fact]
    public async Task AForeignKeyThatCannotBeIsRefusedInTheWordsOfTheTransformations()
    {
        var (orders, sales, customers) = await RegisterSalesAndCustomersAsync();
        var activity = await RegisterActivityAsync(sales);
        var shortKeys = new ReferenceData
        {
            Id = Unique("short"),
            Columns = [Column("code", SqlDataKind.String, isNullable: false, maxLength: 20)],
            KeyColumns = [new("code")],
        };
        await References.CreateAsync(shortKeys);
        var missing = Unique("nothing");
        const DataTransformationDependencyKind transformation = DataTransformationDependencyKind.Transformation;
        Task Add(IReadOnlyList<SqlColumnName> columns, DataTransformationDependencyKind kind, string target, IReadOnlyList<SqlColumnName>? keys = null) =>
            Transformations.AddForeignKeyAsync(sales.Id, columns, kind, target, keys);

        var itself = await Assert.ThrowsAsync<ArgumentException>(() => Add(Customer, transformation, sales.Id));
        var unregistered = await Assert.ThrowsAsync<InvalidOperationException>(() => Add(Customer, transformation, missing));
        var noReference = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Add(Customer, DataTransformationDependencyKind.Reference, missing));
        var dataset = await Assert.ThrowsAsync<ArgumentException>(
            () => Add(Customer, DataTransformationDependencyKind.SourceDataset, orders.Source.Id));
        var notAKey = await Assert.ThrowsAsync<ArgumentException>(() => Add([new("order_id")], transformation, activity.Id, [new("total")]));
        var tooMany = await Assert.ThrowsAsync<ArgumentException>(() => Add([new("customer"), new("order_id")], transformation, customers.Id));
        var unknown = await Assert.ThrowsAsync<ArgumentException>(() => Add([new("region")], transformation, customers.Id));
        var kind = await Assert.ThrowsAsync<ArgumentException>(() => Add([new("amount")], transformation, customers.Id));
        var size = await Assert.ThrowsAsync<ArgumentException>(() => Add(Customer, DataTransformationDependencyKind.Reference, shortKeys.Id));
        var circle = await Assert.ThrowsAsync<InvalidOperationException>(() => Add(Customer, transformation, activity.Id));
        await Add(Customer, transformation, customers.Id);
        var same = await Assert.ThrowsAsync<InvalidOperationException>(() => Add(Customer, transformation, customers.Id, Customer));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot refer to its own table. A foreign key refers to the key of a reference or of " +
            "another transformation.",
            itself.Message);
        Assert.Equal($"Transformation '{missing}', which transformation '{sales.Id}' is to refer to, is not registered.", unregistered.Message);
        Assert.Equal($"Reference '{missing}', which transformation '{sales.Id}' is to refer to, does not exist.", noReference.Message);
        Assert.Equal(
            $"A foreign key of transformation '{sales.Id}' refers to a reference or to a transformation, not to SourceDataset.",
            dataset.Message);
        Assert.Equal(
            $"A foreign key to transformation '{activity.Id}' refers to its key, which is customer, and not to total.", notAKey.Message);
        Assert.Equal(
            $"A foreign key to customer of transformation '{customers.Id}' needs one column for each of them, not 2 columns.",
            tooMany.Message);
        Assert.Equal(
            $"The table of transformation '{sales.Id}' has no column named 'region' to refer to transformation '{customers.Id}' with.",
            unknown.Message);
        Assert.StartsWith(
            $"Column 'amount' of transformation '{sales.Id}' cannot refer to 'customer' of transformation '{customers.Id}': it holds Decimal values",
            kind.Message);
        Assert.Equal(
            $"Column 'customer' of transformation '{sales.Id}' cannot refer to 'code' of reference '{shortKeys.Id}': it holds at most 40 " +
            "characters and 'code' holds at most 20. Both must hold text of the same length.",
            size.Message);
        Assert.Equal(
            $"Transformation '{sales.Id}' cannot refer to transformation '{activity.Id}', because '{activity.Id}' is built on " +
            $"'{sales.Id}'. Each would then have to be refreshed before the other.",
            circle.Message);
        Assert.Equal(
            $"The table of transformation '{sales.Id}' already has the constraint that customer refers to customer of transformation " +
            $"'{customers.Id}'.",
            same.Message);

        // Only the one that could be was added.
        Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Equal(2, (await Transformations.GetChangesAsync(sales.Id)).Count);
    }

    [Fact]
    public async Task AForeignKeyThatTheRowsOfTheTableBreakIsRefusedAndNothingComesOfIt()
    {
        var (_, sales, customers) = await RegisterSalesAndCustomersAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // The customers have not been refreshed, so no sale has its customer there.
        var refused = await Assert.ThrowsAsync<SqlBatchException>(() => ReferToCustomersAsync(sales, customers));

        Assert.Equal(
            $"Cannot create a foreign key from customer of table warehouse.{sales.Id} to customer of table " +
            $"warehouse.{customers.Id} because rows of warehouse.{sales.Id} refer to rows of warehouse.{customers.Id} that do not exist.",
            refused.Failure.Reason);
        Assert.DoesNotContain("fk_", refused.Message);
        Assert.Empty(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Empty(await ForeignKeysOfTableAsync(sales));
        Assert.Single(await Transformations.GetChangesAsync(sales.Id));
    }

    // Refreshing

    [Fact]
    public async Task ARefreshWhoseRowsReferToARowThatIsNotThereFailsAndLeavesTheTableAsItWas()
    {
        var (orders, sales, customers) = await RegisterSalesAndCustomersAsync();
        await ReferToCustomersAsync(sales, customers);

        // The customers have yet to be refreshed.
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Equal(
            $"Its input was refused. It returns a row that refers to a row of transformation '{customers.Id}' that is not there, and " +
            $"its table has the constraint that customer refers to customer of transformation '{customers.Id}'.",
            ExecutionOf(failed).Reason);
        Assert.Empty(await PublishedAsync(sales));

        // Refreshed together, the customers come first.
        var run = await Refreshes.RefreshManyAsync([sales.Id, customers.Id]);
        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal([customers.Id, sales.Id], run.Executions.Select(execution => execution.TransformationId));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);

        // A new customer and their sale arrive together.
        await AddOrderAsync(orders, 4, "initech", 5m);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id, withUpstream: true)).Status);
        Assert.Equal(["acme", "globex", "initech"], await CustomersOfAsync(customers));
    }

    [Fact]
    public async Task ARefreshThatWouldLeaveOutARowThatOthersReferToFailsUntilTheyNoLongerDo()
    {
        var (orders, sales, customers) = await RegisterSalesAndCustomersAsync();
        await Refreshes.RefreshManyAsync([customers.Id, sales.Id]);
        await ReferToCustomersAsync(sales, customers);

        // Globex and its one order leave the outside system.
        await RemoveOrderAsync(orders, 2);
        var run = await Refreshes.RefreshManyAsync([customers.Id, sales.Id]);

        // The customers come first, and cannot let globex go while a sale refers to it. The sales wait on them.
        Assert.Equal(DataRefreshStatus.Failed, run.Status);
        var (first, second) = (run.Executions[0], run.Executions[1]);
        Assert.Equal((customers.Id, DataRefreshStatus.Failed), (first.TransformationId, first.Status));
        Assert.Equal(
            $"Its input was refused. It leaves out rows that rows of transformation '{sales.Id}' still refer to, and that table has " +
            $"the constraint that customer refers to customer of transformation '{customers.Id}'.",
            first.Reason);
        Assert.Equal((sales.Id, DataRefreshStatus.Skipped), (second.TransformationId, second.Status));
        Assert.Equal(["acme", "globex"], await CustomersOfAsync(customers));

        // Once the sales have let it go, so can the customers.
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(customers.Id)).Status);
        Assert.Equal(["acme"], await CustomersOfAsync(customers));
    }

    // Changing and removing

    [Fact]
    public async Task ATransformationThatOthersReferToCannotReadThemOrBeRemovedUntilTheForeignKeyIsDropped()
    {
        var (_, sales, customers) = await RegisterSalesAndCustomersAsync();
        await ReferToCustomersAsync(sales, customers);
        var foreignKey = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));

        var reading = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(
            Changed(customers, sql: $"SELECT DISTINCT customer FROM {Dialect.Quote(TableOf(sales))}")));
        var removing = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(customers.Id));

        Assert.StartsWith(
            $"Transformation '{customers.Id}' cannot be changed because transformations would then read each other in a circle",
            reading.Message);
        Assert.Equal(
            $"Transformation '{customers.Id}' cannot be removed because transformation '{sales.Id}' (through customer) refers to its " +
            $"table, warehouse.{customers.Id}. Drop that foreign key first.",
            removing.Message);

        await Transformations.DropConstraintAsync(sales.Id, foreignKey.Name, new SqlContext { User = "ada" });

        Assert.Empty(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Empty(await ForeignKeysOfTableAsync(sales));
        Assert.Empty(await Transformations.GetReferringAsync(customers.Id));
        var dropped = (await Transformations.GetChangesAsync(sales.Id))[0];
        Assert.Equal(DataTransformationChangeKind.ConstraintDropped, dropped.Kind);
        Assert.Equal($"customer refers to customer of transformation '{customers.Id}'", dropped.Constraint!.Describe(sales.Columns));
        Assert.DoesNotContain((await Transformations.GetGraphAsync()).GetUpstream(sales.Id), read => read.Relation == TableOf(customers));

        await Transformations.RemoveAsync(customers.Id);
    }

    [Fact]
    public async Task ATransformationWithAForeignKeyIsRemovedWithIt()
    {
        var (_, sales, customers) = await RegisterSalesAndCustomersAsync();
        await ReferToCustomersAsync(sales, customers);

        await Transformations.RemoveAsync(sales.Id);

        Assert.Empty(await Transformations.GetReferringAsync(customers.Id));
        await Transformations.RemoveAsync(customers.Id);
    }

    [Fact]
    public async Task ATransformationThatOthersReferToCanBeGivenAnIdentityKeyAndTheyStillReferToItsMergeKey()
    {
        var (orders, sales, customers) = await RegisterSalesAndCustomersAsync();
        await Refreshes.RefreshManyAsync([customers.Id, sales.Id]);
        await ReferToCustomersAsync(sales, customers);
        var foreignKey = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));

        await Transformations.ChangeAsync(new DataTransformation
        {
            Id = customers.Id,
            InputSql = customers.InputSql,
            Columns = customers.Columns,
            MergeKeyColumns = customers.MergeKeyColumns,
            IdentityColumn = new SqlColumnName("customer_key"),
        });

        // The foreign key is there under its name, and still holds.
        Assert.Equal([foreignKey.Name], await ForeignKeysOfTableAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(customers.Id));
        await RemoveOrderAsync(orders, 2);
        Assert.Equal(DataRefreshStatus.Failed, (await Refreshes.RefreshAsync(customers.Id)).Status);
    }

    [Fact]
    public async Task AForeignKeyThatIsGoneFromTheTableIsAProblem()
    {
        var (_, sales, customers) = await RegisterSalesAndCustomersAsync();
        await ReferToCustomersAsync(sales, customers);
        var foreignKey = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));

        await Controller.ExecuteAsync(new DropForeignKeyCommand(TableOf(sales), foreignKey.Name));

        Assert.Equal(
            [
                $"Its table, warehouse.{sales.Id}, no longer has its constraint that customer refers to customer of transformation " +
                $"'{customers.Id}'.",
            ],
            await Transformations.GetProblemsAsync(sales.Id));
    }
}
