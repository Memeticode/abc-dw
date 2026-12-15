using System.Net;
using System.Net.Http.Json;
using System.Text;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Creating, reading, changing, and dropping references through the API.</summary>
public sealed class ReferenceApiTests(ApiFixture api) : ApiTests(api)
{
    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    [Fact]
    public async Task CreatedReferenceIsReturnedReadBackAndListed()
    {
        var id = Unique();

        var response = await Client.PostAsJsonAsync("/api/references", Countries(id));

        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/references/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(id, created["id"]!.GetValue<string>());
        Assert.Equal(
            new[] { "code:String:False", "label:String:True", "rank:Int32:True" },
            created["columns"]!.AsArray().Select(column =>
                $"{column!["name"]}:{column["dataKind"]}:{column["isNullable"]!.GetValue<bool>()}").ToArray());
        Assert.Equal(new[] { "code" }, created["keyColumns"]!.AsArray().Select(key => key!.GetValue<string>()).ToArray());

        var read = await GetAsync($"/api/references/{id}");
        Assert.Equal(created.ToJsonString(), read.ToJsonString());

        var listed = (await GetAsync("/api/references")).AsArray().Select(entry => entry!["id"]!.GetValue<string>()).ToList();
        Assert.Contains(id, listed);
        Assert.DoesNotContain($"{id}__audit", listed);
        Assert.Equal(listed.Order(StringComparer.Ordinal), listed);
    }

