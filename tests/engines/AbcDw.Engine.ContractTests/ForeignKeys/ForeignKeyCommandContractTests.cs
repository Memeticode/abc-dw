using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Adding foreign keys to an existing table, dropping them, reading one back, and finding the
/// foreign keys that refer to a table.
/// </summary>
public abstract class ForeignKeyCommandContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>Creates a customers table keyed on a text <c>code</c>.</summary>
    private async Task<SqlObjectName> CreateCustomersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("customers"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("region"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("code")],
        }));
        return name;
    }

    /// <summary>Creates an invoices table with two text columns and no foreign keys.</summary>
    private async Task<SqlObjectName> CreateInvoicesAsync(string prefix = "invoices")
    {
        var name = new SqlObjectName("warehouse", Unique(prefix));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("invoice_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer_code"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("billed_to"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("quantity"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("invoice_id")],
        }));
        return name;
    }

    private static SqlForeignKey ForeignKey(
        string name,
        SqlObjectName referencedTable,
        string column = "customer_code",
        string referencedColumn = "code",
        SqlForeignKeyAction onDelete = SqlForeignKeyAction.NoAction) => new()
    {
        Name = name,
        Columns = [new(column)],
        ReferencedTable = referencedTable,
        ReferencedColumns = [new(referencedColumn)],
        OnDelete = onDelete,
    };

    [Fact]
    public async Task CreatedForeignKeyReadsBackAndIsEnforced()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        await Engine.InsertRowsAsync(customers, ["code"], ["ACME"]);
        await Engine.InsertRowsAsync(invoices, ["invoice_id", "customer_code"], [1L, "ACME"], [2L, null]);
        var foreignKey = ForeignKey(Unique("fk"), customers, onDelete: SqlForeignKeyAction.Cascade);

        await Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, foreignKey));

        var actual = await Controller.QueryAsync(new GetForeignKeyQuery(invoices, foreignKey.Name));
        Assert.NotNull(actual);
        Assert.Equal(foreignKey.Columns, actual.Columns);
        Assert.Equal(customers, actual.ReferencedTable);
        Assert.Equal(foreignKey.ReferencedColumns, actual.ReferencedColumns);
        Assert.Equal(SqlForeignKeyAction.Cascade, actual.OnDelete);

        var table = await Controller.QueryAsync(new GetTableQuery(invoices));
        Assert.NotNull(table);
        Assert.Equal(foreignKey.Name, Assert.Single(table.ForeignKeys).Name);
        Assert.Equal(SqlDataKind.String, table.Columns[1].DataKind);
        Assert.True(table.Columns[1].IsNullable);

        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(invoices, ["invoice_id", "customer_code"], [3L, "NOBODY"]));
        await Engine.DeleteRowsAsync(customers);
        Assert.Equal(new object?[][] { new object?[] { 2L } }, await RowsAsync(invoices, "invoice_id"));
    }

    [Fact]
    public async Task ForeignKeyIsRefusedWhenARowAlreadyRefersToAMissingRowAndTheRefusalSaysBetweenWhichColumns()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        await Engine.InsertRowsAsync(invoices, ["invoice_id", "customer_code"], [1L, "NOBODY"]);
        var foreignKey = ForeignKey(Unique("fk"), customers);

        // In the same words on every engine, and without the name of the foreign key, which
        // whoever asked for it may never have seen.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, foreignKey)));
        Assert.Equal(
            $"Cannot create a foreign key from customer_code of table {invoices.Schema}.{invoices.Name} to code " +
            $"of table {customers.Schema}.{customers.Name} because rows of {invoices.Schema}.{invoices.Name} " +
            $"refer to rows of {customers.Schema}.{customers.Name} that do not exist.",
            refused.Message);

        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(invoices, foreignKey.Name)));
        Assert.Single(await RowsAsync(invoices, "invoice_id"));
    }

    [Fact]
    public async Task ForeignKeyNameAlreadyOnTheTableIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var name = Unique("fk");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(name, customers)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(
            new CreateForeignKeyCommand(invoices, ForeignKey(name, customers, column: "billed_to"))));

        var actual = await Controller.QueryAsync(new GetForeignKeyQuery(invoices, name));
        Assert.NotNull(actual);
        Assert.Equal(new[] { new SqlColumnName("customer_code") }, actual.Columns);
    }

    [Fact]
    public async Task ForeignKeyNameOfAnotherTableInTheSchemaIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var first = await CreateInvoicesAsync();
        var second = await CreateInvoicesAsync();
        var name = Unique("fk");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(first, ForeignKey(name, customers)));

        // Added to an existing table, and created together with a new one.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(second, ForeignKey(name, customers))));
        var third = new SqlObjectName("warehouse", Unique("invoices"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(new CreateTableCommand(
            new SqlTable
            {
                Name = third,
                Columns = [new SqlColumn { Name = new("customer_code"), DataKind = SqlDataKind.String }],
                ForeignKeys = [ForeignKey(name, customers)],
            })));

        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(second, name)));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(third, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ForeignKeyNamedLikeATableInTheSchemaIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(customers.Name, customers))));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(invoices.Name, customers))));

        var table = await Controller.QueryAsync(new GetTableQuery(invoices));
        Assert.Empty(table!.ForeignKeys);
    }

    [Fact]
    public async Task ForeignKeyNameCanBeUsedAgainInAnotherSchemaOrOnceItIsDropped()
    {
        var customers = await CreateCustomersAsync();
        var first = await CreateInvoicesAsync();
        var second = await CreateInvoicesAsync();
        var elsewhere = new SqlObjectName("transform", Unique("invoices"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = elsewhere,
            Columns = [new SqlColumn { Name = new("customer_code"), DataKind = SqlDataKind.String }],
        }));
        var name = Unique("fk");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(first, ForeignKey(name, customers)));

        await Controller.ExecuteAsync(new CreateForeignKeyCommand(elsewhere, ForeignKey(name, customers)));
        await Controller.ExecuteAsync(new BatchCommand(
        [
            new DropForeignKeyCommand(first, name),
            new CreateForeignKeyCommand(second, ForeignKey(name, customers)),
        ]));

        Assert.NotNull(await Controller.QueryAsync(new GetForeignKeyQuery(elsewhere, name)));
        Assert.NotNull(await Controller.QueryAsync(new GetForeignKeyQuery(second, name)));
        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(first, name)));
    }

    [Fact]
    public async Task ForeignKeyOnOrToAMissingTableIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(missing, ForeignKey(Unique("fk"), customers))));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(Unique("fk"), missing))));
    }

    [Theory]
    [InlineData("missing", "code")]
    [InlineData("customer_code", "missing")]
    [InlineData("quantity", "code")]
    public async Task InvalidForeignKeyIsRejected(string column, string referencedColumn)
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var foreignKey = ForeignKey(Unique("fk"), customers, column, referencedColumn);

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, foreignKey)));

        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(invoices, foreignKey.Name)));
    }

    [Fact]
    public async Task SecondCascadingForeignKeyToTheSameTableIsRejected()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(
            invoices, ForeignKey(Unique("fk_a"), customers, onDelete: SqlForeignKeyAction.Cascade)));
        var second = ForeignKey(Unique("fk_b"), customers, column: "billed_to", onDelete: SqlForeignKeyAction.Cascade);

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, second)));

        // The same foreign key is fine when it does not cascade.
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(
            invoices, ForeignKey(second.Name, customers, column: "billed_to")));
    }

    [Fact]
    public async Task DroppedForeignKeyIsNoLongerEnforcedAndDroppingAgainDoesNothing()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var name = Unique("fk");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(name, customers)));

        await Controller.ExecuteAsync(new DropForeignKeyCommand(invoices, name));
        await Controller.ExecuteAsync(new DropForeignKeyCommand(invoices, name));

        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(invoices, name)));
        await Engine.InsertRowsAsync(invoices, ["invoice_id", "customer_code"], [1L, "NOBODY"]);
        // Nothing refers to the customers table any more, so it can be dropped.
        await Controller.ExecuteAsync(new DropObjectCommand(customers, SqlObjectKind.Table));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(customers, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task DroppingAForeignKeyFromAMissingTableDoesNothing()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Controller.ExecuteAsync(new DropForeignKeyCommand(missing, Unique("fk")));
    }

    [Fact]
    public async Task ForeignKeyColumnCanBeDroppedOnceItsForeignKeyIsDroppedInTheSameBatch()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var name = Unique("fk");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(name, customers)));

        await Controller.ExecuteAsync(new BatchCommand(
        [
            new DropForeignKeyCommand(invoices, name),
            new AlterTableCommand(invoices) { DropColumns = [new("customer_code")] },
        ]));

        var table = await Controller.QueryAsync(new GetTableQuery(invoices));
        Assert.NotNull(table);
        Assert.Equal(new[] { "invoice_id", "billed_to", "quantity" }, ColumnNames(table.Columns));
    }

    [Fact]
    public async Task UniqueIndexThatAForeignKeyRefersToCannotBeDropped()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var index = new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("region"))], IsUnique = true };
        await Controller.ExecuteAsync(new CreateIndexCommand(customers, index));
        var foreignKey = ForeignKey(Unique("fk"), customers, column: "quantity", referencedColumn: "region");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, foreignKey));

        await Assert.ThrowsAnyAsync<DbException>(
            () => Controller.ExecuteAsync(new DropIndexCommand(customers, index.Name)));
        Assert.NotNull(await Controller.QueryAsync(new GetIndexQuery(customers, index.Name)));

        await Controller.ExecuteAsync(new DropForeignKeyCommand(invoices, foreignKey.Name));
        await Controller.ExecuteAsync(new DropIndexCommand(customers, index.Name));
        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(customers, index.Name)));
    }

    [Fact]
    public async Task MissingForeignKeyOrTableReadsBackAsNull()
    {
        var invoices = await CreateInvoicesAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(invoices, "fk_missing")));
        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(missing, "fk_missing")));
    }

    [Fact]
    public async Task ForeignKeysThatReferToATableAreListedByTableThenName()
    {
        var customers = await CreateCustomersAsync();
        var first = await CreateInvoicesAsync("a_invoices");
        var second = await CreateInvoicesAsync("b_invoices");
        var other = await CreateCustomersAsync();
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(second, ForeignKey("fk_b_only", customers)));
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(first, ForeignKey("fk_a_second", customers, "billed_to")));
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(first, ForeignKey("fk_a_first", customers)));
        // A foreign key to some other table is not listed.
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(second, ForeignKey("fk_b_other", other, "billed_to")));

        var references = await Controller.QueryAsync(new GetReferencingForeignKeysQuery(customers));

        Assert.Equal(
            new[] { (first, "fk_a_first"), (first, "fk_a_second"), (second, "fk_b_only") },
            references.Select(reference => (reference.Table, reference.ForeignKey.Name)));
        Assert.All(references, reference => Assert.Equal(customers, reference.ForeignKey.ReferencedTable));
    }

    [Fact]
    public async Task TableThatRefersToItselfIsListedAsReferringToItself()
    {
        var name = new SqlObjectName("warehouse", Unique("employees"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("employee_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("manager_id"), DataKind = SqlDataKind.Int64 },
            ],
            KeyColumns = [new("employee_id")],
        }));
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(
            name, ForeignKey("fk_manager", name, "manager_id", "employee_id")));

        var reference = Assert.Single(await Controller.QueryAsync(new GetReferencingForeignKeysQuery(name)));

        Assert.Equal(name, reference.Table);
        Assert.Equal("fk_manager", reference.ForeignKey.Name);
    }

    [Fact]
    public async Task NothingRefersToAnUnreferencedOrMissingTable()
    {
        var customers = await CreateCustomersAsync();
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        Assert.Empty(await Controller.QueryAsync(new GetReferencingForeignKeysQuery(customers)));
        Assert.Empty(await Controller.QueryAsync(new GetReferencingForeignKeysQuery(missing)));
    }

    [Fact]
    public async Task PreviewDescribesCreatingAndDroppingAForeignKeyAndChangesNothing()
    {
        var customers = await CreateCustomersAsync();
        var invoices = await CreateInvoicesAsync();
        var kept = Unique("fk_kept");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(invoices, ForeignKey(kept, customers)));
        var added = ForeignKey(Unique("fk_added"), customers, column: "billed_to");

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(
        [
            new CreateForeignKeyCommand(invoices, added),
            new DropForeignKeyCommand(invoices, kept),
        ]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            $"Create a foreign key from billed_to of table {invoices.Schema}.{invoices.Name} " +
            $"to code of table {customers.Schema}.{customers.Name}",
            preview.Steps[0].Description);
        Assert.Equal(
            $"Drop a foreign key from table {invoices.Schema}.{invoices.Name} if it exists",
            preview.Steps[1].Description);

        // The names are in the statements, for whoever wants to see what is run.
        Assert.Contains(preview.Steps[0].Statements, statement => statement.Contains(added.Name));
        Assert.Contains(preview.Steps[1].Statements, statement => statement.Contains(kept));
        Assert.All(preview.Steps, step => Assert.NotEmpty(step.Statements));
        Assert.Null(await Controller.QueryAsync(new GetForeignKeyQuery(invoices, added.Name)));
        Assert.NotNull(await Controller.QueryAsync(new GetForeignKeyQuery(invoices, kept)));
    }
}
