using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The descriptions of data sources and datasets through the API: given when they are made,
/// changed and taken away as revisions, listed with them, and, for a dataset, the comment the
/// source keeps with the table behind it.
/// </summary>
public sealed class DataSourceDescriptionApiTests(ApiFixture api) : ApiTests(api)
{
    private static string?[] NullableTexts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]?.GetValue<string>()).ToArray();

    /// <summary>A table of orders in a schema of its own, with a comment of the source's own.</summary>
    private async Task<string> CreateOrdersAsync()
    {
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint PRIMARY KEY, amount numeric(12, 2));
            CREATE TABLE "{schema}".plain (order_id bigint PRIMARY KEY);
            COMMENT ON TABLE "{schema}".orders IS 'Every order the tills rang up.';
            """);
        return schema;
    }

    private Task<HttpResponseMessage> RegisterAsync(string source, string schema, string id, string? description) =>
        Client.PostAsJsonAsync(
            $"/api/data-sources/{source}/datasets",
            new { id, backingRelation = new { schema, name = id }, columns = new[] { "order_id" }, description });

    private Task<HttpResponseMessage> SetAsync(string path, string? description, string? comment = null, bool preview = false) =>
        Client.PutAsJsonAsync($"{path}/description{(preview ? "?preview=true" : "")}", new { description, comment });

    [Fact]
    public async Task ASourceAndADatasetAreMadeWithDescriptionsThatAreListedWithThem()
    {
        var source = Unique("erp");
        var schema = await CreateOrdersAsync();

        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id = source, description = "The tills.\nRead nightly." }),
            HttpStatusCode.Created);
        var registered = await ReadAsync(await RegisterAsync(source, schema, "orders", "Every order."), HttpStatusCode.Created);
        await ReadAsync(await RegisterAsync(source, schema, "plain", "   "), HttpStatusCode.Created);

        Assert.Equal("The tills.\nRead nightly.", created["description"]!.GetValue<string>());
        Assert.Equal("Every order.", registered["description"]!.GetValue<string>());

        // The comment the source keeps with the table behind the dataset comes with it, apart.
        Assert.Equal("Every order the tills rang up.", registered["sourceComment"]!.GetValue<string>());
        Assert.Equal(registered.ToJsonString(), (await GetAsync($"/api/data-sources/{source}/datasets/orders")).ToJsonString());
        Assert.Null((await GetAsync($"/api/data-sources/{source}/datasets/plain"))["description"]);

        var read = await GetAsync($"/api/data-sources/{source}");
        Assert.Equal("The tills.\nRead nightly.", read["description"]!.GetValue<string>());
        Assert.Equal(["Every order.", null], NullableTexts(read["datasets"], "description"));

        var listed = (await GetAsync("/api/data-sources")).AsArray().Single(each => each!["id"]!.GetValue<string>() == source)!;
        Assert.Equal("The tills.\nRead nightly.", listed["description"]!.GetValue<string>());
        Assert.Equal(["Every order.", null], NullableTexts(listed["datasets"], "description"));

        var revisions = (await GetAsync($"/api/data-sources/{source}/descriptions")).AsArray();
        Assert.Equal(1, Assert.Single(revisions)!["revision"]!.GetValue<int>());
        Assert.Equal(ApiFixture.UserName, revisions[0]!["changedBy"]!.GetValue<string>());
        Assert.Single((await GetAsync($"/api/data-sources/{source}/datasets/orders/descriptions")).AsArray());
        Assert.Empty((await GetAsync($"/api/data-sources/{source}/datasets/plain/descriptions")).AsArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/datasets/orders")]
    public async Task ADescriptionIsPreviewedGivenAndTakenAwayEachTimeAsARevisionWithWhy(string of)
    {
        var source = Unique("erp");
        var schema = await CreateOrdersAsync();
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = source }), HttpStatusCode.Created);
        await ReadAsync(await RegisterAsync(source, schema, "orders", null), HttpStatusCode.Created);
        var path = $"/api/data-sources/{source}{of}";
        var table = of == "" ? "data_source_description" : "dataset_description";

        var preview = await ReadAsync(await SetAsync(path, "The tills.", preview: true), HttpStatusCode.OK);
        Assert.Equal(
            $"Insert 1 row into table data_source_registry.{table}",
            Assert.Single(preview["steps"]!.AsArray())!["description"]!.GetValue<string>());
        Assert.Empty((await GetAsync($"{path}/descriptions")).AsArray());

        Assert.Equal(HttpStatusCode.NoContent, (await SetAsync(path, "The tills.", "Say what it is")).StatusCode);
        Assert.Equal("The tills.", (await GetAsync(path))["description"]!.GetValue<string>());

        // The same again changes nothing, and spaces take it away.
        Assert.Empty((await ReadAsync(await SetAsync(path, "The tills.", preview: true), HttpStatusCode.OK))["steps"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await SetAsync(path, " ")).StatusCode);
        Assert.Null((await GetAsync(path))["description"]);

        var revisions = (await GetAsync($"{path}/descriptions")).AsArray();
        Assert.Equal([2, 1], revisions.Select(revision => revision!["revision"]!.GetValue<int>()));
        Assert.Equal([null, "The tills."], NullableTexts(revisions, "description"));
        Assert.Equal([null, "Say what it is"], NullableTexts(revisions, "comment"));
    }

    [Fact]
    public async Task ADescriptionOfWhatIsNotThereIsNotFoundAndOneThatCannotBeKeptIsRefused()
    {
        var source = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = source }), HttpStatusCode.Created);
        var missing = Unique("missing");

        await ReadAsync(await SetAsync($"/api/data-sources/{missing}", "Gone."), HttpStatusCode.NotFound);
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{missing}/descriptions"), HttpStatusCode.NotFound);
        await ReadAsync(await SetAsync($"/api/data-sources/{source}/datasets/{missing}", "Gone."), HttpStatusCode.NotFound);
        await ReadAsync(
            await Client.GetAsync($"/api/data-sources/{source}/datasets/{missing}/descriptions"), HttpStatusCode.NotFound);

        var tooLong = await ReadAsync(
            await SetAsync($"/api/data-sources/{source}", new string('x', 2001), preview: true), HttpStatusCode.BadRequest);
        Assert.Contains("has 2001 characters. The most allowed is 2000.", tooLong.ToJsonString());
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id = Unique("crm"), description = "A\0B" }),
            HttpStatusCode.BadRequest);
        Assert.Empty((await GetAsync($"/api/data-sources/{source}/descriptions")).AsArray());
    }
}