    [Fact]
    public async Task CreatingAReferenceThatExistsIsAConflict()
    {
        var id = await CreateCountriesAsync();

        var response = await Client.PostAsJsonAsync("/api/references", Countries(id));

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "already exists");
    }

    [Theory]
    [InlineData("""{ "id": "ID", "columns": [{ "name": "code", "dataKind": "String" }], "keyColumns": [] }""", "key")]
    [InlineData("""{ "id": "ID", "columns": [], "keyColumns": ["code"] }""", "no columns")]
    [InlineData("""{ "id": "ID", "columns": [{ "name": "code", "dataKind": "String" }], "keyColumns": ["other"] }""", "other")]
    [InlineData("""{ "id": "ID", "columns": [{ "name": "__audit_event", "dataKind": "String" }], "keyColumns": ["__audit_event"] }""", "audit")]
    [InlineData("""{ "id": "has space", "columns": [{ "name": "code", "dataKind": "String" }], "keyColumns": ["code"] }""", "reference ID")]
    [InlineData("""{ "id": "Ref_Currency", "columns": [{ "name": "code", "dataKind": "String" }], "keyColumns": ["code"] }""", "contain only lower-case ASCII letters")]
    [InlineData("""{ "id": "a__b", "columns": [{ "name": "code", "dataKind": "String" }], "keyColumns": ["code"] }""", "underscores")]
    [InlineData("""{ "columns": [{ "name": "code", "dataKind": "String" }], "keyColumns": ["code"] }""", "reference ID")]
    [InlineData("""{ "id": "ID", "columns": [{ "name": "bad name", "dataKind": "String" }], "keyColumns": ["bad name"] }""", "identifier")]
    public async Task ReferenceThatBreaksARuleIsABadRequestAndIsNotCreated(string body, string detailContains)
    {
        var id = Unique();

        var response = await Client.PostAsync("/api/references", Json(body.Replace("\"ID\"", $"\"{id}\"")));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, detailContains);
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("""{ "id": "x", "columns": [""")]
    [InlineData("""{ "id": "x", "columns": [{ "name": "code", "dataKind": "Text" }], "keyColumns": ["code"] }""")]
    [InlineData("""{ "id": "x", "columns": [{ "name": "code", "dataKind": 7 }], "keyColumns": ["code"] }""")]
    [InlineData("""{ "id": "x", "columns": [{ "name": "code" }], "keyColumns": ["code"] }""")]
    [InlineData("""{ "id": "x", "columns": "code", "keyColumns": ["code"] }""")]
    [InlineData("")]
    public async Task RequestThatCannotBeReadIsABadRequestThatSaysWhy(string body)
    {
        var response = await Client.PostAsync("/api/references", Json(body));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "");
        var problem = await ReadAsync(response, HttpStatusCode.BadRequest);
        Assert.False(string.IsNullOrWhiteSpace(problem["detail"]?.GetValue<string>()));
    }

    [Fact]
    public async Task PreviewOfCreatingShowsTheStepsAndCreatesNothing()
    {
        var id = Unique();

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync("/api/references?preview=true", Countries(id)), HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Null(preview["failureReason"]);
        var steps = preview["steps"]!.AsArray();
        Assert.Contains(steps, step => step!["description"]!.GetValue<string>().Contains($"reference.{id}__audit"));
        Assert.Contains(steps, step => step!["statements"]!.AsArray().Any(sql => sql!.GetValue<string>().Contains("CREATE TABLE")));
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EveryEndpointOfAMissingReferenceIsNotFound()
    {
        var id = Unique();
        var path = $"/api/references/{id}";
        var none = new { };

        await AssertProblemAsync(await Client.GetAsync(path), HttpStatusCode.NotFound, id);
        await AssertProblemAsync(await Client.DeleteAsync(path), HttpStatusCode.NotFound, id);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"{path}/columns", none), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync($"{path}/rows"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"{path}/rows", none), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.PutAsJsonAsync($"{path}/rows", none), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.PatchAsJsonAsync($"{path}/rows", none), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.PostAsJsonAsync($"{path}/rows/delete", none), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync($"{path}/rows/history?key=code:NO"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync($"{path}/changes"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ColumnsAreAddedAndDroppedAndTheReferenceIsReturnedAsItIsNow()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1));

        var altered = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new
            {
                add = new[] { new { name = "continent", dataKind = "String" } },
                drop = new[] { "rank" },
            }),
            HttpStatusCode.OK);

        Assert.Equal(
            new[] { "code", "label", "continent" },
            altered["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()).ToArray());
        var rows = await GetAsync($"/api/references/{id}/rows");
        Assert.Equal(new[] { "NO" }, Column(rows, "code"));
        Assert.Equal(new string?[] { null }, Column(rows, "continent"));
    }

    [Fact]
    public async Task PreviewOfChangingColumnsShowsTheStepsAndChangesNothing()
    {
        var id = await CreateCountriesAsync();

        var preview = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns?preview=true", new { drop = new[] { "rank" } }),
            HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains(preview["steps"]!.AsArray(), step => step!["description"]!.GetValue<string>().Contains("rank"));
        var unchanged = await GetAsync($"/api/references/{id}");
        Assert.Equal(3, unchanged["columns"]!.AsArray().Count);
    }

    [Fact]
    public async Task ColumnChangeThatCannotBeMadeIsRefusedAndChangesNothing()
    {
        var id = await CreateCountriesAsync();
        var path = $"/api/references/{id}/columns";

        await AssertProblemAsync(await Client.PostAsJsonAsync(path, new { }), HttpStatusCode.BadRequest, "No columns");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { drop = new[] { "code" } }), HttpStatusCode.BadRequest, "code");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { add = new[] { new { name = "label", dataKind = "String" } } }),
            HttpStatusCode.BadRequest,
            "label");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { add = new[] { new { name = "__audit_note", dataKind = "String" } } }),
            HttpStatusCode.BadRequest,
            "audit");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { drop = new[] { "missing" } }), HttpStatusCode.Conflict, "missing");

        var unchanged = await GetAsync($"/api/references/{id}");
        Assert.Equal(3, unchanged["columns"]!.AsArray().Count);
    }

    [Fact]
    public async Task DroppedReferenceIsGoneAndDroppingItAgainIsNotFound()
    {
        var id = await CreateCountriesAsync();

        var preview = await ReadAsync(await Client.DeleteAsync($"/api/references/{id}?preview=true"), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(id, (await GetAsync($"/api/references/{id}"))["id"]!.GetValue<string>());

        var dropped = await Client.DeleteAsync($"/api/references/{id}");
        Assert.Equal(HttpStatusCode.NoContent, dropped.StatusCode);

        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
        Assert.False(await Api.Sql.QueryAsync(
            new ObjectExistsQuery(ReferenceData.AuditTableOf(id), SqlObjectKind.Table)));
    }

    [Fact]
    public async Task ReferenceThatAForeignKeyRefersToCannotBeDropped()
    {
        var id = await CreateCountriesAsync();
        var orders = new SqlObjectName("warehouse", Unique("orders"));
        await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = orders,
            Columns = [new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = Unique("fk"),
                    Columns = [new("country")],
                    ReferencedTable = ReferenceData.TableOf(id),
                    ReferencedColumns = [new("code")],
                },
            ],
        }));

        // Said by what refers to it and through which column, before the database is asked to drop anything.
        var reason =
            $"Reference '{id}' cannot be dropped because table {orders.Schema}.{orders.Name} (through country) refers " +
            "to it. Drop that foreign key first.";
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{id}?preview=true"), HttpStatusCode.Conflict, reason);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/references/{id}"), HttpStatusCode.Conflict, reason);
        Assert.Equal(id, (await GetAsync($"/api/references/{id}"))["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReferencesAreRefusedUntilTheDatabaseIsSetUp()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        var id = Unique();

        foreach (var response in new[]
        {
            await own.Client.GetAsync("/api/references"),
            await own.Client.PostAsJsonAsync("/api/references", Countries(id)),
            await own.Client.PostAsJsonAsync("/api/references?preview=true", Countries(id)),
        })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
            Assert.Equal("The database is not set up", problem["title"]!.GetValue<string>());
            Assert.Equal(
                "The database is not set up for this yet: schema 'reference' is missing. " +
                "It is created when the database is set up. That is done on the Administration page.",
                problem["detail"]!.GetValue<string>());
        }

        // Nothing was created on the way, and a single reference is simply not there.
        Assert.False(await own.Sql.QueryAsync(new SchemaExistsQuery("reference")));
        await AssertProblemAsync(await own.Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);

        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync("/api/references"), HttpStatusCode.OK)).AsArray());
        await ReadAsync(await own.Client.PostAsJsonAsync("/api/references", Countries(id)), HttpStatusCode.Created);
    }

    [Fact]
    public async Task HealthSaysTheDatabaseAnswersAndAnUnknownPathIsNotFound()
    {
        var health = await GetAsync("/api/health");
        Assert.Equal("ok", health["database"]!.GetValue<string>());

        // There is no sign-in yet, so every request is made by the same stand-in user.
        var me = await GetAsync("/api/me");
        Assert.Equal("test_user_no_auth", me["name"]!.GetValue<string>());
        Assert.False(me["isSignedIn"]!.GetValue<bool>());

        await AssertProblemAsync(await Client.GetAsync("/api/no-such-endpoint"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await Client.GetAsync("/api/references/a/b/c/d"), HttpStatusCode.NotFound);
    }
}
