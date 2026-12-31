using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Validations of a transformation: what the database makes of SQL that is to be one, adding
/// a validation, which is a record and a view, changing and removing it, checking it, and
/// reading the rows that fail it.
/// </summary>
/// <remarks>
/// <para>
/// The rows a validation looks at are put in the transformation's table directly. What a
/// refresh does with validations is in <see cref="DataValidationRefreshContractTests"/>.
/// </para>
/// <para>
/// A transformation is given a validation when it is registered, which
/// <see cref="DataValidationAggregateContractTests"/> is about. Most tests here remove it
/// first, so that what they find is of the validations they add. Its number stays taken: the
/// first validation such a test adds is number 2.
/// </para>
/// <para>
/// The tests have a database of their own. Nearly every one of them creates views, some of
/// them in transactions that are undone, and in the database every class shares that would
/// be one more thing for the changes of the other classes to wait on.
/// </para>
/// </remarks>
public abstract class DataValidationContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private static readonly SqlObjectName ValidationTable = new("validation_registry", "validation");
    private static readonly SqlObjectName ResultTable = new("validation_registry", "validation_result");
    private static readonly SqlObjectName CheckTable = new("validation_registry", "validation_check");

    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    public async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(GetType().Name);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private DataValidationController Validations => new(Controller);

    private static DataValidationSubject SubjectOf(DataTransformation transformation) =>
        DataValidationSubject.Transformation(transformation.Id);

    private static SqlObjectName ViewOf(DataTransformation transformation, int number) =>
        DataValidationView.NameOf(SubjectOf(transformation), DataValidationLevel.Row, number);

    private Task<bool> ViewExistsAsync(DataTransformation transformation, int number) =>
        Controller.QueryAsync(new ObjectExistsQuery(ViewOf(transformation, number), SqlObjectKind.View));

    /// <summary>
    /// A registered sales transformation whose table holds three orders, as a refresh would
    /// have left it: one of 10.50, one of 20, and one without an amount.
    /// </summary>
    private async Task<(Orders Orders, DataTransformation Sales)> RegisterSalesWithRowsAsync()
    {
        var (orders, sales) = await RegisterBareSalesAsync();
        await InsertRowsAsync(
            DataTransformationInternalDefinition.OutputTableOf(sales.Id),
            ["order_id", "customer", "amount"],
            [1L, "acme", 10.5m],
            [2L, "globex", 20m],
            [3L, "acme", null]);
        return (orders, sales);
    }

    /// <summary>
    /// A registered sales transformation whose table is empty and which has no validations:
    /// the one it was given is removed.
    /// </summary>
    private async Task<(Orders Orders, DataTransformation Sales)> RegisterBareSalesAsync()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Validations.RemoveAsync(SubjectOf(sales), 1);
        return (orders, sales);
    }

    /// <summary>A validation of a sales transformation that returns every column of the rows a condition picks.</summary>
    private DataValidation Failing(
        DataTransformation sales, string where, string? name = null, DataValidationSeverity severity = DataValidationSeverity.Error) =>
        new()
        {
            Subject = SubjectOf(sales),
            Name = name ?? $"No order where {where}",
            Severity = severity,
            Sql = $"SELECT * FROM {Published(sales)} WHERE {where}",
        };

    /// <summary>A definition as it is to be after a change: the registered one but for what is given.</summary>
    private static DataValidation Changed(
        DataValidation validation, string? sql = null, string? name = null, DataValidationSeverity? severity = null) => new()
    {
        Subject = validation.Subject,
        Number = validation.Number,
        Level = validation.Level,
        Severity = severity ?? validation.Severity,
        Name = name ?? validation.Name,
        Description = validation.Description,
        Sql = sql ?? validation.Sql,
    };

    private async Task<string[]> DescribeAsync(BatchCommand plan)
    {
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        return preview.Steps.Select(step => step.Description).ToArray();
    }

    private static object?[][] Rows(SqlRowSet set) => set.Rows.Select(row => row.ToArray()).ToArray();

    private async Task<long> RecordedAsync(SqlObjectName table, DataTransformation transformation) => (await Controller.QueryAsync(
        new GetRowsQuery(table, 1)
        {
            Filters = [new SqlFilter(new("subject_id"), SqlFilterOperator.Equal, transformation.Id)],
        })).TotalRowCount;

    [Fact]
    public async Task NothingCanBeDoneWithValidationsUntilTheDatabaseIsSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var validations = new DataValidationController(empty);
        var subject = DataValidationSubject.Transformation("sales");
        var validation = new DataValidation { Subject = subject, Name = "No order", Sql = "SELECT 1 AS order_id" };

        var refusals = new[]
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.ListAsync(subject)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.GetAsync(subject, 2)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.GetSummaryAsync(subject)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(
                () => validations.GetSummariesAsync(DataValidationSubjectKind.Transformation)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.ListChecksAsync(subject, 2, 10)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.ListChangesAsync(subject, 2)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.ListChecksOfExecutionAsync(Guid.NewGuid())),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(
                () => validations.InspectAsync(subject, DataValidationLevel.Row, validation.Sql)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.AddAsync(validation)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.CheckAsync(subject, 2)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => validations.GetRowsAsync(subject, 2, 10)),
        };

        Assert.All(refusals, refusal => Assert.Equal("table 'validation_registry.validation'", refusal.Missing));

        // Nothing was created on the way.
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery(DataValidationView.Schema)));
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery("validation_registry")));
    }

    // What the database makes of SQL that is to be a validation

    [Fact]
    public async Task InspectSaysWhatAValidationReturnsAndReads()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var sql =
            $"SELECT s.order_id, s.amount, o.ordered_on FROM {Published(sales)} s " +
            $"JOIN {Dialect.Quote(orders.Dataset)} o ON o.order_id = s.order_id WHERE s.amount IS NULL";

        var inspection = await Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Row, sql);

        Assert.Equal(["order_id", "amount", "ordered_on"], ColumnNames(inspection.Columns));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.Decimal, SqlDataKind.Date], DataKinds(inspection.Columns));
        Assert.Equal(
            [
                (DataTransformationDependencyKind.SourceDataset, orders.Dataset),
                (DataTransformationDependencyKind.Transformation, DataTransformationInternalDefinition.OutputTableOf(sales.Id)),
            ],
            inspection.Dependencies.Select(dependency => (dependency.Kind, dependency.Relation)));
        Assert.False(await ViewExistsAsync(sales, 2));
    }

    [Fact]
    public async Task AValidationMustReadTheTableOfItsTransformation()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var sql = $"SELECT order_id FROM {Dialect.Quote(orders.Dataset)} WHERE amount IS NULL";

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Row, sql));

        Assert.Equal(
            $"A validation of transformation '{sales.Id}' must read its table, warehouse.{sales.Id}: each row the " +
            "validation returns stands for a row of that table that fails the check.",
            refusal.Message);
        Assert.Equal(
            refusal.Message,
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => Validations.AddAsync(new DataValidation { Subject = SubjectOf(sales), Name = "No amount", Sql = sql }))).Message);
        Assert.Empty(await Validations.ListAsync(SubjectOf(sales)));
    }

    [Fact]
    public async Task AValidationMustReturnTheIdColumnsOfItsTransformation()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var sql = $"SELECT customer, amount FROM {Published(sales)} WHERE amount IS NULL";

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Row, sql));

        Assert.Equal(
            $"A validation of transformation '{sales.Id}' must return its merge key column, order_id, so that each row that " +
            "fails can be told from the others. The SQL does not return order_id.",
            refusal.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.PreviewRowsAsync(SubjectOf(sales), DataValidationLevel.Row, sql, 10));
    }

    [Fact]
    public async Task AValidationOfATransformationWithSeveralIdColumnsMustReturnEveryOneOfThem()
    {
        var (_, sales) = await RegisterSalesAsync();
        var sql = $"SELECT order_id, customer, amount FROM {Published(sales)}";
        var keyed = new DataTransformation
        {
            Id = Unique("pairs"),
            InputSql = sql,
            Columns = (await Transformations.InspectAsync(sql)).Columns,
            MergeKeyColumns = [new("order_id"), new("customer")],
        };
        await Transformations.RegisterAsync(keyed);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.InspectAsync(
            SubjectOf(keyed), DataValidationLevel.Row, $"SELECT order_id, amount FROM {Published(keyed)} WHERE amount IS NULL"));

        Assert.Equal(
            $"A validation of transformation '{keyed.Id}' must return its merge key columns, order_id, customer, so that each " +
            "row that fails can be told from the others. The SQL does not return customer.",
            refusal.Message);
        await Validations.InspectAsync(
            SubjectOf(keyed),
            DataValidationLevel.Row,
            $"SELECT customer, order_id FROM {Published(keyed)} WHERE amount IS NULL");
    }

    [Fact]
    public async Task AValidationCanReadNothingThatAnInputCannotRead()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var sql =
            $"SELECT s.order_id FROM {Published(sales)} s " +
            $"JOIN {Dialect.Quote(orders.Table)} o ON o.order_id = s.order_id";

        var refusal = await Assert.ThrowsAsync<SqlStatementException>(
            () => Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Row, sql));

        Assert.Equal(
            $"The validation reads {Label(orders.Table)}, which is not a registered dataset, a reference, or the table " +
            "of a transformation. A validation can read nothing else.",
            refusal.Message);
        Assert.NotNull(refusal.Position);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ThereMustBeSqlToLookAt(string sql)
    {
        var (_, sales) = await RegisterSalesAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Row, sql));
    }

    [Fact]
    public async Task SqlThatTheDatabaseRefusesIsRefusedWithThePlaceOfTheFault()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var sql = $"SELECT order_id, nothing_like_it FROM {Published(sales)}";

        var refusal = await Assert.ThrowsAsync<SqlStatementException>(
            () => Validations.InspectAsync(SubjectOf(sales), DataValidationLevel.Row, sql));

        Assert.Equal(sql.IndexOf("nothing_like_it", StringComparison.Ordinal), refusal.Position);
    }

    [Fact]
    public async Task PreviewRowsReturnsTheRowsThatFailNowAndKeepsNothing()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var sql = $"SELECT order_id, customer FROM {Published(sales)} WHERE amount IS NULL OR amount > 15";

        var rows = await Validations.PreviewRowsAsync(SubjectOf(sales), DataValidationLevel.Row, sql, 1);

        Assert.Equal(["order_id", "customer"], ColumnNames(rows.Columns));
        Assert.Single(rows.Rows);
        Assert.Equal(2, rows.TotalRowCount);
        Assert.Empty(await Validations.ListAsync(SubjectOf(sales)));
        Assert.False(await ViewExistsAsync(sales, 2));
    }

    [Fact]
    public async Task ThereAreNoValidationsOfATransformationThatIsNotRegistered()
    {
        var subject = DataValidationSubject.Transformation(Unique("missing"));
        var said = $"Transformation '{subject.Id}' is not registered.";
        var validation = new DataValidation { Subject = subject, Name = "No order", Sql = "SELECT 1 AS order_id" };

        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ListAsync(subject))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.GetAsync(subject, 2))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.AddAsync(validation))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.CheckAsync(subject, 2))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.CheckAllAsync(subject))).Message);
        Assert.Equal(
            said,
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => Validations.InspectAsync(subject, DataValidationLevel.Row, validation.Sql))).Message);

        // How none of them stand is no question of whether there is such a transformation.
        Assert.Equal(DataValidationSummary.None, await Validations.GetSummaryAsync(subject));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Validations.ListAsync(DataValidationSubject.Transformation("Not An Id")));
    }

    // Adding

    [Fact]
    public async Task AValidationIsAddedWithTheNextNumberARecordAndAView()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var noAmount = Failing(sales, "amount IS NULL", name: "  Every order has an amount  ");

        var first = await Validations.AddAsync(
            new DataValidation
            {
                Subject = noAmount.Subject,
                Number = 77,
                Name = noAmount.Name,
                Description = "  An order without an amount cannot be invoiced.  ",
                Sql = $"\n{noAmount.Sql}\n",
                Revision = 5,
            },
            new SqlContext { User = "ada" });
        var second = await Validations.AddAsync(Failing(sales, "amount > 15", severity: DataValidationSeverity.Warning));

        // The number is given, whatever the definition said, and the text is kept without the blanks around it.
        Assert.Equal((2, 1), (first.Number, first.Revision));
        Assert.Equal((3, 1), (second.Number, second.Revision));
        Assert.Equal("Every order has an amount", first.Name);
        Assert.Equal("An order without an amount cannot be invoiced.", first.Description);
        Assert.Equal(noAmount.Sql, first.Sql);

        var state = await Validations.GetAsync(SubjectOf(sales), 2);
        Assert.NotNull(state);
        Assert.Equal(
            (first.Number, first.Name, first.Description, first.Sql, first.Revision),
            (state.Validation.Number, state.Validation.Name, state.Validation.Description, state.Validation.Sql,
                state.Validation.Revision));
        Assert.Equal(
            (DataValidationLevel.Row, DataValidationSeverity.Error), (state.Validation.Level, state.Validation.Severity));
        Assert.Equal(("ada", "ada"), (state.CreatedBy, state.ChangedBy));
        Assert.InRange(state.CreatedAt, before, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(state.CreatedAt, state.ChangedAt);
        Assert.False(state.IsRemoved);

        // Adding does not check: nothing is known of it yet.
        Assert.Null(state.Check);
        Assert.Equal(new DataValidationSummary(2, 0, 0, 0, 2), await Validations.GetSummaryAsync(SubjectOf(sales)));

        var listed = await Validations.ListAsync(SubjectOf(sales));
        Assert.Equal([2, 3], listed.Select(each => each.Validation.Number));
        Assert.Equal(
            [DataValidationSeverity.Error, DataValidationSeverity.Warning], listed.Select(each => each.Validation.Severity));

        // The view returns the rows that fail.
        Assert.Equal(new object?[][] { [3L] }, await RowsAsync(ViewOf(sales, 2), "order_id"));
        Assert.Equal(new object?[][] { [2L] }, await RowsAsync(ViewOf(sales, 3), "order_id"));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task AddingIsPreviewedAndThePreviewLeavesNothingBehind()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();

        var (validation, plan) = await Validations.PlanAddAsync(Failing(sales, "amount IS NULL"));
        var steps = await DescribeAsync(plan);

        // The first step keeps a refresh from starting until the validation is added, and fails while one runs.
        Assert.Equal(2, validation.Number);
        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                "Insert 1 row into table validation_registry.validation",
                "Insert 1 row into table validation_registry.validation_change",
                $"Create or replace procedure transform.up_create_{sales.Id}",
                $"Create or replace procedure transform.up_delete_{sales.Id}",
                $"Create or replace view validation.{sales.Id}__r0002",
            ],
            steps);
        Assert.False(await ViewExistsAsync(sales, 2));
        Assert.Null(await Validations.GetAsync(SubjectOf(sales), 2));
        Assert.Empty(await Validations.ListAsync(SubjectOf(sales)));
    }

    [Fact]
    public async Task ADefinitionThatBreaksTheRulesIsRefusedBeforeTheDatabaseIsAsked()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var valid = Failing(sales, "amount IS NULL");

        await Assert.ThrowsAsync<ArgumentException>(() => Validations.AddAsync(new DataValidation
        {
            Subject = valid.Subject,
            Name = " ",
            Sql = valid.Sql,
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => Validations.AddAsync(new DataValidation
        {
            Subject = valid.Subject,
            Name = valid.Name,
            Sql = " ",
        }));
        Assert.Empty(await Validations.ListAsync(SubjectOf(sales)));
    }

    [Fact]
    public async Task ANameThatIsTakenIsRefusedAndWhatHasItIsLeftAsItIs()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var taken = ViewOf(sales, 2);
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(
            new SqlView { Name = taken, Definition = $"SELECT customer FROM {Published(sales)}" }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.AddAsync(Failing(sales, "amount IS NULL")));

        Assert.Equal(
            $"Validation 2 cannot be added to transformation '{sales.Id}' because {Label(taken)} already exists and is " +
            "not a validation.",
            refusal.Message);
        Assert.Equal(["customer"], ColumnNames((await Controller.QueryAsync(new GetViewQuery(taken)))!.Columns));
        Assert.Empty(await Validations.ListAsync(SubjectOf(sales)));

        // A view that is no validation is not taken for one, and stands in the way of removing the table it reads.
        var kept = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));
        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because view {Label(taken)} reads its table, warehouse.{sales.Id}.",
            kept.Message);
    }

    // The rules are about how many there are and which numbers were given, so the records
    // are written directly: a thousand views would say nothing more.
    private Task RecordAsync(DataTransformation sales, IEnumerable<int> numbers, bool removed)
    {
        var at = DateTimeOffset.UtcNow;
        return Controller.ExecuteAsync(new InsertRowsCommand(
            ValidationTable,
            [
                new("subject_kind"), new("subject_id"), new("number"), new("level"), new("severity"), new("name"),
                new("sql"), new("revision"), new("created_at"), new("changed_at"), new("removed_at"),
            ],
            numbers
                .Select(number => (IReadOnlyList<object?>)
                [
                    "Transformation", sales.Id, number, "Row", "Error", $"Validation {number}", "SELECT 1", 1, at, at,
                    removed ? at : null,
                ])
                .ToArray()));
    }

    [Fact]
    public async Task ATransformationCanHaveAThousandValidationsAndNoMore()
    {
        // The one it was given was removed, so it is counted for the number and not for how many there are.
        var (_, sales) = await RegisterSalesWithRowsAsync();
        await RecordAsync(sales, Enumerable.Range(2, 999), removed: false);

        var last = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.AddAsync(Failing(sales, "amount > 15")));

        Assert.Equal(1001, last.Number);
        Assert.Equal(
            $"No validation can be added to transformation '{sales.Id}': it has 1000, which is the most there can be. " +
            "Remove one first.",
            refusal.Message);

        // Once one is removed there is room for another, which gets a number of its own.
        await Validations.RemoveAsync(SubjectOf(sales), 1001);
        Assert.Equal(1002, (await Validations.AddAsync(Failing(sales, "amount > 15"))).Number);
    }

    [Fact]
    public async Task ANumberIsGivenOnceAndTheyRunOutAtTheHighest()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        await RecordAsync(sales, [9998], removed: true);

        var last = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.AddAsync(Failing(sales, "amount > 15")));

        Assert.Equal(9999, last.Number);
        Assert.Equal(
            $"No validation can be added to transformation '{sales.Id}': every number up to 9999 has been given, and a " +
            "number is given once.",
            refusal.Message);
        Assert.True(await ViewExistsAsync(sales, 9999));
    }

    // Checking

    [Fact]
    public async Task ACheckCountsTheRowsThatFailAndRecordsWhatItFound()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var noAmount = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var failed = await Validations.CheckAsync(subject, noAmount.Number, new SqlContext { User = "ada" });

        Assert.Equal(DataValidationOutcome.Failed, failed.Outcome);
        Assert.Equal(1, failed.FailingRows);
        Assert.Null(failed.Reason);
        Assert.Equal((subject, 2, 1, DataValidationSeverity.Error), (failed.Subject, failed.Number, failed.Revision, failed.Severity));
        Assert.Equal("ada", failed.CheckedBy);
        Assert.Null(failed.ExecutionId);
        Assert.InRange(failed.CheckedAt, before, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.True(failed.DurationMs >= 0);

        // What was found is how the validation stands, and how its transformation does.
        var state = (await Validations.GetAsync(subject, 2))!;
        Assert.Equal(failed.Id, state.Check!.Id);
        Assert.Equal((DataValidationOutcome.Failed, 1L), (state.Check.Outcome, state.Check.FailingRows));
        var summary = await Validations.GetSummaryAsync(subject);
        Assert.Equal(new DataValidationSummary(Total: 1, Passed: 0, Warnings: 0, Errors: 1, NotChecked: 0), summary);
        Assert.Equal(DataValidationStatus.Invalid, summary.Status);

        // Once the row is put right, the next check passes.
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(
                DataTransformationInternalDefinition.OutputTableOf(sales.Id), [new SqlColumnValue(new("amount"), 30m)])
            {
                Filters = [new SqlFilter(new("order_id"), SqlFilterOperator.Equal, 3L)],
            });
        var passed = await Validations.CheckAsync(subject, noAmount.Number);

        Assert.Equal((DataValidationOutcome.Passed, 0L), (passed.Outcome, passed.FailingRows));
        Assert.Null(passed.CheckedBy);
        Assert.Equal(DataValidationStatus.Healthy, (await Validations.GetSummaryAsync(subject)).Status);
        Assert.Equal(passed.Id, (await Validations.GetAsync(subject, 2))!.Check!.Id);

        // Every check stays on record, the newest first.
        var checks = await Validations.ListChecksAsync(subject, 2, 10);
        Assert.Equal(2, checks.TotalCount);
        Assert.Equal([passed.Id, failed.Id], checks.Items.Select(check => check.Id));
        Assert.Equal(
            [DataValidationOutcome.Passed, DataValidationOutcome.Failed], checks.Items.Select(check => check.Outcome));
        var page = await Validations.ListChecksAsync(subject, 2, limit: 1, offset: 1);
        Assert.Equal((2L, failed.Id), (page.TotalCount, Assert.Single(page.Items).Id));
        Assert.Empty((await Validations.ListChecksAsync(subject, 3, 10)).Items);
    }

    [Fact]
    public async Task HowATransformationStandsGoesByTheWorstOfWhatDidNotPass()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        await Validations.AddAsync(Failing(sales, "amount < 0"));
        await Validations.AddAsync(Failing(sales, "amount > 15", severity: DataValidationSeverity.Warning));
        await Validations.AddAsync(Failing(sales, "amount IS NULL"));

        // Until every one has been checked, nothing is said, unless one is known to fail.
        await Validations.CheckAsync(subject, 2);
        var one = await Validations.GetSummaryAsync(subject);
        await Validations.CheckAsync(subject, 3);
        var two = await Validations.GetSummaryAsync(subject);
        await Validations.CheckAsync(subject, 4);
        var three = await Validations.GetSummaryAsync(subject);

        Assert.Equal(new DataValidationSummary(3, 1, 0, 0, 2), one);
        Assert.Null(one.Status);
        Assert.Equal(new DataValidationSummary(3, 1, 1, 0, 1), two);
        Assert.Equal(DataValidationStatus.Warnings, two.Status);
        Assert.Equal(new DataValidationSummary(3, 1, 1, 1, 0), three);
        Assert.Equal(DataValidationStatus.Invalid, three.Status);

        // The same is told of every transformation at once, for a list of them.
        var all = await Validations.GetSummariesAsync(DataValidationSubjectKind.Transformation);
        Assert.Equal(three, all[sales.Id]);

        // One without validations is not among them. One that was only just registered has the one it was given.
        var (_, bare) = await RegisterBareSalesAsync();
        var (_, given) = await RegisterSalesAsync();
        all = await Validations.GetSummariesAsync(DataValidationSubjectKind.Transformation);
        Assert.False(all.ContainsKey(bare.Id));
        Assert.Equal(DataValidationSummary.None, await Validations.GetSummaryAsync(SubjectOf(bare)));
        Assert.Equal(new DataValidationSummary(1, 0, 0, 0, 1), all[given.Id]);
    }

    [Fact]
    public async Task EveryValidationOfATransformationCanBeCheckedInOneGo()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        await Validations.AddAsync(Failing(sales, "amount < 0"));
        await Validations.AddAsync(Failing(sales, "amount > 15", severity: DataValidationSeverity.Warning));
        await Validations.AddAsync(Failing(sales, "customer = 'acme'", severity: DataValidationSeverity.Warning));
        await Validations.RemoveAsync(subject, 3);

        var summary = await Validations.CheckAllAsync(subject, new SqlContext { User = "ada" });

        Assert.Equal(new DataValidationSummary(Total: 2, Passed: 1, Warnings: 1, Errors: 0, NotChecked: 0), summary);
        var listed = await Validations.ListAsync(subject);
        Assert.Equal([2, 4], listed.Select(each => each.Validation.Number));
        Assert.Equal([0L, 2L], listed.Select(each => each.Check!.FailingRows));
        Assert.All(listed, each => Assert.Equal("ada", each.Check!.CheckedBy));

        // One that was removed is not checked.
        Assert.Empty((await Validations.ListChecksAsync(subject, 3, 10)).Items);
        Assert.Equal(DataValidationSummary.None, await Validations.CheckAllAsync(SubjectOf((await RegisterBareSalesAsync()).Sales)));
    }

    [Fact]
    public async Task AValidationThatCannotBeCountedIsBrokenAndSaysWhy()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var noAmount = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        var asAdded = await Validations.GetProblemsAsync(subject, 2);
        await Controller.ExecuteAsync(new DropObjectCommand(ViewOf(sales, 2), SqlObjectKind.View));

        var broken = await Validations.CheckAsync(subject, 2);

        // That its view is gone is told without checking it.
        Assert.Empty(asAdded);
        Assert.Equal(
            [$"Its view, validation.{sales.Id}__r0002, is missing. Saving the validation again makes it again."],
            await Validations.GetProblemsAsync(subject, 2));
        Assert.Null(await Validations.ReadViewAsync(subject, 2));

        // It is an outcome and not an exception, and it counts as not passing.
        Assert.Equal(DataValidationOutcome.Broken, broken.Outcome);
        Assert.Null(broken.FailingRows);
        Assert.False(string.IsNullOrWhiteSpace(broken.Reason));
        Assert.Equal(broken.Id, (await Validations.GetAsync(subject, 2))!.Check!.Id);
        var summary = await Validations.GetSummaryAsync(subject);
        Assert.Equal(new DataValidationSummary(Total: 1, Passed: 0, Warnings: 0, Errors: 1, NotChecked: 0), summary);
        Assert.Equal(DataValidationStatus.Invalid, summary.Status);
        Assert.Equal(broken.Id, Assert.Single((await Validations.ListChecksAsync(subject, 2, 10)).Items).Id);

        var unreadable = await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.GetRowsAsync(subject, 2, 10));
        Assert.Equal(
            $"The rows that fail validation 2 of transformation '{sales.Id}' could not be read. Its view, " +
            $"validation.{sales.Id}__r0002, is missing. Saving the validation again makes it again.",
            unreadable.Message);

        // Saved again as it is, it has its view again, and what was found of it still stands until it is checked.
        await Validations.ChangeAsync(noAmount);
        Assert.True(await ViewExistsAsync(sales, 2));
        Assert.Empty(await Validations.GetProblemsAsync(subject, 2));
        Assert.Equal(1, (await Validations.GetAsync(subject, 2))!.Validation.Revision);
        Assert.Equal(DataValidationOutcome.Broken, (await Validations.GetAsync(subject, 2))!.Check!.Outcome);
        Assert.Equal(DataValidationOutcome.Failed, (await Validations.CheckAsync(subject, 2)).Outcome);
    }

    // Comparing a validation with the database

    [Fact]
    public async Task WhatARegisteredValidationReturnsAndReadsIsAskedOfItsView()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "Every order has an amount",
            Sql =
                $"SELECT s.order_id, o.ordered_on FROM {Published(sales)} s " +
                $"JOIN {Dialect.Quote(orders.Dataset)} o ON o.order_id = s.order_id WHERE s.amount IS NULL",
        });

        var view = await Validations.ReadViewAsync(subject, 2);

        Assert.NotNull(view);
        Assert.Equal(["order_id", "ordered_on"], ColumnNames(view.Columns));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.Date], DataKinds(view.Columns));
        Assert.Equal(
            [
                (DataTransformationDependencyKind.SourceDataset, orders.Dataset),
                (DataTransformationDependencyKind.Transformation, DataTransformationInternalDefinition.OutputTableOf(sales.Id)),
            ],
            view.Dependencies.Select(dependency => (dependency.Kind, dependency.Relation)));
        Assert.Empty(await Validations.GetProblemsAsync(subject, 2));

        // A validation that was removed has no view, and nothing about it disagrees with the database.
        await Validations.RemoveAsync(subject, 2);
        Assert.Null(await Validations.ReadViewAsync(subject, 2));
        Assert.Empty(await Validations.GetProblemsAsync(subject, 2));

        var said = $"There is no validation 3 of transformation '{sales.Id}'.";
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ReadViewAsync(subject, 3))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.GetProblemsAsync(subject, 3))).Message);
    }

    [Fact]
    public async Task AViewThatWasChangedOutsideAbcDwIsReported()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        var view = ViewOf(sales, 2);

        // Someone puts a view of their own in its place, which reads what an outside system holds.
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(
            new SqlView { Name = view, Definition = $"SELECT customer FROM {Dialect.Quote(orders.Table)}" }));

        Assert.Equal(
            [
                $"Its view, {Label(view)}, no longer reads warehouse.{sales.Id}.",
                $"Its view, {Label(view)}, now reads {Label(orders.Table)}, which a validation cannot read.",
                $"Its view, {Label(view)}, no longer returns order_id.",
            ],
            await Validations.GetProblemsAsync(subject, 2));
        var read = await Validations.ReadViewAsync(subject, 2);
        Assert.Equal(["customer"], ColumnNames(read!.Columns));
        Assert.Empty(read.Dependencies);

        // It can no longer be counted by what tells one row from another, so a check says it is broken.
        Assert.Equal(DataValidationOutcome.Broken, (await Validations.CheckAsync(subject, 2)).Outcome);

        // Saved again as it is registered, it has its own view back.
        await Validations.ChangeAsync(added);
        Assert.Empty(await Validations.GetProblemsAsync(subject, 2));
        Assert.Equal(DataValidationOutcome.Failed, (await Validations.CheckAsync(subject, 2)).Outcome);
    }

    [Fact]
    public async Task ThereIsNoCheckingAValidationThereIsNot()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var said = $"There is no validation 5 of transformation '{sales.Id}'.";

        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.CheckAsync(subject, 5))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.GetRowsAsync(subject, 5, 10))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.RemoveAsync(subject, 5))).Message);
        var fifth = new DataValidation
        {
            Subject = subject,
            Number = 5,
            Name = "No order without an amount",
            Sql = Failing(sales, "amount IS NULL").Sql,
        };
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ChangeAsync(fifth))).Message);
        Assert.Null(await Validations.GetAsync(subject, 5));
        Assert.Equal(0, await RecordedAsync(CheckTable, sales));
    }

    // Reading the rows that fail

    [Fact]
    public async Task TheRowsThatFailAreReadAPageAtATimeSortedAndFiltered()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        await InsertRowsAsync(
            DataTransformationInternalDefinition.OutputTableOf(sales.Id),
            ["order_id", "customer", "amount"],
            [4L, "initech", 40m],
            [5L, "acme", 50m]);
        await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No order over 15",
            Sql = $"SELECT customer, order_id, amount FROM {Published(sales)} WHERE amount > 15",
        });

        // Without a sort, the rows come in the order of the transformation's ID.
        var first = await Validations.GetRowsAsync(subject, 2, limit: 2);
        var second = await Validations.GetRowsAsync(subject, 2, limit: 2, offset: 2);
        Assert.Equal(["customer", "order_id", "amount"], ColumnNames(first.Columns));
        Assert.Equal(3, first.TotalRowCount);
        Assert.Equal(new object?[][] { ["globex", 2L, 20m], ["initech", 4L, 40m] }, Rows(first));
        Assert.Equal(new object?[][] { ["acme", 5L, 50m] }, Rows(second));

        var sorted = await Validations.GetRowsAsync(subject, 2, 10, sorts: [new SqlSort(new("amount"), Descending: true)]);
        Assert.Equal(new object?[] { 5L, 4L, 2L }, Rows(sorted).Select(row => row[1]).ToArray());

        var filtered = await Validations.GetRowsAsync(
            subject, 2, 10, filters: [new SqlFilter(new("customer"), SqlFilterOperator.Equal, "acme")]);
        Assert.Equal(1, filtered.TotalRowCount);
        Assert.Equal(new object?[][] { ["acme", 5L, 50m] }, Rows(filtered));

        // What it reads is what the view returns now, whatever the last check counted.
        var counted = await Validations.CheckAsync(subject, 2);
        await Controller.ExecuteAsync(
            new DeleteRowsCommand(DataTransformationInternalDefinition.OutputTableOf(sales.Id))
            {
                Filters = [new SqlFilter(new("order_id"), SqlFilterOperator.Equal, 5L)],
            });
        Assert.Equal(3, counted.FailingRows);
        Assert.Equal(2, (await Validations.GetRowsAsync(subject, 2, 10)).TotalRowCount);

        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Validations.GetRowsAsync(subject, 2, 10, sorts: [new SqlSort(new("ordered_on"))]));
        Assert.Equal($"Validation 2 of transformation '{sales.Id}' returns no column named 'ordered_on'.", unknown.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Validations.GetRowsAsync(
            subject, 2, 10, filters: [new SqlFilter(new("amount"), SqlFilterOperator.Contains, "5")]));
    }

    // Changing

    [Fact]
    public async Task ChangingTheSqlMakesARevisionAndWhatWasFoundNoLongerHolds()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), new SqlContext { User = "ada" });
        var found = await Validations.CheckAsync(subject, 2);
        var wider = Changed(added, sql: $"SELECT * FROM {Published(sales)} WHERE amount IS NULL OR amount > 15");

        var steps = await DescribeAsync(await Validations.PlanChangeAsync(wider));
        await Validations.ChangeAsync(wider, new SqlContext { User = "grace" });

        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                "Update severity, name, description, sql, revision, changed_at, changed_by in the rows filtered on " +
                "subject_kind, subject_id, number, removed_at of table validation_registry.validation",
                "Insert 1 row into table validation_registry.validation_change",
                $"Create or replace procedure transform.up_create_{sales.Id}",
                $"Create or replace procedure transform.up_delete_{sales.Id}",
                $"Create or replace view validation.{sales.Id}__r0002",
                "Delete the rows filtered on subject_kind, subject_id, number of table validation_registry.validation_result",
            ],
            steps);

        var state = (await Validations.GetAsync(subject, 2))!;
        Assert.Equal((2, wider.Sql), (state.Validation.Revision, state.Validation.Sql));
        Assert.Equal(("ada", "grace"), (state.CreatedBy, state.ChangedBy));
        Assert.True(state.ChangedAt > state.CreatedAt);
        Assert.Equal(2, (await RowsAsync(ViewOf(sales, 2), "order_id")).Length);

        // The one row that failed was found by other SQL, so the validation has yet to be checked.
        Assert.Null(state.Check);
        Assert.Equal(new DataValidationSummary(1, 0, 0, 0, 1), await Validations.GetSummaryAsync(subject));
        Assert.Equal(1, found.FailingRows);

        var again = await Validations.CheckAsync(subject, 2);
        Assert.Equal((2, 2L), (again.Revision, again.FailingRows));
        Assert.Equal([2, 1], (await Validations.ListChecksAsync(subject, 2, 10)).Items.Select(check => check.Revision));
    }

    [Fact]
    public async Task ChangingWhatDescribesAValidationOrHowMuchItMattersKeepsWhatWasFound()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        var found = await Validations.CheckAsync(subject, 2);
        Assert.Equal(DataValidationStatus.Invalid, (await Validations.GetSummaryAsync(subject)).Status);

        await Validations.ChangeAsync(
            Changed(added, name: "  An amount is worth having  ", severity: DataValidationSeverity.Warning));

        var state = (await Validations.GetAsync(subject, 2))!;
        Assert.Equal(
            ("An amount is worth having", DataValidationSeverity.Warning, 1),
            (state.Validation.Name, state.Validation.Severity, state.Validation.Revision));
        Assert.Equal(found.Id, state.Check!.Id);

        // The check says what it mattered then, and the transformation stands by what it matters now.
        Assert.Equal(DataValidationSeverity.Error, state.Check.Severity);
        Assert.Equal(DataValidationStatus.Warnings, (await Validations.GetSummaryAsync(subject)).Status);
    }

    [Fact]
    public async Task AChangeToSqlThatCannotBeAValidationIsRefusedAndTheValidationIsAsItWas()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ChangeAsync(
            Changed(added, sql: $"SELECT customer FROM {Published(sales)} WHERE amount IS NULL")));
        await Assert.ThrowsAsync<SqlStatementException>(() => Validations.ChangeAsync(
            Changed(added, sql: $"SELECT order_id FROM {Dialect.Quote(orders.Table)}")));
        await Assert.ThrowsAsync<ArgumentException>(() => Validations.ChangeAsync(Changed(added, name: " ")));

        var state = (await Validations.GetAsync(subject, 2))!;
        Assert.Equal((added.Sql, added.Name, 1), (state.Validation.Sql, state.Validation.Name, state.Validation.Revision));
        Assert.Equal(new object?[][] { [3L] }, await RowsAsync(ViewOf(sales, 2), "order_id"));
    }

    // Removing

    [Fact]
    public async Task ARemovedValidationKeepsItsRecordAndItsNumberIsNotGivenAgain()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        var first = await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        await Validations.AddAsync(Failing(sales, "amount > 15"));
        var found = await Validations.CheckAsync(subject, 2);

        var steps = await DescribeAsync(await Validations.PlanRemoveAsync(subject, 2));
        await Validations.RemoveAsync(subject, 2, new SqlContext { User = "grace" });

        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                $"Drop view validation.{sales.Id}__r0002 if it exists",
                "Update removed_at, removed_by in the rows filtered on subject_kind, subject_id, number, removed_at of " +
                "table validation_registry.validation",
                "Insert 1 row into table validation_registry.validation_change",
                "Delete the rows filtered on subject_kind, subject_id, number of table validation_registry.validation_result",
                $"Create or replace procedure transform.up_create_{sales.Id}",
                $"Create or replace procedure transform.up_delete_{sales.Id}",
            ],
            steps);
        Assert.False(await ViewExistsAsync(sales, 2));
        Assert.True(await ViewExistsAsync(sales, 3));

        // It is no longer listed or counted, and what was found of it can still be read.
        Assert.Equal([3], (await Validations.ListAsync(subject)).Select(each => each.Validation.Number));
        Assert.Equal(new DataValidationSummary(1, 0, 0, 0, 1), await Validations.GetSummaryAsync(subject));
        var removed = (await Validations.GetAsync(subject, 2))!;
        Assert.True(removed.IsRemoved);
        Assert.Equal("grace", removed.RemovedBy);
        Assert.Equal(first.Sql, removed.Validation.Sql);
        Assert.Null(removed.Check);
        Assert.Equal(
            [(1, true), (2, true), (3, false)],
            (await Validations.ListAsync(subject, includeRemoved: true)).Select(each => (each.Validation.Number, each.IsRemoved)));
        Assert.Equal(found.Id, Assert.Single((await Validations.ListChecksAsync(subject, 2, 10)).Items).Id);

        // Nothing more can be done with it, and the next one gets a number of its own.
        var said = $"Validation 2 of transformation '{sales.Id}' was removed.";
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.CheckAsync(subject, 2))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.RemoveAsync(subject, 2))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ChangeAsync(first))).Message);
        Assert.Equal(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.GetRowsAsync(subject, 2, 10))).Message);
        Assert.Equal(4, (await Validations.AddAsync(Failing(sales, "amount < 0"))).Number);
    }

    // Validations and the transformation they are of

    [Fact]
    public async Task RemovingATransformationRemovesItsValidationsAndEverythingThatWasFoundOfThem()
    {
        var (_, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        await Validations.AddAsync(Failing(sales, "amount > 15"));
        await Validations.AddAsync(Failing(sales, "amount < 0"));
        await Validations.CheckAllAsync(subject);
        await Validations.RemoveAsync(subject, 4);

        var steps = await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id));
        await Transformations.RemoveAsync(sales.Id);

        // The views of the validations that are there go before the table they read.
        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                $"Drop view validation.{sales.Id}__r0002 if it exists",
                $"Drop view validation.{sales.Id}__r0003 if it exists",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_result",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_check",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_change",
                "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation",
                $"Run procedure transform.up_delete_{sales.Id}",
            ],
            steps.Take(8));
        Assert.False(await ViewExistsAsync(sales, 2));
        Assert.False(await ViewExistsAsync(sales, 3));
        Assert.Equal(
            (0L, 0L, 0L),
            (await RecordedAsync(ValidationTable, sales), await RecordedAsync(ResultTable, sales), await RecordedAsync(CheckTable, sales)));

        // A transformation that is registered under the ID again starts as any other does: with the validation
        // it is given, as number 1, and nothing of the ones it had.
        await Transformations.RegisterAsync(sales);
        Assert.Equal(
            [(1, "Has rows", false)],
            (await Validations.ListAsync(subject, includeRemoved: true))
                .Select(each => (each.Validation.Number, each.Validation.Name, each.IsRemoved)));
        Assert.Equal(2, (await Validations.AddAsync(Failing(sales, "amount IS NULL"))).Number);
    }

    [Fact]
    public async Task ATransformationThatAValidationOfAnotherReadsCannotBeRemoved()
    {
        var orders = await CreateOrdersAsync();
        var (sales, invoices) = (Sales(orders), Sales(orders));
        await Transformations.RegisterAsync(sales);
        await Transformations.RegisterAsync(invoices);
        await Validations.AddAsync(Failing(invoices, "amount IS NULL"));
        await Validations.AddAsync(new DataValidation
        {
            Subject = SubjectOf(invoices),
            Name = "Every invoice is of an order that was sold",
            Sql =
                $"SELECT i.order_id FROM {Published(invoices)} i " +
                $"LEFT JOIN {Published(sales)} s ON s.order_id = i.order_id WHERE s.order_id IS NULL",
        });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.RemoveAsync(sales.Id));

        Assert.Equal(
            $"Transformation '{sales.Id}' cannot be removed because validation 3 of transformation '{invoices.Id}' reads " +
            $"its table, warehouse.{sales.Id}.",
            refusal.Message);
        Assert.NotNull(await Transformations.GetAsync(sales.Id));

        // Without that validation nothing reads the table, and the one that has it goes with its own validations.
        await Validations.RemoveAsync(SubjectOf(invoices), 3);
        await Transformations.RemoveAsync(sales.Id);
        await Transformations.RemoveAsync(invoices.Id);
        Assert.Null(await Transformations.GetAsync(invoices.Id));
    }

    [Fact]
    public async Task AColumnThatIsAddedToATransformationIsReturnedByItsValidationsThatSelectEveryColumn()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var subject = SubjectOf(sales);
        await Validations.AddAsync(Failing(sales, "amount IS NULL"));
        await Validations.AddAsync(new DataValidation
        {
            Subject = subject,
            Name = "No order over 15",
            Sql = $"SELECT order_id, amount FROM {Published(sales)} WHERE amount > 15",
        });
        await Validations.RemoveAsync(subject, 3);
        await Validations.AddAsync(Failing(sales, "amount > 15", severity: DataValidationSeverity.Warning));
        var found = await Validations.CheckAllAsync(subject);

        var wider = Changed(
            sales,
            sql: $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)}",
            columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)]);
        var steps = await DescribeAsync(await Transformations.PlanChangeAsync(wider));
        await Transformations.ChangeAsync(wider);

        // The views of the validations that are there are made again, once the table has the column.
        Assert.Equal(
            [
                $"Create or replace view validation.{sales.Id}__r0002",
                $"Create or replace view validation.{sales.Id}__r0004",
            ],
            steps.Where(step => step.Contains("validation.", StringComparison.Ordinal)));
        Assert.True(
            Array.FindIndex(steps, step => step.StartsWith("Alter table", StringComparison.Ordinal))
            < Array.FindIndex(steps, step => step.Contains("validation.", StringComparison.Ordinal)));
        Assert.Equal(
            ["order_id", "customer", "amount", "ordered_on"],
            ColumnNames((await Validations.GetRowsAsync(subject, 2, 10)).Columns));
        Assert.Equal(
            ["order_id", "customer", "amount", "ordered_on"],
            ColumnNames((await Validations.GetRowsAsync(subject, 4, 10)).Columns));

        // The rows are as they were, so what was found of them still holds.
        Assert.Equal(found, await Validations.GetSummaryAsync(subject));
        Assert.Equal(new DataValidationSummary(2, 0, 1, 1, 0), found);

        // A change that adds no column leaves the views alone.
        var renamed = new DataTransformation
        {
            Id = wider.Id,
            Name = "Sales",
            InputSql = wider.InputSql,
            Columns = wider.Columns,
            MergeKeyColumns = wider.MergeKeyColumns,
        };
        Assert.DoesNotContain(
            await DescribeAsync(await Transformations.PlanChangeAsync(renamed)),
            step => step.Contains("validation.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADatasetThatAValidationReadsCannotBeRemoved()
    {
        var (orders, sales) = await RegisterSalesWithRowsAsync();
        var customers = new SqlObjectName(orders.Table.Schema, "customers");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns = [Column("customer", SqlDataKind.String, isNullable: false, maxLength: 40)],
            KeyColumns = [new("customer")],
        }));
        await Databases.RegisterAsync(orders.Source.Id, "customers", customers, [new("customer")]);
        await Validations.AddAsync(new DataValidation
        {
            Subject = SubjectOf(sales),
            Name = "Every order is of a customer we know",
            Sql =
                $"SELECT s.order_id, s.customer FROM {Published(sales)} s " +
                $"LEFT JOIN {Dialect.Quote(SourceDataset.RelationOf(orders.Source.Id, "customers"))} c " +
                "ON c.customer = s.customer WHERE c.customer IS NULL",
        });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RemoveAsync(orders.Source.Id, "customers"));

        Assert.Contains($"view validation.{sales.Id}__r0002 reads it", refusal.Message);
        Assert.Equal(3, (await Validations.CheckAsync(SubjectOf(sales), 2)).FailingRows);
    }
}
