using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Listing everything rows can be read from, and reading the columns, the constraints, and the
/// indexes of any of it.
/// </summary>
public abstract class RelationContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private async Task<(SqlObjectName Table, SqlObjectName View)> CreateOrdersAndViewAsync(string schema)
    {
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var table = new SqlObjectName(schema, "orders");
        var view = new SqlObjectName(schema, "large_orders");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, amount FROM {schema}.orders WHERE amount > 100",
        }));
        return (table, view);
    }

    [Fact]
    public async Task RelationsAreTheTablesAndViewsOfEverySchemaInNameOrder()
    {
        var first = Unique("first");
        var second = Unique("second");
        var (table, view) = await CreateOrdersAndViewAsync(first);
        var other = new SqlObjectName(second, "customers");
        await Controller.ExecuteAsync(new CreateSchemaCommand(second));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(other)));

        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.Equal(
            [new SqlRelation(view, SqlRelationKind.View), new SqlRelation(table, SqlRelationKind.Table)],
            relations.Where(relation => relation.Name.Schema == first));
        Assert.Equal(
            [new SqlRelation(other, SqlRelationKind.Table)], relations.Where(relation => relation.Name.Schema == second));
        Assert.Equal(
            relations.OrderBy(relation => relation.Name.Schema, StringComparer.Ordinal)
                .ThenBy(relation => relation.Name.Name, StringComparer.Ordinal),
            relations);
    }

    [Fact]
    public async Task RelationsLeaveOutTheSchemasOfTheEngineItself()
    {
        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.NotEmpty(relations);
        Assert.DoesNotContain(relations, relation => relation.Name.Schema is
            "pg_catalog" or "information_schema" or "sys" or "INFORMATION_SCHEMA");
    }

    [Fact]
    public async Task ColumnsOfATableAreReadWithTheirKinds()
    {
        var (table, _) = await CreateOrdersAndViewAsync(Unique("sales"));

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(table));

        Assert.NotNull(columns);
        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], columns.Select(column => column.Name));
        Assert.All(columns, column => Assert.Null(column.Unusable));
        Assert.All(columns, column => Assert.False(string.IsNullOrWhiteSpace(column.TypeName)));
        Assert.Equal(
            [SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date],
            columns.Select(column => column.Column!.DataKind));
        Assert.Equal(columns.Select(column => column.Name), columns.Select(column => column.Column!.Name.Name));
        Assert.False(columns[0].Column!.IsNullable);
        Assert.True(columns[1].Column!.IsNullable);
    }

    [Fact]
    public async Task ColumnsOfAViewAreRead()
    {
        var (_, view) = await CreateOrdersAndViewAsync(Unique("sales"));

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(view));

        Assert.NotNull(columns);
        Assert.Equal(["order_id", "amount"], columns.Select(column => column.Name));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.Decimal], columns.Select(column => column.Column!.DataKind));
    }

    [Fact]
    public async Task AColumnWhoseTypeHasNoDataKindIsReportedAndTheOthersAreStillRead()
    {
        var table = new SqlObjectName("warehouse", Unique("shapes"));
        await Engine.CreateTableWithUnsupportedColumnAsync(table);

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(table));

        Assert.NotNull(columns);
        Assert.Equal(["id", "outline"], columns.Select(column => column.Name));
        Assert.Equal(SqlDataKind.Int64, columns[0].Column!.DataKind);
        Assert.Null(columns[0].Unusable);
        Assert.Null(columns[1].Column);
        Assert.Equal($"No data kind represents its type, {columns[1].TypeName}.", columns[1].Unusable);
    }

    [Fact]
    public async Task ARelationThatDoesNotExistHasNoColumnsToRead()
    {
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new("warehouse", Unique("missing")))));
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new(Unique("missing"), "orders"))));
    }

    // Constraints and indexes

    /// <summary>
    /// A customers table, and an order lines table whose key has two columns, that refers to
    /// the customers, and that has an index and a unique index of its own.
    /// </summary>
    private async Task<(SqlObjectName Customers, SqlObjectName Lines)> CreateCustomersAndLinesAsync(string schema)
    {
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var customers = new SqlObjectName(schema, "customers");
        var lines = new SqlObjectName(schema, "order_lines");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns =
            [
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("customer_id")],
        }));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = lines,
            Columns =
            [
                new SqlColumn { Name = new("line"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("ordered_on"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal },
            ],
            KeyColumns = [new("order_id"), new("line")],
            Indexes =
            [
                new SqlIndex
                {
                    Name = "ix_lines_by_day",
                    KeyColumns = [new SqlSort(new("ordered_on"), Descending: true), new SqlSort(new("customer_id"))],
                    IncludedColumns = [new("amount")],
                },
                new SqlIndex
                {
                    Name = "ux_lines_one_a_day",
                    KeyColumns = [new SqlSort(new("customer_id")), new SqlSort(new("ordered_on"))],
                    IsUnique = true,
                },
            ],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_lines_customer",
                    Columns = [new("customer_id")],
                    ReferencedTable = customers,
                    ReferencedColumns = [new("customer_id")],
                    OnDelete = SqlForeignKeyAction.Cascade,
                },
            ],
        }));
        return (customers, lines);
    }

    [Fact]
    public async Task ConstraintsOfATableAreItsKeyAndItsForeignKeysWithTheirColumnsInOrder()
    {
        var (customers, lines) = await CreateCustomersAndLinesAsync(Unique("sales"));

        var constraints = await Controller.QueryAsync(new GetRelationConstraintsQuery(lines));

        Assert.NotNull(constraints);
        Assert.Equal(2, constraints.Count);
        Assert.Equal(constraints.OrderBy(constraint => constraint.Name, StringComparer.Ordinal), constraints);

        // The key's columns come in the order of the key, which is not the order of the table.
        var key = Assert.Single(constraints, constraint => constraint.Kind == SqlRelationConstraintKind.PrimaryKey);
        Assert.Equal(["order_id", "line"], key.Columns);
        Assert.Null(key.ReferencedRelation);
        Assert.Empty(key.ReferencedColumns);
        Assert.StartsWith("PRIMARY KEY", key.Definition);
        Assert.True(key.IsValidated);

        var foreignKey = Assert.Single(constraints, constraint => constraint.Kind == SqlRelationConstraintKind.ForeignKey);
        Assert.Equal("fk_lines_customer", foreignKey.Name);
        Assert.Equal(["customer_id"], foreignKey.Columns);
        Assert.Equal(customers, foreignKey.ReferencedRelation);
        Assert.Equal(["customer_id"], foreignKey.ReferencedColumns);
        Assert.StartsWith("FOREIGN KEY", foreignKey.Definition);
        Assert.EndsWith("ON DELETE CASCADE", foreignKey.Definition);
        Assert.True(foreignKey.IsValidated);

        // A table that nothing but its key holds to a rule has that one constraint.
        var ofCustomers = await Controller.QueryAsync(new GetRelationConstraintsQuery(customers));
        Assert.Equal(SqlRelationConstraintKind.PrimaryKey, Assert.Single(ofCustomers!).Kind);
    }

    [Fact]
    public async Task KeysOfSeveralRelationsAreReadTogetherByRelationAndWithWhatTheyReferTo()
    {
        var sales = Unique("sales");
        var (customers, lines) = await CreateCustomersAndLinesAsync(sales);

        // In another schema, a table whose foreign keys refer to the customers and to itself.
        var other = Unique("crm");
        await Controller.ExecuteAsync(new CreateSchemaCommand(other));
        var contacts = new SqlObjectName(other, "contacts");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = contacts,
            Columns =
            [
                new SqlColumn { Name = new("contact_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer_id"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("reports_to"), DataKind = SqlDataKind.Int64 },
            ],
            KeyColumns = [new("contact_id")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_contacts_customer",
                    Columns = [new("customer_id")],
                    ReferencedTable = customers,
                    ReferencedColumns = [new("customer_id")],
                },
                new SqlForeignKey
                {
                    Name = "fk_contacts_manager",
                    Columns = [new("reports_to")],
                    ReferencedTable = contacts,
                    ReferencedColumns = [new("contact_id")],
                },
            ],
        }));
        var view = new SqlObjectName(sales, "large_lines");
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, line FROM {sales}.order_lines",
        }));
        var missing = new SqlObjectName(sales, "missing");

        var keys = await Controller.QueryAsync(
            new GetRelationKeysQuery([lines, contacts, view, missing, customers, lines]));

        // A view, which has no keys, and what is not there have nothing in the answer, and a
        // relation that is asked about twice is there once. The relations come in order of their
        // schemas and names, and the keys of each in order of their names.
        Assert.Equal(
            [contacts, customers, lines],
            keys.Select(relation => relation.Relation));
        Assert.Equal(
            ["fk_contacts_customer", "fk_contacts_manager"],
            keys[0].Keys.Where(key => key.Kind == SqlRelationConstraintKind.ForeignKey).Select(key => key.Name));
        Assert.All(keys, relation => Assert.Equal(
            relation.Keys.OrderBy(key => key.Name, StringComparer.Ordinal), relation.Keys));

        // Each key is as the constraints of its relation have it, and only keys are among them.
        foreach (var relation in keys)
        {
            var constraints = await Controller.QueryAsync(new GetRelationConstraintsQuery(relation.Relation));
            Assert.Equal(
                constraints!.Where(constraint => constraint.Kind is
                    SqlRelationConstraintKind.PrimaryKey or SqlRelationConstraintKind.ForeignKey),
                relation.Keys,
                new KeyComparer());
        }

        var manager = Assert.Single(keys[0].Keys, key => key.Name == "fk_contacts_manager");
        Assert.Equal(contacts, manager.ReferencedRelation);
        Assert.Equal(["reports_to"], manager.Columns);
        Assert.Equal(["contact_id"], manager.ReferencedColumns);
        Assert.Equal(customers, Assert.Single(keys[0].Keys, key => key.Name == "fk_contacts_customer").ReferencedRelation);
        Assert.Equal(["customer_id"], Assert.Single(keys[1].Keys).Columns);
    }

    [Fact]
    public async Task KeysOfNoRelationAreNone()
    {
        Assert.Empty(await Controller.QueryAsync(new GetRelationKeysQuery([])));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRelationKeysQuery([new SqlObjectName("sales", "orders'; --")])));
    }

    /// <summary>Two constraints are the same when everything that is said of them is.</summary>
    private sealed class KeyComparer : IEqualityComparer<SqlRelationConstraint>
    {
        public bool Equals(SqlRelationConstraint? x, SqlRelationConstraint? y) =>
            x is not null && y is not null
            && x.Name == y.Name && x.Kind == y.Kind && x.Columns.SequenceEqual(y.Columns)
            && x.ReferencedRelation == y.ReferencedRelation && x.ReferencedColumns.SequenceEqual(y.ReferencedColumns)
            && x.Definition == y.Definition && x.IsValidated == y.IsValidated;

        public int GetHashCode(SqlRelationConstraint obj) => obj.Name.GetHashCode(StringComparison.Ordinal);
    }

    [Fact]
    public async Task IndexesOfATableAreReadWithWhatEachIsOrderedByAndTheIndexOfItsKeyIsAmongThem()
    {
        var (_, lines) = await CreateCustomersAndLinesAsync(Unique("sales"));

        var indexes = await Controller.QueryAsync(new GetRelationIndexesQuery(lines));
        var constraints = await Controller.QueryAsync(new GetRelationConstraintsQuery(lines));

        Assert.NotNull(indexes);
        Assert.Equal(3, indexes.Count);
        Assert.Equal(indexes.OrderBy(index => index.Name, StringComparer.Ordinal), indexes);
        Assert.All(indexes, index => Assert.False(string.IsNullOrWhiteSpace(index.Method)));
        Assert.All(indexes, index => Assert.Null(index.Filter));

        var byDay = Assert.Single(indexes, index => index.Name == "ix_lines_by_day");
        Assert.False(byDay.IsUnique);
        Assert.Equal(
            [new SqlRelationIndexColumn("ordered_on", true), new SqlRelationIndexColumn("customer_id", false)],
            byDay.KeyColumns);
        Assert.Equal(["amount"], byDay.IncludedColumns);
        Assert.Null(byDay.Constraint);

        var oneADay = Assert.Single(indexes, index => index.Name == "ux_lines_one_a_day");
        Assert.True(oneADay.IsUnique);
        Assert.Equal(
            [new SqlRelationIndexColumn("customer_id", false), new SqlRelationIndexColumn("ordered_on", false)],
            oneADay.KeyColumns);
        Assert.Empty(oneADay.IncludedColumns);
        Assert.Null(oneADay.Constraint);

        // The key is kept with an index, which says that it is there for the key.
        var key = Assert.Single(constraints!, constraint => constraint.Kind == SqlRelationConstraintKind.PrimaryKey);
        var ofKey = Assert.Single(indexes, index => index.Constraint is not null);
        Assert.Equal(key.Name, ofKey.Constraint);
        Assert.True(ofKey.IsUnique);
        Assert.Equal(["order_id", "line"], ofKey.KeyColumns.Select(column => column.Expression));
    }

    [Fact]
    public async Task AViewHasNoConstraintsAndNoIndexesOfItsOwn()
    {
        var (_, view) = await CreateOrdersAndViewAsync(Unique("sales"));

        var constraints = await Controller.QueryAsync(new GetRelationConstraintsQuery(view));
        var indexes = await Controller.QueryAsync(new GetRelationIndexesQuery(view));

        // Empty, and not null: the view is there.
        Assert.NotNull(constraints);
        Assert.Empty(constraints);
        Assert.NotNull(indexes);
        Assert.Empty(indexes);
    }

    [Fact]
    public async Task ARelationThatDoesNotExistHasNoConstraintsOrIndexesToRead()
    {
        var noTable = new SqlObjectName("warehouse", Unique("missing"));
        var noSchema = new SqlObjectName(Unique("missing"), "orders");

        Assert.Null(await Controller.QueryAsync(new GetRelationConstraintsQuery(noTable)));
        Assert.Null(await Controller.QueryAsync(new GetRelationConstraintsQuery(noSchema)));
        Assert.Null(await Controller.QueryAsync(new GetRelationIndexesQuery(noTable)));
        Assert.Null(await Controller.QueryAsync(new GetRelationIndexesQuery(noSchema)));
    }

    [Theory]
    [InlineData("sales", "order lines")]
    [InlineData("sales", "orders'; --")]
    [InlineData("1st", "orders")]
    [InlineData("sales", "")]
    public async Task ConstraintsAndIndexesAreNotReadOfARelationWhoseNameCannotBeWritten(string schema, string name)
    {
        var relation = new SqlObjectName(schema, name);
        var broken = schema == "1st" ? schema : name;

        var constraints = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRelationConstraintsQuery(relation)));
        var indexes = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRelationIndexesQuery(relation)));

        Assert.Equal(
            $"The name '{broken}' must be 1 to 128 characters, start with a letter or underscore, and contain only " +
            "ASCII letters, digits, and underscores.",
            constraints.Message);
        Assert.Equal(constraints.Message, indexes.Message);
    }

    [Fact]
    public async Task ConstraintsAndIndexesCanBeReadInsideABatch()
    {
        var schema = Unique("sales");
        var orders = new SqlObjectName(schema, "orders");
        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new CreateSchemaCommand(schema));
        await batch.ExecuteAsync(new CreateTableCommand(OrdersTable(orders)));

        var constraints = await batch.QueryAsync(new GetRelationConstraintsQuery(orders));
        var indexes = await batch.QueryAsync(new GetRelationIndexesQuery(orders));

        // The batch sees what it has made, before anybody else does.
        Assert.Equal(SqlRelationConstraintKind.PrimaryKey, Assert.Single(constraints!).Kind);
        Assert.Equal(["order_id"], Assert.Single(indexes!).KeyColumns.Select(column => column.Expression));
    }

    [Fact]
    public async Task RelationsAndTheirColumnsCanBeReadInsideABatch()
    {
        var schema = Unique("sales");
        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new CreateSchemaCommand(schema));
        await batch.ExecuteAsync(new CreateTableCommand(OrdersTable(new(schema, "orders"))));

        var inside = await batch.QueryAsync(new GetRelationsQuery());
        var columns = await batch.QueryAsync(new GetRelationColumnsQuery(new(schema, "orders")));

        // The batch sees what it has made. Nobody else does, and it is gone when the batch is not committed.
        Assert.Contains(new SqlRelation(new(schema, "orders"), SqlRelationKind.Table), inside);
        Assert.Equal(4, columns!.Count);
    }
}
