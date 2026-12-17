using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The constraints of a transformation's table: unique columns and checks, added and dropped
/// one at a time under a name AbcDw makes up, without a revision, each time an entry in the
/// transformation's history. A refresh that would break one fails and leaves the table as it was.
/// </summary>
public abstract class DataTransformationConstraintContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    private static readonly SqlColumnName[] Customer = [new("customer")];

    private static readonly SqlColumnName[] CustomerAndAmount = [new("customer"), new("amount")];

    private static SqlCheckCondition AmountIsAtLeast(string amount) => new()
    {
        Kind = SqlCheckKind.Compare,
        Column = new("amount"),
        Comparison = SqlComparison.GreaterThanOrEqual,
        Values = [amount],
    };

    private Task SetCustomerAsync(Orders orders, long id, string customer) => Controller.ExecuteAsync(
        new UpdateRowsCommand(orders.Table, [new SqlColumnValue(new("customer"), customer)]) { Filters = Order(id) });

    private async Task<string[]> CustomersAsync(DataTransformation sales) =>
        (await PublishedAsync(sales)).Select(row => $"{row[0]} {row[1]}").ToArray();

    /// <summary>The names of the unique constraints and the checks the table was given, the ones that came with it left out.</summary>
    private async Task<string[]> ConstraintsOfTableAsync(DataTransformation transformation)
    {
        var table = TableOf(transformation);
        var unique = (await Controller.QueryAsync(new GetRelationConstraintsQuery(table)) ?? [])
            .Where(constraint => constraint.Kind is SqlRelationConstraintKind.Unique)
            .Select(constraint => constraint.Name);
        var checks = (await Controller.QueryAsync(new GetTableQuery(table)))!.Checks.Select(check => check.Name);
        return unique.Concat(checks)
            .Where(name => name.StartsWith("uq_", StringComparison.Ordinal) || name.StartsWith("ck_", StringComparison.Ordinal))
            .Order()
            .ToArray();
    }

    // Adding

    [Fact]
    public async Task AUniqueConstraintIsAddedUnderANameOfItsOwnAndIsAnEntryInTheHistoryThatMakesNoRevision()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        var steps = (await Transformations.PlanAddUniqueConstraintAsync(sales.Id, CustomerAndAmount))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.AddUniqueConstraintAsync(
            sales.Id, CustomerAndAmount, new SqlContext { User = "ada", Comment = "One sale of an amount per customer" });

        // It is shown as what it does, and its name, which nobody chose, is in none of it.
        Assert.Equal("Share lock abcdw_refresh until the batch ends", steps[0]);
        Assert.Equal($"Keep customer, amount unique in table warehouse.{sales.Id}", steps[^1]);
        Assert.DoesNotContain(steps, step => step.Contains("uq_", StringComparison.Ordinal));

        // The transformation reports it, by what it asks, and the table has it.
        var constraint = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Matches("^uq_[0-9a-f]{32}$", constraint.Name);
        Assert.Equal(DataTransformationConstraintKind.Unique, constraint.Kind);
        Assert.Equal(CustomerAndAmount, constraint.Columns);
        Assert.Null(constraint.Condition);
        Assert.Equal("customer, amount are unique together", constraint.Describe(sales.Columns));
        Assert.Equal([constraint.Name], await ConstraintsOfTableAsync(sales));

        // It is no part of what produces the rows: the revision stays, and the history has an entry for it.
        Assert.Equal(1, (await Transformations.GetAsync(sales.Id))!.Revision);
        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            [DataTransformationChangeKind.ConstraintAdded, DataTransformationChangeKind.Registered],
            changes.Select(change => change.Kind));
        Assert.Equal(
            (2, 1, "ada", "One sale of an amount per customer"),
            (changes[0].Sequence, changes[0].Revision, changes[0].ChangedBy, changes[0].Comment));
        Assert.Equal(constraint.Name, changes[0].Constraint!.Name);
        Assert.Equal(CustomerAndAmount, changes[0].Constraint!.Columns);
        Assert.Null(changes[1].Constraint);

        // The table kept its rows, agrees with what is registered, and is refreshed as before.
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task ACheckIsAddedUnderANameOfItsOwnAndIsAnEntryInTheHistoryThatMakesNoRevision()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        var steps = (await Transformations.PlanAddCheckAsync(sales.Id, AmountIsAtLeast("0")))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();

        // The third order has no amount, and a row that holds nothing in the column meets the check.
        await Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0"), new SqlContext { User = "ada" });

        Assert.Equal($"Create a check on table warehouse.{sales.Id} that amount is at least 0", steps[^1]);
        Assert.DoesNotContain(steps, step => step.Contains("ck_", StringComparison.Ordinal));

        var check = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Matches("^ck_[0-9a-f]{32}$", check.Name);
        Assert.Equal(DataTransformationConstraintKind.Check, check.Kind);
        Assert.Equal([new SqlColumnName("amount")], check.Columns);
        Assert.True(check.Condition!.SameAs(AmountIsAtLeast("0")));
        Assert.Equal("amount is at least 0", check.Describe(sales.Columns));
        Assert.Equal([check.Name], await ConstraintsOfTableAsync(sales));

        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            (DataTransformationChangeKind.ConstraintAdded, 1, "ada"), (changes[0].Kind, changes[0].Revision, changes[0].ChangedBy));
        Assert.Equal("amount is at least 0", changes[0].Constraint!.Describe(sales.Columns));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
    }

    [Fact]
    public async Task ConstraintsAreListedInTheOrderTheyWereAddedAndNoTwoHaveTheSameNameAnywhere()
    {
        var orders = await CreateOrdersAsync();
        var keyed = new DataTransformation
        {
            Id = Unique("sales"),
            InputSql = SalesSql(orders),
            Columns = Sales(orders).Columns,
            MergeKeyColumns = [new("order_id")],
            IdentityColumn = new SqlColumnName("sales_key"),
        };
        await Transformations.RegisterAsync(keyed);
        var (_, other) = await RegisterSalesAsync();

        await Transformations.AddCheckAsync(keyed.Id, AmountIsAtLeast("0"));
        await Transformations.AddUniqueConstraintAsync(keyed.Id, CustomerAndAmount);

        // The identity key is a column of the table like the others, and can be one of several.
        await Transformations.AddUniqueConstraintAsync(keyed.Id, [new("sales_key"), new("customer")]);
        await Transformations.AddCheckAsync(other.Id, AmountIsAtLeast("0"));
        await Transformations.AddUniqueConstraintAsync(other.Id, CustomerAndAmount);

        var constraints = await Transformations.GetConstraintsAsync(keyed.Id);
        var table = (await Transformations.GetAsync(keyed.Id))!.TableColumns;
        Assert.Equal(
            ["amount is at least 0", "customer, amount are unique together", "sales_key, customer are unique together"],
            constraints.Select(constraint => constraint.Describe(table)));
        var names = constraints.Concat(await Transformations.GetConstraintsAsync(other.Id)).Select(each => each.Name).ToArray();
        Assert.Equal(5, names.Distinct().Count());
        Assert.Equal(names.Take(3).Order(), await ConstraintsOfTableAsync(keyed));
        Assert.Empty(await Transformations.GetProblemsAsync(keyed.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(other.Id));
        Assert.Empty(await Transformations.GetConstraintsAsync(Unique("missing")));

        // Both are refreshed with what they were given.
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(keyed.Id)).Status);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(other.Id)).Status);
    }

    [Fact]
    public async Task AConstraintThatCannotBeIsRefusedInTheWordsOfTheTransformation()
    {
        var orders = await CreateOrdersAsync();
        var notes = new DataTransformation
        {
            Id = Unique("notes"),
            InputSql = $"SELECT order_id, customer AS note, amount FROM {Dialect.Quote(orders.Dataset)}",
            Columns =
            [
                Column("order_id", SqlDataKind.Int64),
                Column("note", SqlDataKind.String),
                Column("amount", SqlDataKind.Decimal, precision: 12, scale: 2),
            ],
            MergeKeyColumns = [new("order_id")],
            IdentityColumn = new SqlColumnName("note_key"),
        };
        await Transformations.RegisterAsync(notes);
        var id = notes.Id;
        await Transformations.AddUniqueConstraintAsync(id, [new("amount"), new("order_id")]);
        await Transformations.AddCheckAsync(id, AmountIsAtLeast("0"));

        var none = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.AddUniqueConstraintAsync(id, []));
        var unknown = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.AddUniqueConstraintAsync(id, Customer));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.AddUniqueConstraintAsync(id, [new("amount"), new("amount")]));
        var unbounded = await Assert.ThrowsAsync<ArgumentException>(
            () => Transformations.PlanAddUniqueConstraintAsync(id, [new("note")]));
        var mergeKey = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddUniqueConstraintAsync(id, [new("order_id")]));
        var identityKey = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddUniqueConstraintAsync(id, [new("note_key")]));

        // Columns are unique together whatever order they are named in.
        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddUniqueConstraintAsync(id, [new("order_id"), new("amount")]));
        var sameCheck = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddCheckAsync(id, AmountIsAtLeast("0")));
        var checkOfNoColumn = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.AddCheckAsync(
            id,
            new SqlCheckCondition
            {
                Kind = SqlCheckKind.Compare, Column = new("customer"), Comparison = SqlComparison.Equal, Values = ["acme"],
            }));
        var missing = Unique("missing");
        var noTransformation = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddUniqueConstraintAsync(missing, Customer));
        var noTransformationToCheck = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.AddCheckAsync(missing, AmountIsAtLeast("0")));

        Assert.Equal($"A unique constraint of transformation '{id}' needs at least one column.", none.Message);
        Assert.Equal($"The table of transformation '{id}' has no column named 'customer' to keep unique.", unknown.Message);
        Assert.Equal($"A unique constraint of transformation '{id}' cannot name column 'amount' more than once.", twice.Message);
        Assert.Equal(
            $"Column 'note' of transformation '{id}' cannot be kept unique: it holds text of any length. A column " +
            "that an index is ordered by holds at most 450 characters, and a column of a transformation keeps the size it " +
            "was registered with.",
            unbounded.Message);
        Assert.Equal($"In the table of transformation '{id}', order_id is unique already: it is its merge key.", mergeKey.Message);
        Assert.Equal($"In the table of transformation '{id}', note_key is unique already: it is its identity key.", identityKey.Message);
        Assert.Equal(
            $"The table of transformation '{id}' already has the constraint that order_id, amount are unique together.", same.Message);
        Assert.Equal($"The table of transformation '{id}' already has the constraint that amount is at least 0.", sameCheck.Message);
        Assert.Contains("customer", checkOfNoColumn.Message);
        Assert.Equal($"Transformation '{missing}' is not registered.", noTransformation.Message);
        Assert.Equal($"Transformation '{missing}' is not registered.", noTransformationToCheck.Message);

        // Nothing came of any of them: two constraints, an entry for each.
        Assert.Equal(2, (await Transformations.GetConstraintsAsync(id)).Count);
        Assert.Equal(3, (await Transformations.GetChangesAsync(id)).Count);
    }

    [Fact]
    public async Task AConstraintThatTheRowsOfTheTableBreakIsRefusedAndNothingComesOfIt()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        // Two orders are of acme, and one is of 10.50.
        var unique = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.AddUniqueConstraintAsync(sales.Id, Customer));
        var check = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("15")));

        Assert.Equal(
            $"Cannot keep customer unique in table warehouse.{sales.Id} because some of its rows have the same customer as another row.",
            unique.Failure.Reason);
        Assert.StartsWith(
            $"Cannot add the check that amount is at least 15 to warehouse.{sales.Id} because 1 row does not meet it",
            check.Failure.Reason);
        Assert.DoesNotContain("uq_", unique.Message);
        Assert.DoesNotContain("ck_", check.Message);

        // Neither is recorded, the table has neither, and the history says nothing of them.
        Assert.Empty(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Empty(await ConstraintsOfTableAsync(sales));
        Assert.Single(await Transformations.GetChangesAsync(sales.Id));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task NoConstraintIsAddedOrDroppedWhileARefreshRuns()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Transformations.AddUniqueConstraintAsync(sales.Id, CustomerAndAmount);
        var constraint = Assert.Single(await Transformations.GetConstraintsAsync(sales.Id));
        const string busy = "A refresh is running. No transformation can be registered, changed, or removed until it has ended.";

        await using (var held = await Controller.TryLockAsync("abcdw_refresh"))
        {
            Assert.NotNull(held);
            var adding = await Assert.ThrowsAsync<SqlBatchException>(() => Transformations.AddUniqueConstraintAsync(sales.Id, Customer));
            var checking = await Assert.ThrowsAsync<SqlBatchException>(
                () => Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0")));
            var dropping = await Assert.ThrowsAsync<SqlBatchException>(
                () => Transformations.DropConstraintAsync(sales.Id, constraint.Name));
            Assert.Equal((busy, busy, busy), (adding.Failure.Reason, checking.Failure.Reason, dropping.Failure.Reason));
        }

        Assert.Equal([constraint.Name], (await Transformations.GetConstraintsAsync(sales.Id)).Select(each => each.Name));
        Assert.Equal([constraint.Name], await ConstraintsOfTableAsync(sales));
    }

    // Refreshing

    [Fact]
    public async Task ARefreshWhoseRowsWouldBreakAUniqueConstraintFailsAndLeavesTheTableAsItWas()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await RemoveOrderAsync(orders, 3);
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.AddUniqueConstraintAsync(sales.Id, Customer);

        // A second order of acme, and a change to the first that would otherwise be published.
        await AddOrderAsync(orders, 4, "acme", 40m);
        await SetAmountAsync(orders, 1, 11m);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Equal(
            "Its input was refused. It returns rows that hold the same customer, and its table has the constraint that " +
            "customer is unique.",
            ExecutionOf(failed).Reason);
        Assert.Equal(["1 acme", "2 globex"], await CustomersAsync(sales));
        Assert.Equal(10.5m, (await PublishedAsync(sales))[0][2]);

        // Once the input no longer returns the same customer twice, it is refreshed.
        await SetCustomerAsync(orders, 4, "initech");
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(["1 acme", "2 globex", "4 initech"], await CustomersAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task AUniqueConstraintIsJudgedWhenTheLoadIsDoneSoValuesCanPassBetweenRows()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await RemoveOrderAsync(orders, 3);
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.AddUniqueConstraintAsync(sales.Id, Customer);

        // Two rows take each other's customer.
        await SetCustomerAsync(orders, 1, "globex");
        await SetCustomerAsync(orders, 2, "acme");
        var swapped = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal((DataRefreshStatus.Succeeded, null), (swapped.Status, ExecutionOf(swapped).Reason));
        Assert.Equal(["1 globex", "2 acme"], await CustomersAsync(sales));

        // A customer passes from a row that stays to a new row, and from a row that goes to another new one.
        await SetCustomerAsync(orders, 1, "initech");
        await AddOrderAsync(orders, 5, "globex", 50m);
        await RemoveOrderAsync(orders, 2);
        await AddOrderAsync(orders, 6, "acme", 60m);
        var passed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal((DataRefreshStatus.Succeeded, null), (passed.Status, ExecutionOf(passed).Reason));
        Assert.Equal(["1 initech", "5 globex", "6 acme"], await CustomersAsync(sales));
    }

    [Fact]
    public async Task AUniqueConstraintCountsNothingAsAValue()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.AddUniqueConstraintAsync(sales.Id, [new("amount")]);

        // The third order has no amount. A second one without is a second row that holds the same.
        await AddOrderAsync(orders, 4, "initech", null);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.Equal(
            "Its input was refused. It returns rows that hold the same amount, and its table has the constraint that " +
            "amount is unique.",
            ExecutionOf(failed).Reason);
        Assert.Equal(3, (await PublishedAsync(sales)).Length);
    }

    [Fact]
    public async Task ARefreshWhoseRowsWouldBreakACheckFailsAndLeavesTheTableAsItWas()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0"));

        // A refund comes in as a new order, and then an order that was there is changed to one.
        await AddOrderAsync(orders, 4, "initech", -5m);
        await SetAmountAsync(orders, 2, 21m);
        var added = await Refreshes.RefreshAsync(sales.Id);
        await RemoveOrderAsync(orders, 4);
        await SetAmountAsync(orders, 2, -21m);
        var changed = await Refreshes.RefreshAsync(sales.Id);

        const string reason = "Its input was refused. It returns a row that does not meet the check that amount is at least 0.";
        Assert.Equal((DataRefreshStatus.Failed, reason), (added.Status, ExecutionOf(added).Reason));
        Assert.Equal((DataRefreshStatus.Failed, reason), (changed.Status, ExecutionOf(changed).Reason));
        Assert.Equal(["1 acme", "2 globex", "3 acme"], await CustomersAsync(sales));
        Assert.Equal(20m, (await PublishedAsync(sales))[1][2]);

        // Once every row meets it, the transformation is refreshed.
        await SetAmountAsync(orders, 2, 0m);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(0m, (await PublishedAsync(sales))[1][2]);
    }

    // Dropping

    [Fact]
    public async Task ADroppedConstraintIsGoneFromTheTableAndTheHistoryStillSaysWhatItWas()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        await Transformations.AddUniqueConstraintAsync(sales.Id, CustomerAndAmount, new SqlContext { User = "ada" });
        await Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0"));
        var constraints = await Transformations.GetConstraintsAsync(sales.Id);

        var uniqueSteps = (await Transformations.PlanDropConstraintAsync(sales.Id, constraints[0].Name))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.DropConstraintAsync(
            sales.Id, constraints[0].Name, new SqlContext { User = "grace", Comment = "Customers order the same twice" });

        Assert.Equal($"Drop a unique constraint from table warehouse.{sales.Id} if it exists", uniqueSteps[^1]);
        Assert.Equal([constraints[1].Name], (await Transformations.GetConstraintsAsync(sales.Id)).Select(each => each.Name));
        Assert.Equal([constraints[1].Name], await ConstraintsOfTableAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // What it kept out now comes in.
        await AddOrderAsync(orders, 4, "globex", 20m);
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(4, (await PublishedAsync(sales)).Length);

        var checkSteps = (await Transformations.PlanDropConstraintAsync(sales.Id, constraints[1].Name))
            .Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.DropConstraintAsync(sales.Id, constraints[1].Name);

        Assert.Equal($"Drop a check from table warehouse.{sales.Id} if it exists", checkSteps[^1]);
        Assert.Empty(await Transformations.GetConstraintsAsync(sales.Id));
        Assert.Empty(await ConstraintsOfTableAsync(sales));

        // Each entry says which constraint it was about, also the ones that are gone.
        var changes = await Transformations.GetChangesAsync(sales.Id);
        Assert.Equal(
            [
                (DataTransformationChangeKind.ConstraintDropped, "amount is at least 0"),
                (DataTransformationChangeKind.ConstraintDropped, "customer, amount are unique together"),
                (DataTransformationChangeKind.ConstraintAdded, "amount is at least 0"),
                (DataTransformationChangeKind.ConstraintAdded, "customer, amount are unique together"),
            ],
            changes.Take(4).Select(change => (change.Kind, change.Constraint!.Describe(sales.Columns))));
        Assert.Equal(
            ("grace", "Customers order the same twice", 1), (changes[1].ChangedBy, changes[1].Comment, changes[1].Revision));

        // One that asks the same can be added again, and is another constraint.
        await Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0"));
        Assert.NotEqual(constraints[1].Name, Assert.Single(await Transformations.GetConstraintsAsync(sales.Id)).Name);

        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.DropConstraintAsync(sales.Id, constraints[0].Name));
        Assert.Equal(
            $"The table of transformation '{sales.Id}' has no constraint named '{constraints[0].Name}'.", unknown.Message);
    }

    // With the rest of the transformation

    [Fact]
    public async Task AConstraintThatIsGoneFromTheTableIsReportedByWhatItAsked()
    {
        var (_, sales) = await RegisterSalesAsync();
        await Transformations.AddUniqueConstraintAsync(sales.Id, CustomerAndAmount);
        await Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0"));
        var constraints = await Transformations.GetConstraintsAsync(sales.Id);

        // Someone drops both behind AbcDw's back.
        await Controller.ExecuteAsync(new DropUniqueConstraintCommand(TableOf(sales), constraints[0].Name));
        await Controller.ExecuteAsync(new DropCheckCommand(TableOf(sales), constraints[1].Name));

        var problems = await Transformations.GetProblemsAsync(sales.Id);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(
            [
                $"Its table, warehouse.{sales.Id}, no longer has its constraint that customer, amount are unique together.",
                $"Its table, warehouse.{sales.Id}, no longer has its constraint that amount is at least 0.",
            ],
            problems);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.EndsWith(string.Join(" ", problems), ExecutionOf(failed).Reason);

        // Dropping them here puts the record right, whether the table still has them or not.
        await Transformations.DropConstraintAsync(sales.Id, constraints[0].Name);
        await Transformations.DropConstraintAsync(sales.Id, constraints[1].Name);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task ATransformationWithConstraintsIsChangedGivenAnIdentityKeyAndRemovedLikeAnyOther()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Transformations.AddUniqueConstraintAsync(sales.Id, CustomerAndAmount);
        await Transformations.AddCheckAsync(sales.Id, AmountIsAtLeast("0"));
        await Refreshes.RefreshAsync(sales.Id);
        var names = (await Transformations.GetConstraintsAsync(sales.Id)).Select(constraint => constraint.Name).Order().ToArray();

        // A change to the SQL is a revision, which leaves the constraints where they are.
        await Transformations.ChangeAsync(Changed(sales, sql: SalesSql(orders) + " WHERE order_id <> 2"));
        Assert.Equal(names, await ConstraintsOfTableAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // So does an identity key that the table is given later.
        var changed = await Transformations.GetAsync(sales.Id);
        await Transformations.ChangeAsync(new DataTransformation
        {
            Id = sales.Id,
            InputSql = changed!.InputSql,
            Columns = changed.Columns,
            MergeKeyColumns = changed.MergeKeyColumns,
            IdentityColumn = new SqlColumnName("sales_key"),
        });
        Assert.Equal(names, await ConstraintsOfTableAsync(sales));
        Assert.Equal(2, (await Transformations.GetConstraintsAsync(sales.Id)).Count);
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(
            [
                DataTransformationChangeKind.Changed, DataTransformationChangeKind.Changed,
                DataTransformationChangeKind.ConstraintAdded, DataTransformationChangeKind.ConstraintAdded,
                DataTransformationChangeKind.Registered,
            ],
            (await Transformations.GetChangesAsync(sales.Id)).Select(change => change.Kind));

        var steps = (await Transformations.PlanRemoveAsync(sales.Id)).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.RemoveAsync(sales.Id);

        Assert.Contains(
            "Delete the rows filtered on transformation_id of table transformation_registry.transformation_constraint_column", steps);
        Assert.Contains("Delete the rows filtered on transformation_id of table transformation_registry.transformation_constraint", steps);
        Assert.Null(await Transformations.GetAsync(sales.Id));
        Assert.Empty(await Transformations.GetConstraintsAsync(sales.Id));
    }
}
