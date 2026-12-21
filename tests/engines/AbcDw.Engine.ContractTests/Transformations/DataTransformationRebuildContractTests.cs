using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The procedures that create and delete the table of a transformation, which hold all of it:
/// the table, its constraints and indexes, and the views of its validations. A change that the
/// table cannot take with its rows deletes it and creates it again with them, empty.
/// </summary>
public abstract class DataTransformationRebuildContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private static readonly SqlColumnName[] Customer = [new("customer")];

    private DataValidationController Validations => new(Controller);

    /// <summary>A transformation with one row for each customer the orders have, its merge key the customer.</summary>
    private async Task<DataTransformation> RegisterCustomersAsync(Orders orders)
    {
        var sql = $"SELECT DISTINCT customer FROM {Dialect.Quote(orders.Dataset)}";
        var customers = new DataTransformation
        {
            Id = Unique("customers"),
            InputSql = sql,
            Columns = (await Transformations.InspectAsync(sql)).Columns,
            MergeKeyColumns = Customer,
        };
        await Transformations.RegisterAsync(customers);
        return customers;
    }

    /// <summary>The names of what the table has besides its columns and its key: its indexes, unique constraints, checks, and foreign keys.</summary>
    private async Task<string[]> PartsOfTableAsync(DataTransformation transformation)
    {
        var table = (await Controller.QueryAsync(new GetTableQuery(TableOf(transformation))))!;
        var unique = (await Controller.QueryAsync(new GetRelationConstraintsQuery(TableOf(transformation))) ?? [])
            .Where(constraint => constraint.Kind is SqlRelationConstraintKind.Unique)
            .Select(constraint => constraint.Name);
        return table.Indexes.Select(index => index.Name)
            .Concat(unique)
            .Concat(table.Checks.Select(check => check.Name))
            .Concat(table.ForeignKeys.Select(foreignKey => foreignKey.Name))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private Task<bool> ViewExistsAsync(SqlObjectName view) =>
        Controller.QueryAsync(new ObjectExistsQuery(view, SqlObjectKind.View));

    [Fact]
    public async Task TheProceduresDeleteTheTableWithTheViewsOfItsValidationsAndCreateItAgainWithAllItHad()
    {
        var orders = await CreateOrdersAsync();
        var customers = await RegisterCustomersAsync(orders);
        var sales = Sales(orders);
        await Transformations.RegisterAsync(sales);
        await Refreshes.RefreshManyAsync([customers.Id, sales.Id]);

        await Transformations.AddIndexAsync(sales.Id, [new SqlSort(new("amount"), Descending: true)]);
        await Transformations.AddUniqueConstraintAsync(sales.Id, [new("customer"), new("amount")]);
        await Transformations.AddCheckAsync(sales.Id, new SqlCheckCondition
        {
            Kind = SqlCheckKind.Compare,
            Column = new("amount"),
            Comparison = SqlComparison.GreaterThanOrEqual,
            Values = ["0"],
        });
        await Transformations.AddForeignKeyAsync(sales.Id, Customer, DataTransformationDependencyKind.Transformation, customers.Id);

        // A validation whose SQL holds a quote, which the procedure has to hand on as it is.
        var validation = await Validations.AddAsync(new DataValidation
        {
            Subject = DataValidationSubject.Transformation(sales.Id),
            Level = DataValidationLevel.Row,
            Severity = DataValidationSeverity.Error,
            Name = "No unknown customers",
            Sql = $"SELECT * FROM {Dialect.Quote(TableOf(sales))} WHERE customer = 'nobody''s'",
        });
        var views = new[]
        {
            DataValidationView.NameOf(DataValidationSubject.Transformation(sales.Id), DataValidationLevel.Aggregate, 1),
            DataValidationView.Of(validation).Name,
        };
        var parts = await PartsOfTableAsync(sales);
        Assert.Equal(4, parts.Length);

        // The procedures are as AbcDw generates them, so nothing is reported of them.
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        await Controller.ExecuteAsync(new ExecuteProcedureCommand(DataTransformationInternalDefinition.DeleteProcedureOf(sales.Id)));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(TableOf(sales), SqlObjectKind.Table)));
        foreach (var view in views)
        {
            Assert.False(await ViewExistsAsync(view));
        }

        await Controller.ExecuteAsync(new ExecuteProcedureCommand(DataTransformationInternalDefinition.CreateProcedureOf(sales.Id)));

        Assert.Equal(parts, await PartsOfTableAsync(sales));
        foreach (var view in views)
        {
            Assert.True(await ViewExistsAsync(view));
        }

        Assert.Empty(await PublishedAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
    }

    /// <summary>The sales as they are to be, with the columns given and the SQL that returns them.</summary>
    private DataTransformation Reshaped(DataTransformation sales, Orders orders, string select, params SqlColumn[] columns) => new()
    {
        Id = sales.Id,
        InputSql = $"SELECT {select} FROM {Dialect.Quote(orders.Dataset)}",
        Columns = columns,
        MergeKeyColumns = sales.MergeKeyColumns,
    };

    private static SqlColumn OrderId => Column("order_id", SqlDataKind.Int64);

    private static SqlColumn CustomerColumn => Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40);

    private static SqlColumn Amount => Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2);

    [Fact]
    public async Task AChangeTheTableCannotTakeWithItsRowsClearsItOnlyWhenThatIsAllowedAndSaysSo()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var subject = DataValidationSubject.Transformation(sales.Id);
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.AddIndexAsync(sales.Id, [new SqlSort(new("customer"))]);

        // Refreshed, it was checked, and it has rows.
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.GetStateAsync(sales.Id)).LatestExecution!.Status);
        Assert.Equal((1, 1, 0), Checked(await Validations.GetSummaryAsync(subject)));
        Assert.Null((await Refreshes.GetStateAsync(sales.Id)).Cleared);

        // The amount comes before the customer.
        var moved = Reshaped(sales, orders, "order_id, amount, customer", OrderId, Amount, CustomerColumn);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(moved));
        Assert.Equal(
            $"Transformation '{sales.Id}' can only be changed this way by clearing its table, because its columns are put in " +
            "another order. Allow its table to be cleared to make the change.",
            refused.Message);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);

        var (_, clearing) = await Transformations.PlanChangeWithClearingAsync(moved, clearTable: true);
        Assert.Equal(
            [
                "Its table is cleared, because its columns are put in another order: the 3 rows it holds are deleted. It stays " +
                "empty until it is refreshed.",
            ],
            clearing!.Describe(sales.Columns));

        await Transformations.ChangeAsync(moved, clearTable: true, new SqlContext { User = "ada", Comment = "Amount first" });

        // The table is as the new revision has it, empty, with its index and the view of its validation.
        var read = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(2, read.Revision);
        Assert.Equal(
            ["order_id", "amount", "customer"],
            ColumnNames((await Controller.QueryAsync(new GetTableQuery(TableOf(sales))))!.Columns));
        Assert.Empty(await PublishedAsync(sales));
        Assert.Single(await Transformations.GetIndexesAsync(sales.Id));
        Assert.Single(await PartsOfTableAsync(sales));
        Assert.True(await ViewExistsAsync(
            DataValidationView.NameOf(DataValidationSubject.Transformation(sales.Id), DataValidationLevel.Aggregate, 1)));
        Assert.Null((await Refreshes.GetStateAsync(sales.Id)).Publication);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // The entry of the change says that it cleared the table.
        var change = (await Transformations.GetChangesAsync(sales.Id))[0];
        Assert.Equal(
            (DataTransformationChangeKind.Changed, 2, "ada", "Amount first"), (change.Kind, change.Revision, change.ChangedBy, change.Comment));
        Assert.Equal([sales.Id], change.ClearedTables);

        // It stands as cleared, whatever its last refresh did, and its validation has yet to be checked again.
        var cleared = (await Refreshes.GetStateAsync(sales.Id)).Cleared!;
        Assert.Equal((sales.Id, change.Sequence, change.ChangedAt, "ada"), (cleared.ByTransformationId, cleared.Sequence, cleared.At, cleared.By));
        Assert.Equal((1, 0, 1), Checked(await Validations.GetSummaryAsync(subject)));
        Assert.Null((await Validations.GetSummaryAsync(subject)).Status);

        // A refresh ends that: it is refreshed and checked again.
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Null((await Refreshes.GetStateAsync(sales.Id)).Cleared);
        Assert.Equal((1, 1, 0), Checked(await Validations.GetSummaryAsync(subject)));
    }

    /// <summary>How many validations there are, how many passed, and how many have yet to be checked.</summary>
    private static (int Total, int Passed, int NotChecked) Checked(DataValidationSummary summary) =>
        (summary.Total, summary.Passed, summary.NotChecked);

    [Fact]
    public async Task IndexesAndConstraintsTheNewColumnsLeaveNoRoomForGoAndEachIsAnEntryOfItsOwn()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Transformations.AddIndexAsync(sales.Id, [new SqlSort(new("amount"))]);
        await Transformations.AddIndexAsync(sales.Id, [new SqlSort(new("customer"))]);
        await Transformations.AddCheckAsync(sales.Id, new SqlCheckCondition
        {
            Kind = SqlCheckKind.Compare,
            Column = new("amount"),
            Comparison = SqlComparison.GreaterThanOrEqual,
            Values = ["0"],
        });
        await Transformations.AddUniqueConstraintAsync(sales.Id, [new("order_id"), new("customer")]);

        // The amount is taken away.
        var narrowed = Reshaped(sales, orders, "order_id, customer", OrderId, CustomerColumn);
        var (_, clearing) = await Transformations.PlanChangeWithClearingAsync(narrowed, clearTable: true);
        await Transformations.ChangeAsync(narrowed, clearTable: true);

        Assert.Equal(
            [
                "Its table is cleared, because column 'amount' is taken away: it holds no rows. It stays empty until it is " +
                "refreshed.",
                "Its index ordered by amount goes, because the columns no longer allow it.",
                "Its constraint that amount is at least 0 goes, because the columns no longer allow it.",
            ],
            clearing!.Describe(sales.Columns));
        Assert.Equal(["customer"], (await Transformations.GetIndexesAsync(sales.Id)).Select(index => index.OrderedBy));
        Assert.Equal(
            ["order_id, customer are unique together"],
            (await Transformations.GetConstraintsAsync(sales.Id)).Select(constraint => constraint.Describe(narrowed.Columns)));
        Assert.Equal(2, (await PartsOfTableAsync(sales)).Length);
        Assert.Equal(
            [
                DataTransformationChangeKind.ConstraintDropped,
                DataTransformationChangeKind.IndexDropped,
                DataTransformationChangeKind.Changed,
            ],
            (await Transformations.GetChangesAsync(sales.Id)).Take(3).Select(change => change.Kind));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task TheTablesWhoseRowsReferToItAreClearedFirstAndTheirForeignKeysComeBack()
    {
        var orders = await CreateOrdersAsync();
        var customers = await RegisterCustomersAsync(orders);
        var sales = Sales(orders);
        await Transformations.RegisterAsync(sales);
        var notes = await RegisterOverAsync("notes", $"SELECT order_id, customer AS note FROM {Published(sales)}", "order_id");
        await Transformations.AddForeignKeyAsync(sales.Id, Customer, DataTransformationDependencyKind.Transformation, customers.Id);
        await Transformations.AddForeignKeyAsync(notes.Id, [new("order_id")], DataTransformationDependencyKind.Transformation, sales.Id);
        await Refreshes.RefreshManyAsync([customers.Id, sales.Id, notes.Id]);
        var salesKey = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id)).Name;

        // The customers get a column before the one they have.
        var sql = $"SELECT 1 AS rank, customer FROM {Dialect.Quote(orders.Dataset)} GROUP BY customer";
        var ranked = new DataTransformation
        {
            Id = customers.Id,
            InputSql = sql,
            Columns = (await Transformations.InspectAsync(sql)).Columns,
            MergeKeyColumns = Customer,
        };
        var (_, clearing) = await Transformations.PlanChangeWithClearingAsync(ranked, clearTable: true);
        await Transformations.ChangeAsync(ranked, clearTable: true);

        // The notes refer to the sales, which refer to the customers: the notes are cleared first.
        Assert.Equal([notes.Id, sales.Id], clearing!.AlsoCleared);
        Assert.Equal([customers.Id, notes.Id, sales.Id], (await Transformations.GetChangesAsync(customers.Id))[0].ClearedTables);
        Assert.Empty(await PublishedAsync(sales));
        Assert.Null((await Refreshes.GetStateAsync(sales.Id)).Publication);
        Assert.Null((await Refreshes.GetStateAsync(notes.Id)).Publication);

        // Each stands as cleared by the change to the customers, and none of their validations counts as checked.
        foreach (var each in new[] { customers, sales, notes })
        {
            Assert.Equal(customers.Id, (await Refreshes.GetStateAsync(each.Id)).Cleared!.ByTransformationId);
            Assert.Equal(1, (await Validations.GetSummaryAsync(DataValidationSubject.Transformation(each.Id))).NotChecked);
        }

        // The foreign key of the sales is there again under its name, and the three are refreshed in order.
        Assert.Contains(salesKey, await PartsOfTableAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(customers.Id));
        var run = await Refreshes.RefreshAsync(customers.Id, withDownstream: true);
        Assert.Equal(DataRefreshStatus.Succeeded, run.Status);
        Assert.Equal([customers.Id, sales.Id, notes.Id], run.Executions.Select(execution => execution.TransformationId));
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Null((await Refreshes.GetStateAsync(notes.Id)).Cleared);
    }

    [Fact]
    public async Task TheViewsOfOtherTransformationsThatReadTheTableAreMadeAgainAndTheirTablesKeepTheirRows()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var activity = await RegisterActivityAsync(sales);
        await Refreshes.RefreshAsync(sales.Id, withDownstream: true);

        await Transformations.ChangeAsync(
            Reshaped(sales, orders, "order_id, amount, customer", OrderId, Amount, CustomerColumn), clearTable: true);

        Assert.Empty(await PublishedAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(activity.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id, withDownstream: true)).Status);
    }

    [Fact]
    public async Task TakingAwayAColumnThatSomethingElseReadsOrRefersToIsRefusedInWordsAndNothingIsChanged()
    {
        var orders = await CreateOrdersAsync();
        var customers = await RegisterCustomersAsync(orders);
        var sales = Sales(orders);
        await Transformations.RegisterAsync(sales);
        var activity = await RegisterActivityAsync(sales);
        await Transformations.AddForeignKeyAsync(sales.Id, Customer, DataTransformationDependencyKind.Transformation, customers.Id);
        await Validations.AddAsync(new DataValidation
        {
            Subject = DataValidationSubject.Transformation(sales.Id),
            Level = DataValidationLevel.Row,
            Severity = DataValidationSeverity.Warning,
            Name = "No small amounts",
            Sql = $"SELECT * FROM {Published(sales)} WHERE amount < 1",
        });
        var unmanaged = new SqlObjectName(orders.Table.Schema, "looks_at_sales");
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = unmanaged,
            Definition = $"SELECT order_id FROM {Published(sales)}",
        }));

        // The activity reads the amount, and so does the validation.
        var withoutAmount = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(
            Reshaped(sales, orders, "order_id, customer", OrderId, CustomerColumn), clearTable: true));

        // The customer is what the sales refer to the customers by, and what they are known by.
        var renamedCustomer = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(new DataTransformation
        {
            Id = customers.Id,
            InputSql = $"SELECT DISTINCT customer AS name FROM {Dialect.Quote(orders.Dataset)}",
            Columns = [Column("name", SqlDataKind.String, isNullable: false, maxLength: 40)],
            MergeKeyColumns = [new("name")],
        }, clearTable: true));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be changed this way, because view {unmanaged.Schema}.{unmanaged.Name} reads its " +
            $"table, transformation '{activity.Id}' reads column 'amount' and validation 2 of transformation '{sales.Id}' reads " +
            "column 'amount'. Change those first.",
            withoutAmount.Message);
        Assert.Equal(
            $"Transformation '{customers.Id}' cannot be changed this way, because transformation '{sales.Id}' refers to column " +
            "'customer' of its table (through customer). Change that first.",
            renamedCustomer.Message);
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        Assert.Equal(1, (await Transformations.GetAsync(customers.Id))!.Revision);
    }
}
