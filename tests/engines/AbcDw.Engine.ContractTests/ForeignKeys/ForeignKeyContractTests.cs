using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Creating a table with foreign keys, reading them back, and what they enforce.</summary>
public abstract class ForeignKeyContractTests(SqlEngineFixture engine) : ForeignKeyContractTestsBase(engine)
{
    [Fact]
    public async Task CreatedTableReadsBackWithItsForeignKeysInNameOrder()
    {
        var customers = await CreateCustomersAsync();
        var orders = await CreateOrdersAsync();
        var toCustomer = ForeignKey(Unique("fk_b"), customers, "customer_code", "code");
        var toOrder = ForeignKey(Unique("fk_a"), orders, "order_id", "order_id");
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(name, toCustomer, toOrder)));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(2, table.ForeignKeys.Count);
        AssertSameForeignKey(toOrder, table.ForeignKeys[0]);
        AssertSameForeignKey(toCustomer, table.ForeignKeys[1]);

        // A foreign key is not an index, and it does not change what its columns are.
        Assert.Empty(table.Indexes);
        Assert.Equal(SqlDataKind.String, table.Columns[1].DataKind);
        Assert.True(table.Columns[1].IsNullable);
    }

    [Fact]
    public async Task TableWithoutForeignKeysReadsBackWithNone()
    {
        var customers = await CreateCustomersAsync();

        var table = await Controller.QueryAsync(new GetTableQuery(customers));

        Assert.NotNull(table);
        Assert.Empty(table.ForeignKeys);
    }

    [Fact]
    public async Task RowMustReferToAnExistingRowUnlessItHoldsNull()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        await Controller.ExecuteAsync(new CreateTableCommand(
            InvoicesTable(name, ForeignKey(Unique("fk"), customers, "customer_code", "code"))));
        await Engine.InsertRowsAsync(customers, ["code"], ["ACME"]);

        await Engine.InsertRowsAsync(name, ["invoice_id", "customer_code"], [1L, "ACME"], [2L, null]);
        var refusal = await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(name, ["invoice_id", "customer_code"], [3L, "NOBODY"]));
        Assert.Equal(name, refusal.Table);
        Assert.Equal(customers, refusal.OtherTable);

        Assert.Equal(
            new object?[][] { new object?[] { 1L, "ACME" }, new object?[] { 2L, null } },
            await RowsAsync(name, "invoice_id", "customer_code"));
    }

    [Fact]
    public async Task ForeignKeyCanReferToTheKeyOfAUniqueIndex()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = ForeignKey(Unique("fk"), customers, "contact_email", "email");

        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(name, foreignKey)));
        await Engine.InsertRowsAsync(customers, ["code", "email"], ["ACME", "hello@acme.example"]);

        await Engine.InsertRowsAsync(name, ["invoice_id", "contact_email"], [1L, "hello@acme.example"]);
        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(name, ["invoice_id", "contact_email"], [2L, "other@acme.example"]));
    }

    [Fact]
    public async Task ForeignKeyCanMatchSeveralColumns()
    {
        var lines = new SqlObjectName("warehouse", Unique("order_lines"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = lines,
            Columns =
            [
                new SqlColumn { Name = new("order_code"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("line_number"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("order_code"), new("line_number")],
        }));
        var foreignKey = new SqlForeignKey
        {
            Name = Unique("fk"),
            Columns = [new("customer_code"), new("quantity")],
            ReferencedTable = lines,
            ReferencedColumns = [new("order_code"), new("line_number")],
        };
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(name, foreignKey)));
        await Engine.InsertRowsAsync(lines, ["order_code", "line_number"], ["A-1", 1]);

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        AssertSameForeignKey(foreignKey, Assert.Single(table.ForeignKeys));
        await Engine.InsertRowsAsync(name, ["invoice_id", "customer_code", "quantity"], [1L, "A-1", 1]);
        var refusal = await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(name, ["invoice_id", "customer_code", "quantity"], [2L, "A-1", 2]));
        Assert.Equal(foreignKey.Name, refusal.ConstraintName);
        Assert.Contains("customer_code, quantity", refusal.Message);
    }

    [Fact]
    public async Task TableCanReferToItself()
    {
        var name = new SqlObjectName("warehouse", Unique("employees"));
        var foreignKey = ForeignKey(Unique("fk"), name, "manager_id", "employee_id");

        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("employee_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("manager_id"), DataKind = SqlDataKind.Int64 },
            ],
            KeyColumns = [new("employee_id")],
            ForeignKeys = [foreignKey],
        }));

        await Engine.InsertRowsAsync(name, ["employee_id", "manager_id"], [1L, null], [2L, 1L]);
        // The table is at both ends of the foreign key. Adding a row can only break the referring end.
        var refusal = await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(name, ["employee_id", "manager_id"], [3L, 99L]));
        Assert.Equal(name, refusal.OtherTable);
        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        AssertSameForeignKey(foreignKey, Assert.Single(table.ForeignKeys));
    }

    [Fact]
    public async Task ReferencedTableCannotBeDroppedUntilTheTableReferringToItIs()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        await Controller.ExecuteAsync(new CreateTableCommand(
            InvoicesTable(name, ForeignKey(Unique("fk"), customers, "customer_code", "code"))));

        await Assert.ThrowsAnyAsync<DbException>(
            () => Controller.ExecuteAsync(new DropObjectCommand(customers, SqlObjectKind.Table)));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(customers, SqlObjectKind.Table)));

        await Controller.ExecuteAsync(new DropObjectCommand(name, SqlObjectKind.Table));
        await Controller.ExecuteAsync(new DropObjectCommand(customers, SqlObjectKind.Table));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(customers, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ReferencedRowCannotBeDeletedByDefault()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = ForeignKey(Unique("fk"), customers, "customer_code", "code");
        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(name, foreignKey)));
        await Engine.InsertRowsAsync(customers, ["code"], ["ACME"]);
        await Engine.InsertRowsAsync(name, ["invoice_id", "customer_code"], [1L, "ACME"]);

        var refusal = await AssertBreaksAsync(SqlConstraintKind.StillReferenced, () => Engine.DeleteRowsAsync(customers));
        Assert.Equal(customers, refusal.Table);
        Assert.Equal(name, refusal.OtherTable);

        Assert.Single(await RowsAsync(customers, "code"));
        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Equal(SqlForeignKeyAction.NoAction, Assert.Single(table.ForeignKeys).OnDelete);
    }

    [Fact]
    public async Task ForeignKeyToAMissingTableIsRejected()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(InvoicesTable(name, ForeignKey(Unique("fk"), missing, "customer_code", "code")))));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ForeignKeyToAMissingColumnIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(InvoicesTable(name, ForeignKey(Unique("fk"), customers, "customer_code", "nope")))));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ForeignKeyBetweenDifferentKindsOfValueIsRejected()
    {
        var orders = await CreateOrdersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        // quantity holds Int32 values and order_id holds Int64 values.
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(InvoicesTable(name, ForeignKey(Unique("fk"), orders, "quantity", "order_id")))));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ForeignKeyToColumnsThatAreNotUniqueIsRejectedByTheDatabase()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAnyAsync<DbException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(InvoicesTable(name, ForeignKey(Unique("fk"), customers, "quantity", "region")))));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    public static TheoryData<string, SqlForeignKey> InvalidForeignKeys
    {
        get
        {
            var target = new SqlObjectName("warehouse", "anything");
            return new()
            {
                {
                    "no columns",
                    new SqlForeignKey { Name = "fk_bad", Columns = [], ReferencedTable = target, ReferencedColumns = [] }
                },
                {
                    "fewer referenced columns",
                    new SqlForeignKey
                    {
                        Name = "fk_bad",
                        Columns = [new("customer_code"), new("order_id")],
                        ReferencedTable = target,
                        ReferencedColumns = [new("code")],
                    }
                },
                { "unknown column", ForeignKey("fk_bad", target, "missing", "code") },
                {
                    "column listed twice",
                    new SqlForeignKey
                    {
                        Name = "fk_bad",
                        Columns = [new("order_id"), new("order_id")],
                        ReferencedTable = target,
                        ReferencedColumns = [new("a"), new("b")],
                    }
                },
                {
                    "referenced column listed twice",
                    new SqlForeignKey
                    {
                        Name = "fk_bad",
                        Columns = [new("order_id"), new("invoice_id")],
                        ReferencedTable = target,
                        ReferencedColumns = [new("a"), new("a")],
                    }
                },
                { "JSON column", ForeignKey("fk_bad", target, "details", "code") },
            };
        }
    }

    [Theory]
    [MemberData(nameof(InvalidForeignKeys))]
    public async Task InvalidForeignKeyIsRejectedAndNoTableIsCreated(string reason, SqlForeignKey foreignKey)
    {
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(name, foreignKey))));

        Assert.False(
            await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)), reason);
    }

    [Fact]
    public async Task ForeignKeyWithAnUnsafeNameIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(InvoicesTable(name, ForeignKey("fk bad", customers, "customer_code", "code")))));
    }

    [Fact]
    public async Task TwoForeignKeysWithOneNameAreRejected()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = Unique("fk");

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(
            name,
            ForeignKey(foreignKey, customers, "customer_code", "code"),
            ForeignKey(foreignKey, customers, "contact_email", "email")))));
    }

    [Fact]
    public async Task ForeignKeyNamedLikeItsTableIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(InvoicesTable(name, ForeignKey(name.Name, customers, "customer_code", "code")))));
    }

    [Fact]
    public async Task PreviewDescribesTheForeignKeysAndCreatesNothing()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var command = new CreateTableCommand(
            InvoicesTable(name, ForeignKey(Unique("fk"), customers, "customer_code", "code")));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([command]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Contains("and foreign keys", Assert.Single(preview.Steps).Description);
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task BatchCanCreateAReferencedTableAndTheTableReferringToItTogether()
    {
        var customers = new SqlObjectName("warehouse", Unique("customers"));
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = ForeignKey(Unique("fk"), customers, "customer_code", "code");

        await Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateTableCommand(CustomersTable(customers)),
            new CreateTableCommand(InvoicesTable(name, foreignKey)),
        ]));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        AssertSameForeignKey(foreignKey, Assert.Single(table.ForeignKeys));
    }

    [Theory]
    [InlineData("customer_code")]
    [InlineData("order_id")]
    [InlineData("quantity")]
    public async Task ColumnUsedByAForeignKeyOrAnIndexCannotBeDropped(string column)
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var invoices = InvoicesTable(name, ForeignKey(Unique("fk"), customers, "customer_code", "code"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = invoices.Name,
            Columns = invoices.Columns,
            KeyColumns = invoices.KeyColumns,
            ForeignKeys = invoices.ForeignKeys,
            Indexes =
            [
                new SqlIndex
                {
                    Name = Unique("ix"),
                    KeyColumns = [new SqlSort(new("order_id"))],
                    IncludedColumns = [new("quantity")],
                },
            ],
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterTableCommand(name) { DropColumns = [new(column)] }));

        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.Contains(column, ColumnNames(table.Columns));
        Assert.Single(table.ForeignKeys);
        Assert.Single(table.Indexes);

        // A column nothing uses can still be dropped.
        await Controller.ExecuteAsync(new AlterTableCommand(name) { DropColumns = [new("contact_email")] });
    }
}
