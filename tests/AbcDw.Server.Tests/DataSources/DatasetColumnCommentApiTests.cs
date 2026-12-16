using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The comments on the columns of a dataset through the API: the source's, read where the rows
/// are, and the users' own, given and taken away as revisions. And the columns behind a dataset
/// that it does not have.
/// </summary>
public sealed class DatasetColumnCommentApiTests(ApiFixture api) : ApiTests(api)
{
    private static string[] Texts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]!.GetValue<string>()).ToArray();

    private static string?[] NullableTexts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]?.GetValue<string>()).ToArray();

    /// <summary>
    /// A source, and a table of orders in a schema of its own whose amount and place have
    /// comments of the source's own, and whose place has a type no data kind represents. The
    /// orders are registered as a dataset with their number and amount.
    /// </summary>
    private async Task<(string Source, string Schema)> RegisterOrdersAsync()
    {
        var source = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = source }), HttpStatusCode.Created);
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint PRIMARY KEY, customer varchar(40), amount numeric(12, 2), place point);
            COMMENT ON COLUMN "{schema}".orders.amount IS 'Before tax, as the till rang it up.';
            COMMENT ON COLUMN "{schema}".orders.place IS 'Where it was sold.';
            """);
        await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{source}/datasets",
                new { id = "orders", backingRelation = new { schema, name = "orders" }, columns = new[] { "order_id", "amount" } }),
            HttpStatusCode.Created);
        return (source, schema);
    }

    private Task<HttpResponseMessage> SetAsync(
        string source, string column, string? text, string? comment = null, bool preview = false, string dataset = "orders") =>
        Client.PutAsJsonAsync(
            $"/api/data-sources/{source}/datasets/{dataset}/columns/{column}/comment{(preview ? "?preview=true" : "")}",
            new { text, comment });

    [Fact]
    public async Task ADatasetComesWithTheCommentsOfItsColumnsAndTheColumnsBehindItThatItLeftOut()
    {
        var (source, schema) = await RegisterOrdersAsync();

        var dataset = await GetAsync($"/api/data-sources/{source}/datasets/orders");

        // The source's comments come with the columns of the dataset. No user gave one yet.
        var columns = dataset["columns"]!;
        Assert.Equal(["order_id", "amount"], Texts(columns, "name"));
        Assert.Equal([null, "Before tax, as the till rang it up."], NullableTexts(columns, "sourceComment"));
        Assert.Equal([null, null], NullableTexts(columns, "comment"));

        // The columns of the table that the dataset does not have, in the table's order, each
        // as the table has it now: one that was left out, and one that cannot be part of a dataset.
        var others = dataset["otherColumns"]!;
        Assert.Equal(["customer", "place"], Texts(others, "name"));
        Assert.Equal("String", others[0]!["dataKind"]!.GetValue<string>());
        Assert.Equal(40, others[0]!["maxLength"]!.GetValue<int>());
        Assert.Null(others[0]!["unusable"]);
        Assert.Null(others[1]!["dataKind"]);
        Assert.Equal("No data kind represents its type, point.", others[1]!["unusable"]!.GetValue<string>());
        Assert.Equal([null, "Where it was sold."], NullableTexts(others, "comment"));

        // The table itself, before or without registering, has the same comments.
        var relation = await GetAsync($"/api/data-sources/{source}/relations/{schema}/orders/columns");
        Assert.Equal(
            [null, null, "Before tax, as the till rang it up.", "Where it was sold."], NullableTexts(relation, "comment"));
    }

    [Fact]
    public async Task ADatasetIsReturnedAsItIsReadBackWhenItIsRegistered()
    {
        var source = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = source }), HttpStatusCode.Created);
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        await Api.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint PRIMARY KEY, amount numeric(12, 2), place point);
            COMMENT ON COLUMN "{schema}".orders.amount IS 'Before tax.';
            """);

        var created = await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{source}/datasets",
                new { id = "orders", backingRelation = new { schema, name = "orders" }, columns = new[] { "order_id", "amount" } }),
            HttpStatusCode.Created);

        Assert.Equal("Before tax.", created["columns"]![1]!["sourceComment"]!.GetValue<string>());
        Assert.Equal(["place"], Texts(created["otherColumns"], "name"));
        Assert.Equal(created.ToJsonString(), (await GetAsync($"/api/data-sources/{source}/datasets/orders")).ToJsonString());
    }

    [Fact]
    public async Task AColumnIsGivenACommentAndHasItTakenAwayEachTimeAsARevision()
    {
        var (source, _) = await RegisterOrdersAsync();

        var preview = await ReadAsync(await SetAsync(source, "amount", "Net of tax.", preview: true), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            ["Insert 1 row into table data_source_registry.dataset_column_comment"], Texts(preview["steps"], "description"));
        Assert.Empty((await GetAsync($"/api/data-sources/{source}/datasets/orders/column-comments")).AsArray());

        Assert.Equal(HttpStatusCode.NoContent, (await SetAsync(source, "amount", "Net of tax.", "Agreed with finance")).StatusCode);
        var given = await GetAsync($"/api/data-sources/{source}/datasets/orders");
        Assert.Equal([null, "Net of tax."], NullableTexts(given["columns"], "comment"));
        Assert.Equal([null, "Before tax, as the till rang it up."], NullableTexts(given["columns"], "sourceComment"));

        // Empty text takes the comment away.
        Assert.Equal(HttpStatusCode.NoContent, (await SetAsync(source, "amount", "")).StatusCode);
        Assert.Equal([null, null], NullableTexts((await GetAsync($"/api/data-sources/{source}/datasets/orders"))["columns"], "comment"));

        var revisions = (await GetAsync($"/api/data-sources/{source}/datasets/orders/column-comments")).AsArray();
        Assert.Equal(["amount", "amount"], Texts(revisions, "column"));
        Assert.Equal([2, 1], revisions.Select(revision => revision!["revision"]!.GetValue<int>()));
        Assert.Equal([null, "Net of tax."], NullableTexts(revisions, "text"));
        Assert.Equal([null, "Agreed with finance"], NullableTexts(revisions, "comment"));
        Assert.Equal([ApiFixture.UserName, ApiFixture.UserName], Texts(revisions, "changedBy"));
        Assert.All(revisions, revision => Assert.True(revision!["changedAt"]!.GetValue<DateTimeOffset>() > DateTimeOffset.UnixEpoch));

        // The comment it has already is no change, and the preview says there is nothing to do.
        var same = await ReadAsync(await SetAsync(source, "amount", null, preview: true), HttpStatusCode.OK);
        Assert.True(same["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(same["steps"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await SetAsync(source, "amount", null)).StatusCode);
        Assert.Equal(2, (await GetAsync($"/api/data-sources/{source}/datasets/orders/column-comments")).AsArray().Count);
    }

    [Fact]
    public async Task ACommentIsRefusedForWhatIsNotThereAndWhenItCannotBeKept()
    {
        var (source, _) = await RegisterOrdersAsync();
        var missing = Unique("missing");

        // The table has the column, and the dataset left it out.
        await AssertProblemAsync(
            await SetAsync(source, "customer", "Who ordered."),
            HttpStatusCode.NotFound,
            $"Dataset 'orders' of data source '{source}' has no column named 'customer'.");
        await AssertProblemAsync(
            await SetAsync(source, "amount", "Net of tax.", dataset: missing),
            HttpStatusCode.NotFound,
            $"Dataset '{missing}' of data source '{source}' is not registered.");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/datasets/{missing}/column-comments"),
            HttpStatusCode.NotFound,
            "is not registered");
        await AssertProblemAsync(
            await SetAsync(source, "amount", new string('a', 2001)),
            HttpStatusCode.BadRequest,
            "has a comment of 2001 characters. It can have at most 2000.");
        await AssertProblemAsync(
            await SetAsync(source, "amount", "Net of tax.", preview: true, dataset: missing), HttpStatusCode.NotFound);

        Assert.Empty((await GetAsync($"/api/data-sources/{source}/datasets/orders/column-comments")).AsArray());
    }

    [Fact]
    public async Task ADatasetWithCommentsIsRemovedWithThem()
    {
        var (source, _) = await RegisterOrdersAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await SetAsync(source, "amount", "Net of tax.")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{source}/datasets/orders")).StatusCode);

        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/datasets/orders/column-comments"), HttpStatusCode.NotFound);
    }
}
