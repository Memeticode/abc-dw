using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The identity key of a transformation: a column the database numbers, which is the primary
/// key of its table in place of the merge key. A row keeps its number from one refresh to the
/// next, and a transformation can be given the key when it is registered or later.
/// </summary>
public abstract class DataTransformationIdentityKeyContractTests(SqlEngineFixture engine) : RefreshContractTests(engine)
{
    /// <summary>A definition with an identity key: the same but for the key, under its usual name or the one given.</summary>
    private static DataTransformation Keyed(DataTransformation transformation, string? key = null, string? sql = null, IReadOnlyList<SqlColumn>? columns = null) => new()
    {
        Id = transformation.Id,
        Name = transformation.Name,
        Description = transformation.Description,
        InputSql = sql ?? transformation.InputSql,
        Columns = columns ?? transformation.Columns,
        MergeKeyColumns = transformation.MergeKeyColumns,
        IdentityColumn = key is null ? DataTransformation.DefaultIdentityColumnOf(transformation.Id) : new SqlColumnName(key),
    };

    private async Task<(Orders Orders, DataTransformation Sales, string Key)> RegisterKeyedSalesAsync()
    {
        var orders = await CreateOrdersAsync();
        var sales = Keyed(Sales(orders));
        await Transformations.RegisterAsync(sales);
        return (orders, sales, sales.IdentityColumn!.Value.Name);
    }

    /// <summary>The number each order has in the table of a sales transformation, by the order's ID.</summary>
    private async Task<Dictionary<long, long>> NumbersAsync(DataTransformation sales, string key) =>
        (await RowsAsync(TableOf(sales), "order_id", key)).ToDictionary(row => (long)row[0]!, row => (long)row[1]!);

    private async Task<bool> MergeKeyIsUniqueAsync(DataTransformation sales) =>
        (await Controller.QueryAsync(new GetRelationConstraintsQuery(TableOf(sales))))!.Any(constraint =>
            constraint.Kind is SqlRelationConstraintKind.Unique && constraint.Columns.SequenceEqual(["order_id"]));

    // Registered with a key

    [Fact]
    public async Task ATransformationRegisteredWithAnIdentityKeyHasItAsThePrimaryKeyOfItsTableBeforeTheOtherColumns()
    {
        var orders = await CreateOrdersAsync();
        var sales = Keyed(Sales(orders));
        var key = $"{sales.Id}_id";

        var steps = (await Transformations.PlanRegisterAsync(sales)).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.RegisterAsync(sales);

        // It is recorded with the transformation, apart from the columns its SQL returns.
        var read = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal(new SqlColumnName(key), read.IdentityColumn);
        Assert.Equal(["order_id", "customer", "amount"], ColumnNames(read.Columns));
        Assert.Equal([key, "order_id", "customer", "amount"], ColumnNames(read.TableColumns));
        Assert.Equal(new SqlColumnName(key), Assert.Single(await Transformations.GetRevisionsAsync(sales.Id)).IdentityColumn);
        Assert.Contains("Insert 1 row into table transformation_registry.transformation_identity_column", steps);

        // The table has the column first. It is the key, and the merge key is unique beside it.
        var table = (await Controller.QueryAsync(new GetTableQuery(TableOf(sales))))!;
        Assert.Equal([key, "order_id", "customer", "amount"], ColumnNames(table.Columns));
        Assert.True(table.Columns[0].IsIdentity);
        Assert.Equal(SqlDataKind.Int64, table.Columns[0].DataKind);
        Assert.Equal([new SqlColumnName(key)], table.KeyColumns);
        Assert.False(table.Columns[1].IsNullable);
        Assert.True(await MergeKeyIsUniqueAsync(sales));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // An input that reads the table is offered the column with the others.
        var readable = (await Transformations.GetReadableAsync()).Single(each => each.Dependency.Relation == TableOf(sales));
        Assert.Equal([key, "order_id", "customer", "amount"], ColumnNames(readable.Columns));

        // A transformation without one is as it was: the merge key is the key of its table.
        var plain = Sales(orders);
        await Transformations.RegisterAsync(plain);
        Assert.Null((await Transformations.GetAsync(plain.Id))!.IdentityColumn);
        Assert.Equal(plain.MergeKeyColumns, (await Controller.QueryAsync(new GetTableQuery(TableOf(plain))))!.KeyColumns);
    }

