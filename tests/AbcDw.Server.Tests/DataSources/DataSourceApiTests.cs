using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Creating data sources, and registering and removing their datasets, through the API.</summary>
public sealed class DataSourceApiTests(ApiFixture api) : ApiTests(api)
{
    private static string[] Texts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]!.GetValue<string>()).ToArray();

    private static string[] Texts(JsonNode? array) => array!.AsArray().Select(item => item!.GetValue<string>()).ToArray();

    private async Task<string> CreateSourceAsync()
    {
        var id = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id }), HttpStatusCode.Created);
        return id;
    }

    /// <summary>A table of orders with two rows, in a schema of its own that stands for an outside system.</summary>
    private async Task<string> CreateOrdersAsync()
    {
        var schema = Unique("landed");
        var table = new SqlObjectName(schema, "orders");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40 },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("order_id")],
        }));
        await Api.Sql.ExecuteAsync(new InsertRowsCommand(
            table, [new("order_id"), new("customer"), new("amount")], [[1L, "acme", 10.5m], [2L, "globex", 20m]]));
        return schema;
    }

    private static object Orders(string schema, string id = "orders") => new
    {
        id,
        backingRelation = new { schema, name = "orders" },
        columns = new[] { "order_id", "amount" },
    };

    private async Task<(string Source, string Schema)> RegisterOrdersAsync()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateOrdersAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", Orders(schema)), HttpStatusCode.Created);
        return (source, schema);
    }

    // Data sources

    [Fact]
    public async Task CreatedSourceIsReturnedReadBackAndListed()
    {
        var id = Unique("erp");

        var response = await Client.PostAsJsonAsync("/api/data-sources", new { id });

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/data-sources/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(id, created["id"]!.GetValue<string>());
        Assert.Equal("ExistingRelations", created["type"]!.GetValue<string>());
        Assert.Equal($"source_{id}", created["schema"]!.GetValue<string>());
        Assert.Empty(created["datasets"]!.AsArray());

        var read = await GetAsync($"/api/data-sources/{id}");
        Assert.Equal(created.ToJsonString(), read.ToJsonString());

        var listed = (await GetAsync("/api/data-sources")).AsArray();
        var entry = listed.Single(each => each!["id"]!.GetValue<string>() == id)!;
        Assert.Equal(0, entry["datasetCount"]!.GetValue<int>());
        Assert.Empty(entry["datasets"]!.AsArray());
        Assert.Equal($"source_{id}", entry["schema"]!.GetValue<string>());
        Assert.Equal(Texts(listed, "id").Order(StringComparer.Ordinal), Texts(listed, "id"));
    }

    [Fact]
    public async Task CreatingASourceThatExistsIsAConflict()
    {
        var id = await CreateSourceAsync();

        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id }), HttpStatusCode.Conflict, "already exists");
    }

    [Theory]
    [InlineData("""{ "id": "ERP" }""")]
    [InlineData("""{ "id": "has space" }""")]
    [InlineData("""{ "id": "" }""")]
    [InlineData("""{ }""")]
    public async Task ASourceIdThatBreaksTheRulesIsABadRequest(string body)
    {
        var response = await Client.PostAsync(
            "/api/data-sources", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "lower-case");
    }

    [Fact]
    public async Task ASourceThatDoesNotExistIsNotFound()
    {
        var id = Unique("missing");

        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}"), HttpStatusCode.NotFound, id);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/data-sources/{id}"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{id}/relations"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{id}/datasets", Orders("landed")), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DroppingASourceCanBePreviewedAndThenRemovesIt()
    {
        var (source, _) = await RegisterOrdersAsync();
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/data-sources/{source}"), HttpStatusCode.Conflict, "still has 1 dataset");
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{source}/datasets/orders")).StatusCode);

        var preview = await ReadAsync(await Client.DeleteAsync($"/api/data-sources/{source}?preview=true"), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal($"Drop schema source_{source} if it exists", preview["steps"]![0]!["description"]!.GetValue<string>());
        await GetAsync($"/api/data-sources/{source}");

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{source}")).StatusCode);
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{source}"), HttpStatusCode.NotFound);
        Assert.False(await Api.Sql.QueryAsync(new SchemaExistsQuery($"source_{source}")));
    }

    // What can be registered

    [Fact]
    public async Task RelationsThatCanBeRegisteredAreListedWithoutTheOnesAbcDwKeepsForItself()
    {
        var (source, schema) = await RegisterOrdersAsync();

        var relations = (await GetAsync($"/api/data-sources/{source}/relations")).AsArray();

        var orders = relations.Single(each => each!["schema"]!.GetValue<string>() == schema)!;
        Assert.Equal("orders", orders["name"]!.GetValue<string>());
        Assert.Equal("Table", orders["kind"]!.GetValue<string>());
        Assert.DoesNotContain(relations, each => each!["schema"]!.GetValue<string>() is
            "reference" or "warehouse" or "transform" or "data_source_registry");
        Assert.DoesNotContain(relations, each => each!["schema"]!.GetValue<string>().StartsWith("source_"));
    }

    [Fact]
    public async Task ColumnsOfARelationAreReadWithTheKindEachWouldHave()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateOrdersAsync();

        var columns = (await GetAsync($"/api/data-sources/{source}/relations/{schema}/orders/columns")).AsArray();

        Assert.Equal(["order_id", "customer", "amount"], Texts(columns, "name"));
        Assert.Equal(["Int64", "String", "Decimal"], Texts(columns, "dataKind"));
        Assert.Equal([false, true, true], columns.Select(column => column!["isNullable"]!.GetValue<bool>()));

        // The size each would be registered with comes with its kind.
        Assert.Equal(40, columns[1]!["maxLength"]!.GetValue<int>());
        Assert.Equal(12, columns[2]!["precision"]!.GetValue<int>());
        Assert.Equal(2, columns[2]!["scale"]!.GetValue<int>());
        Assert.Null(columns[0]!["maxLength"]);
        Assert.Null(columns[0]!["precision"]);
        Assert.All(columns, column => Assert.Null(column!["unusable"]));
        Assert.All(columns, column => Assert.False(string.IsNullOrWhiteSpace(column!["typeName"]!.GetValue<string>())));
    }

    [Fact]
    public async Task AColumnThatCannotBePartOfADatasetSaysWhy()
    {
        var source = await CreateSourceAsync();
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync($"""CREATE TABLE "{schema}".shapes (id bigint, outline xml, "Unit Price" numeric)""");

        var columns = (await GetAsync($"/api/data-sources/{source}/relations/{schema}/shapes/columns")).AsArray();

        Assert.Equal("Int64", columns[0]!["dataKind"]!.GetValue<string>());
        Assert.Null(columns[1]!["dataKind"]);
        Assert.Null(columns[1]!["isNullable"]);
        Assert.Null(columns[1]!["maxLength"]);
        Assert.Equal("No data kind represents its type, xml.", columns[1]!["unusable"]!.GetValue<string>());
        Assert.Equal(
            "Its name has characters that a column name cannot have here.", columns[2]!["unusable"]!.GetValue<string>());
    }

    [Fact]
    public async Task ColumnsOfShapesAreRegisteredAndTheirShapesAreReadAsShapesAreWritten()
    {
        var source = await CreateSourceAsync();
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".stores (store_id integer PRIMARY KEY, position point, area geography, plan geometry);
            INSERT INTO "{schema}".stores VALUES
                (1, point(-122.33, 47.61), 'POLYGON((4 51,5 51,5 52,4 52,4 51))', 'SRID=28992;LINESTRING(0 0,3 4)'),
                (2, NULL, NULL, NULL);
            """);

        // One of PostgreSQL's own shapes is shown as the type it is and read as a flat shape.
        var columns = (await GetAsync($"/api/data-sources/{source}/relations/{schema}/stores/columns")).AsArray();
        Assert.Equal(
            ["store_id:int4:Int32", "position:point:Geometry", "area:geography:Geography", "plan:geometry:Geometry"],
            columns.Select(column => $"{column!["name"]}:{column["typeName"]}:{column["dataKind"]}"));

        await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{source}/datasets",
                new
                {
                    id = "stores",
                    backingRelation = new { schema, name = "stores" },
                    columns = new[] { "store_id", "position", "area", "plan" },
                }),
            HttpStatusCode.Created);
        var path = $"/api/data-sources/{source}/datasets/stores/rows";

        var rows = await GetAsync(path);
        Assert.Equal(["Int32", "Geometry", "Geography", "Geometry"], Texts(rows["columns"], "dataKind"));
        Assert.Equal(
            """[[1,"POINT (-122.33 47.61)","POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))","SRID=28992;LINESTRING (0 0, 3 4)"],[2,null,null,null]]""",
            rows["rows"]!.ToJsonString());
        Assert.Equal(rows["rows"]!.ToJsonString(), (await GetAsync($"/api/data-sources/{source}/relations/{schema}/stores/rows"))["rows"]!.ToJsonString());

        // A shape is there or it is not, and that is all that can be asked of it.
        Assert.Equal(1, (await GetAsync($"{path}?filter=area:IsNotNull"))["totalRowCount"]!.GetValue<long>());
        await ReadAsync(await Client.GetAsync($"{path}?sort=area"), HttpStatusCode.BadRequest);
        await ReadAsync(
            await Client.GetAsync($"{path}?filter=position:Equal:{Uri.EscapeDataString("POINT (1 2)")}"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task APointIsRegisteredAsAPlaceOnTheEarthWhenTheRequestSaysHowItIsRead()
    {
        var source = await CreateSourceAsync();
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".stores (store_id integer PRIMARY KEY, position point);
            INSERT INTO "{schema}".stores VALUES (1, point(51.9225, 4.47917));
            """);
        object Request(string id, object readings) => new
        {
            id,
            backingRelation = new { schema, name = "stores" },
            columns = new[] { "store_id", "position" },
            readings,
        };

        // The column says in which other ways it can be read.
        var columns = (await GetAsync($"/api/data-sources/{source}/relations/{schema}/stores/columns")).AsArray();
        Assert.Equal("[]", columns[0]!["readings"]!.ToJsonString());
        Assert.Equal("""["OnTheEarth","OnTheEarthLatitudeFirst"]""", columns[1]!["readings"]!.ToJsonString());

        // A column that offers no other way is read as it is, and a way that is none is refused.
        var asItIs = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", Request("stores", new { store_id = "OnTheEarth" })),
            HttpStatusCode.BadRequest);
        Assert.Equal(
            $"Column 'store_id' of {schema}.stores cannot be read as a place on the earth, longitude first. It is read as " +
            "what it is and in no other way.",
            asItIs["detail"]!.GetValue<string>());
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", Request("stores", new { position = "Sideways" })),
            HttpStatusCode.BadRequest);

        var registered = await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{source}/datasets", Request("stores", new { position = "OnTheEarthLatitudeFirst" })),
            HttpStatusCode.Created);

        Assert.Equal(["Int32", "Geography"], Texts(registered["columns"], "dataKind"));
        Assert.Null(registered["columns"]![0]!["reading"]);
        Assert.Equal("OnTheEarthLatitudeFirst", registered["columns"]![1]!["reading"]!.GetValue<string>());
        Assert.Empty(registered["problems"]!.AsArray());
        Assert.Equal(
            """[[1,"POINT (4.47917 51.9225)"]]""",
            (await GetAsync($"/api/data-sources/{source}/datasets/stores/rows"))["rows"]!.ToJsonString());
    }

    [Fact]
    public async Task ColumnsOfARelationThatIsMissingOrKeptByAbcDwAreNotRead()
    {
        var source = await CreateSourceAsync();

        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/{Unique("landed")}/orders/columns"),
            HttpStatusCode.NotFound,
            "There is no table or view");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/data_source_registry/dataset/columns"),
            HttpStatusCode.BadRequest,
            "keeps for itself");
    }

    /// <summary>Customers, and orders that refer to them and are held to a condition, with an index of their own.</summary>
    private async Task<string> CreateCustomersAndOrdersAsync()
    {
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".customers (customer_id integer CONSTRAINT customers_pkey PRIMARY KEY);
            CREATE TABLE "{schema}".orders (
                order_id bigint CONSTRAINT orders_pkey PRIMARY KEY,
                customer_id integer NOT NULL
                    CONSTRAINT orders_customer_fkey REFERENCES "{schema}".customers ON DELETE CASCADE,
                status text NOT NULL CONSTRAINT orders_status_check CHECK (status <> ''));
            CREATE INDEX ix_orders_open ON "{schema}".orders (customer_id DESC, order_id) INCLUDE (status) WHERE status = 'open';
            CREATE VIEW "{schema}".open_orders AS SELECT order_id FROM "{schema}".orders WHERE status = 'open';
            """);
        return schema;
    }

    [Fact]
    public async Task ConstraintsOfARelationAreReadAsTheDatabaseHasThem()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateCustomersAndOrdersAsync();

        var constraints = (await GetAsync($"/api/data-sources/{source}/relations/{schema}/orders/constraints")).AsArray();

        Assert.Equal(["orders_customer_fkey", "orders_pkey", "orders_status_check"], Texts(constraints, "name"));
        Assert.Equal(["ForeignKey", "PrimaryKey", "Check"], Texts(constraints, "kind"));
        Assert.Equal(
            [
                $"FOREIGN KEY (customer_id) REFERENCES {schema}.customers(customer_id) ON DELETE CASCADE",
                "PRIMARY KEY (order_id)",
                "CHECK (status <> ''::text)",
            ],
            Texts(constraints, "definition"));
        Assert.Equal(["customer_id"], Texts(constraints[0]!["columns"]));
        Assert.Equal(["order_id"], Texts(constraints[1]!["columns"]));
        Assert.Equal(["status"], Texts(constraints[2]!["columns"]));
        Assert.All(constraints, constraint => Assert.True(constraint!["isValidated"]!.GetValue<bool>()));

        // Only a foreign key refers to another relation.
        Assert.Equal(schema, constraints[0]!["referencedRelation"]!["schema"]!.GetValue<string>());
        Assert.Equal("customers", constraints[0]!["referencedRelation"]!["name"]!.GetValue<string>());
        Assert.Equal(["customer_id"], Texts(constraints[0]!["referencedColumns"]));
        Assert.Null(constraints[1]!["referencedRelation"]);
        Assert.Empty(constraints[1]!["referencedColumns"]!.AsArray());
    }

    [Fact]
    public async Task TheDiagramOfASourceHasItsDatasetsTheirKeysAndWhatTheyReferToThatIsNotRegistered()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateCustomersAndOrdersAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", new
            {
                id = "orders",
                backingRelation = new { schema, name = "orders" },
                columns = new[] { "order_id", "customer_id" },
            }),
            HttpStatusCode.Created);

        var diagram = await GetAsync($"/api/data-sources/{source}/diagram");

        // The dataset, with the columns it was registered with.
        var dataset = Assert.Single(diagram["datasets"]!.AsArray())!;
        Assert.Equal("orders", dataset["id"]!.GetValue<string>());
        Assert.Equal(schema, dataset["backingRelation"]!["schema"]!.GetValue<string>());
        Assert.Equal(["order_id", "customer_id"], Texts(dataset["columns"], "name"));
        Assert.Equal(["Int64", "Int32"], Texts(dataset["columns"], "dataKind"));

        // The customers its foreign key refers to are not registered, and are there with their columns.
        var other = Assert.Single(diagram["otherRelations"]!.AsArray())!;
        Assert.Equal("customers", other["relation"]!["name"]!.GetValue<string>());
        Assert.Equal(["customer_id"], Texts(other["columns"], "name"));

        // The keys of both, without the check, which is no key.
        var keys = diagram["keys"]!.AsArray();
        Assert.Equal(["customers", "orders"], keys.Select(relation => relation!["relation"]!["name"]!.GetValue<string>()));
        Assert.Equal(["customers_pkey"], Texts(keys[0]!["keys"], "name"));
        Assert.Equal(["orders_customer_fkey", "orders_pkey"], Texts(keys[1]!["keys"], "name"));
        Assert.Equal("customers", keys[1]!["keys"]![0]!["referencedRelation"]!["name"]!.GetValue<string>());
        Assert.Null(diagram["keysError"]);

        // Registered too, the customers are a dataset and no longer another relation.
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", new
            {
                id = "customers",
                backingRelation = new { schema, name = "customers" },
                columns = new[] { "customer_id" },
            }),
            HttpStatusCode.Created);
        diagram = await GetAsync($"/api/data-sources/{source}/diagram");
        Assert.Equal(["customers", "orders"], Texts(diagram["datasets"], "id"));
        Assert.Empty(diagram["otherRelations"]!.AsArray());
        Assert.Equal(2, diagram["keys"]!.AsArray().Count);
    }

    [Fact]
    public async Task ASourceWithoutDatasetsHasAnEmptyDiagramAndOneThatIsNotThereHasNone()
    {
        var source = await CreateSourceAsync();

        var diagram = await GetAsync($"/api/data-sources/{source}/diagram");

        Assert.Empty(diagram["datasets"]!.AsArray());
        Assert.Empty(diagram["keys"]!.AsArray());
        Assert.Empty(diagram["otherRelations"]!.AsArray());
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{Unique("nothing")}/diagram"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task IndexesOfARelationAreReadAsTheDatabaseHasThem()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateCustomersAndOrdersAsync();

        var indexes = (await GetAsync($"/api/data-sources/{source}/relations/{schema}/orders/indexes")).AsArray();

        Assert.Equal(["ix_orders_open", "orders_pkey"], Texts(indexes, "name"));
        Assert.Equal(["btree", "btree"], Texts(indexes, "method"));
        Assert.Equal([false, true], indexes.Select(index => index!["isUnique"]!.GetValue<bool>()));

        var open = indexes[0]!;
        Assert.Equal(["customer_id", "order_id"], Texts(open["keyColumns"], "expression"));
        Assert.Equal([true, false], open["keyColumns"]!.AsArray().Select(column => column!["isDescending"]!.GetValue<bool>()));
        Assert.Equal(["status"], Texts(open["includedColumns"]));
        Assert.Equal("status = 'open'::text", open["filter"]!.GetValue<string>());
        Assert.Null(open["constraint"]);

        // The index of the key says which constraint it is there for.
        Assert.Equal("orders_pkey", indexes[1]!["constraint"]!.GetValue<string>());
        Assert.Null(indexes[1]!["filter"]);
        Assert.Empty(indexes[1]!["includedColumns"]!.AsArray());
    }

    [Fact]
    public async Task WhatIsBehindADatasetIsReadByTheRelationItReadsAndAViewHasNone()
    {
        var (source, schema) = await RegisterOrdersAsync();
        var views = await CreateCustomersAndOrdersAsync();

        // The dataset says which relation supplies its rows, and that relation is asked.
        var backing = (await GetAsync($"/api/data-sources/{source}/datasets/orders"))["backingRelation"]!;
        var of = $"/api/data-sources/{source}/relations/{backing["schema"]!.GetValue<string>()}/{backing["name"]!.GetValue<string>()}";
        var constraints = (await GetAsync($"{of}/constraints")).AsArray();
        var indexes = (await GetAsync($"{of}/indexes")).AsArray();

        Assert.Equal(schema, backing["schema"]!.GetValue<string>());
        Assert.Equal(["PrimaryKey"], Texts(constraints, "kind"));
        Assert.Equal(["order_id"], Texts(constraints[0]!["columns"]));
        Assert.Equal(Texts(constraints, "name"), Texts(indexes, "constraint"));

        // A view is there and has none of its own, which is an empty list and no error.
        Assert.Empty((await GetAsync($"/api/data-sources/{source}/relations/{views}/open_orders/constraints")).AsArray());
        Assert.Empty((await GetAsync($"/api/data-sources/{source}/relations/{views}/open_orders/indexes")).AsArray());
    }

    [Theory]
    [InlineData("constraints")]
    [InlineData("indexes")]
    public async Task ConstraintsAndIndexesOfARelationThatIsMissingKeptByAbcDwOrUnwritableAreNotRead(string what)
    {
        var source = await CreateSourceAsync();

        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/{Unique("landed")}/orders/{what}"),
            HttpStatusCode.NotFound,
            "There is no table or view");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/data_source_registry/dataset/{what}"),
            HttpStatusCode.BadRequest,
            "keeps for itself");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/landed/order%20lines/{what}"),
            HttpStatusCode.BadRequest,
            "The name 'order lines' must be 1 to 128 characters");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{Unique("none")}/relations/landed/orders/{what}"),
            HttpStatusCode.NotFound,
            "does not exist");
    }

    // Datasets

    [Fact]
    public async Task ATableThatIsADatasetAlreadyIsAConflictInThePreviewToo()
    {
        var (source, schema) = await RegisterOrdersAsync();
        var group = await CreateSourceAsync();

        foreach (var query in new[] { "?preview=true", "" })
        {
            await AssertProblemAsync(
                await Client.PostAsJsonAsync($"/api/data-sources/{group}/datasets{query}", Orders(schema, "again")),
                HttpStatusCode.Conflict,
                $"{schema}.orders is already registered as dataset 'orders' of data source '{source}'.");
        }
    }

    [Fact]
    public async Task ARegisteredDatasetIsReturnedReadBackAndListedWithItsSource()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateOrdersAsync();

        var response = await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", Orders(schema, "sales_orders"));

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/data-sources/{source}/datasets/sales_orders", response.Headers.Location?.OriginalString);
        Assert.Equal(source, created["sourceId"]!.GetValue<string>());
        Assert.Equal("sales_orders", created["id"]!.GetValue<string>());
        Assert.Equal($"source_{source}", created["relation"]!["schema"]!.GetValue<string>());
        Assert.Equal("sales_orders", created["relation"]!["name"]!.GetValue<string>());
        Assert.Equal(schema, created["backingRelation"]!["schema"]!.GetValue<string>());
        Assert.Equal("orders", created["backingRelation"]!["name"]!.GetValue<string>());
        // Each column has the name it has in the relation, and nothing says another.
        Assert.Equal(["order_id", "amount"], Texts(created["columns"], "name"));
        Assert.All(created["columns"]!.AsArray(), column => Assert.Null(column!["backingColumn"]));
        Assert.Equal(["Int64", "Decimal"], Texts(created["columns"], "dataKind"));
        Assert.Equal(12, created["columns"]![1]!["precision"]!.GetValue<int>());
        Assert.Equal(2, created["columns"]![1]!["scale"]!.GetValue<int>());
        Assert.Empty(created["problems"]!.AsArray());

        var read = await GetAsync($"/api/data-sources/{source}/datasets/sales_orders");
        Assert.Equal(created.ToJsonString(), read.ToJsonString());

        var listed = (await GetAsync($"/api/data-sources/{source}"))["datasets"]!.AsArray();
        Assert.Equal(["sales_orders"], Texts(listed, "id"));
        Assert.Equal(2, listed[0]!["columnCount"]!.GetValue<int>());
        Assert.Equal("orders", listed[0]!["backingRelation"]!["name"]!.GetValue<string>());
        var summary = (await GetAsync("/api/data-sources")).AsArray().Single(each => each!["id"]!.GetValue<string>() == source)!;
        Assert.Equal(1, summary["datasetCount"]!.GetValue<int>());
        var named = Assert.Single(summary["datasets"]!.AsArray())!;
        Assert.Equal("sales_orders", named["id"]!.GetValue<string>());
        Assert.Equal(created["backingRelation"]!.ToJsonString(), named["backingRelation"]!.ToJsonString());

        // The dataset is a view over the rows where they are.
        var rows = await Api.Sql.QueryAsync(new GetRowsQuery(new($"source_{source}", "sales_orders"), 10));
        Assert.Equal(["order_id", "amount"], rows.Columns.Select(column => column.Name.Name));
        Assert.Equal(2, rows.TotalRowCount);
    }

    [Fact]
    public async Task PreviewOfRegisteringShowsTheRecordAndTheViewAndRegistersNothing()
    {
        var source = await CreateSourceAsync();
        var schema = await CreateOrdersAsync();

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets?preview=true", Orders(schema)),
            HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Insert 1 row into table data_source_registry.dataset",
                "Insert 2 rows into table data_source_registry.dataset_column",
                $"Create schema source_{source} if it does not exist",
                $"Let role abcdw_consumer read what schema source_{source} holds",
                $"Create or replace view source_{source}.orders",
            ],
            Texts(preview["steps"], "description"));
        Assert.Contains(
            preview["steps"]![4]!["statements"]!.AsArray(),
            sql => sql!.GetValue<string>().Contains($"""SELECT "order_id", "amount" FROM "{schema}"."orders" """.Trim()));
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{source}/datasets/orders"), HttpStatusCode.NotFound);
        Assert.False(await Api.Sql.QueryAsync(new SchemaExistsQuery($"source_{source}")));
    }

    [Theory]
    [InlineData("""{ "id": "orders", "columns": ["order_id"] }""", HttpStatusCode.BadRequest, "was not given")]
    [InlineData("""{ "id": "Orders", "backingRelation": RELATION, "columns": ["order_id"] }""", HttpStatusCode.BadRequest, "lower-case")]
    [InlineData("""{ "backingRelation": RELATION, "columns": ["order_id"] }""", HttpStatusCode.BadRequest, "lower-case")]
    [InlineData("""{ "id": "orders", "backingRelation": RELATION, "columns": [] }""", HttpStatusCode.BadRequest, "has no columns")]
    [InlineData("""{ "id": "orders", "backingRelation": RELATION }""", HttpStatusCode.BadRequest, "has no columns")]
    [InlineData("""{ "id": "orders", "backingRelation": RELATION, "columns": ["total"] }""", HttpStatusCode.BadRequest, "has no column named 'total'")]
    [InlineData("""{ "id": "orders", "backingRelation": RELATION, "columns": ["order_id", "amount", "order_id"] }""", HttpStatusCode.BadRequest, "more than once")]
    [InlineData("""{ "id": "orders", "backingRelation": RELATION, "columns": ["Order_Id"] }""", HttpStatusCode.BadRequest, "has no column named 'Order_Id'")]
    [InlineData("""{ "id": "orders", "backingRelation": RELATION, "columns": [{ "name": "id", "backingColumn": "order_id" }] }""", HttpStatusCode.BadRequest, null)]
    [InlineData("""{ "id": "orders", "backingRelation": { "schema": "nowhere", "name": "orders" }, "columns": ["order_id"] }""", HttpStatusCode.Conflict, "There is no table or view nowhere.orders")]
    [InlineData("""{ "id": "orders", "backingRelation": { "schema": "data_source_registry", "name": "dataset" }, "columns": ["id"] }""", HttpStatusCode.BadRequest, "keeps for itself")]
    [InlineData("""{ "id": "orders", "backingRelation": { "schema": "landed" }, "columns": ["order_id"] }""", HttpStatusCode.BadRequest, null)]
    public async Task ADatasetThatBreaksARuleIsRefusedAndNotRegistered(string body, HttpStatusCode status, string? detailContains)
    {
        var source = await CreateSourceAsync();
        var schema = await CreateOrdersAsync();
        var json = body.Replace("RELATION", $$"""{ "schema": "{{schema}}", "name": "orders" }""");

        foreach (var path in new[] { $"/api/data-sources/{source}/datasets?preview=true", $"/api/data-sources/{source}/datasets" })
        {
            var response = await Client.PostAsync(path, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

            await AssertProblemAsync(response, status, detailContains);
        }

        Assert.Empty((await GetAsync($"/api/data-sources/{source}"))["datasets"]!.AsArray());
    }

    [Fact]
    public async Task RegisteringADatasetTwiceIsAConflict()
    {
        var (source, schema) = await RegisterOrdersAsync();

        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", Orders(schema)),
            HttpStatusCode.Conflict,
            "is already registered");
    }

    [Fact]
    public async Task RemovingADatasetCanBePreviewedAndThenDropsItsViewOnly()
    {
        var (source, schema) = await RegisterOrdersAsync();
        var view = new SqlObjectName($"source_{source}", "orders");

        var preview = await ReadAsync(
            await Client.DeleteAsync($"/api/data-sources/{source}/datasets/orders?preview=true"), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal($"Drop view source_{source}.orders if it exists", preview["steps"]![0]!["description"]!.GetValue<string>());
        Assert.True(await Api.Sql.QueryAsync(new ObjectExistsQuery(view, SqlObjectKind.View)));

        var response = await Client.DeleteAsync($"/api/data-sources/{source}/datasets/orders");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await AssertProblemAsync(await Client.GetAsync($"/api/data-sources/{source}/datasets/orders"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/data-sources/{source}/datasets/orders"), HttpStatusCode.NotFound);
        Assert.False(await Api.Sql.QueryAsync(new ObjectExistsQuery(view, SqlObjectKind.View)));
        Assert.Equal(2, (await Api.Sql.QueryAsync(new GetRowsQuery(new(schema, "orders"), 10))).TotalRowCount);
    }

    [Fact]
    public async Task ADatasetThatAViewReadsCannotBeRemoved()
    {
        var (source, _) = await RegisterOrdersAsync();
        var reader = new SqlObjectName("transform", Unique("v_input_orders"));
        await Api.Sql.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = reader,
            Definition = $"SELECT order_id FROM source_{source}.orders",
        }));

        foreach (var path in new[] { $"/api/data-sources/{source}/datasets/orders?preview=true", $"/api/data-sources/{source}/datasets/orders" })
        {
            await AssertProblemAsync(
                await Client.DeleteAsync(path), HttpStatusCode.Conflict, $"view transform.{reader.Name} reads it");
        }

        await GetAsync($"/api/data-sources/{source}/datasets/orders");
    }

    [Fact]
    public async Task ADatasetWhoseViewIsGoneSaysSo()
    {
        var (source, _) = await RegisterOrdersAsync();
        await Api.Sql.ExecuteAsync(new DropObjectCommand(new($"source_{source}", "orders"), SqlObjectKind.View));

        var dataset = await GetAsync($"/api/data-sources/{source}/datasets/orders");

        Assert.Equal(
            [$"Its view, source_{source}.orders, is missing."],
            dataset["problems"]!.AsArray().Select(problem => problem!.GetValue<string>()));
    }

    // A database that is not set up

    [Fact]
    public async Task EveryEndpointSaysTheDatabaseIsNotSetUpUntilItIs()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        foreach (var response in new[]
        {
            await own.Client.GetAsync("/api/data-sources"),
            await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "erp" }),
            await own.Client.GetAsync("/api/data-sources/erp"),
            await own.Client.GetAsync("/api/data-sources/erp/relations"),
            await own.Client.GetAsync("/api/data-sources/erp/datasets/orders"),
        })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
            Assert.Equal("The database is not set up", problem["title"]!.GetValue<string>());
            Assert.Equal(
                "The database is not set up for this yet: table 'data_source_registry.connection' is missing. " +
                "It is created when the database is set up. That is done on the Administration page.",
                problem["detail"]!.GetValue<string>());
        }

        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/data-sources", new { id = "erp" }), HttpStatusCode.Created);
        Assert.Equal(["erp"], Texts(await ReadAsync(await own.Client.GetAsync("/api/data-sources"), HttpStatusCode.OK), "id"));
    }
}
