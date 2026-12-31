using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Data sources and their datasets: creating and dropping a source, and registering a
/// relation that is already in the database as a dataset, which is a record and a view.
/// </summary>
public abstract class DataSourceContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private DataSourceController Sources => new(Controller);

    private DatabaseSourceController Databases => new(Controller);

    /// <summary>A source that reads this database, for asking what one could register.</summary>
    private static readonly DataSource Local = new() { Id = "local" };

    private async Task<DataSource> CreateSourceAsync()
    {
        var source = new DataSource { Id = Unique("erp") };
        await Databases.CreateAsync(source);
        return source;
    }

    /// <summary>An orders table with two rows, in a schema of its own that stands for an outside system.</summary>
    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var schema = Unique("landed");
        var table = new SqlObjectName(schema, "orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Engine.InsertRowsAsync(
            table,
            ["order_id", "customer", "amount", "ordered_on"],
            [1L, "acme", 10.5m, new DateOnly(2026, 1, 2)],
            [2L, "globex", 20m, new DateOnly(2026, 1, 3)]);
        return table;
    }

    /// <summary>Another table with the columns of the orders, beside them.</summary>
    private async Task<SqlObjectName> CreateTableBesideAsync(SqlObjectName orders, string name)
    {
        var table = new SqlObjectName(orders.Schema, name);
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        return table;
    }

    private async Task<(DataSource Source, SqlObjectName Orders, SourceDataset Dataset)> RegisterOrdersAsync()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();
        await Databases.RegisterAsync(source.Id, "orders", orders, [new("order_id"), new("amount")]);
        return (source, orders, (await Sources.GetDatasetAsync(source.Id, "orders"))!);
    }

    // Data sources

    [Fact]
    public async Task CreatedSourceIsReadBackAndListedAndHasNoSchemaUntilItHasADataset()
    {
        var source = await CreateSourceAsync();

        var read = await Sources.GetAsync(source.Id);
        var listed = await Sources.ListAsync();

        Assert.Equal(source.Id, read!.Id);
        Assert.Equal(DataSourceType.ExistingRelations, read.Type);
        Assert.Equal($"source_{source.Id}", read.Schema);
        Assert.Contains(source.Id, listed.Select(each => each.Id));
        Assert.Equal(listed.Select(each => each.Id).Order(StringComparer.Ordinal), listed.Select(each => each.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
    }

    [Fact]
    public async Task ASourceThatDoesNotExistReadsBackAsNull()
    {
        Assert.Null(await Sources.GetAsync(Unique("missing")));
    }

    [Fact]
    public async Task CreatingASourceThatExistsIsRefused()
    {
        var source = await CreateSourceAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.CreateAsync(new DataSource { Id = source.Id }));

        Assert.Equal($"Data source '{source.Id}' already exists.", refusal.Message);
    }

    [Fact]
    public async Task ASourceWhoseSchemaIsAlreadyThereIsRefused()
    {
        var id = Unique("erp");
        await Controller.ExecuteAsync(new CreateSchemaCommand($"source_{id}"));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.CreateAsync(new DataSource { Id = id }));

        Assert.Contains($"schema source_{id}, which would be its own, already exists", refusal.Message);
        Assert.Null(await Sources.GetAsync(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ERP")]
    [InlineData("1erp")]
    [InlineData("has space")]
    [InlineData("erp-prod")]
    [InlineData("a_data_source_id_that_is_fifty_seven_characters_long_xxxxx")]
    public async Task ASourceIdThatBreaksTheRulesIsRefused(string id)
    {
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Databases.CreateAsync(new DataSource { Id = id }));

        Assert.Contains("lower-case", refusal.Message);
    }

    [Fact]
    public async Task DroppingASourceRemovesItsRecordAndItsSchema()
    {
        var (source, _, _) = await RegisterOrdersAsync();
        await Databases.RemoveAsync(source.Id, "orders");
        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));

        await Databases.DropAsync(source.Id);

        Assert.Null(await Sources.GetAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
    }

    [Fact]
    public async Task ASourceThatStillHasDatasetsCannotBeDropped()
    {
        var (source, _, _) = await RegisterOrdersAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.DropAsync(source.Id));

        Assert.Equal($"Data source '{source.Id}' still has 1 dataset. Remove them first.", refusal.Message);
        Assert.NotNull(await Sources.GetAsync(source.Id));
    }

    [Fact]
    public async Task DroppingASourceThatDoesNotExistIsRefused()
    {
        var id = Unique("missing");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.DropAsync(id));

        Assert.Equal($"Data source '{id}' does not exist.", refusal.Message);
    }

    [Fact]
    public async Task ASourceWhoseSchemaHoldsSomethingElseIsNotDroppedAndKeepsItsRecord()
    {
        var (source, _, _) = await RegisterOrdersAsync();
        await Databases.RemoveAsync(source.Id, "orders");
        var stray = new SqlObjectName(source.Schema, "stray");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(stray)));

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Databases.DropAsync(source.Id));

        Assert.Equal($"Schema {source.Schema} cannot be dropped because it still holds something.", failure.Failure.Reason);
        Assert.NotNull(await Sources.GetAsync(source.Id));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(stray, SqlObjectKind.Table)));
    }

    // What can be registered

    [Fact]
    public async Task RelationsOutsideTheSchemasAbcDwKeepsForItselfCanBeRegistered()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();
        var kept = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(kept)));

        var relations = await Databases.GetRegistrableRelationsAsync(source);

        Assert.Contains(new SqlRelation(orders, SqlRelationKind.Table), relations);
        Assert.DoesNotContain(relations, relation => relation.Name == kept);
        Assert.DoesNotContain(relations, relation => relation.Name == dataset.Relation);
        Assert.DoesNotContain(relations, relation => relation.Name.Schema == source.Schema);
        Assert.DoesNotContain(relations, relation => relation.Name.Schema is
            "transform" or "warehouse" or "reference" or "data_source_registry"
            or "transformation_registry");
    }

    [Fact]
    public async Task ColumnsOfARelationThatCanBeRegisteredAreReadWithTheirKinds()
    {
        var orders = await CreateOrdersAsync();

        var columns = await Databases.GetRelationColumnsAsync(Local, orders);

        Assert.Equal(
            ["order_id:Int64", "customer:String", "amount:Decimal", "ordered_on:Date"],
            columns!.Select(column => $"{column.Name}:{column.Column!.DataKind}"));
    }

    [Fact]
    public async Task ColumnsOfARelationThatCannotBeRegisteredAreNotRead()
    {
        var kept = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(kept)));
        var missing = new SqlObjectName(Unique("landed"), "orders");

        var own = await Assert.ThrowsAsync<ArgumentException>(() => Databases.GetRelationColumnsAsync(Local, kept));

        Assert.Equal(
            $"warehouse.{kept.Name} is in a schema AbcDw keeps for itself, so it cannot be registered as a dataset.",
            own.Message);
        Assert.Null(await Databases.GetRelationColumnsAsync(Local, missing));
    }

    // The catalog of a database describes the server: its logins, what each session runs, and
    // the passwords it keeps for its links. A source is pointed at none of it.
    [Fact]
    public async Task ASourceIsNotPointedAtWhatTheDatabaseKeepsForItself()
    {
        var source = await CreateSourceAsync();

        foreach (var relation in Engine.CatalogRelations)
        {
            var message =
                $"{relation.Schema}.{relation.Name} is in a schema the database keeps for itself, so it cannot be " +
                "read or registered as a dataset.";

            async Task RefusedAsync(Func<Task> read) =>
                Assert.Equal(message, (await Assert.ThrowsAsync<ArgumentException>(read)).Message);

            await RefusedAsync(() => Databases.GetRelationColumnsAsync(source, relation));
            await RefusedAsync(() => Databases.GetRelationConstraintsAsync(source, relation));
            await RefusedAsync(() => Databases.GetRelationIndexesAsync(source, relation));
            await RefusedAsync(() => Databases.GetRelationCommentAsync(source, relation));
            await RefusedAsync(() => Databases.GetRelationRowsAsync(source, relation, 10));
            await RefusedAsync(() => Databases.RegisterAsync(source.Id, "kept", relation, [new("name")]));
            await RefusedAsync(() => Databases.PlanRegisterAsync(source.Id, "kept", relation, [new("name")]));
        }

        // Nor is any of it among what the source can register.
        Assert.DoesNotContain(
            await Databases.GetRegistrableRelationsAsync(source),
            relation => Controller.Dialect.IsSystemSchema(relation.Name.Schema));
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
    }

    [Fact]
    public async Task ConstraintsAndIndexesOfARelationThatCanBeRegisteredAreRead()
    {
        var orders = await CreateOrdersAsync();

        var constraints = await Databases.GetRelationConstraintsAsync(Local, orders);
        var indexes = await Databases.GetRelationIndexesAsync(Local, orders);

        var key = Assert.Single(constraints!);
        Assert.Equal(SqlRelationConstraintKind.PrimaryKey, key.Kind);
        Assert.Equal(["order_id"], key.Columns);
        var index = Assert.Single(indexes!);
        Assert.Equal(key.Name, index.Constraint);
        Assert.Equal([new SqlRelationIndexColumn("order_id", false)], index.KeyColumns);
    }

    [Fact]
    public async Task ConstraintsAndIndexesOfARelationThatCannotBeRegisteredAreNotRead()
    {
        var kept = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(kept)));
        var missing = new SqlObjectName(Unique("landed"), "orders");

        var constraints = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.GetRelationConstraintsAsync(Local, kept));
        var indexes = await Assert.ThrowsAsync<ArgumentException>(() => Databases.GetRelationIndexesAsync(Local, kept));

        Assert.Equal(
            $"warehouse.{kept.Name} is in a schema AbcDw keeps for itself, so it cannot be registered as a dataset.",
            constraints.Message);
        Assert.Equal(constraints.Message, indexes.Message);
        Assert.Null(await Databases.GetRelationConstraintsAsync(Local, missing));
        Assert.Null(await Databases.GetRelationIndexesAsync(Local, missing));
    }

    [Fact]
    public async Task WhatIsBehindADatasetIsReadByTheRelationItReadsAndItsViewHasNoneOfIt()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();

        // Registering recorded nothing of them: they are read where the rows are, as they are now.
        var constraints = await Databases.GetRelationConstraintsAsync(source, dataset.BackingRelation);
        var indexes = await Databases.GetRelationIndexesAsync(source, dataset.BackingRelation);

        Assert.Equal(orders, dataset.BackingRelation);
        Assert.Equal(SqlRelationConstraintKind.PrimaryKey, Assert.Single(constraints!).Kind);
        Assert.Single(indexes!);

        // The view that transformations read is there, and has none of its own.
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(dataset.Relation)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationIndexesQuery(dataset.Relation)))!);
    }

    // Registering

    [Fact]
    public async Task ARegisteredDatasetIsAViewOverTheRelationWithTheChosenColumns()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        // The dataset has some of the relation's columns, in the order they were asked for.
        await Databases.RegisterAsync(
            source.Id, "sales_orders", orders, [new("ordered_on"), new("order_id"), new("amount")]);

        // Each has the name it has in the relation: a dataset gives a column no other.
        var relation = new SqlObjectName(source.Schema, "sales_orders");
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(relation, SqlObjectKind.View)));
        var view = await Controller.QueryAsync(new GetViewQuery(relation));
        Assert.Equal(["ordered_on", "order_id", "amount"], ColumnNames(view!.Columns));
        Assert.Equal([SqlDataKind.Date, SqlDataKind.Int64, SqlDataKind.Decimal], DataKinds(view.Columns));
        Assert.Equal([orders], await Controller.QueryAsync(new GetViewDependenciesQuery(relation)));

        // The view reads the rows where they are: nothing was copied.
        var rows = await RowsAsync(relation, "order_id", "amount", "ordered_on");
        Assert.Equal(
            [[1L, 10.5m, new DateOnly(2026, 1, 2)], [2L, 20m, new DateOnly(2026, 1, 3)]],
            rows.OrderBy(row => row[0]));
        await Engine.InsertRowsAsync(orders, ["order_id", "customer"], [3L, "initech"]);
        Assert.Equal(3, (await RowsAsync(relation, "order_id")).Length);
    }

    [Fact]
    public async Task ARegisteredDatasetIsReadBackAsItWasRegistered()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        await Databases.RegisterAsync(source.Id, "sales_orders", orders, [new("order_id"), new("customer")]);

        var dataset = await Sources.GetDatasetAsync(source.Id, "sales_orders");
        Assert.NotNull(dataset);
        Assert.Equal(source.Id, dataset.SourceId);
        Assert.Equal("sales_orders", dataset.Id);
        Assert.Equal(orders, dataset.BackingRelation);
        Assert.Equal(new SqlObjectName(source.Schema, "sales_orders"), dataset.Relation);
        Assert.Equal(["order_id", "customer"], dataset.Columns.Select(column => column.Name.Name));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.String], dataset.Columns.Select(column => column.DataKind));
        Assert.Equal([false, true], dataset.Columns.Select(column => column.IsNullable));

        var listed = await Sources.ListDatasetsAsync(source.Id);
        Assert.Equal(["sales_orders"], listed.Select(each => each.Id));
        Assert.Equal(["order_id", "customer"], listed[0].Columns.Select(column => column.Name.Name));
        Assert.Equal(
            [new SourceDatasetName(source.Id, "sales_orders", orders)],
            (await Sources.ListDatasetNamesAsync())[source.Id]);
        Assert.Empty(await Sources.GetProblemsAsync(dataset));
    }

    [Fact]
    public async Task DatasetsOfASourceAreListedInOrderEachWithItsOwnColumns()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();
        await Databases.RegisterAsync(source.Id, "b_orders", orders, [new("amount"), new("order_id")]);
        var returns = await CreateTableBesideAsync(orders, "returns");
        await Databases.RegisterAsync(source.Id, "a_orders", returns, [new("customer")]);

        var listed = await Sources.ListDatasetsAsync(source.Id);

        Assert.Equal(["a_orders", "b_orders"], listed.Select(each => each.Id));
        Assert.Equal(["customer"], listed[0].Columns.Select(column => column.Name.Name));
        Assert.Equal(["amount", "order_id"], listed[1].Columns.Select(column => column.Name.Name));
    }

    /// <summary>
    /// The engines do not agree on where an underscore or a digit comes among letters, so a
    /// list that the database put in order would differ from one engine to the other.
    /// </summary>
    [Fact]
    public async Task SourcesAndDatasetsAreListedInTheSameOrderOnEveryEngine()
    {
        var prefix = Unique("s");
        string[] ids = [$"{prefix}a", $"{prefix}_a", $"{prefix}_1", $"{prefix}1"];
        foreach (var id in ids)
        {
            await Databases.CreateAsync(new DataSource { Id = id });
        }

        var orders = await CreateOrdersAsync();
        foreach (var id in new[] { "oa", "o_a", "o_1", "o1" })
        {
            await Databases.RegisterAsync(
                ids[0], id, await CreateTableBesideAsync(orders, $"of_{id}"), [new("order_id")]);
        }

        var sources = (await Sources.ListAsync()).Select(each => each.Id).Where(id => id.StartsWith(prefix));
        var datasets = (await Sources.ListDatasetsAsync(ids[0])).Select(each => each.Id);

        // A digit comes before an underscore, and an underscore before a letter.
        Assert.Equal([$"{prefix}1", $"{prefix}_1", $"{prefix}_a", $"{prefix}a"], sources);
        Assert.Equal(["o1", "o_1", "o_a", "oa"], datasets);
    }

    [Fact]
    public async Task AViewCanBeRegisteredLikeATable()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();
        var large = new SqlObjectName(orders.Schema, "large_orders");
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = large,
            Definition = $"SELECT order_id, amount FROM {orders.Schema}.orders WHERE amount > 15",
        }));

        await Databases.RegisterAsync(source.Id, "large_orders", large, [new("order_id"), new("amount")]);

        Assert.Equal([[2L]], await RowsAsync(new(source.Schema, "large_orders"), "order_id"));
    }

    [Fact]
    public async Task RegisteringCanBePreviewedAsOneChangeThatChangesNothing()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        var plan = await Databases.PlanRegisterAsync(source.Id, "orders", orders, [new("order_id"), new("amount")]);
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.dataset",
                "Insert 2 rows into table data_source_registry.dataset_column",
                $"Create schema {source.Schema} if it does not exist",

                // Where there are roles, a consumer reads what a data source holds.
                .. Controller.Dialect.RunsAsRoles ? new[] { $"Let role abcdw_consumer read what schema {source.Schema} holds" } : [],
                $"Create or replace view {source.Schema}.orders",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
    }

    [Fact]
    public async Task WhenTheViewCannotBeMadeNothingIsRecorded()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();
        var plan = await Databases.PlanRegisterAsync(source.Id, "orders", orders, [new("order_id")]);

        // Between the plan and its run, something else takes the name the view was to have.
        await Controller.ExecuteAsync(new CreateSchemaCommand(source.Schema));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(new(source.Schema, "orders"))));

        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(plan));

        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
    }

    [Fact]
    public async Task ADatasetCannotBeRegisteredUnderASourceThatDoesNotExistOrTwice()
    {
        var (source, orders, _) = await RegisterOrdersAsync();
        var missing = Unique("missing");

        var noSource = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterAsync(missing, "orders", orders, [new("order_id")]));
        var twice = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterAsync(source.Id, "orders", orders, [new("customer")]));

        Assert.Equal($"Data source '{missing}' does not exist.", noSource.Message);
        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' is already registered.", twice.Message);
        Assert.Equal(
            ["order_id", "amount"],
            (await Sources.GetDatasetAsync(source.Id, "orders"))!.Columns.Select(column => column.Name.Name));
    }

    [Fact]
    public async Task ARelationIsADatasetOnceInAllTheSourcesThatReadThisDatabaseUntilItIsRemoved()
    {
        var (source, orders, _) = await RegisterOrdersAsync();
        var group = await CreateSourceAsync();
        var message = $"{orders.Schema}.orders is already registered as dataset 'orders' of data source '{source.Id}'.";

        // Other columns, or another group of this database, make no other dataset of it.
        foreach (var other in new[] { source, group })
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Databases.RegisterAsync(other.Id, "again", orders, [new("customer")]));
            var planned = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Databases.PlanRegisterAsync(other.Id, "again", orders, [new("customer")]));

            Assert.Equal(message, refusal.Message);
            Assert.Equal(message, planned.Message);
            Assert.Null(await Sources.GetDatasetAsync(other.Id, "again"));
        }

        // Among several, it keeps the others from being registered too.
        var returns = await CreateTableBesideAsync(orders, "returns");
        var several = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterManyAsync(group.Id, [returns, orders]));
        Assert.Equal(message, several.Message);
        Assert.Empty(await Sources.ListDatasetsAsync(group.Id));

        // Removed there, it can be registered here.
        await Databases.RemoveAsync(source.Id, "orders");
        await Databases.RegisterAsync(group.Id, "again", orders, [new("customer")]);
        Assert.Equal(orders, (await Sources.GetDatasetAsync(group.Id, "again"))!.BackingRelation);
    }

    [Fact]
    public async Task ARelationWrittenInOtherCapitalsIsTheSameOneWhereTheEngineSaysSo()
    {
        var (source, orders, _) = await RegisterOrdersAsync();
        var capitals = new SqlObjectName(orders.Schema, "ORDERS");

        if (Controller.Dialect.IsSameObject(orders, capitals))
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Databases.RegisterAsync(source.Id, "capitals", capitals, [new("order_id")]));
            Assert.Contains("is already registered as dataset 'orders'", refusal.Message);
        }
        else
        {
            await CreateTableBesideAsync(orders, "ORDERS");
            await Databases.RegisterAsync(source.Id, "capitals", capitals, [new("order_id")]);
            Assert.Equal(capitals, (await Sources.GetDatasetAsync(source.Id, "capitals"))!.BackingRelation);
        }
    }

    [Fact]
    public async Task ADatasetCannotReadARelationThatIsMissingOrThatAbcDwKeepsForItself()
    {
        var (source, _, dataset) = await RegisterOrdersAsync();
        var missing = new SqlObjectName(Unique("landed"), "orders");

        var gone = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterAsync(source.Id, "other", missing, [new("order_id")]));
        var own = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "other", dataset.Relation, [new("order_id")]));

        Assert.Equal($"There is no table or view {missing.Schema}.orders to register.", gone.Message);
        Assert.Contains("is in a schema AbcDw keeps for itself", own.Message);
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "other"));
    }

    [Fact]
    public async Task ADatasetNeedsColumnsThatAreInTheRelationEachGivenOnce()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        var none = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "orders", orders, []));
        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "orders", orders, [new("order_id"), new("total")]));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "orders", orders, [new("order_id"), new("amount"), new("order_id")]));

        // A name is the column's own, to the letter: one that differs in its capitals names no column.
        var otherCapitals = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "orders", orders, [new("Order_Id")]));

        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' has no columns.", none.Message);
        Assert.Equal($"{orders.Schema}.orders has no column named 'total'.", unknown.Message);
        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' lists column 'order_id' more than once.", twice.Message);
        Assert.Equal($"{orders.Schema}.orders has no column named 'Order_Id'.", otherCapitals.Message);
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task AColumnWhoseTypeHasNoDataKindCannotBePartOfADatasetButTheOthersCan()
    {
        var source = await CreateSourceAsync();
        var schema = Unique("landed");
        var shapes = new SqlObjectName(schema, "shapes");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await Engine.CreateTableWithUnsupportedColumnAsync(shapes);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, "shapes", shapes, [new("id"), new("outline")]));
        await Databases.RegisterAsync(source.Id, "shapes", shapes, [new("id")]);

        Assert.StartsWith($"Column 'outline' of {schema}.shapes cannot be part of a dataset. No data kind", refusal.Message);
        Assert.Equal([[7L]], await RowsAsync(new(source.Schema, "shapes"), "id"));
    }

    [Fact]
    public async Task AColumnIsReadAsItIsUnlessItOffersAnotherWayAndADatasetWithoutOneHasNone()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        var columns = (await Databases.GetRelationColumnsAsync(source, orders))!;
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Databases.RegisterAsync(
            source.Id,
            "orders",
            orders,
            [new("order_id"), new("amount")],
            readings: new Dictionary<SqlColumnName, SqlColumnReading> { [new("amount")] = SqlColumnReading.OnTheEarth }));
        await Databases.RegisterAsync(source.Id, "orders", orders, [new("order_id"), new("amount")]);

        Assert.All(columns, column => Assert.Null(column.Readings));
        Assert.Equal(
            $"Column 'amount' of {orders.Schema}.orders cannot be read as a place on the earth, longitude first. It is read " +
            "as what it is and in no other way.",
            refusal.Message);
        Assert.Empty((await Sources.GetDatasetAsync(source.Id, "orders"))!.Readings);
        Assert.Empty(Assert.Single(await Sources.ListDatasetsAsync(source.Id)).Readings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Orders")]
    [InlineData("1st")]
    [InlineData("has space")]
    public async Task ADatasetIdThatBreaksTheRulesIsRefused(string id)
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterAsync(source.Id, id, orders, [new("order_id")]));

        Assert.Contains("lower-case", refusal.Message);
    }

    [Fact]
    public async Task ANameThatSomethingElseInTheSourcesSchemaHasIsNotTakenOver()
    {
        var (source, orders, _) = await RegisterOrdersAsync();
        var stray = new SqlObjectName(source.Schema, "stray");
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = stray,
            Definition = $"SELECT customer FROM {orders.Schema}.orders",
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await Databases.RegisterAsync(
                source.Id, "stray", await CreateTableBesideAsync(orders, "returns"), [new("order_id")]));

        Assert.Contains($"{source.Schema}.stray already exists and is not a dataset", refusal.Message);
        Assert.Equal(["customer"], ColumnNames((await Controller.QueryAsync(new GetViewQuery(stray)))!.Columns));
    }

    // Removing

    [Fact]
    public async Task ARemovedDatasetIsGoneAndTheRelationItReadIsAsItWas()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();

        await Databases.RemoveAsync(source.Id, "orders");

        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(dataset.Relation, SqlObjectKind.View)));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(orders, SqlObjectKind.Table)));
        Assert.Equal(2, (await RowsAsync(orders, "order_id")).Length);

        // The ID is free again.
        await Databases.RegisterAsync(source.Id, "orders", orders, [new("customer")]);
        Assert.Equal(["customer"], ColumnNames((await Controller.QueryAsync(new GetViewQuery(dataset.Relation)))!.Columns));
    }

    [Fact]
    public async Task RemovingCanBePreviewedAsOneChangeThatChangesNothing()
    {
        var (source, _, dataset) = await RegisterOrdersAsync();

        var plan = await Databases.PlanRemoveAsync(source.Id, "orders");
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(
            [
                $"Drop view {source.Schema}.orders if it exists",
                "Delete the rows filtered on source_id, dataset_id of table data_source_registry.dataset_description",
                "Delete the rows filtered on source_id, dataset_id of table data_source_registry.dataset_column_comment",
                "Delete the rows filtered on source_id, dataset_id of table data_source_registry.dataset_column",
                "Delete the rows filtered on source_id, id of table data_source_registry.dataset",
            ],
            preview.Steps.Select(step => step.Description));
        Assert.NotNull(await Sources.GetDatasetAsync(source.Id, "orders"));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(dataset.Relation, SqlObjectKind.View)));
    }

    [Fact]
    public async Task ADatasetThatAViewReadsCannotBeRemovedUntilThatViewIsGone()
    {
        var (source, _, dataset) = await RegisterOrdersAsync();
        var reader = new SqlObjectName("transform", Unique("v_input_orders"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = reader,
            Definition = $"SELECT order_id FROM {source.Schema}.orders",
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.RemoveAsync(source.Id, "orders"));

        Assert.Equal(
            $"Dataset 'orders' of data source '{source.Id}' cannot be removed because view transform.{reader.Name} reads it.",
            refusal.Message);
        Assert.NotNull(await Sources.GetDatasetAsync(source.Id, "orders"));
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(dataset.Relation, SqlObjectKind.View)));

        await Controller.ExecuteAsync(new DropObjectCommand(reader, SqlObjectKind.View));
        await Databases.RemoveAsync(source.Id, "orders");
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task RemovingADatasetThatIsNotRegisteredIsRefused()
    {
        var source = await CreateSourceAsync();

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.RemoveAsync(source.Id, "orders"));

        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' is not registered.", refusal.Message);
    }

    // What no longer agrees

    [Fact]
    public async Task AViewThatWasDroppedBehindTheRegistryIsReportedAndTheDatasetCanStillBeRemoved()
    {
        var (source, _, dataset) = await RegisterOrdersAsync();
        await Controller.ExecuteAsync(new DropObjectCommand(dataset.Relation, SqlObjectKind.View));

        var problems = await Sources.GetProblemsAsync(dataset);

        Assert.Equal([$"Its view, {source.Schema}.orders, is missing."], problems);
        await Databases.RemoveAsync(source.Id, "orders");
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task AViewThatWasReplacedBehindTheRegistryIsReported()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = dataset.Relation,
            Definition = $"SELECT customer FROM {orders.Schema}.orders",
        }));

        var problems = await Sources.GetProblemsAsync(dataset);

        Assert.Equal([$"Its view, {source.Schema}.orders, no longer has the columns that were registered."], problems);
    }

    // A database that is not set up

    [Fact]
    public async Task NothingCanBeDoneWithDataSourcesUntilTheDatabaseIsSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var sources = new DataSourceController(empty);
        var databases = new DatabaseSourceController(empty);

        var listing = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => sources.ListAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => databases.CreateAsync(new DataSource { Id = "erp" }));
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => sources.ListDatasetsAsync("erp"));

        Assert.Equal("table 'data_source_registry.connection'", listing.Missing);
        Assert.Equal(
            "The database is not set up for this yet: table 'data_source_registry.connection' is missing. " +
            "It is created when the database is set up.",
            listing.Message);
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery("data_source_registry")));

        await new AbcDwDatabase(empty).SetUpAsync();
        await databases.CreateAsync(new DataSource { Id = "erp" });
        Assert.Equal(["erp"], (await sources.ListAsync()).Select(source => source.Id));
    }
    // Sources on a connection. Making one is tested with the engine that can make a connection.

    [Fact]
    public async Task ASourceThatReadsThisDatabaseHasNoConnectionAndNothingToReach()
    {
        var source = await CreateSourceAsync();

        var read = await Sources.GetAsync(source.Id);
        Assert.Null(read!.ConnectionId);
        Assert.Null(read.Database);
        Assert.Equal(DataSourceType.ExistingRelations, read.Type);

        var state = await Databases.GetStateAsync(source.Id);
        Assert.True(state.Reached);
        Assert.Null(state.Error);
        Assert.Empty(state.Problems);
    }

    [Fact]
    public async Task ASourceNamesBothItsConnectionAndItsDatabaseOrNeither()
    {
        var id = Unique("src");

        var noDatabase = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.CreateAsync(new DataSource { Id = id, ConnectionId = "pg01" }));
        var noConnection = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.CreateAsync(new DataSource { Id = id, Database = "erp" }));
        var badConnection = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.CreateAsync(new DataSource { Id = id, ConnectionId = "PG 01", Database = "erp" }));

        Assert.Equal($"Data source '{id}' does not say which database on connection 'pg01' it reads.", noDatabase.Message);
        Assert.Equal(
            $"Data source '{id}' names the database 'erp' and no connection to reach it through.", noConnection.Message);
        Assert.StartsWith("The connection ID 'PG 01' must be 1 to 52 characters", badConnection.Message);
        Assert.Null(await Sources.GetAsync(id));
    }

    [Fact]
    public async Task ASourceOnAConnectionThatDoesNotExistIsNotCreated()
    {
        var id = Unique("src");
        var connection = Unique("pg");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.CreateAsync(new DataSource { Id = id, ConnectionId = connection, Database = "erp" }));

        Assert.Equal($"Connection '{connection}' does not exist.", refusal.Message);
        Assert.Null(await Sources.GetAsync(id));
    }

    [Fact]
    public async Task TheStateOfASourceThatDoesNotExistIsRefused()
    {
        var id = Unique("src");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.GetStateAsync(id));

        Assert.Equal($"Data source '{id}' does not exist.", refusal.Message);
    }
    // Rows

    [Fact]
    public async Task TheRowsOfADatasetAreReadThroughItsViewWithItsColumnsAPageAtATime()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();
        var expected = (await Controller.QueryAsync(new GetRowsQuery(orders, 100)
        {
            Columns = [new SqlColumnName("order_id")],
            Sorts = [new SqlSort(new SqlColumnName("order_id"))],
        })).Rows.Select(row => Convert.ToInt64(row[0])).ToArray();
        Assert.True(expected.Length >= 2);

        var rows = await Sources.GetRowsAsync(dataset, 100);

        // Only the dataset's columns, and in the order of the first of them unless another is asked for.
        Assert.Equal(["order_id", "amount"], rows.Columns.Select(column => column.Name.Name));
        Assert.Equal(expected.Length, rows.TotalRowCount);
        Assert.Equal(expected, rows.Rows.Select(row => Convert.ToInt64(row[0])));

        var last = await Sources.GetRowsAsync(
            dataset, 1, 0, [new SqlSort(new SqlColumnName("order_id"), Descending: true)]);
        Assert.Equal(expected.Length, last.TotalRowCount);
        Assert.Equal(expected[^1], Convert.ToInt64(Assert.Single(last.Rows)[0]));

        var second = await Sources.GetRowsAsync(dataset, 1, 1);
        Assert.Equal(expected[1], Convert.ToInt64(Assert.Single(second.Rows)[0]));

        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.GetRowsAsync(dataset, 10, 0, [new SqlSort(new SqlColumnName("colour"))]));
        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' has no column named 'colour'.", unknown.Message);
    }

    [Fact]
    public async Task TheRowsOfADatasetAreFilteredByItsColumns()
    {
        var (source, _, dataset) = await RegisterOrdersAsync();
        static SqlFilter Filter(string column, SqlFilterOperator comparison, object? value = null) =>
            new(new SqlColumnName(column), comparison, value);
        static long[] Orders(SqlRowSet rows) => rows.Rows.Select(row => Convert.ToInt64(row[0])).ToArray();

        var over = await Sources.GetRowsAsync(dataset, 10, filters: [Filter("amount", SqlFilterOperator.GreaterThan, 15m)]);
        var both = await Sources.GetRowsAsync(
            dataset,
            10,
            filters: [Filter("amount", SqlFilterOperator.GreaterThan, 5m), Filter("order_id", SqlFilterOperator.NotEqual, 2L)]);
        var none = await Sources.GetRowsAsync(dataset, 10, filters: [Filter("amount", SqlFilterOperator.IsNull)]);
        var lastOfThoseWithAnAmount = await Sources.GetRowsAsync(
            dataset,
            1,
            sorts: [new SqlSort(new SqlColumnName("order_id"), Descending: true)],
            filters: [Filter("amount", SqlFilterOperator.IsNotNull)]);

        // Every filter has to be met, and the total is of the rows that meet them.
        Assert.Equal(1, over.TotalRowCount);
        Assert.Equal(new long[] { 2 }, Orders(over));
        Assert.Equal(1, both.TotalRowCount);
        Assert.Equal(new long[] { 1 }, Orders(both));
        Assert.Equal((0L, 0), (none.TotalRowCount, none.Rows.Count));
        Assert.Equal(2, lastOfThoseWithAnAmount.TotalRowCount);
        Assert.Equal(new long[] { 2 }, Orders(lastOfThoseWithAnAmount));

        // A filter that cannot be applied is refused for what it is, before the database is asked:
        // on a column the dataset does not have, of a kind the column cannot be compared by, or without its value.
        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.GetRowsAsync(dataset, 10, filters: [Filter("customer", SqlFilterOperator.Equal, "acme")]));
        var unfit = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.GetRowsAsync(dataset, 10, filters: [Filter("amount", SqlFilterOperator.Contains, "1")]));
        var valueless = await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.GetRowsAsync(dataset, 10, filters: [Filter("amount", SqlFilterOperator.Equal)]));
        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' has no column named 'customer'.", unknown.Message);
        Assert.Equal(
            "The filter operator Contains cannot be used on column 'amount', which holds Decimal values.", unfit.Message);
        Assert.StartsWith("The Equal filter on column 'amount' needs a value.", valueless.Message);
    }

    [Fact]
    public async Task TheRowsOfADatasetWhoseViewIsNotAsRegisteredAreNotRead()
    {
        var (source, orders, dataset) = await RegisterOrdersAsync();

        // The view is dropped behind AbcDw's back.
        await Controller.ExecuteAsync(new DropObjectCommand(dataset.Relation, SqlObjectKind.View));
        var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => Sources.GetRowsAsync(dataset, 10));
        Assert.Equal($"Cannot read rows because source_{source.Id}.orders does not exist.", gone.Message);

        // Then one is put in its place that lacks a registered column.
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = dataset.Relation,
            Definition = $"SELECT {Controller.Dialect.Quote(new SqlColumnName("order_id"))} FROM {Controller.Dialect.Quote(orders)}",
        }));
        var lacking = await Assert.ThrowsAsync<InvalidOperationException>(() => Sources.GetRowsAsync(dataset, 10));
        Assert.Equal(
            $"The rows of dataset 'orders' of data source '{source.Id}' could not be read. " +
            $"source_{source.Id}.orders has no column named 'amount'.",
            lacking.Message);
    }
    // Looking at a relation before it is registered

    [Fact]
    public async Task TheRowsOfARelationCanBeLookedAtWithoutRegisteringIt()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();

        var rows = await Databases.GetRelationRowsAsync(source, orders, 10);

        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], rows!.Columns.Select(column => column.Name.Name));
        Assert.Equal(2, rows.TotalRowCount);
        Assert.Equal([1L, 2L], rows.Rows.Select(row => Convert.ToInt64(row[0])));

        var last = await Databases.GetRelationRowsAsync(
            source, orders, 1, 0, [new SqlSort(new SqlColumnName("order_id"), Descending: true)]);
        Assert.Equal(2L, Convert.ToInt64(Assert.Single(last!.Rows)[0]));

        // Nothing was registered by looking.
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
    }

    [Fact]
    public async Task OnlyTheColumnsThatCouldBePartOfADatasetAreLookedAt()
    {
        var source = await CreateSourceAsync();
        var schema = Unique("landed");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var table = new SqlObjectName(schema, "shapes");
        await Engine.CreateTableWithUnsupportedColumnAsync(table);

        var rows = await Databases.GetRelationRowsAsync(source, table, 10);

        Assert.Equal(["id"], rows!.Columns.Select(column => column.Name.Name));
        Assert.Equal(1, rows.TotalRowCount);

        var unknown = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.GetRelationRowsAsync(source, table, 10, 0, [new SqlSort(new SqlColumnName("outline"))]));
        Assert.Equal($"{schema}.shapes has no column named 'outline' that can be read here.", unknown.Message);
    }

    [Fact]
    public async Task ARelationThatIsNotThereOrIsAbcDwsOwnIsNotLookedAt()
    {
        var source = await CreateSourceAsync();

        Assert.Null(await Databases.GetRelationRowsAsync(source, new SqlObjectName(Unique("landed"), "orders"), 10));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.GetRelationRowsAsync(source, new SqlObjectName("data_source_registry", "dataset"), 10));
    }

    // Registering several at once

    [Fact]
    public async Task SeveralRelationsAreRegisteredAtOnceUnderTheirNamesWithEveryColumnThatCanBeUsed()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();
        var shapes = new SqlObjectName(orders.Schema, "Shapes");
        await Engine.CreateTableWithUnsupportedColumnAsync(shapes);

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery((await Databases.PlanRegisterManyAsync(source.Id, [orders, shapes])).Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));

        await Databases.RegisterManyAsync(source.Id, [orders, shapes]);

        var datasets = await Sources.ListDatasetsAsync(source.Id);
        Assert.Equal(["orders", "shapes"], datasets.Select(dataset => dataset.Id));
        Assert.Equal([orders, shapes], datasets.Select(dataset => dataset.BackingRelation));
        Assert.Equal(
            ["order_id", "customer", "amount", "ordered_on"], datasets[0].Columns.Select(column => column.Name.Name));
        Assert.Equal(["id"], datasets[1].Columns.Select(column => column.Name.Name));
        Assert.Equal(2, (await Sources.GetRowsAsync(datasets[0], 10)).TotalRowCount);
        Assert.All(datasets, dataset => Assert.Empty(Sources.GetProblemsAsync(dataset).GetAwaiter().GetResult()));
    }

    [Fact]
    public async Task SeveralRelationsAreAllRegisteredOrNoneIs()
    {
        var (source, orders, _) = await RegisterOrdersAsync();
        var other = new SqlObjectName(orders.Schema, "customers");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(other)));

        // One of the two would get the ID of a dataset there is already.
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterManyAsync(source.Id, [other, orders]));

        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' is already registered.", taken.Message);
        Assert.Equal(["orders"], (await Sources.ListDatasetsAsync(source.Id)).Select(dataset => dataset.Id));
    }

    [Fact]
    public async Task SeveralRelationsNeedAnIdEachThatIsTheirOwn()
    {
        var source = await CreateSourceAsync();
        var orders = await CreateOrdersAsync();
        var elsewhere = new SqlObjectName(Unique("landed"), "Orders");
        var unnamed = new SqlObjectName(orders.Schema, new string('a', SourceDataset.MaxIdLength + 1));

        var none = await Assert.ThrowsAsync<ArgumentException>(() => Databases.RegisterManyAsync(source.Id, []));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterManyAsync(source.Id, [orders, orders]));
        var same = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterManyAsync(source.Id, [orders, elsewhere]));
        var tooLong = await Assert.ThrowsAsync<ArgumentException>(
            () => Databases.RegisterManyAsync(source.Id, [unnamed]));
        var noSource = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Databases.RegisterManyAsync(Unique("src"), [orders]));

        Assert.Equal("No table or view was given to register.", none.Message);
        Assert.Equal($"{orders.Schema}.orders is given more than once.", twice.Message);
        Assert.Equal(
            $"{orders.Schema}.orders and {elsewhere.Schema}.Orders would both get the ID 'orders'. Register one of " +
            "them on its own, with an ID you choose.",
            same.Message);
        Assert.Equal(
            $"{orders.Schema}.{unnamed.Name} cannot be registered with an ID made from its name. Register it on its " +
            "own, with an ID you choose.",
            tooLong.Message);
        Assert.EndsWith("does not exist.", noSource.Message);
        Assert.Empty(await Sources.ListDatasetsAsync(source.Id));
    }
}