    [Fact]
    public async Task ARowKeepsItsNumberForAsLongAsTheInputReturnsItsMergeKey()
    {
        var (orders, sales, key) = await RegisterKeyedSalesAsync();

        var first = await Refreshes.RefreshAsync(sales.Id);
        var numbered = await NumbersAsync(sales, key);

        // Order 1 changes, order 2 leaves the input, order 3 stays as it is, and order 4 is new.
        await SetAmountAsync(orders, 1, 11m);
        await RemoveOrderAsync(orders, 2);
        await AddOrderAsync(orders, 4, "initech", 40m);
        var later = await Refreshes.RefreshAsync(sales.Id);
        var afterLater = await NumbersAsync(sales, key);
        var publishedLater = await PublishedAsync(sales);

        // Order 2 comes back, and nothing else changes.
        await AddOrderAsync(orders, 2, "globex", 20m);
        var back = await Refreshes.RefreshAsync(sales.Id);
        var afterBack = await NumbersAsync(sales, key);
        var again = await Refreshes.RefreshAsync(sales.Id);

        // The first load numbers the rows from 1.
        Assert.Equal(DataRefreshStatus.Succeeded, first.Status);
        Assert.Equal([1L, 2L, 3L], numbered.Values.Order());

        // A row that is changed, or left alone, keeps its number, and a new one gets the next.
        Assert.Equal((DataRefreshStatus.Succeeded, (3L, 1L, 1L)), (later.Status, Counts(later)));
        Assert.Equal(1, Deleted(later));
        Assert.Equal([1L, 3L, 4L], afterLater.Keys.Order());
        Assert.Equal((numbered[1], numbered[3]), (afterLater[1], afterLater[3]));
        Assert.Equal(4, afterLater[4]);
        Assert.Equal(new object?[][] { [1L, "acme", 11m], [3L, "acme", null], [4L, "initech", 40m] }, publishedLater);

        // A row that left the input was deleted, so when it comes back it is a new row with another number.
        Assert.Equal(DataRefreshStatus.Succeeded, back.Status);
        Assert.Equal(5, afterBack[2]);
        Assert.NotEqual(numbered[2], afterBack[2]);
        Assert.Equal((afterLater[1], afterLater[3], afterLater[4]), (afterBack[1], afterBack[3], afterBack[4]));

        // A refresh that finds nothing changed writes no row, and the numbers are as they were.
        Assert.Equal((4L, 0L, 0L), Counts(again));
        Assert.Equal(afterBack, await NumbersAsync(sales, key));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    [Fact]
    public async Task TheRowsOfATransformationWithAnIdentityKeyHaveItFirstAndCanBeSortedAndFilteredByIt()
    {
        var (_, sales, key) = await RegisterKeyedSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);

        var rows = await Transformations.GetRowsAsync(sales.Id, 10);
        var descending = await Transformations.GetRowsAsync(sales.Id, 10, sorts: [new SqlSort(new(key), Descending: true)]);
        var one = await Transformations.GetRowsAsync(
            sales.Id, 10, filters: [new SqlFilter(new(key), SqlFilterOperator.Equal, 2L)]);

        Assert.Equal([key, "order_id", "customer", "amount"], rows.Columns.Select(column => column.Name.Name));
        Assert.Equal(3, rows.TotalRowCount);

        // Without an order that is asked for, the rows come in the order of the merge key.
        Assert.Equal([1L, 2L, 3L], rows.Rows.Select(row => (long)row[1]!));
        Assert.Equal([3L, 2L, 1L], descending.Rows.Select(row => (long)row[0]!));
        Assert.Equal(2L, Assert.Single(one.Rows)[0]);
    }

    // Given a key later

