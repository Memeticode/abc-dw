using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The record of what was done to a validation: an entry when it is added, for each change
/// to it, and when it is removed, each with who did it and why, and with the whole validation
/// as it was from then on.
/// </summary>
/// <remarks>
/// The tests have a database of their own, as those of <see cref="DataValidationContractTests"/>
/// have and for the same reason.
/// </remarks>
public abstract class DataValidationChangeContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private static readonly SqlObjectName ChangeTable = new("validation_registry", "validation_change");

    private static readonly SqlContext Ada = new() { User = "ada", Comment = "Finance asked for it" };

    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    public async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(GetType().Name);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private DataValidationController Validations => new(Controller);

    private static DataValidationSubject SubjectOf(DataTransformation transformation) =>
        DataValidationSubject.Transformation(transformation.Id);

    /// <summary>A validation of a sales transformation that returns the orders a condition picks.</summary>
    private DataValidation Failing(DataTransformation sales, string where, string name = "Every order has an amount") => new()
    {
        Subject = SubjectOf(sales),
        Name = name,
        Sql = $"SELECT * FROM {Published(sales)} WHERE {where}",
    };

    /// <summary>A definition as it is to be after a change: the registered one but for what is given.</summary>
    private static DataValidation Changed(
        DataValidation validation,
        string? sql = null,
        string? name = null,
        DataValidationSeverity? severity = null,
        string? description = null) => new()
    {
        Subject = validation.Subject,
        Number = validation.Number,
        Level = validation.Level,
        Severity = severity ?? validation.Severity,
        Name = name ?? validation.Name,
        Description = description ?? validation.Description,
        Sql = sql ?? validation.Sql,
    };

    /// <summary>What an entry says was done and by whom: its sequence, its kind, the revision from then on, who, and why.</summary>
    private static (int Sequence, DataValidationChangeKind Kind, int Revision, string? By, string? Comment) Done(
        DataValidationChange change) => (change.Sequence, change.Kind, change.Revision, change.ChangedBy, change.Comment);

    /// <summary>What an entry says the validation was from then on.</summary>
    private static (string Name, string? Description, DataValidationSeverity Severity, string Sql) Held(
        DataValidationChange change) => (change.Name, change.Description, change.Severity, change.Sql);

    private Task<IReadOnlyList<DataValidationChange>> ChangesAsync(DataTransformation transformation, int number) =>
        Validations.ListChangesAsync(SubjectOf(transformation), number);

    private async Task<long> RecordedAsync(DataTransformation transformation, int? number = null) => (await Controller.QueryAsync(
        new GetRowsQuery(ChangeTable, 1)
        {
            Filters =
            [
                new SqlFilter(new("subject_id"), SqlFilterOperator.Equal, transformation.Id),
                .. number is { } one
                    ? new[] { new SqlFilter(new("number"), SqlFilterOperator.Equal, one) }
                    : Array.Empty<SqlFilter>(),
            ],
        })).TotalRowCount;

    /// <summary>Makes a validation one that was added before changes were kept: what was recorded of its changes is taken away.</summary>
    private Task ForgetChangesAsync(DataTransformation transformation, int number) => Controller.ExecuteAsync(
        new DeleteRowsCommand(ChangeTable)
        {
            Filters =
            [
                new SqlFilter(new("subject_id"), SqlFilterOperator.Equal, transformation.Id),
                new SqlFilter(new("number"), SqlFilterOperator.Equal, number),
            ],
        });

    private async Task<string[]> DescribeAsync(BatchCommand plan)
    {
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        return preview.Steps.Select(step => step.Description).ToArray();
    }

    // Adding

    [Fact]
    public async Task AValidationThatIsAddedHasOneEntryThatSaysWhoAddedItAndWhy()
    {
        var (_, sales) = await RegisterSalesAsync();

        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);

        var entry = Assert.Single(await ChangesAsync(sales, added.Number));
        Assert.Equal((1, DataValidationChangeKind.Added, 1, "ada", "Finance asked for it"), Done(entry));
        Assert.Equal(("Every order has an amount", null, DataValidationSeverity.Error, added.Sql), Held(entry));
        Assert.Equal((SubjectOf(sales), added.Number), (entry.Subject, entry.Number));

        // It was added at the moment the validation says it was.
        var state = (await Validations.GetAsync(SubjectOf(sales), added.Number))!;
        Assert.Equal(state.CreatedAt, entry.ChangedAt);
    }

    [Fact]
    public async Task TheValidationATransformationIsGivenIsRecordedAsAddedWithIt()
    {
        var orders = await CreateOrdersAsync();
        var sales = Sales(orders);

        await Transformations.RegisterAsync(sales, new SqlContext { User = "grace", Comment = "The first of the sales tables" });

        var entry = Assert.Single(await ChangesAsync(sales, 1));
        Assert.Equal((1, DataValidationChangeKind.Added, 1, "grace", "The first of the sales tables"), Done(entry));
        Assert.Equal(("Has rows", DataValidationSeverity.Error), (entry.Name, entry.Severity));
        Assert.Equal((await Validations.GetAsync(SubjectOf(sales), 1))!.Validation.Sql, entry.Sql);
    }

    // Changing

    [Fact]
    public async Task EveryChangeIsAnEntryWithTheWholeValidationAndOnlyAChangeToTheSqlIsARevision()
    {
        var (_, sales) = await RegisterSalesAsync();
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);
        var subject = SubjectOf(sales);
        var zeroToo = Failing(sales, "amount IS NULL OR amount = 0").Sql;
        var negativeToo = Failing(sales, "amount IS NULL OR amount <= 0").Sql;

        await Validations.ChangeAsync(
            Changed(added, name: "No order lacks an amount"), new SqlContext { User = "grace", Comment = "Said as a rule" });
        var renamed = (await Validations.GetAsync(subject, added.Number))!.Validation;
        await Validations.ChangeAsync(Changed(renamed, severity: DataValidationSeverity.Warning), new SqlContext { User = "grace" });
        var eased = (await Validations.GetAsync(subject, added.Number))!.Validation;
        await Validations.ChangeAsync(Changed(eased, sql: zeroToo), new SqlContext { User = "ada", Comment = "Nothing is free" });
        var widened = (await Validations.GetAsync(subject, added.Number))!.Validation;
        await Validations.ChangeAsync(Changed(widened, sql: negativeToo, description: "An amount is above zero."));

        var changes = await ChangesAsync(sales, added.Number);

        // The latest first. The revision counts the versions of the SQL, so it stays through
        // the change of name and the change of severity.
        Assert.Equal(
            [
                (5, DataValidationChangeKind.Changed, 3, null, null),
                (4, DataValidationChangeKind.Changed, 2, "ada", "Nothing is free"),
                (3, DataValidationChangeKind.Changed, 1, "grace", null),
                (2, DataValidationChangeKind.Changed, 1, "grace", "Said as a rule"),
                (1, DataValidationChangeKind.Added, 1, "ada", "Finance asked for it"),
            ],
            changes.Select(Done));

        // Each holds the validation as it was from then on, also what that change left alone.
        Assert.Equal(
            [
                ("No order lacks an amount", "An amount is above zero.", DataValidationSeverity.Warning, negativeToo),
                ("No order lacks an amount", null, DataValidationSeverity.Warning, zeroToo),
                ("No order lacks an amount", null, DataValidationSeverity.Warning, added.Sql),
                ("No order lacks an amount", null, DataValidationSeverity.Error, added.Sql),
                ("Every order has an amount", null, DataValidationSeverity.Error, added.Sql),
            ],
            changes.Select(Held));

        // The latest entry is the validation as it is, and was made when the validation says it last changed.
        var state = (await Validations.GetAsync(subject, added.Number))!;
        Assert.Equal(
            (state.Validation.Name, state.Validation.Description, state.Validation.Severity, state.Validation.Sql),
            Held(changes[0]));
        Assert.Equal((3, state.ChangedAt), (state.Validation.Revision, changes[0].ChangedAt));
        Assert.True(changes.Zip(changes.Skip(1)).All(pair => pair.First.ChangedAt >= pair.Second.ChangedAt));
    }

    [Fact]
    public async Task SavingAValidationAsItIsRecordsNothingAndLeavesWhenItWasLastChanged()
    {
        var (_, sales) = await RegisterSalesAsync();
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);
        var subject = SubjectOf(sales);
        var before = (await Validations.GetAsync(subject, added.Number))!;
        var view = DataValidationView.Of(added).Name;
        await Controller.ExecuteAsync(new DropObjectCommand(view, SqlObjectKind.View));

        // As it is, give or take the spaces around what was typed.
        var same = Changed(added, sql: $"  {added.Sql}\n", name: $" {added.Name} ");
        var steps = await DescribeAsync(await Validations.PlanChangeAsync(same));
        await Validations.ChangeAsync(same, new SqlContext { User = "grace", Comment = "Nothing, really" });

        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                $"Create or replace procedure transform.up_create_{sales.Id}",
                $"Create or replace procedure transform.up_delete_{sales.Id}",
                $"Create or replace view {view.Schema}.{view.Name}",
            ],
            steps);
        var only = Assert.Single(await ChangesAsync(sales, added.Number));
        Assert.Equal((1, DataValidationChangeKind.Added, 1, "ada", "Finance asked for it"), Done(only));
        var after = (await Validations.GetAsync(subject, added.Number))!;
        Assert.Equal((before.ChangedAt, before.ChangedBy, 1), (after.ChangedAt, after.ChangedBy, after.Validation.Revision));

        // The view that was lost is there again all the same.
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(view, SqlObjectKind.View)));
    }

    [Fact]
    public async Task AChangeThatIsRefusedRecordsNothing()
    {
        var (_, sales) = await RegisterSalesAsync();
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ChangeAsync(
            Changed(added, sql: $"SELECT customer FROM {Published(sales)} WHERE amount IS NULL", name: "Another name")));
        await Assert.ThrowsAsync<ArgumentException>(() => Validations.ChangeAsync(Changed(added, name: " ")));

        Assert.Equal(DataValidationChangeKind.Added, Assert.Single(await ChangesAsync(sales, added.Number)).Kind);
        Assert.Equal("Every order has an amount", (await Validations.GetAsync(SubjectOf(sales), added.Number))!.Validation.Name);
    }

    // Removing

    [Fact]
    public async Task RemovingIsTheLastEntryAndTheEntriesStayWithTheValidationThatIsGone()
    {
        var (_, sales) = await RegisterSalesAsync();
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);
        var subject = SubjectOf(sales);
        await Validations.ChangeAsync(Changed(added, severity: DataValidationSeverity.Warning));

        await Validations.RemoveAsync(subject, added.Number, new SqlContext { User = "grace", Comment = "The source fills it in now" });

        var changes = await ChangesAsync(sales, added.Number);
        Assert.Equal(
            [
                (3, DataValidationChangeKind.Removed, 1, "grace", "The source fills it in now"),
                (2, DataValidationChangeKind.Changed, 1, null, null),
                (1, DataValidationChangeKind.Added, 1, "ada", "Finance asked for it"),
            ],
            changes.Select(Done));

        // What it was when it went is what the entry before said it was.
        Assert.Equal(Held(changes[1]), Held(changes[0]));
        var state = (await Validations.GetAsync(subject, added.Number))!;
        Assert.Equal(state.RemovedAt, changes[0].ChangedAt);
        Assert.Equal(state.RemovedBy, changes[0].ChangedBy);

        // Nothing more is done to one that is gone, so nothing more is recorded of it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.ChangeAsync(Changed(added, name: "Back again")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Validations.RemoveAsync(subject, added.Number));
        Assert.Equal(3, (await ChangesAsync(sales, added.Number)).Count);
    }

    [Fact]
    public async Task TheChangesOfItsValidationsGoWithATransformation()
    {
        var (_, sales) = await RegisterSalesAsync();
        var (_, other) = await RegisterSalesAsync();
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);
        await Validations.ChangeAsync(Changed(added, severity: DataValidationSeverity.Warning));
        await Validations.RemoveAsync(SubjectOf(sales), 1);
        Assert.Equal(4, await RecordedAsync(sales));

        var steps = await DescribeAsync(await Transformations.PlanRemoveAsync(sales.Id));
        await Transformations.RemoveAsync(sales.Id);

        Assert.Contains(
            "Delete the rows filtered on subject_kind, subject_id of table validation_registry.validation_change", steps);
        Assert.Equal(0, await RecordedAsync(sales));
        Assert.Equal(1, await RecordedAsync(other));
    }

    // Validations that were there before changes were kept

    [Fact]
    public async Task AValidationFromBeforeChangesWereKeptSaysWhatItIsAndGetsThatAsItsFirstEntryWhenItIsChanged()
    {
        var (_, sales) = await RegisterSalesAsync();
        var added = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);
        var subject = SubjectOf(sales);
        await Validations.ChangeAsync(Changed(added, name: "No order lacks an amount"), new SqlContext { User = "linus" });
        await ForgetChangesAsync(sales, added.Number);
        var state = (await Validations.GetAsync(subject, added.Number))!;

        // Nothing is recorded, so what is told is what the validation itself knows: what it
        // is, and who changed it last and when. Reading it writes nothing.
        var known = Assert.Single(await ChangesAsync(sales, added.Number));
        Assert.Equal((1, DataValidationChangeKind.Existing, 1, "linus", null), Done(known));
        Assert.Equal(("No order lacks an amount", null, DataValidationSeverity.Error, added.Sql), Held(known));
        Assert.Equal(state.ChangedAt, known.ChangedAt);
        Assert.Equal(0, await RecordedAsync(sales, added.Number));

        // The first change that is made puts it on record before itself, so that what the change did can be told.
        await Validations.ChangeAsync(
            Changed(state.Validation, severity: DataValidationSeverity.Warning), new SqlContext { User = "grace", Comment = "Only a hint" });

        var changes = await ChangesAsync(sales, added.Number);
        Assert.Equal(
            [
                (2, DataValidationChangeKind.Changed, 1, "grace", "Only a hint"),
                (1, DataValidationChangeKind.Existing, 1, "linus", null),
            ],
            changes.Select(Done));
        Assert.Equal(
            [DataValidationSeverity.Warning, DataValidationSeverity.Error], changes.Select(change => change.Severity));
        Assert.Equal(state.ChangedAt, changes[1].ChangedAt);
        Assert.Equal(2, await RecordedAsync(sales, added.Number));
    }

    [Fact]
    public async Task AValidationFromBeforeChangesWereKeptThatIsRemovedSaysSoBeforeAndAfter()
    {
        var (_, sales) = await RegisterSalesAsync();
        var subject = SubjectOf(sales);
        var first = await Validations.AddAsync(Failing(sales, "amount IS NULL"), Ada);
        var second = await Validations.AddAsync(Failing(sales, "amount < 0", "No amount is below zero"), Ada);

        // One that was removed before changes were kept: that it was is told from the validation itself.
        await Validations.RemoveAsync(subject, first.Number, new SqlContext { User = "linus" });
        await ForgetChangesAsync(sales, first.Number);
        var gone = (await Validations.GetAsync(subject, first.Number))!;
        var told = await ChangesAsync(sales, first.Number);
        Assert.Equal(
            [(2, DataValidationChangeKind.Removed, 1, "linus", null), (1, DataValidationChangeKind.Existing, 1, "ada", null)],
            told.Select(Done));
        Assert.Equal(gone.RemovedAt, told[0].ChangedAt);
        Assert.Equal(0, await RecordedAsync(sales, first.Number));

        // One that is removed now: what it was goes on record first, and then that it was removed.
        await ForgetChangesAsync(sales, second.Number);
        await Validations.RemoveAsync(subject, second.Number, new SqlContext { User = "grace", Comment = "No longer needed" });
        Assert.Equal(
            [
                (2, DataValidationChangeKind.Removed, 1, "grace", "No longer needed"),
                (1, DataValidationChangeKind.Existing, 1, "ada", null),
            ],
            (await ChangesAsync(sales, second.Number)).Select(Done));
        Assert.Equal(2, await RecordedAsync(sales, second.Number));
    }

    // What there is none of

    [Fact]
    public async Task AValidationThatNeverWasHasNoChangesAndATransformationThatIsNotThereIsRefused()
    {
        var (_, sales) = await RegisterSalesAsync();

        Assert.Empty(await ChangesAsync(sales, 2));
        Assert.Empty(await ChangesAsync(sales, 9999));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Validations.ListChangesAsync(DataValidationSubject.Transformation("nowhere"), 1));
        Assert.Equal("Transformation 'nowhere' is not registered.", refusal.Message);
    }
}
