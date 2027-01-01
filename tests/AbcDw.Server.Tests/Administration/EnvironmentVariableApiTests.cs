using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Reading, setting, and removing the deployment's environment variables through the API.</summary>
public sealed class EnvironmentVariableApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/administration/environment/variables";

    /// <summary>The variable of a name among those an answer lists, or null when it is not there.</summary>
    private static JsonNode? Of(JsonNode listed, string name) =>
        listed.AsArray().SingleOrDefault(each => each!["name"]!.GetValue<string>() == name);

    [Fact]
    public async Task AVariableIsSetShownAsAChangeBeforeItIsMadeChangedAndRemovedAndEveryChangeIsKept()
    {
        var name = Unique("retention_days");
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        // Setting it says what it would do, and does not do it.
        var plan = await ReadAsync(
            await Client.PutAsJsonAsync($"{Path}/{name}?preview=true", new { kind = "Integer", value = "30" }), HttpStatusCode.OK);
        Assert.True(plan["wouldSucceed"]!.GetValue<bool>(), plan.ToJsonString());
        Assert.Equal(
            ["Insert 1 row into table deployment_registry.environment_variable"],
            plan["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.Null(Of(await GetAsync(Path), name));

        // Set, it is read back as it is kept, with who set it and when.
        var set = await ReadAsync(
            await Client.PutAsJsonAsync(
                $"{Path}/{name}",
                new { kind = "Integer", value = " 30 ", description = "How long orders are kept.", comment = "A month to start with" }),
            HttpStatusCode.OK);
        Assert.Equal((name, "Integer", "30", "How long orders are kept.", 1, ApiFixture.UserName), (
            set["name"]!.GetValue<string>(), set["kind"]!.GetValue<string>(), set["value"]!.GetValue<string>(),
            set["description"]!.GetValue<string>(), set["revision"]!.GetValue<int>(), set["changedBy"]!.GetValue<string>()));
        Assert.InRange(set["changedAt"]!.GetValue<DateTimeOffset>(), before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(set.ToJsonString(), Of(await GetAsync(Path), name)!.ToJsonString());

        // Set to what it is already, nothing is recorded. Set to something else, that is the next change.
        await ReadAsync(
            await Client.PutAsJsonAsync($"{Path}/{name}", new { kind = "Integer", value = "30", description = "How long orders are kept." }),
            HttpStatusCode.OK);
        var changed = await ReadAsync(
            await Client.PutAsJsonAsync($"{Path}/{name}", new { kind = "Integer", value = "365" }), HttpStatusCode.OK);
        Assert.Equal(("365", 2), (changed["value"]!.GetValue<string>(), changed["revision"]!.GetValue<int>()));
        Assert.Null(changed["description"]);

        // Removed, it is no longer listed, and what it was stays among the changes with why it went.
        var removing = await ReadAsync(await Client.DeleteAsync($"{Path}/{name}?preview=true"), HttpStatusCode.OK);
        Assert.True(removing["wouldSucceed"]!.GetValue<bool>(), removing.ToJsonString());
        Assert.Equal(
            HttpStatusCode.NoContent, (await Client.DeleteAsync($"{Path}/{name}?comment=No%20longer%20used")).StatusCode);
        Assert.Null(Of(await GetAsync(Path), name));
        var changes = (await GetAsync($"{Path}/changes")).AsArray()
            .Where(change => change!["name"]!.GetValue<string>() == name)
            .ToArray();
        Assert.Equal(
            [(3, true, null, "No longer used"), (2, false, "365", null), (1, false, "30", "A month to start with")],
            changes.Select(change => (
                change!["revision"]!.GetValue<int>(), change["isRemoved"]!.GetValue<bool>(), change["value"]?.GetValue<string>(),
                change["comment"]?.GetValue<string>())));
        Assert.All(changes, change => Assert.Equal(ApiFixture.UserName, change!["changedBy"]!.GetValue<string>()));
        Assert.Null(changes[0]!["kind"]);
    }

    [Fact]
    public async Task AValueOfEachKindIsTakenAsItIsWrittenAndOneThatIsNotOfItsKindIsRefusedWithHowItIsWritten()
    {
        (string Kind, string Value, string Kept)[] taken =
        [
            ("Text", " finance/landing ", " finance/landing "), ("Text", "", ""), ("Integer", "-7", "-7"), ("Decimal", "0.210", "0.210"),
            ("Date", "2026-07-01", "2026-07-01"), ("Boolean", "TRUE", "true"),
        ];
        foreach (var (kind, value, kept) in taken)
        {
            var name = Unique("variable");
            var set = await ReadAsync(await Client.PutAsJsonAsync($"{Path}/{name}", new { kind, value }), HttpStatusCode.OK);
            Assert.Equal((kind, kept), (set["kind"]!.GetValue<string>(), set["value"]!.GetValue<string>()));
        }

        var refused = Unique("variable");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"{Path}/{refused}", new { kind = "Date", value = "01/07/2026" }),
            HttpStatusCode.BadRequest,
            "A date is written as year, month, and day, such as 2026-07-01.");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"{Path}/{refused}", new { kind = "Integer" }),
            HttpStatusCode.BadRequest,
            "is given no value");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"{Path}/{refused}", new { value = "30" }),
            HttpStatusCode.BadRequest,
            "does not say which kind of value it holds");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"{Path}/Retention-Days", new { kind = "Integer", value = "30" }),
            HttpStatusCode.BadRequest,
            "lower-case ASCII letters, digits, and underscores");
        Assert.Null(Of(await GetAsync(Path), refused));

        // What is not there cannot be removed.
        await AssertProblemAsync(
            await Client.DeleteAsync($"{Path}/{refused}"), HttpStatusCode.NotFound, $"There is no environment variable '{refused}'.");
    }

    /// <summary>A data source with a dataset <c>orders</c> of three orders, and the name of the dataset's view as SQL writes it.</summary>
    private static async Task<string> CreateOrdersAsync(ISqlDbController sql)
    {
        SqlColumnName[] columns = [new("order_id"), new("customer"), new("amount")];
        var source = new DataSource { Id = Unique("erp") };
        var databases = new DatabaseSourceController(sql);
        await databases.CreateAsync(source);
        var table = new SqlObjectName(Unique("landed"), "orders");
        await sql.ExecuteAsync(new CreateSchemaCommand(table.Schema));
        await sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40, IsNullable = false },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("order_id")],
        }));
        await sql.ExecuteAsync(new InsertRowsCommand(table, columns, [[1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", null]]));
        await databases.RegisterAsync(source.Id, "orders", table, columns);
        return $"source_{source.Id}.orders";
    }

    [Fact]
    public async Task AVariableThatSqlNamesSaysWhatNamesItFollowsAChangeOfItsValueAndKeepsItsKindAndItsPlace()
    {
        // One run runs at a time in a database, so a test that refreshes has a database of its own.
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        var client = own.Client;
        async Task<JsonNode> ReadOkAsync(string path) => await ReadAsync(await client.GetAsync(path), HttpStatusCode.OK);
        var dataset = await CreateOrdersAsync(own.Sql);
        var minimum = Unique("minimum");
        var id = Unique("sales");
        var sql = $"SELECT order_id, customer, amount FROM {dataset} WHERE amount >= {{env:{minimum}}}";

        // SQL that names a variable there is none of is refused where it is looked at, with the name.
        await AssertProblemAsync(
            await client.PostAsJsonAsync("/api/transformations/inspect", new { sql }),
            HttpStatusCode.BadRequest,
            $"The SQL names the environment variable '{minimum}', and there is no variable of that name.");

        await ReadAsync(await client.PutAsJsonAsync($"{Path}/{minimum}", new { kind = "Decimal", value = "15" }), HttpStatusCode.OK);
        var inspection = await ReadAsync(await client.PostAsJsonAsync("/api/transformations/inspect", new { sql }), HttpStatusCode.OK);
        Assert.Equal(3, inspection["columns"]!.AsArray().Count);
        await ReadAsync(
            await client.PostAsJsonAsync(
                "/api/transformations",
                new
                {
                    id,
                    sql,
                    columns = new object[]
                    {
                        new { name = "order_id", dataKind = "Int64" },
                        new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
                        new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
                    },
                    mergeKeyColumns = new[] { "order_id" },
                }),
            HttpStatusCode.Created);
        await new DataRefreshController(own.Sql).RefreshAsync(id);

        // The variable says what names it, and the transformation keeps the tag in its SQL.
        var use = Assert.Single(Of(await ReadOkAsync(Path), minimum)!["usedBy"]!.AsArray())!;
        Assert.Equal(id, use["transformationId"]!.GetValue<string>());
        Assert.Null(use["validationNumber"]);
        var registered = await ReadOkAsync($"/api/transformations/{id}");
        Assert.Contains($"{{env:{minimum}}}", registered["sql"]!.GetValue<string>());
        Assert.Empty(registered["earlierValues"]!.AsArray());
        Assert.Equal(1, registered["publication"]!["rowCount"]!.GetValue<long>());

        // Giving it another value says that the view is made again, and then makes it.
        var plan = await ReadAsync(
            await client.PutAsJsonAsync($"{Path}/{minimum}?preview=true", new { kind = "Decimal", value = "10" }), HttpStatusCode.OK);
        Assert.True(plan["wouldSucceed"]!.GetValue<bool>(), plan.ToJsonString());
        var steps = plan["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()).ToArray();
        Assert.Equal("Insert 1 row into table deployment_registry.environment_variable", steps[0]);
        Assert.Contains(steps, step => step.Contains($"view transform.v_input_{id}", StringComparison.Ordinal));
        var changed = await ReadAsync(
            await client.PutAsJsonAsync($"{Path}/{minimum}", new { kind = "Decimal", value = "10", comment = "Smaller orders count too" }),
            HttpStatusCode.OK);
        Assert.Equal("10", changed["value"]!.GetValue<string>());
        Assert.Single(changed["usedBy"]!.AsArray());

        // The table keeps its rows, and the transformation says which value they were loaded with.
        var after = await ReadOkAsync($"/api/transformations/{id}");
        Assert.Empty(after["problems"]!.AsArray());
        var earlier = Assert.Single(after["earlierValues"]!.AsArray())!;
        Assert.Equal((minimum, "Decimal", "15"), (
            earlier["variable"]!.GetValue<string>(), earlier["kind"]!.GetValue<string>(), earlier["value"]!.GetValue<string>()));
        await new DataRefreshController(own.Sql).RefreshAsync(id);
        var reloaded = await ReadOkAsync($"/api/transformations/{id}");
        Assert.Empty(reloaded["earlierValues"]!.AsArray());
        Assert.Equal(2, reloaded["publication"]!["rowCount"]!.GetValue<long>());

        // While the SQL names it, it keeps its kind and its place.
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Path}/{minimum}", new { kind = "Text", value = "ten" }),
            HttpStatusCode.Conflict,
            "It can hold a value of the kind Text once nothing names it.");
        await AssertProblemAsync(
            await client.DeleteAsync($"{Path}/{minimum}"), HttpStatusCode.Conflict, "It can be removed once nothing names it.");
        Assert.Equal("10", Of(await ReadOkAsync(Path), minimum)!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task EveryoneReadsTheVariablesAndOnlyAnAdministratorChangesThem()
    {
        var name = Unique("retention_days");
        await ReadAsync(await Client.PutAsJsonAsync($"{Path}/{name}", new { kind = "Integer", value = "30" }), HttpStatusCode.OK);
        var consumer = await Api.Shared.SignedInAsAsync(UserRole.Consumer);
        var engineer = await Api.Shared.SignedInAsAsync(UserRole.Engineer);

        foreach (var client in new[] { consumer, engineer })
        {
            Assert.NotNull(Of(await ReadAsync(await client.GetAsync(Path), HttpStatusCode.OK), name));
            await ReadAsync(await client.GetAsync($"{Path}/changes"), HttpStatusCode.OK);
            await AssertProblemAsync(
                await client.PutAsJsonAsync($"{Path}/{name}", new { kind = "Integer", value = "365" }),
                HttpStatusCode.Forbidden,
                "takes the role Administrator");
            await AssertProblemAsync(
                await client.DeleteAsync($"{Path}/{name}"), HttpStatusCode.Forbidden, "takes the role Administrator");
        }

        Assert.Equal("30", Of(await GetAsync(Path), name)!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpHasNoVariables()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        var problem = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.Conflict);

        Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
        Assert.Contains("deployment_registry.environment_variable", problem["detail"]!.GetValue<string>());
    }
}