    [Fact]
    public async Task ATransformationThatHasRowsIsGivenAnIdentityKeyWhichNumbersThemAndComesAfterTheColumnsItHad()
    {
        var (orders, sales) = await RegisterSalesAsync();
        await Refreshes.RefreshAsync(sales.Id);
        var keyed = Keyed(sales);
        var key = keyed.IdentityColumn!.Value.Name;

        var steps = (await Transformations.PlanChangeAsync(keyed)).Commands.Select(SqlCommandDescriptions.Describe).ToArray();
        await Transformations.ChangeAsync(keyed, new SqlContext { User = "ada", Comment = "Facts are to refer to it" });

        // It is a new revision of the definition, which says what was done to the table.
        Assert.Contains(
            $"Add identity column {key} to table warehouse.{sales.Id} and make it the key in place of order_id, which stays unique",
            steps);
        var read = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal((2, new SqlColumnName(key)), (read.Revision, read.IdentityColumn!.Value));
        var revisions = await Transformations.GetRevisionsAsync(sales.Id);
        Assert.Equal([new SqlColumnName(key), null], revisions.Select(revision => revision.IdentityColumn));
        Assert.Equal(("ada", "Facts are to refer to it"), (revisions[0].CreatedBy, revisions[0].Comment));

        // The table kept its rows, each with a number, and the column is after the ones it had.
        var table = (await Controller.QueryAsync(new GetTableQuery(TableOf(sales))))!;
        Assert.Equal(["order_id", "customer", "amount", key], ColumnNames(table.Columns));
        Assert.Equal([new SqlColumnName(key)], table.KeyColumns);
        Assert.True(await MergeKeyIsUniqueAsync(sales));
        var numbered = await NumbersAsync(sales, key);
        Assert.Equal([1L, 2L, 3L], numbered.Keys.Order());
        Assert.Equal([1L, 2L, 3L], numbered.Values.Order());
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));

        // A refresh keeps the numbers, and a new row gets the next.
        await AddOrderAsync(orders, 4, "initech", 40m);
        var refreshed = await Refreshes.RefreshAsync(sales.Id);
        var after = await NumbersAsync(sales, key);
        Assert.Equal((DataRefreshStatus.Succeeded, (4L, 1L, 0L)), (refreshed.Status, Counts(refreshed)));
        Assert.Equal((numbered[1], numbered[2], numbered[3], 4L), (after[1], after[2], after[3], after[4]));

        // A column that is added later comes after the key, and the table still agrees with what is registered.
        await Transformations.ChangeAsync(Keyed(
            sales,
            sql: $"SELECT order_id, customer, amount, ordered_on FROM {Dialect.Quote(orders.Dataset)}",
            columns: [.. sales.Columns, Column("ordered_on", SqlDataKind.Date)]));
        Assert.Equal(
            ["order_id", "customer", "amount", key, "ordered_on"],
            ColumnNames((await Controller.QueryAsync(new GetTableQuery(TableOf(sales))))!.Columns));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
        Assert.Equal(DataRefreshStatus.Succeeded, (await Refreshes.RefreshAsync(sales.Id)).Status);
        Assert.Equal(after, await NumbersAsync(sales, key));
    }

    [Fact]
    public async Task AnIdentityKeyIsTakenAwayOrRenamedOnlyByClearingTheTableAndCannotHaveTheNameOfAColumn()
    {
        var (orders, sales, key) = await RegisterKeyedSalesAsync();
        var cannot = $"Transformation '{sales.Id}' can only be changed this way by clearing its table, because its identity key, {key}, ";
        const string allow = ". Allow its table to be cleared to make the change.";

        var takenAway = await Assert.ThrowsAsync<InvalidOperationException>(() => Transformations.ChangeAsync(Changed(sales)));
        var renamed = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Transformations.ChangeAsync(Keyed(sales, key: "sales_key")));
        var plain = Sales(orders);
        var named = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(Keyed(plain, key: "Customer")));
        var unwritable = await Assert.ThrowsAsync<ArgumentException>(() => Transformations.RegisterAsync(Keyed(plain, key: "sales key")));

        Assert.Equal($"{cannot}is taken away{allow}", takenAway.Message);
        Assert.Equal($"{cannot}is renamed sales_key{allow}", renamed.Message);
        Assert.Equal(
            $"The identity key of transformation '{plain.Id}' cannot be named 'Customer', because its SQL returns a column " +
            "of that name. Give the identity key another name.",
            named.Message);
        Assert.StartsWith($"Transformation '{plain.Id}' cannot have an identity key named 'sales key'.", unwritable.Message);
        Assert.Null(await Transformations.GetAsync(plain.Id));

        // What can be changed of any transformation can be changed of one with a key, which it keeps.
        await Transformations.ChangeAsync(Keyed(sales, sql: SalesSql(orders) + " WHERE order_id <> 2"));
        var read = (await Transformations.GetAsync(sales.Id))!;
        Assert.Equal((2, new SqlColumnName(key)), (read.Revision, read.IdentityColumn!.Value));
        Assert.Empty(await Transformations.GetProblemsAsync(sales.Id));
    }

    // What no longer agrees

    [Fact]
    public async Task ATableWhoseMergeKeyIsNoLongerUniqueOrWhoseKeyIsGoneIsReportedAndNotRefreshed()
    {
        var (_, sales, key) = await RegisterKeyedSalesAsync();
        var table = TableOf(sales);
        var unique = (await Controller.QueryAsync(new GetRelationConstraintsQuery(table)))!
            .Single(constraint => constraint.Kind is SqlRelationConstraintKind.Unique);

        // Someone drops the constraint that keeps the merge key unique, behind AbcDw's back.
        var drop = new SqlObjectName("transform", Unique("up_drop"));
        await Controller.ExecuteAsync(new CreateOrReplaceProcedureCommand(new SqlProcedure
        {
            Name = drop,
            Definition = $"ALTER TABLE {Dialect.Quote(table)} DROP CONSTRAINT {Dialect.Quote(unique.Name)};",
        }));
        await Controller.ExecuteAsync(new ExecuteProcedureCommand(drop));

        var problems = await Transformations.GetProblemsAsync(sales.Id);
        var failed = await Refreshes.RefreshAsync(sales.Id);

        Assert.Equal(
            [$"Its table, warehouse.{sales.Id}, no longer keeps its merge key, order_id, unique: it has no unique constraint on it."],
            problems);
        Assert.Equal(DataRefreshStatus.Failed, failed.Status);
        Assert.EndsWith(problems[0], ExecutionOf(failed).Reason);

        // A transformation without a key says nothing of the kind: its merge key is the key of its table.
        var (_, plain) = await RegisterSalesAsync();
        Assert.Empty(await Transformations.GetProblemsAsync(plain.Id));
        Assert.Equal(new SqlColumnName(key), (await Transformations.GetAsync(sales.Id))!.IdentityColumn);
    }
}
