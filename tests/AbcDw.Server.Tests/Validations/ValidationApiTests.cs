using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The validations of a transformation through the API: looking at SQL, adding, changing,
/// removing, and checking a validation, reading the rows that fail it, and what a refresh
/// says of them.
/// </summary>
/// <remarks>
/// <para>
/// Changing and checking a validation shares the lock that a refresh run holds, and the tests
/// of transformations refresh in the shared database. So each test here has an API over a
/// database of its own, where nothing else refreshes.
/// </para>
/// <para>
/// A transformation is given a validation when it is registered, number 1. Unless a test is
/// about that one, it is removed first, so that what the test finds is of the validations it
/// adds, the first of which is number 2.
/// </para>
/// </remarks>
public sealed class ValidationApiTests(ApiFixture api) : ApiTests(api)
{
    private const string NoUser = ApiFixture.UserName;

    private const string Validations = "/api/transformations/sales/validations";

    private const string NoAmount = "SELECT order_id, customer FROM warehouse.sales WHERE amount IS NULL";

    private static readonly SqlColumnName[] OrderColumns = [new("order_id"), new("customer"), new("amount")];

    /// <summary>
    /// An API over a database of its own that is set up and has a transformation <c>sales</c>
    /// over the dataset <c>source_erp.orders</c> of three orders: one of 10.50, one of 20, and
    /// one without an amount.
    /// </summary>
    /// <param name="loaded">
    /// True to put the three orders in the table of the transformation, as a refresh would
    /// have left them. False to leave the table empty until the transformation is refreshed.
    /// </param>
    /// <param name="given">
    /// True to leave the transformation the validation it was given when it was registered.
    /// False to remove it, so that the transformation has no validations.
    /// </param>
    private async Task<TestApi> StartApiWithSalesAsync(bool loaded = true, bool given = false)
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        try
        {
            await new AbcDwDatabase(own.Sql).SetUpAsync();
            var databases = new DatabaseSourceController(own.Sql);
            await databases.CreateAsync(new DataSource { Id = "erp" });
            var orders = new SqlObjectName("landed", "orders");
            await own.Sql.ExecuteAsync(new CreateSchemaCommand(orders.Schema));
            await own.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
            {
                Name = orders,
                Columns =
                [
                    new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                    new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40, IsNullable = false },
                    new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                ],
                KeyColumns = [new("order_id")],
            }));
            object?[][] rows = [[1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", null]];
            await own.Sql.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, rows));
            await databases.RegisterAsync("erp", "orders", orders, OrderColumns);
            await ReadAsync(
                await own.Client.PostAsJsonAsync("/api/transformations", new
                {
                    id = "sales",
                    sql = "SELECT order_id, customer, amount FROM source_erp.orders",
                    columns = new object[]
                    {
                        new { name = "order_id", dataKind = "Int64" },
                        new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
                        new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
                    },
                    mergeKeyColumns = new[] { "order_id" },
                }),
                HttpStatusCode.Created);
            if (loaded)
            {
                await own.Sql.ExecuteAsync(new InsertRowsCommand(
                    DataTransformationInternalDefinition.OutputTableOf("sales"), OrderColumns, rows));
            }

            if (!given)
            {
                Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Validations}/1")).StatusCode);
            }

            return own;
        }
        catch
        {
            await own.DisposeAsync();
            throw;
        }
    }

    private static object Validation(
        string name, string sql, string? severity = null, string? description = null, string? level = null) =>
        new { name, description, severity, sql, level };

    private static async Task<JsonNode> AddAsync(HttpClient client, string name, string sql, string? severity = null) =>
        await ReadAsync(await client.PostAsJsonAsync(Validations, Validation(name, sql, severity)), HttpStatusCode.Created);

    private static async Task<JsonNode> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync(path), HttpStatusCode.OK);

    private static async Task<JsonNode> PostAsync(HttpClient client, string path, HttpStatusCode expected = HttpStatusCode.OK) =>
        await ReadAsync(await client.PostAsync(path, null), expected);

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    private static string[] Names(JsonNode? array) => array!.AsArray().Select(each => Text(each!["name"])).ToArray();

    private static string Detail(JsonNode problem) => Text(problem["detail"]);

    /// <summary>What a summary says: its status, then how many there are, passed, warn, are in error, and are not checked.</summary>
    private static (string? Status, int Total, int Passed, int Warnings, int Errors, int NotChecked) Summary(JsonNode? summary) => (
        summary!["status"]?.GetValue<string>(),
        summary["total"]!.GetValue<int>(),
        summary["passed"]!.GetValue<int>(),
        summary["warnings"]!.GetValue<int>(),
        summary["errors"]!.GetValue<int>(),
        summary["notChecked"]!.GetValue<int>());

    [Fact]
    public async Task AValidationIsLookedAtPreviewedAddedCheckedAndRead()
    {
        await using var own = await StartApiWithSalesAsync();
        var client = own.Client;

        // Looking at SQL before anything is saved.
        var inspection = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect", new { sql = NoAmount }), HttpStatusCode.OK);
        var withoutId = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect", new { sql = "SELECT customer FROM warehouse.sales" }),
            HttpStatusCode.Conflict);
        var outsideSql = "SELECT order_id FROM landed.orders";
        var outside = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect", new { sql = outsideSql }), HttpStatusCode.Conflict);
        var faultySql = "SELECT order_id, no_such_column FROM warehouse.sales";
        var faulty = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect", new { sql = faultySql }), HttpStatusCode.Conflict);
        var looked = await ReadAsync(
            await client.PostAsJsonAsync(
                $"{Validations}/inspect/rows?limit=1",
                new { sql = "SELECT order_id FROM warehouse.sales WHERE amount IS NULL OR amount > 15" }),
            HttpStatusCode.OK);
        var preview = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}?preview=true", Validation("Every order has an amount", NoAmount)),
            HttpStatusCode.OK);
        var none = await GetAsync(client, Validations);

        Assert.Equal(["order_id", "customer"], Names(inspection["columns"]));
        var reads = Assert.Single(inspection["reads"]!.AsArray())!;
        Assert.Equal(("Transformation", "sales"), (Text(reads["kind"]), Text(reads["id"])));
        Assert.Contains("must return its merge key column, order_id", Detail(withoutId));

        // What a validation may not read, and SQL the database cannot read, are answered with the place of the fault.
        Assert.StartsWith("The validation reads landed.orders, which is not a registered dataset", Detail(outside));
        Assert.Equal(
            "landed.orders", outsideSql.Substring(outside["position"]!.GetValue<int>(), outside["length"]!.GetValue<int>()));
        Assert.Equal(
            "no_such_column", faultySql.Substring(faulty["position"]!.GetValue<int>(), faulty["length"]!.GetValue<int>()));

        // The rows that fail now, without anything being kept.
        Assert.Equal(2, looked["totalRowCount"]!.GetValue<long>());
        Assert.Single(looked["rows"]!.AsArray());
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Share lock abcdw_refresh until the batch ends",
                "Insert 1 row into table validation_registry.validation",
                "Insert 1 row into table validation_registry.validation_change",
                "Create or replace procedure transform.up_create_sales",
                "Create or replace procedure transform.up_delete_sales",
                "Create or replace view validation.sales__r0002",
            ],
            preview["steps"]!.AsArray().Select(step => Text(step!["description"])));
        Assert.Empty(none["items"]!.AsArray());
        Assert.Equal((null, 0, 0, 0, 0, 0), Summary(none["summary"]));

        // Adding gives it the next number, and does not check it.
        var response = await client.PostAsJsonAsync(
            Validations, Validation("Every order has an amount", NoAmount, description: "An order without one cannot be invoiced."));
        var created = await ReadAsync(response, HttpStatusCode.Created);
        var read = await GetAsync(client, $"{Validations}/2");
        var listed = await GetAsync(client, Validations);

        Assert.EndsWith($"{Validations}/2", response.Headers.Location!.ToString());
        Assert.Equal(
            ("sales", 2, "Every order has an amount", "An order without one cannot be invoiced.", NoAmount, 1),
            (Text(created["transformationId"]), created["number"]!.GetValue<int>(), Text(created["name"]),
                Text(created["description"]), Text(created["sql"]), created["revision"]!.GetValue<int>()));
        Assert.Equal(("Row", "Error"), (Text(created["level"]), Text(created["severity"])));
        Assert.Equal(("validation", "sales__r0002"), (Text(created["view"]!["schema"]), Text(created["view"]!["name"])));
        Assert.Equal((NoUser, NoUser), (Text(created["createdBy"]), Text(created["changedBy"])));
        Assert.Null(created["removedAt"]);
        Assert.Null(created["check"]);
        Assert.Equal(["order_id", "customer"], Names(created["columns"]));
        Assert.Equal("Transformation", Text(Assert.Single(created["reads"]!.AsArray())!["kind"]));
        Assert.Empty(created["problems"]!.AsArray());
        Assert.Equal(created.ToJsonString(), read.ToJsonString());

        // The list says what each is called and how it stands, without its SQL.
        var item = Assert.Single(listed["items"]!.AsArray())!;
        Assert.Equal((2, "Every order has an amount", "Error"), (item["number"]!.GetValue<int>(), Text(item["name"]), Text(item["severity"])));
        Assert.Null(item["check"]);
        Assert.Null(item["sql"]);
        Assert.Equal((null, 1, 0, 0, 0, 1), Summary(listed["summary"]));

        // A check counts the rows that fail, and says who asked.
        var check = await PostAsync(client, $"{Validations}/2/check");
        var checkedList = await GetAsync(client, Validations);
        var transformation = await GetAsync(client, "/api/transformations/sales");
        var transformations = await GetAsync(client, "/api/transformations");

        Assert.Equal(("Failed", 1L, NoUser), (Text(check["outcome"]), check["failingRows"]!.GetValue<long>(), Text(check["checkedBy"])));
        Assert.Null(check["executionId"]);
        Assert.Null(check["reason"]);
        Assert.Equal(Text(check["id"]), Text(checkedList["items"]![0]!["check"]!["id"]));
        Assert.Equal(("Invalid", 1, 0, 0, 1, 0), Summary(checkedList["summary"]));

        // The transformation says how its validations stand, by itself and in the list.
        Assert.Equal(("Invalid", 1, 0, 0, 1, 0), Summary(transformation["validations"]));
        Assert.Equal(("Invalid", 1, 0, 0, 1, 0), Summary(Assert.Single(transformations.AsArray())!["validations"]));

        // The rows that fail, and the checks that were made.
        var rows = await GetAsync(client, $"{Validations}/2/rows");
        var checks = await GetAsync(client, $"{Validations}/2/checks");
        Assert.Equal(1, rows["totalRowCount"]!.GetValue<long>());
        Assert.Equal(["order_id", "customer"], Names(rows["columns"]));
        Assert.Equal(["3"], Column(rows, "order_id"));
        Assert.Equal(1, checks["totalCount"]!.GetValue<long>());
        Assert.Equal(Text(check["id"]), Text(checks["items"]![0]!["id"]));

        // What is not there, and what cannot be a validation.
        await AssertProblemAsync(
            await client.GetAsync("/api/transformations/missing/validations"), HttpStatusCode.NotFound, "There is no transformation 'missing'.");
        await AssertProblemAsync(
            await client.GetAsync($"{Validations}/7"), HttpStatusCode.NotFound, "Transformation 'sales' has no validation 7.");
        await AssertProblemAsync(await client.PostAsync($"{Validations}/7/check", null), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.GetAsync($"{Validations}/7/rows"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.GetAsync($"{Validations}/seven"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Validations, new { sql = NoAmount }), HttpStatusCode.BadRequest, "A validation needs a name");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Validations, Validation("No customer", "SELECT customer FROM warehouse.sales")),
            HttpStatusCode.Conflict,
            "must return its merge key column");
        Assert.Single((await GetAsync(client, Validations))["items"]!.AsArray());
    }

    [Fact]
    public async Task AValidationIsChangedAndRemoved()
    {
        await using var own = await StartApiWithSalesAsync();
        var client = own.Client;
        await AddAsync(client, "Every order has an amount", NoAmount);
        var found = await PostAsync(client, $"{Validations}/2/check");

        // How much it matters and what it is called change nothing about what was found.
        var warned = await ReadAsync(
            await client.PutAsJsonAsync($"{Validations}/2", Validation("An amount is worth having", NoAmount, "Warning")),
            HttpStatusCode.OK);
        var asWarning = await GetAsync(client, Validations);

        Assert.Equal(
            ("An amount is worth having", "Warning", 1),
            (Text(warned["name"]), Text(warned["severity"]), warned["revision"]!.GetValue<int>()));
        Assert.Equal(Text(found["id"]), Text(warned["check"]!["id"]));
        Assert.Equal(("Warnings", 1, 0, 1, 0, 0), Summary(asWarning["summary"]));

        // Other SQL makes a revision, and what was found no longer holds. A request that does not say is an error again.
        var over15 = "SELECT order_id FROM warehouse.sales WHERE amount > 15";
        var preview = await ReadAsync(
            await client.PutAsJsonAsync($"{Validations}/2?preview=true", Validation("No order over 15", over15)), HttpStatusCode.OK);
        var changed = await ReadAsync(
            await client.PutAsJsonAsync($"{Validations}/2", Validation("No order over 15", over15)), HttpStatusCode.OK);
        var afterChange = await GetAsync(client, Validations);
        var refused = await client.PutAsJsonAsync(
            $"{Validations}/2", Validation("No customer", "SELECT customer FROM warehouse.sales"));

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(("No order over 15", "Error", 2, over15), (
            Text(changed["name"]), Text(changed["severity"]), changed["revision"]!.GetValue<int>(), Text(changed["sql"])));
        Assert.Null(changed["check"]);
        Assert.Equal(["order_id"], Names(changed["columns"]));
        Assert.Equal((null, 1, 0, 0, 0, 1), Summary(afterChange["summary"]));
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "must return its merge key column");
        Assert.Equal(2, (await GetAsync(client, $"{Validations}/2"))["revision"]!.GetValue<int>());

        // Removing drops its view and keeps its record.
        var removal = await ReadAsync(await client.DeleteAsync($"{Validations}/2?preview=true"), HttpStatusCode.OK);
        var removed = await client.DeleteAsync($"{Validations}/2");
        var listed = await GetAsync(client, Validations);
        var withRemoved = await GetAsync(client, $"{Validations}?removed=true");
        var read = await GetAsync(client, $"{Validations}/2");

        Assert.True(removal["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains("Drop view validation.sales__r0002 if it exists", removal["steps"]!.AsArray().Select(step => Text(step!["description"])));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty(listed["items"]!.AsArray());
        Assert.Equal((null, 0, 0, 0, 0, 0), Summary(listed["summary"]));
        Assert.Equal([1, 2], withRemoved["items"]!.AsArray().Select(each => each!["number"]!.GetValue<int>()));
        Assert.All(withRemoved["items"]!.AsArray(), each => Assert.NotNull(each!["removedAt"]));
        Assert.NotNull(read["removedAt"]);
        Assert.Equal(NoUser, Text(read["removedBy"]));
        Assert.Empty(read["columns"]!.AsArray());
        Assert.Empty(read["problems"]!.AsArray());
        Assert.False(await own.Sql.QueryAsync(new ObjectExistsQuery(new("validation", "sales__r0002"), SqlObjectKind.View)));

        // Nothing more can be done with it, its checks can still be read, and the next one gets a number of its own.
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Validations}/2", Validation("No order over 15", over15)),
            HttpStatusCode.Conflict,
            "Validation 2 of transformation 'sales' was removed.");
        await AssertProblemAsync(await client.DeleteAsync($"{Validations}/2"), HttpStatusCode.Conflict, "was removed");
        await AssertProblemAsync(await client.PostAsync($"{Validations}/2/check", null), HttpStatusCode.Conflict, "was removed");
        await AssertProblemAsync(await client.GetAsync($"{Validations}/2/rows"), HttpStatusCode.Conflict, "was removed");
        Assert.Equal(1, (await GetAsync(client, $"{Validations}/2/checks"))["totalCount"]!.GetValue<long>());
        Assert.Equal(3, (await AddAsync(client, "Every order has an amount", NoAmount))["number"]!.GetValue<int>());
    }

    [Fact]
    public async Task EveryValidationIsCheckedInOneGoAndTheRowsThatFailAreSortedAndFiltered()
    {
        await using var own = await StartApiWithSalesAsync();
        var client = own.Client;
        await AddAsync(client, "No order of a negative amount", "SELECT * FROM warehouse.sales WHERE amount < 0");
        await AddAsync(client, "No order of acme", "SELECT * FROM warehouse.sales WHERE customer = 'acme'", "Warning");

        var all = await PostAsync(client, $"{Validations}/check");

        Assert.Equal(("Warnings", 2, 1, 1, 0, 0), Summary(all["summary"]));
        Assert.Equal(
            [("Passed", 0L), ("Failed", 2L)],
            all["items"]!.AsArray().Select(each => (Text(each!["check"]!["outcome"]), each["check"]!["failingRows"]!.GetValue<long>())));
        Assert.Equal(all.ToJsonString(), (await GetAsync(client, Validations)).ToJsonString());

        // The rows that fail, a page at a time, in an order that is chosen, and only those that meet a filter.
        var rows = await GetAsync(client, $"{Validations}/3/rows?limit=1&sort=-order_id");
        var next = await GetAsync(client, $"{Validations}/3/rows?limit=1&offset=1&sort=-order_id");
        var withAmount = await GetAsync(client, $"{Validations}/3/rows?filter=amount:IsNotNull");
        var cheap = await GetAsync(client, $"{Validations}/3/rows?filter=amount:LessThan:11.5&filter=customer:Contains:cm");

        Assert.Equal(["order_id", "customer", "amount"], Names(rows["columns"]));
        Assert.Equal((2L, "3"), (rows["totalRowCount"]!.GetValue<long>(), Assert.Single(Column(rows, "order_id"))));
        Assert.Equal(["1"], Column(next, "order_id"));
        Assert.Equal(["1"], Column(withAmount, "order_id"));
        Assert.Equal((1L, "1"), (cheap["totalRowCount"]!.GetValue<long>(), Assert.Single(Column(cheap, "order_id"))));

        await AssertProblemAsync(
            await client.GetAsync($"{Validations}/3/rows?filter=nothing:Equal:1"),
            HttpStatusCode.BadRequest,
            "Validation 3 of transformation 'sales' returns no column named 'nothing'.");
        await AssertProblemAsync(
            await client.GetAsync($"{Validations}/3/rows?sort=nothing"), HttpStatusCode.BadRequest, "returns no column named 'nothing'");
        await AssertProblemAsync(await client.GetAsync($"{Validations}/3/rows?limit=many"), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/transformations/missing/validations/check", null)).StatusCode);
    }

    [Fact]
    public async Task ARunSumsUpWhatWasNotPublishedAndWhatTheValidationsFound()
    {
        await using var own = await StartApiWithSalesAsync(loaded: false);
        var client = own.Client;
        await AddAsync(client, "Every order has an amount", NoAmount);
        await AddAsync(client, "No order over 15", "SELECT order_id FROM warehouse.sales WHERE amount > 15", "Warning");
        await AddAsync(client, "No order of a negative amount", "SELECT order_id FROM warehouse.sales WHERE amount < 0");

        // One transformation whose load is refused, since two orders are of one customer, and one that reads it.
        await ReadAsync(
            await client.PostAsJsonAsync("/api/transformations", new
            {
                id = "customers",
                sql = "SELECT customer FROM warehouse.sales",
                columns = new object[] { new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 } },
                mergeKeyColumns = new[] { "customer" },
            }),
            HttpStatusCode.Created);
        await ReadAsync(
            await client.PostAsJsonAsync("/api/transformations", new
            {
                id = "customer_names",
                sql = "SELECT customer FROM warehouse.customers",
                columns = new object[] { new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 } },
                mergeKeyColumns = new[] { "customer" },
            }),
            HttpStatusCode.Created);

        var started = await ReadAsync(await client.PostAsJsonAsync("/api/refreshes", new { all = true }), HttpStatusCode.Accepted);
        var run = await ReadOnceEndedAsync(client, Text(started["id"]));

        // As it starts, everything is still to come, and nothing is said of validations.
        Assert.Equal(
            """{"total":3,"succeeded":0,"failed":0,"skipped":0,"cancelled":0,"interrupted":0,"waiting":3}""",
            started["summary"]!["transformations"]!.ToJsonString());
        Assert.Null(started["summary"]!["validations"]!["status"]);

        // Ended, the run failed, and its summary says which transformations published nothing and what the validations found.
        Assert.Equal("Failed", Text(run["status"]));
        var summary = run["summary"]!;
        Assert.Equal(
            """{"total":3,"succeeded":1,"failed":1,"skipped":1,"cancelled":0,"interrupted":0,"waiting":0}""",
            summary["transformations"]!.ToJsonString());
        Assert.Equal(
            """{"status":"Invalid","checked":3,"passed":1,"warnings":1,"errors":1,"transformationsNotChecked":0}""",
            summary["validations"]!.ToJsonString());
        var notPublished = summary["notPublished"]!.AsArray();
        Assert.Equal(
            [("customers", "Failed"), ("customer_names", "Skipped")],
            notPublished.Select(each => (Text(each!["transformationId"]), Text(each["status"]))));
        Assert.StartsWith("Its input was refused.", Text(notPublished[0]!["reason"]));
        Assert.Equal("customers, which it reads, failed in this run.", Text(notPublished[1]!["reason"]));
        Assert.Equal(
            """[{"transformationId":"sales","warnings":1,"errors":1}]""", summary["validationProblems"]!.ToJsonString());

        // The list of runs says the same of it.
        var listed = (await GetAsync(client, "/api/refreshes"))["items"]!.AsArray().Single(each => Text(each!["id"]) == Text(run["id"]))!;
        Assert.Equal(summary.ToJsonString(), listed["summary"]!.ToJsonString());
    }

    [Fact]
    public async Task ARefreshChecksTheValidationsAndItsRunSaysHowTheyWent()
    {
        await using var own = await StartApiWithSalesAsync(loaded: false);
        var client = own.Client;
        await AddAsync(client, "Every order has an amount", NoAmount);
        await AddAsync(client, "No order over 15", "SELECT order_id FROM warehouse.sales WHERE amount > 15", "Warning");
        await AddAsync(client, "No order of a negative amount", "SELECT order_id FROM warehouse.sales WHERE amount < 0");

        var started = await ReadAsync(
            await client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { "sales" } }), HttpStatusCode.Accepted);
        var run = await ReadOnceEndedAsync(client, Text(started["id"]));

        // The rows are published and the run succeeded, whatever the validations found.
        Assert.Equal("Succeeded", Text(run["status"]));
        var execution = Assert.Single(run["executions"]!.AsArray())!;
        Assert.Equal(("Succeeded", 3L), (Text(execution["status"]), execution["rowsAfter"]!.GetValue<long>()));
        Assert.Equal(
            (3, 1, 1, "Invalid"),
            (execution["validations"]!.GetValue<int>(), execution["validationWarnings"]!.GetValue<int>(),
                execution["validationErrors"]!.GetValue<int>(), Text(execution["validationStatus"])));
        Assert.Null(Assert.Single(started["executions"]!.AsArray())!["validations"]);

        // What each validation was found to be when the execution had published the rows.
        var executionId = Text(execution["id"]);
        var found = await GetAsync(client, $"/api/transformations/sales/executions/{executionId}/validations");
        Assert.Equal(
            [
                (2, "Every order has an amount", "Failed", 1L),
                (3, "No order over 15", "Failed", 1L),
                (4, "No order of a negative amount", "Passed", 0L),
            ],
            found.AsArray().Select(each => (
                each!["number"]!.GetValue<int>(), Text(each["name"]), Text(each["check"]!["outcome"]),
                each["check"]!["failingRows"]!.GetValue<long>())));
        Assert.All(found.AsArray(), each => Assert.Equal(executionId, Text(each!["check"]!["executionId"])));

        // The same is how they stand now, and what the transformation and its executions say.
        var listed = await GetAsync(client, Validations);
        var transformation = await GetAsync(client, "/api/transformations/sales");
        var history = await GetAsync(client, "/api/transformations/sales/executions");
        Assert.Equal(("Invalid", 3, 1, 1, 1, 0), Summary(listed["summary"]));
        Assert.Equal(found.ToJsonString(), listed["items"]!.ToJsonString());
        Assert.Equal(("Invalid", 3, 1, 1, 1, 0), Summary(transformation["validations"]));
        Assert.Equal("Invalid", Text(transformation["latestExecution"]!["validationStatus"]));
        Assert.Equal(3, history["items"]![0]!["validations"]!.GetValue<int>());

        // An execution there is none of found nothing, and a transformation there is none of is not there.
        Assert.Empty((await GetAsync(client, $"/api/transformations/sales/executions/{Guid.NewGuid()}/validations")).AsArray());
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/transformations/missing/executions/{executionId}/validations")).StatusCode);
    }

    [Fact]
    public async Task WhileARefreshRunsAValidationCanBeReadAndNeitherChangedNorChecked()
    {
        await using var own = await StartApiWithSalesAsync();
        var client = own.Client;
        await AddAsync(client, "Every order has an amount", NoAmount);
        const string busy =
            "A refresh is running. No validation can be added, changed, removed, or checked on request until it has ended.";

        // What a run holds for as long as it lasts.
        await using (var held = await own.Sql.TryLockAsync("abcdw_refresh"))
        {
            Assert.NotNull(held);
            await AssertProblemAsync(
                await client.PostAsJsonAsync(Validations, Validation("No order over 15", NoAmount)), HttpStatusCode.Conflict, busy);
            await AssertProblemAsync(
                await client.PutAsJsonAsync($"{Validations}/2", Validation("Renamed", NoAmount)), HttpStatusCode.Conflict, busy);
            await AssertProblemAsync(await client.DeleteAsync($"{Validations}/2"), HttpStatusCode.Conflict, busy);
            await AssertProblemAsync(await client.PostAsync($"{Validations}/2/check", null), HttpStatusCode.Conflict, busy);
            await AssertProblemAsync(await client.PostAsync($"{Validations}/check", null), HttpStatusCode.Conflict, busy);

            // A preview says that it would be refused, and reading is not held up.
            var preview = await ReadAsync(await client.DeleteAsync($"{Validations}/2?preview=true"), HttpStatusCode.OK);
            Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
            Assert.Equal(busy, Text(preview["failureReason"]));
            Assert.Equal("Every order has an amount", Text((await GetAsync(client, $"{Validations}/2"))["name"]));
            Assert.Equal(1, (await GetAsync(client, $"{Validations}/2/rows"))["totalRowCount"]!.GetValue<long>());
        }

        Assert.Equal("Failed", Text((await PostAsync(client, $"{Validations}/2/check"))["outcome"]));
    }

    [Fact]
    public async Task AValidationWhoseViewIsGoneSaysSoAndHasItAgainOnceItIsSaved()
    {
        await using var own = await StartApiWithSalesAsync();
        var client = own.Client;
        await AddAsync(client, "Every order has an amount", NoAmount);
        await own.Sql.ExecuteAsync(new DropObjectCommand(new("validation", "sales__r0002"), SqlObjectKind.View));
        const string missing = "Its view, validation.sales__r0002, is missing. Saving the validation again makes it again.";

        var read = await GetAsync(client, $"{Validations}/2");
        var check = await PostAsync(client, $"{Validations}/2/check");
        var listed = await GetAsync(client, Validations);

        Assert.Equal([missing], read["problems"]!.AsArray().Select(Text));
        Assert.Empty(read["columns"]!.AsArray());
        Assert.Empty(read["reads"]!.AsArray());
        await AssertProblemAsync(await client.GetAsync($"{Validations}/2/rows?filter=customer:Equal:acme"), HttpStatusCode.Conflict, missing);

        // A validation that cannot be checked is an answer, which says why, and counts as not passing.
        Assert.Equal("Broken", Text(check["outcome"]));
        Assert.Null(check["failingRows"]);
        Assert.False(string.IsNullOrWhiteSpace(Text(check["reason"])));
        Assert.Equal(("Invalid", 1, 0, 0, 1, 0), Summary(listed["summary"]));

        var saved = await ReadAsync(
            await client.PutAsJsonAsync($"{Validations}/2", Validation("Every order has an amount", NoAmount)), HttpStatusCode.OK);
        Assert.Empty(saved["problems"]!.AsArray());
        Assert.Equal(["order_id", "customer"], Names(saved["columns"]));
        Assert.Equal("Failed", Text((await PostAsync(client, $"{Validations}/2/check"))["outcome"]));
    }

    [Fact]
    public async Task ATransformationStartsWithAValidationThatItHasRowsAndOthersCanBeAggregateToo()
    {
        await using var own = await StartApiWithSalesAsync(loaded: false, given: true);
        var client = own.Client;

        // Registered and not refreshed yet: it has the validation it was given, which has yet to be checked.
        var listed = await GetAsync(client, Validations);
        var given = await GetAsync(client, $"{Validations}/1");
        var transformation = await GetAsync(client, "/api/transformations/sales");

        var item = Assert.Single(listed["items"]!.AsArray())!;
        Assert.Equal(
            (1, "Has rows", "Aggregate", "Error"),
            (item["number"]!.GetValue<int>(), Text(item["name"]), Text(item["level"]), Text(item["severity"])));
        Assert.Null(item["check"]);
        Assert.Equal((null, 1, 0, 0, 0, 1), Summary(listed["summary"]));
        Assert.Equal((null, 1, 0, 0, 0, 1), Summary(transformation["validations"]));
        Assert.Equal(("validation", "sales__a0001"), (Text(given["view"]!["schema"]), Text(given["view"]!["name"])));
        Assert.Equal(["row_count"], Names(given["columns"]));
        Assert.Equal(NoUser, Text(given["createdBy"]));
        Assert.Contains("HAVING COUNT(*) = 0", Text(given["sql"]));
        Assert.Empty(given["problems"]!.AsArray());

        // SQL that returns no merge key column can be a validation at the level of aggregates, and at no other.
        var twice = "SELECT customer, COUNT(*) AS orders FROM warehouse.sales GROUP BY customer HAVING COUNT(*) > 1";
        var asRows = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect", new { sql = twice }), HttpStatusCode.Conflict);
        var inspection = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect", new { sql = twice, level = "Aggregate" }), HttpStatusCode.OK);
        var looked = await ReadAsync(
            await client.PostAsJsonAsync($"{Validations}/inspect/rows", new { sql = twice, level = "Aggregate" }),
            HttpStatusCode.OK);
        var preview = await ReadAsync(
            await client.PostAsJsonAsync(
                $"{Validations}?preview=true", Validation("No customer orders twice", twice, "Warning", level: "Aggregate")),
            HttpStatusCode.OK);
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Validations, Validation("No customer orders twice", twice, "Warning")),
            HttpStatusCode.Conflict,
            "must return its merge key column");
        var added = await ReadAsync(
            await client.PostAsJsonAsync(Validations, Validation("No customer orders twice", twice, "Warning", level: "Aggregate")),
            HttpStatusCode.Created);

        Assert.Contains("must return its merge key column, order_id", Detail(asRows));
        Assert.Equal(["customer", "orders"], Names(inspection["columns"]));
        Assert.Equal(0, looked["totalRowCount"]!.GetValue<long>());
        Assert.Equal(
            "Create or replace view validation.sales__a0002",
            Text(preview["steps"]!.AsArray()[^1]!["description"]));
        Assert.Equal(
            (2, "Aggregate", "Warning", "sales__a0002"),
            (added["number"]!.GetValue<int>(), Text(added["level"]), Text(added["severity"]), Text(added["view"]!["name"])));
        Assert.Empty(added["problems"]!.AsArray());

        // A refresh publishes three orders, two of them of one customer: the table has rows, and that customer is found.
        var started = await ReadAsync(
            await client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { "sales" } }), HttpStatusCode.Accepted);
        var execution = Assert.Single((await ReadOnceEndedAsync(client, Text(started["id"])))["executions"]!.AsArray())!;
        var found = await GetAsync(client, Validations);
        var rows = await GetAsync(client, $"{Validations}/2/rows");

        Assert.Equal(
            (2, 1, 0, "Warnings"),
            (execution["validations"]!.GetValue<int>(), execution["validationWarnings"]!.GetValue<int>(),
                execution["validationErrors"]!.GetValue<int>(), Text(execution["validationStatus"])));
        Assert.Equal(
            [("Has rows", "Passed", 0L), ("No customer orders twice", "Failed", 1L)],
            found["items"]!.AsArray().Select(each => (
                Text(each!["name"]), Text(each["check"]!["outcome"]), each["check"]!["failingRows"]!.GetValue<long>())));
        Assert.Equal(["customer", "orders"], Names(rows["columns"]));
        Assert.Equal((1L, "acme"), (rows["totalRowCount"]!.GetValue<long>(), Assert.Single(Column(rows, "customer"))));

        // A change that names no level keeps the one it has. One that names the other is refused.
        var often = "SELECT customer FROM warehouse.sales GROUP BY customer HAVING COUNT(*) > 5";
        var changed = await ReadAsync(
            await client.PutAsJsonAsync($"{Validations}/2", Validation("No customer orders often", often, "Warning")),
            HttpStatusCode.OK);
        Assert.Equal(("Aggregate", 2), (Text(changed["level"]), changed["revision"]!.GetValue<int>()));
        Assert.Equal(["customer"], Names(changed["columns"]));
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Validations}/2", Validation("No customer orders often", often, level: "Row")),
            HttpStatusCode.Conflict,
            "The level of validation 2 of transformation 'sales' cannot be changed.");
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Validations}/1", Validation("Has rows", Text(given["sql"]), level: "Row")),
            HttpStatusCode.Conflict,
            "The level of validation 1 of transformation 'sales' cannot be changed.");

        // The one it was given is removed like any other, and then the transformation has it no more.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Validations}/1")).StatusCode);
        Assert.Equal(["No customer orders often"], Names((await GetAsync(client, Validations))["items"]));
    }

    /// <summary>What the entries of a validation's changes say was done: the kind of each, the revision from then on, and why.</summary>
    private static (string Kind, int Revision, string? Comment)[] Done(JsonNode changes) => changes.AsArray()
        .Select(change => (Text(change!["kind"]), change["revision"]!.GetValue<int>(), change["comment"]?.GetValue<string>()))
        .ToArray();

    /// <summary>What an entry says the validation was from then on: its name, its severity, and its SQL.</summary>
    private static (string Name, string Severity, string Sql) Held(JsonNode? change) =>
        (Text(change!["name"]), Text(change["severity"]), Text(change["sql"]));

    [Fact]
    public async Task WhatIsDoneToAValidationIsKeptWithWhoDidItAndWhy()
    {
        await using var own = await StartApiWithSalesAsync();
        var client = own.Client;
        const string Wider = "SELECT order_id, customer FROM warehouse.sales WHERE amount IS NULL OR amount = 0";
        const string Renamed = "No order lacks an amount";

        // Added with a reason, renamed and eased without one, and given other SQL with one.
        var added = await ReadAsync(
            await client.PostAsJsonAsync(
                Validations, new { name = "Every order has an amount", sql = NoAmount, comment = "Finance asked for it" }),
            HttpStatusCode.Created);
        var path = $"{Validations}/{added["number"]!.GetValue<int>()}";
        await ReadAsync(
            await client.PutAsJsonAsync(path, new { name = Renamed, severity = "Warning", sql = NoAmount }), HttpStatusCode.OK);
        await ReadAsync(
            await client.PutAsJsonAsync(path, new { name = Renamed, severity = "Warning", sql = Wider, comment = "Nothing is free" }),
            HttpStatusCode.OK);

        // Looking at what a change would do keeps nothing, and neither does saving the validation as it is.
        var preview = await ReadAsync(
            await client.PutAsJsonAsync($"{path}?preview=true", new { name = "Another name", severity = "Warning", sql = Wider }),
            HttpStatusCode.OK);
        Assert.Contains(
            "Insert 1 row into table validation_registry.validation_change",
            preview["steps"]!.AsArray().Select(step => Text(step!["description"])));
        await ReadAsync(
            await client.PutAsJsonAsync(path, new { name = Renamed, severity = "Warning", sql = Wider, comment = "Nothing, really" }),
            HttpStatusCode.OK);

        var changes = await GetAsync(client, $"{path}/changes");

        // The latest first. Only the change to the SQL made a revision.
        Assert.Equal(
            [("Changed", 2, "Nothing is free"), ("Changed", 1, null), ("Added", 1, "Finance asked for it")], Done(changes));
        Assert.Equal([3, 2, 1], changes.AsArray().Select(change => change!["sequence"]!.GetValue<int>()));

        // Each holds the validation as it was from then on, and who did it is the user of the request.
        Assert.Equal((Renamed, "Warning", Wider), Held(changes[0]));
        Assert.Equal((Renamed, "Warning", NoAmount), Held(changes[1]));
        Assert.Equal(("Every order has an amount", "Error", NoAmount), Held(changes[2]));
        Assert.All(changes.AsArray(), change => Assert.Equal(NoUser, Text(change!["changedBy"])));
        Assert.Equal(Text((await GetAsync(client, path))["changedAt"]), Text(changes[0]!["changedAt"]));

        // Why a validation is removed is said in the address, and its changes are read as before once it is gone.
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await client.DeleteAsync($"{path}?comment=The%20source%20fills%20it%20in%20now")).StatusCode);
        var afterwards = await GetAsync(client, $"{path}/changes");
        Assert.Equal(4, afterwards.AsArray().Count);
        Assert.Equal(("Removed", 2, "The source fills it in now"), Done(afterwards)[0]);
        Assert.Equal(Held(afterwards[1]), Held(afterwards[0]));

        // The one the transformation was given, which was removed without a word.
        Assert.Equal([("Removed", 1, null), ("Added", 1, null)], Done(await GetAsync(client, $"{Validations}/1/changes")));

        // What is not there has no changes to read, and a reason has its limit.
        await AssertProblemAsync(
            await client.GetAsync($"{Validations}/9/changes"), HttpStatusCode.NotFound, "Transformation 'sales' has no validation 9.");
        await AssertProblemAsync(
            await client.GetAsync("/api/transformations/nowhere/validations/1/changes"),
            HttpStatusCode.NotFound,
            "There is no transformation 'nowhere'.");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(
                Validations, new { name = "Every order has a customer", sql = NoAmount, comment = new string('x', 2001) }),
            HttpStatusCode.BadRequest);
        Assert.Empty((await GetAsync(client, Validations))["items"]!.AsArray());
    }

    [Fact]
    public async Task NothingOfValidationsIsAnsweredUntilTheDatabaseIsSetUp()
    {
        await using var notSetUp = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        foreach (var response in new[]
                 {
                     await notSetUp.Client.GetAsync(Validations),
                     await notSetUp.Client.GetAsync($"{Validations}/2"),
                     await notSetUp.Client.GetAsync($"{Validations}/2/changes"),
                     await notSetUp.Client.PostAsJsonAsync(Validations, Validation("Every order has an amount", NoAmount)),
                     await notSetUp.Client.PostAsync($"{Validations}/2/check", null),
                 })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", Text(problem["code"]));
        }
    }

    /// <summary>Reads a run until it is no longer running, which the host sees to after it has answered.</summary>
    private static async Task<JsonNode> ReadOnceEndedAsync(HttpClient client, string runId)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var run = await ReadAsync(await client.GetAsync($"/api/refreshes/{runId}"), HttpStatusCode.OK);
            if (Text(run["status"]) != "Running")
            {
                return run;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Run {runId} is still running.");
    }
}
