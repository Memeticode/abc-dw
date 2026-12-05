using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A command that adds, changes, or removes rows and that the database refuses because of the
/// table's key, a unique index, or a foreign key fails with a <see cref="SqlConstraintException"/>
/// that says which rule it was, in the same words on every engine.
/// </summary>
public abstract class RowConstraintContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static readonly SqlColumnName[] CodeAndEmail = [new("code"), new("email")];

    private static SqlColumn Text(string name, bool isNullable = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, IsNullable = isNullable };

    private static SqlFilter Is(string column, object value) => new(new(column), SqlFilterOperator.Equal, value);

    /// <summary>Creates a customers table keyed on <c>code</c>, with a unique index on <c>email</c>.</summary>
    private async Task<(SqlObjectName Table, string UniqueIndex)> CreateCustomersAsync()
    {
        var customers = new SqlObjectName("warehouse", Unique("customers"));
        var index = Unique("ux_email");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns = [Text("code"), Text("email"), Text("name")],
            KeyColumns = [new("code")],
            Indexes = [new SqlIndex { Name = index, KeyColumns = [new SqlSort(new("email"))], IsUnique = true }],
        }));
        await Controller.ExecuteAsync(new InsertRowsCommand(
            customers, CodeAndEmail, [["ACME", "hello@acme.example"], ["BOLT", "hi@bolt.example"]]));
        return (customers, index);
    }

    /// <summary>Creates an invoices table whose <c>customer</c> refers to the code of a customer.</summary>
    private async Task<(SqlObjectName Table, string ForeignKey)> CreateInvoicesAsync(SqlObjectName customers)
    {
        var invoices = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = Unique("fk_customer");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = invoices,
            Columns = [new SqlColumn { Name = new("invoice_id"), DataKind = SqlDataKind.Int64, IsNullable = false }, Text("customer")],
            KeyColumns = [new("invoice_id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = foreignKey,
                    Columns = [new("customer")],
                    ReferencedTable = customers,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await Engine.InsertRowsAsync(invoices, ["invoice_id", "customer"], [1L, "ACME"]);
        return (invoices, foreignKey);
    }

    private async Task<string[]> CodesAsync(SqlObjectName customers) =>
        (await RowsAsync(customers, "code")).Select(row => (string)row[0]!).ToArray();

    // The key and unique indexes

    [Fact]
    public async Task RowThatRepeatsTheKeyIsRefusedAndTheRefusalNamesTheKey()
    {
        var (customers, _) = await CreateCustomersAsync();

        var added = await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => Controller.ExecuteAsync(
            new InsertRowsCommand(customers, CodeAndEmail, [["CRUX", "new@crux.example"], ["ACME", "other@acme.example"]])));
        var changed = await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => Controller.ExecuteAsync(
            new UpdateRowsCommand(customers, [new SqlColumnValue(new("code"), "ACME")]) { Filters = [Is("code", "BOLT")] }));

        Assert.Equal(customers, added.Table);
        Assert.Null(added.ConstraintName);
        Assert.Null(added.OtherTable);
        Assert.Equal(
            $"Cannot add rows to {customers.Schema}.{customers.Name} because a row would have the same key (code) as another row.",
            added.Message);
        Assert.Equal(
            $"Cannot change rows of {customers.Schema}.{customers.Name} because a row would have the same key (code) as another row.",
            changed.Message);
        // Neither command changed anything, not even the row that could have been added.
        Assert.Equal(new[] { "ACME", "BOLT" }, await CodesAsync(customers));
    }

    [Fact]
    public async Task RowsThatRepeatEachOthersKeyInOneCommandAreRefusedTheSameWay()
    {
        var (customers, _) = await CreateCustomersAsync();

        await AssertBreaksAsync(SqlConstraintKind.DuplicateKey, () => Controller.ExecuteAsync(
            new InsertRowsCommand(customers, CodeAndEmail, [["CRUX", "a@crux.example"], ["CRUX", "b@crux.example"]])));

        Assert.Equal(new[] { "ACME", "BOLT" }, await CodesAsync(customers));
    }

    [Fact]
    public async Task KeyOfSeveralColumnsIsNamedInFull()
    {
        var prices = new SqlObjectName("warehouse", Unique("prices"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = prices,
            Columns = [Text("product"), Text("region"), new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal }],
            KeyColumns = [new("product"), new("region")],
        }));
        await Engine.InsertRowsAsync(prices, ["product", "region", "price"], ["bolt", "north", 1m]);

        var refusal = await AssertBreaksAsync(
            SqlConstraintKind.DuplicateKey,
            () => Engine.InsertRowsAsync(prices, ["product", "region", "price"], ["bolt", "north", 2m]));

        Assert.Contains("the same key (product, region)", refusal.Message);
        await Engine.InsertRowsAsync(prices, ["product", "region", "price"], ["bolt", "south", 2m]);
    }

    [Fact]
    public async Task RowThatRepeatsAUniqueIndexIsRefusedAndTheRefusalNamesTheIndexAndItsColumns()
    {
        var (customers, index) = await CreateCustomersAsync();

        var added = await AssertBreaksAsync(SqlConstraintKind.DuplicateInUniqueIndex, () => Controller.ExecuteAsync(
            new InsertRowsCommand(customers, CodeAndEmail, [["CRUX", "hello@acme.example"]])));
        var changed = await AssertBreaksAsync(SqlConstraintKind.DuplicateInUniqueIndex, () => Controller.ExecuteAsync(
            new UpdateRowsCommand(customers, [new SqlColumnValue(new("email"), "hello@acme.example")])
            {
                Filters = [Is("code", "BOLT")],
            }));
        var upserted = await AssertBreaksAsync(SqlConstraintKind.DuplicateInUniqueIndex, () => Controller.ExecuteAsync(
            new UpsertRowsCommand(customers, CodeAndEmail, [["BOLT", "hello@acme.example"]])));

        Assert.Equal(index, added.ConstraintName);
        Assert.Equal(customers, added.Table);
        Assert.Equal(
            $"Cannot add rows to {customers.Schema}.{customers.Name} because a row would have the same email " +
            $"as another row, which the unique index '{index}' does not allow.",
            added.Message);
        Assert.StartsWith($"Cannot change rows of {customers.Schema}.{customers.Name} because", changed.Message);
        Assert.StartsWith($"Cannot add or change rows of {customers.Schema}.{customers.Name} because", upserted.Message);
        Assert.Equal(
            new object?[][] { new object?[] { "ACME", "hello@acme.example" }, new object?[] { "BOLT", "hi@bolt.example" } },
            await RowsAsync(customers, "code", "email"));
    }

    // Foreign keys

    [Fact]
    public async Task RowThatRefersToAMissingRowIsRefusedAndTheRefusalNamesBothTables()
    {
        var (customers, _) = await CreateCustomersAsync();
        var (invoices, foreignKey) = await CreateInvoicesAsync(customers);
        SqlColumnName[] columns = [new("invoice_id"), new("customer")];

        var added = await AssertBreaksAsync(SqlConstraintKind.MissingReferencedRow, () => Controller.ExecuteAsync(
            new InsertRowsCommand(invoices, columns, [[2L, "NOBODY"]])));
        var changed = await AssertBreaksAsync(SqlConstraintKind.MissingReferencedRow, () => Controller.ExecuteAsync(
            new UpdateRowsCommand(invoices, [new SqlColumnValue(new("customer"), "NOBODY")]) { AllRows = true }));
        var upserted = await AssertBreaksAsync(SqlConstraintKind.MissingReferencedRow, () => Controller.ExecuteAsync(
            new UpsertRowsCommand(invoices, columns, [[1L, "NOBODY"]])));

        Assert.Equal(invoices, added.Table);
        Assert.Equal(customers, added.OtherTable);
        Assert.Equal(foreignKey, added.ConstraintName);
        Assert.Equal(
            $"Cannot add rows to {invoices.Schema}.{invoices.Name} because a row would refer, through customer, " +
            $"to a row of {customers.Schema}.{customers.Name} that does not exist (foreign key '{foreignKey}').",
            added.Message);
        Assert.StartsWith($"Cannot change rows of {invoices.Schema}.{invoices.Name} because", changed.Message);
        Assert.StartsWith($"Cannot add or change rows of {invoices.Schema}.{invoices.Name} because", upserted.Message);
        Assert.Equal(new object?[][] { new object?[] { 1L, "ACME" } }, await RowsAsync(invoices, "invoice_id", "customer"));
    }

    [Fact]
    public async Task RowThatIsReferredToCannotBeRemovedOrLoseItsKeyAndTheRefusalNamesTheTableThatRefersToIt()
    {
        var (customers, _) = await CreateCustomersAsync();
        var (invoices, foreignKey) = await CreateInvoicesAsync(customers);

        var removed = await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Controller.ExecuteAsync(
            new DeleteRowsCommand(customers) { Filters = [Is("code", "ACME")] }));
        var changed = await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Controller.ExecuteAsync(
            new UpdateRowsCommand(customers, [new SqlColumnValue(new("code"), "APEX")]) { Filters = [Is("code", "ACME")] }));

        Assert.Equal(customers, removed.Table);
        Assert.Equal(invoices, removed.OtherTable);
        Assert.Equal(foreignKey, removed.ConstraintName);
        Assert.Equal(
            $"Cannot remove rows of {customers.Schema}.{customers.Name} because rows of " +
            $"{invoices.Schema}.{invoices.Name} refer to them (foreign key '{foreignKey}').",
            removed.Message);
        Assert.StartsWith($"Cannot change rows of {customers.Schema}.{customers.Name} because", changed.Message);
        Assert.Equal(new[] { "ACME", "BOLT" }, await CodesAsync(customers));

        // A row that nothing refers to can go.
        await Controller.ExecuteAsync(new DeleteRowsCommand(customers) { Filters = [Is("code", "BOLT")] });
    }

    [Fact]
    public async Task ForeignKeyFromATableToItselfIsToldApartByWhatTheCommandDid()
    {
        var employees = new SqlObjectName("warehouse", Unique("employees"));
        var foreignKey = Unique("fk_manager");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = employees,
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("manager"), DataKind = SqlDataKind.Int64 },
            ],
            KeyColumns = [new("id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = foreignKey,
                    Columns = [new("manager")],
                    ReferencedTable = employees,
                    ReferencedColumns = [new("id")],
                },
            ],
        }));
        await Engine.InsertRowsAsync(employees, ["id", "manager"], [1L, null], [2L, 1L]);
        SqlColumnValue Set(string column, long value) => new(new(column), value);

        // Adding a row or giving a row another manager can only break the end that refers.
        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(employees, ["id", "manager"], [3L, 99L]));
        await AssertBreaksAsync(SqlConstraintKind.MissingReferencedRow, () => Controller.ExecuteAsync(
            new UpdateRowsCommand(employees, [Set("manager", 99)]) { Filters = [Is("id", 2L)] }));

        // Removing a row or giving it another number can only break the end that is referred to.
        var removed = await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Controller.ExecuteAsync(
            new DeleteRowsCommand(employees) { Filters = [Is("id", 1L)] }));
        await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Controller.ExecuteAsync(
            new UpdateRowsCommand(employees, [Set("id", 10)]) { Filters = [Is("id", 1L)] }));
        Assert.Equal(employees, removed.OtherTable);

        // A command that writes both ends could have broken either, so what the database said is passed on.
        await Assert.ThrowsAnyAsync<DbException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(employees, [Set("id", 10), Set("manager", 99)]) { Filters = [Is("id", 1L)] }));

        Assert.Equal(
            new object?[][] { new object?[] { 1L, null }, new object?[] { 2L, 1L } },
            await RowsAsync(employees, "id", "manager"));
    }

    // Batches

    [Fact]
    public async Task RefusalInsideABatchIsTheReasonTheBatchFailed()
    {
        var (customers, _) = await CreateCustomersAsync();
        var refused = new InsertRowsCommand(customers, CodeAndEmail, [["ACME", "again@acme.example"]]);
        ISqlCommand[] commands = [new InsertRowsCommand(customers, CodeAndEmail, [["CRUX", "new@crux.example"]]), refused];

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(commands));
        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(commands)));

        var refusal = Assert.IsType<SqlConstraintException>(failure.InnerException);
        Assert.Equal(SqlConstraintKind.DuplicateKey, refusal.Kind);
        Assert.Equal(refusal.Message, failure.Failure.Reason);
        Assert.Same(refused, failure.Failure.Command);
        Assert.False(preview.WouldSucceed);
        Assert.Equal(refusal.Message, preview.Failure!.Reason);
        Assert.Equal(new[] { "ACME", "BOLT" }, await CodesAsync(customers));
    }

    [Fact]
    public async Task RuleOfATableMadeEarlierInTheSameBatchIsRecognised()
    {
        var customers = new SqlObjectName("warehouse", Unique("customers"));
        var index = Unique("ux_email");

        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns = [Text("code"), Text("email")],
            KeyColumns = [new("code")],
            Indexes = [new SqlIndex { Name = index, KeyColumns = [new SqlSort(new("email"))], IsUnique = true }],
        }));
        await batch.ExecuteAsync(new InsertRowsCommand(customers, CodeAndEmail, [["ACME", "hello@acme.example"]]));

        // The table and its index are not committed yet, and are still found.
        var refusal = await AssertBreaksAsync(SqlConstraintKind.DuplicateInUniqueIndex, () => batch.ExecuteAsync(
            new InsertRowsCommand(customers, CodeAndEmail, [["BOLT", "hello@acme.example"]])));

        Assert.Equal(index, refusal.ConstraintName);
        await Assert.ThrowsAsync<InvalidOperationException>(() => batch.CommitAsync());
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(customers, SqlObjectKind.Table)));
    }
}
