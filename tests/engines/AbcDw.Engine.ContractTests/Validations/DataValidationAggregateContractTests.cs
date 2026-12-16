using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Aggregate validations: a validation whose SQL aggregates the rows of its transformation
/// and keeps what fails, so that what it returns are not rows of the table. And the one every
/// transformation is given when it is registered, which says whether its table has rows.
/// </summary>
/// <remarks>
/// What holds for every validation whatever its level is in <see cref="DataValidationContractTests"/>.
/// </remarks>
public abstract class DataValidationAggregateContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private DataValidationController Validations => new(Controller);

    private static DataValidationSubject SubjectOf(DataTransformation transformation) =>
        DataValidationSubject.Transformation(transformation.Id);

    private static SqlObjectName ViewOf(DataTransformation transformation, DataValidationLevel level, int number) =>
        DataValidationView.NameOf(SubjectOf(transformation), level, number);

    private Task<bool> ViewExistsAsync(DataTransformation transformation, DataValidationLevel level, int number) =>
        Controller.QueryAsync(new ObjectExistsQuery(ViewOf(transformation, level, number), SqlObjectKind.View));

    /// <summary>
    /// A registered sales transformation whose table holds four orders, as a refresh would
    /// have left it: two of acme, one of globex, and one of initech.
    /// </summary>
    private async Task<(Orders Orders, DataTransformation Sales)> RegisterSalesWithRowsAsync()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await InsertRowsAsync(
            TableOf(sales),
            ["order_id", "customer", "amount"],
            [1L, "acme", 10.5m],
            [2L, "globex", 20m],
            [3L, "acme", null],
            [4L, "initech", 40m]);
        return (orders, sales);
    }

    /// <summary>An aggregate validation of a sales transformation that returns the customers a condition on their orders picks.</summary>
    private DataValidation CustomersHaving(
        DataTransformation sales, string having, DataValidationSeverity severity = DataValidationSeverity.Error) => new()
    {
        Subject = SubjectOf(sales),
        Level = DataValidationLevel.Aggregate,
        Severity = severity,
        Name = $"No customer having {having}",
        Sql = $"SELECT customer, COUNT(*) AS orders FROM {Published(sales)} GROUP BY customer HAVING {having}",
    };

    private async Task<string[]> DescribeAsync(BatchCommand plan)
    {
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        return preview.Steps.Select(step => step.Description).ToArray();
    }

    /// <summary>The rows of a set, with every whole number as the same kind, since the engines do not count in the same one.</summary>
    private static object?[][] Rows(SqlRowSet set) => set.Rows
        .Select(row => row.Select(value => value is int or short ? Convert.ToInt64(value) : value).ToArray())
        .ToArray();

    private static (int?, int?, int?) ValidationsOf(DataRefreshExecution execution) =>
        (execution.Validations, execution.ValidationWarnings, execution.ValidationErrors);

    // The validation a transformation is given

    [Fact]
    public async Task ATransformationIsGivenAValidationThatItHasRowsWhenItIsRegistered()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        var subject = SubjectOf(sales);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var steps = await DescribeAsync(await Transformations.PlanRegisterAsync(sales));
        await Transformations.RegisterAsync(sales, new SqlContext { User = "ada" });

        // It is added last, once the table its view reads is there.
        Assert.Equal(
            [
                $"Run procedure transform.up_create_{sales.Id}",
                "Insert 1 row into table validation_registry.validation",
                "Insert 1 row into table validation_registry.validation_change",
                $"Create or replace view validation.{sales.Id}__a0001",
            ],
            steps.TakeLast(4));

        var given = Assert.Single(await Validations.ListAsync(subject));
        Assert.Equal(
            (1, "Has rows", "The table holds at least one row.", DataValidationLevel.Aggregate, DataValidationSeverity.Error, 1),
            (given.Validation.Number, given.Validation.Name, given.Validation.Description, given.Validation.Level,
                given.Validation.Severity, given.Validation.Revision));
        Assert.Equal(
            $"SELECT COUNT(*) AS row_count\nFROM {Published(sales)}\nHAVING COUNT(*) = 0", given.Validation.Sql);
        Assert.Equal(("ada", "ada"), (given.CreatedBy, given.ChangedBy));
        Assert.InRange(given.CreatedAt, before, DateTimeOffset.UtcNow.AddSeconds(1));

        // Registering loads nothing, so there is nothing to check it against yet.
        Assert.Null(given.Check);
        var summary = await Validations.GetSummaryAsync(subject);
        Assert.Equal(new DataValidationSummary(Total: 1, Passed: 0, Warnings: 0, Errors: 0, NotChecked: 1), summary);
        Assert.Null(summary.Status);

        // It is a view like that of any validation, under the letter of its level.
        Assert.True(await ViewExistsAsync(sales, DataValidationLevel.Aggregate, 1));
        var view = await Validations.ReadViewAsync(subject, 1);
        Assert.Equal(["row_count"], ColumnNames(view!.Columns));
        Assert.Equal([TableOf(sales)], view.Dependencies.Select(dependency => dependency.Relation));
        Assert.Empty(await Validations.GetProblemsAsync(subject, 1));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // The next validation gets the next number, and the view goes with the transformation.
        Assert.Equal(2, (await Validations.AddAsync(CustomersHaving(sales, "COUNT(*) > 100"))).Number);
        Assert.Equal(
            [
                $"Drop view validation.{sales.Id}__a0001 if it exists",
                $"Drop view validation.{sales.Id}__a0002 if it exists",
            ],
            (await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id))).Skip(1).Take(2));
        await Transformations.RemoveAsync(sales.Id);
        Assert.False(await ViewExistsAsync(sales, DataValidationLevel.Aggregate, 1));
    }

    [Fact]
    public async Task TheValidationItIsGivenFailsWhileTheTableIsEmptyAndPassesOnceItHasRows()
    {
        var (_, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);

        var empty = await Validations.CheckAsync(subject, 1);
        var found = await Validations.GetRowsAsync(subject, 1, 10);

        // What it returns is what it found: that there are no rows.
        Assert.Equal((DataValidationOutcome.Failed, 1L), (empty.Outcome, empty.FailingRows));
        Assert.Equal(["row_count"], ColumnNames(found.Columns));
        Assert.Equal(new object?[][] { [0L] }, Rows(found));
        Assert.Equal(DataValidationStatus.Invalid, (await Validations.GetSummaryAsync(subject)).Status);

        await InsertRowsAsync(TableOf(sales), ["order_id", "customer", "amount"], [1L, "acme", 10.5m]);
        var filled = await Validations.CheckAsync(subject, 1);

        Assert.Equal((DataValidationOutcome.Passed, 0L), (filled.Outcome, filled.FailingRows));
        Assert.Equal(0, (await Validations.GetRowsAsync(subject, 1, 10)).TotalRowCount);
        Assert.Equal(DataValidationStatus.Healthy, (await Validations.GetSummaryAsync(subject)).Status);
    }

    [Fact]
    public async Task ARefreshSaysWhetherWhatItPublishedHasRows()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);
        foreach (var id in new long[] { 1, 2, 3 })
        {
            await RemoveOrderAsync(orders, id);
        }

        // The outside system has no orders, so the refresh succeeds and publishes none.
        var nothing = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        Assert.Equal(DataRefreshStatus.Succeeded, nothing.Status);
        Assert.Equal((1, 0, 1), ValidationsOf(nothing));
        Assert.Equal(DataValidationStatus.Invalid, nothing.ValidationStatus);
        var check = Assert.Single(await Validations.ListChecksOfExecutionAsync(nothing.Id));
        Assert.Equal((1, DataValidationOutcome.Failed, 1L), (check.Number, check.Outcome, check.FailingRows));

        await AddOrderAsync(orders, 7, "acme", 70m);
        var something = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        Assert.Equal((1, 0, 0), ValidationsOf(something));
        Assert.Equal(DataValidationStatus.Healthy, something.ValidationStatus);
        Assert.Equal(DataValidationStatus.Healthy, (await Validations.GetSummaryAsync(subject)).Status);
    }

    [Fact]
    public async Task TheValidationItIsGivenCanBeChangedAndRemovedLikeAnyOther()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var given = (await Validations.GetAsync(subject, 1))!.Validation;
        await Validations.CheckAsync(subject, 1);

        // It asks for more rows than there are, and matters less.
        await Validations.ChangeAsync(new DataValidation
        {
            Subject = subject,
            Number = 1,
            Level = given.Level,
            Severity = DataValidationSeverity.Warning,
            Name = "Has at least ten rows",
            Sql = $"SELECT COUNT(*) AS row_count FROM {Published(sales)} HAVING COUNT(*) < 10",
        });

        var changed = (await Validations.GetAsync(subject, 1))!;
        Assert.Equal(
            ("Has at least ten rows", DataValidationSeverity.Warning, 2, DataValidationLevel.Aggregate),
            (changed.Validation.Name, changed.Validation.Severity, changed.Validation.Revision, changed.Validation.Level));
        Assert.Null(changed.Check);
        var check = await Validations.CheckAsync(subject, 1);
        Assert.Equal((DataValidationOutcome.Failed, 1L), (check.Outcome, check.FailingRows));
        Assert.Equal(new object?[][] { [4L] }, Rows(await Validations.GetRowsAsync(subject, 1, 10)));
        Assert.Equal(DataValidationStatus.Warnings, (await Validations.GetSummaryAsync(subject)).Status);

        // Removed, it is gone for good: nothing gives the transformation another, and its number stays taken.
        await Validations.RemoveAsync(subject, 1);
        Assert.Empty(await Validations.ListAsync(subject));
        Assert.Equal(DataValidationSummary.None, await Validations.GetSummaryAsync(subject));
        Assert.False(await ViewExistsAsync(sales, DataValidationLevel.Aggregate, 1));
        var execution = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));
        Assert.Equal((0, 0, 0), ValidationsOf(execution));
        Assert.Equal(2, (await Validations.AddAsync(CustomersHaving(sales, "COUNT(*) > 100"))).Number);
    }

    [Fact]
    public async Task ATransformationIsNotRegisteredWhileSomethingHasTheNameOfTheViewOfItsValidation()
    {
        var (_, other) = await RegisterSalesAsync();
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);
        var taken = ViewOf(sales, DataValidationLevel.Aggregate, 1);
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(
            new SqlView { Name = taken, Definition = $"SELECT customer FROM {Published(other)}" }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RegisterAsync(sales));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be registered because {Label(taken)} already exists and is not part of " +
            "a transformation.",
            refusal.Message);
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Equal(["customer"], ColumnNames((await Controller.QueryAsync(new GetViewQuery(taken)))!.Columns));

        // A view that is no validation is not taken for one, whatever it is called.
        var kept = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(other.Id));
        Assert.Equal(
            $"Transformation '{other.Id}' cannot be removed because view {Label(taken)} reads its table, warehouse.{other.Id}.",
            kept.Message);
        await Controller.ExecuteAsync(new DropObjectCommand(taken, SqlObjectKind.View));
        await Transformations.RegisterAsync(sales);
    }

    [Fact]
    public async Task AViewNamedAsAValidationOfTheOtherLevelIsNoValidation()
    {
        var orders = await CreateOrdersAsync();
        var (sales, invoices) = (Sales(orders), Sales(orders));
        await Transformations.RegisterAsync(sales);
        await Transformations.RegisterAsync(invoices);

        // Validation 1 of the invoices is an aggregate one. A view under its number and the letter of rows is not it.
        var stray = ViewOf(invoices, DataValidationLevel.Row, 1);
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(
            new SqlView { Name = stray, Definition = $"SELECT order_id FROM {Published(sales)}" }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because view {Label(stray)} reads its table, warehouse.{sales.Id}.",
            refusal.Message);
    }

    [Fact]
    public async Task ATransformationWhoseIdIsAWordOfSqlIsGivenItsValidationToo()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders, id: "order");
        var subject = SubjectOf(sales);

        await Transformations.RegisterAsync(sales);
        try
        {
            Assert.Equal(DataValidationOutcome.Failed, (await Validations.CheckAsync(subject, 1)).Outcome);
            var execution = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));
            Assert.Equal((1, 0, 0), ValidationsOf(execution));
        }
        finally
        {
            // The ID is the same each time the test runs, so it is given back.
            await Transformations.RemoveAsync(sales.Id);
        }
    }

    // Aggregate validations that a person writes

    [Fact]
    public async Task AnAggregateValidationReturnsWhatItFoundAndNeedNotReturnTheIdColumns()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var twice = CustomersHaving(sales, "COUNT(*) > 1");

        // As a validation of rows the same SQL is refused: no column tells which rows of the table fail.
        var asRows = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.InspectAsync(subject, DataValidationLevel.Row, twice.Sql));
        var inspection = await Validations.InspectAsync(subject, DataValidationLevel.Aggregate, twice.Sql);
        var preview = await Validations.PreviewRowsAsync(subject, DataValidationLevel.Aggregate, twice.Sql, 10);
        var (planned, plan) = await Validations.PlanAddAsync(twice);
        var steps = await DescribeAsync(plan);
        var added = await Validations.AddAsync(twice);

        Assert.Equal(
            $"A validation of transformation '{sales.Id}' must return its merge key column, order_id, so that each row that " +
            "fails can be told from the others. The SQL does not return order_id.",
            asRows.Message);
        Assert.Equal(["customer", "orders"], ColumnNames(inspection.Columns));
        Assert.Equal([TableOf(sales)], inspection.Dependencies.Select(dependency => dependency.Relation));
        Assert.Equal(new object?[][] { ["acme", 2L] }, Rows(preview));

        // It is numbered among the transformation's validations whatever their level, and its view says which it is.
        Assert.Equal((2, 2, DataValidationLevel.Aggregate), (planned.Number, added.Number, added.Level));
        Assert.Equal($"Create or replace view validation.{sales.Id}__a0002", steps[^1]);
        Assert.True(await ViewExistsAsync(sales, DataValidationLevel.Aggregate, 2));
        Assert.False(await ViewExistsAsync(sales, DataValidationLevel.Row, 2));
        Assert.Equal(DataValidationLevel.Aggregate, (await Validations.GetAsync(subject, 2))!.Validation.Level);
        Assert.Empty(await Validations.GetProblemsAsync(subject, 2));

        // A check counts what it returns: one customer fails, whatever the number of their orders.
        var check = await Validations.CheckAsync(subject, 2);
        Assert.Equal((DataValidationOutcome.Failed, 1L), (check.Outcome, check.FailingRows));
        Assert.Equal(new object?[][] { ["acme", 2L] }, Rows(await Validations.GetRowsAsync(subject, 2, 10)));

        await Controller.ExecuteAsync(new DeleteRowsCommand(TableOf(sales)) { Filters = Order(3) });
        Assert.Equal(DataValidationOutcome.Passed, (await Validations.CheckAsync(subject, 2)).Outcome);
    }

    [Fact]
    public async Task AnAggregateValidationMustReadTheTableOfItsTransformation()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var sql = $"SELECT COUNT(*) AS orders FROM {Dialect.Quote(orders.Dataset)} HAVING COUNT(*) = 0";

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Aggregate, sql));

        Assert.Equal(
            $"A validation of transformation '{sales.Id}' must read its table, warehouse.{sales.Id}: what the validation " +
            "returns says what is wrong with the rows of that table.",
            refusal.Message);

        // Beside its own table it reads what any validation may read, and nothing else.
        var compared =
            $"SELECT COUNT(*) AS missing FROM {Dialect.Quote(orders.Dataset)} o " +
            $"LEFT JOIN {Published(sales)} s ON s.order_id = o.order_id WHERE s.order_id IS NULL HAVING COUNT(*) > 0";
        var inspection = await Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Aggregate, compared);
        Assert.Equal(
            [DataTransformationDependencyKind.SourceDataset, DataTransformationDependencyKind.Transformation],
            inspection.Dependencies.Select(dependency => dependency.Kind));
        await Assert.ThrowsAsync<SqlStatementException>(() => Validations.InspectAsync(
            SubjectOf(sales),
            DataValidationLevel.Aggregate,
            $"SELECT COUNT(*) AS orders FROM {Published(sales)} s JOIN {Dialect.Quote(orders.Table)} o " +
            "ON o.order_id = s.order_id HAVING COUNT(*) = 0"));
    }

    [Fact]
    public async Task WhatAnAggregateValidationReturnsIsReadAPageAtATimeInTheOrderOfItsColumns()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var every = await Validations.AddAsync(CustomersHaving(sales, "COUNT(*) >= 1"));

        // Without a sort the rows come in the order of the columns, so that a page is the same each time.
        var first = await Validations.GetRowsAsync(subject, every.Number, limit: 2);
        var second = await Validations.GetRowsAsync(subject, every.Number, limit: 2, offset: 2);
        Assert.Equal(3, first.TotalRowCount);
        Assert.Equal(new object?[][] { ["acme", 2L], ["globex", 1L] }, Rows(first));
        Assert.Equal(new object?[][] { ["initech", 1L] }, Rows(second));

        var sorted = await Validations.GetRowsAsync(
            subject, every.Number, 10, sorts: [new SqlSort(new("orders"), Descending: true), new SqlSort(new("customer"), Descending: true)]);
        Assert.Equal(new object?[] { "acme", "initech", "globex" }, Rows(sorted).Select(row => row[0]).ToArray());

        var filtered = await Validations.GetRowsAsync(
            subject, every.Number, 10, filters: [new SqlFilter(new("customer"), SqlFilterOperator.StartsWith, "g")]);
        Assert.Equal(new object?[][] { ["globex", 1L] }, Rows(filtered));

        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Validations.GetRowsAsync(subject, every.Number, 10, sorts: [new SqlSort(new("order_id"))]));
        Assert.Equal($"Validation 2 of transformation '{sales.Id}' returns no column named 'order_id'.", unknown.Message);
    }

    [Fact]
    public async Task AConditionOnAnAggregateOfNoRowsReturnsNothingUnlessItAsksForThat()
    {
        var (_, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);
        DataValidation Highest(string having) => new()
        {
            Subject = subject,
            Level = DataValidationLevel.Aggregate,
            Name = $"The highest amount is not one where {having}",
            Sql = $"SELECT MAX(amount) AS highest FROM {Published(sales)} HAVING {having}",
        };

        // The table is empty, so the highest amount is not known, and nothing is said to be less than it.
        var silent = await Validations.AddAsync(Highest("MAX(amount) < 100"));
        var asking = await Validations.AddAsync(Highest("MAX(amount) < 100 OR MAX(amount) IS NULL"));

        Assert.Equal(DataValidationOutcome.Passed, (await Validations.CheckAsync(subject, silent.Number)).Outcome);
        Assert.Equal(DataValidationOutcome.Failed, (await Validations.CheckAsync(subject, asking.Number)).Outcome);
        Assert.Equal(new object?[][] { [null] }, Rows(await Validations.GetRowsAsync(subject, asking.Number, 10)));

        await InsertRowsAsync(TableOf(sales), ["order_id", "customer", "amount"], [1L, "acme", 10.5m]);
        Assert.Equal(DataValidationOutcome.Failed, (await Validations.CheckAsync(subject, silent.Number)).Outcome);
        Assert.Equal(new object?[][] { [10.5m] }, Rows(await Validations.GetRowsAsync(subject, silent.Number, 10)));
    }

    [Fact]
    public async Task TheLevelOfAValidationCannotBeChanged()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var rows = await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No order without an amount",
            Sql = $"SELECT * FROM {Published(sales)} WHERE amount IS NULL",
        });
        var aggregate = await Validations.AddAsync(CustomersHaving(sales, "COUNT(*) > 1"));
        DataValidation As(DataValidation validation, DataValidationLevel level) => new()
        {
            Subject = validation.Subject,
            Number = validation.Number,
            Level = level,
            Severity = validation.Severity,
            Name = validation.Name,
            Sql = validation.Sql,
        };

        var toAggregate = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.ChangeAsync(As(rows, DataValidationLevel.Aggregate)));
        var toRows = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.ChangeAsync(As(aggregate, DataValidationLevel.Row)));

        Assert.Equal(
            $"The level of validation 2 of transformation '{sales.Id}' cannot be changed. Remove the validation and add another.",
            toAggregate.Message);
        Assert.Equal(
            $"The level of validation 3 of transformation '{sales.Id}' cannot be changed. Remove the validation and add another.",
            toRows.Message);
        Assert.True(await ViewExistsAsync(sales, DataValidationLevel.Row, 2));
        Assert.True(await ViewExistsAsync(sales, DataValidationLevel.Aggregate, 3));

        // An aggregate validation stays one when its SQL is changed, and is held to the rules of its level.
        await Validations.ChangeAsync(new DataValidation
        {
            Subject = subject,
            Number = aggregate.Number,
            Level = DataValidationLevel.Aggregate,
            Name = aggregate.Name,
            Sql = $"SELECT customer FROM {Published(sales)} GROUP BY customer HAVING COUNT(*) > 5",
        });
        Assert.Equal(2, (await Validations.GetAsync(subject, 3))!.Validation.Revision);
        Assert.Equal(["customer"], ColumnNames((await Validations.ReadViewAsync(subject, 3))!.Columns));
    }

    [Fact]
    public async Task ARefreshChecksAggregateValidationsWithTheOthers()
    {
        var (orders, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);
        await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No order without an amount",
            Sql = $"SELECT * FROM {Published(sales)} WHERE amount IS NULL",
        });
        await Validations.AddAsync(CustomersHaving(sales, "COUNT(*) > 1", DataValidationSeverity.Warning));

        var execution = ExecutionOf(await Refreshes.RefreshAsync(sales.Id));

        // It has rows, one of them has no amount, and one customer has two orders.
        Assert.Equal((3, 1, 1), ValidationsOf(execution));
        var checks = await Validations.ListChecksOfExecutionAsync(execution.Id);
        Assert.Equal(
            [(1, DataValidationOutcome.Passed, 0L), (2, DataValidationOutcome.Failed, 1L), (3, DataValidationOutcome.Failed, 1L)],
            checks.Select(check => (check.Number, check.Outcome, check.FailingRows!.Value)));

        // A column that is added to the transformation leaves the aggregate views working.
        var wider = Changed(
            sales,
            sql: $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)}",
            columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)]);
        await Transformations.ChangeAsync(wider);
        Assert.Equal(new DataValidationSummary(3, 1, 1, 1, 0), await Validations.CheckAllAsync(subject));
    }
}
