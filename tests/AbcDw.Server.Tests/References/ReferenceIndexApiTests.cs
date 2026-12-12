using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Giving a reference indexes and taking them away through the API.</summary>
public sealed class ReferenceIndexApiTests(ApiFixture api) : ApiTests(api)
{
    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>
    /// A reference of products keyed on <c>code</c>, with a label and a rank an index can be
    /// ordered by, and notes that hold text of any length, which it cannot.
    /// </summary>
    private async Task<string> CreateProductsAsync()
    {
        var id = Unique();
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", isNullable = false, maxLength = 10 },
                    new { name = "label", dataKind = "String", maxLength = 60 },
                    new { name = "rank", dataKind = "Int32" },
                    new { name = "notes", dataKind = "String" },
                },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.Created);
        return id;
    }

    private async Task AddProductsAsync(string id, params (string Code, string? Label)[] products)
    {
        var rows = products.Select(product => new { code = product.Code, label = product.Label });
        await ReadAsync(await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows }), HttpStatusCode.OK);
    }

    /// <summary>An index of a reference on one line: its name, what it is ordered by, and whether it is unique.</summary>
    private static string[] Indexes(JsonNode reference) => reference["indexes"]!.AsArray()
        .Select(index =>
            $"{index!["name"]!.GetValue<string>()}: " +
            string.Join(", ", index["columns"]!.AsArray().Select(column =>
                column!["name"]!.GetValue<string>() + (column["isDescending"]!.GetValue<bool>() ? " desc" : ""))) +
            (index["isUnique"]!.GetValue<bool>() ? " (unique)" : ""))
        .ToArray();

    [Fact]
    public async Task AnIndexIsAddedReturnedWithTheReferenceAndDroppedByTheNameItWasGiven()
    {
        var id = await CreateProductsAsync();
        Assert.Empty(Indexes(await GetAsync($"/api/references/{id}")));

        // The request names no index: the answer says what the reference called it.
        var added = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", new
            {
                columns = new object[] { new { name = "label" }, new { name = "rank", isDescending = true } },
                isUnique = true,
            }),
            HttpStatusCode.OK);
        var plain = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", new { columns = new[] { new { name = "rank" } } }),
            HttpStatusCode.OK);

        Assert.Equal([$"{id}__ix_1: label, rank desc (unique)"], Indexes(added));
        Assert.Equal([$"{id}__ix_1: label, rank desc (unique)", $"{id}__ix_2: rank"], Indexes(plain));
        Assert.Empty(plain["indexes"]![0]!["includedColumns"]!.AsArray());
        Assert.Equal(4, plain["columns"]!.AsArray().Count);
        Assert.Equal(plain.ToJsonString(), (await GetAsync($"/api/references/{id}")).ToJsonString());

        var dropped = await ReadAsync(
            await Client.DeleteAsync($"/api/references/{id}/indexes/{id}__ix_1"), HttpStatusCode.OK);

        Assert.Equal([$"{id}__ix_2: rank"], Indexes(dropped));
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{id}/indexes/{id}__ix_1"),
            HttpStatusCode.NotFound,
            $"Reference '{id}' has no index named '{id}__ix_1'.");
    }

    [Fact]
    public async Task AddingAndDroppingCanBePreviewedByWhatTheIndexIsOrderedByAndChangeNothing()
    {
        var id = await CreateProductsAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", new { columns = new[] { new { name = "rank" } } }),
            HttpStatusCode.OK);

        var adding = await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/references/{id}/indexes?preview=true", new { columns = new[] { new { name = "label" } }, isUnique = true }),
            HttpStatusCode.OK);
        var dropping = await ReadAsync(
            await Client.DeleteAsync($"/api/references/{id}/indexes/{id}__ix_1?preview=true"), HttpStatusCode.OK);

        // The steps tell an index by its columns. Its name is in the SQL, where the database needs
        // it. The two steps after it record the change in the history of the reference's definition.
        Assert.True(adding["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Create a unique index on table reference.{id}, ordered by label",
            adding["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(3, adding["steps"]!.AsArray().Count);
        Assert.Contains($"{id}__ix_2", adding["steps"]![0]!["statements"]![0]!.GetValue<string>());
        Assert.True(dropping["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Drop an index from table reference.{id} if it exists",
            dropping["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(3, dropping["steps"]!.AsArray().Count);
        Assert.Equal([$"{id}__ix_1: rank"], Indexes(await GetAsync($"/api/references/{id}")));
    }

    [Theory]
    [InlineData("""{ }""", HttpStatusCode.BadRequest, "needs at least one column to be ordered by")]
    [InlineData("""{ "columns": [] }""", HttpStatusCode.BadRequest, "needs at least one column to be ordered by")]
    [InlineData("""{ "columns": [{ "name": "colour" }] }""", HttpStatusCode.BadRequest, "has no column named 'colour' to order an index by")]
    [InlineData("""{ "columns": [{ "name": "label" }, { "name": "label", "isDescending": true }] }""", HttpStatusCode.BadRequest, "cannot be ordered by column 'label' more than once")]
    [InlineData("""{ "columns": [{ "name": "notes" }] }""", HttpStatusCode.BadRequest, "it holds text of any length. Give the column a max length of at most 450 first.")]
    [InlineData("""{ "columns": [{ "isDescending": true }] }""", HttpStatusCode.BadRequest, null)]
    [InlineData("""{ "columns": [{ "name": "rank" }], "isUnique": true }""", HttpStatusCode.Conflict, "already has an index ordered by rank")]
    public async Task AnIndexThatCannotBeIsRefusedWithTheReasonInThePreviewAndWhenAdded(
        string body, HttpStatusCode status, string? detailContains)
    {
        var id = await CreateProductsAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", new { columns = new[] { new { name = "rank" } } }),
            HttpStatusCode.OK);

        foreach (var path in new[] { $"/api/references/{id}/indexes?preview=true", $"/api/references/{id}/indexes" })
        {
            await AssertProblemAsync(await Client.PostAsync(path, Json(body)), status, detailContains);
        }

        Assert.Equal([$"{id}__ix_1: rank"], Indexes(await GetAsync($"/api/references/{id}")));
    }

    [Fact]
    public async Task AUniqueIndexIsRefusedOverRowsThatRepeatAndKeepsRowsFromRepeatingOnceItIsThere()
    {
        var id = await CreateProductsAsync();
        await AddProductsAsync(id, ("A1", "Anvil"), ("A2", "Anvil"));
        var unique = new { columns = new[] { new { name = "label" } }, isUnique = true };
        var reason =
            $"Cannot create a unique index on reference.{id} ordered by label because some of its rows have the " +
            "same label as another row.";

        // The preview says so before anything is tried, in the same words as the refusal.
        var preview = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes?preview=true", unique), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(reason, preview["failureReason"]!.GetValue<string>());
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", unique), HttpStatusCode.Conflict, reason);
        Assert.Empty(Indexes(await GetAsync($"/api/references/{id}")));

        // Once the rows differ the index is made, and a row that would repeat a label is refused by its columns.
        await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "A2" },
                values = new { label = "Axle" },
            }),
            HttpStatusCode.OK);
        await ReadAsync(await Client.PostAsJsonAsync($"/api/references/{id}/indexes", unique), HttpStatusCode.OK);
        var rows = new[] { new { code = "A3", label = "Anvil" } };
        var refusal = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows }), HttpStatusCode.Conflict);
        Assert.Equal(
            $"Cannot add rows to reference.{id} because a row would have the same label as another row, which a " +
            "unique index of the table does not allow.",
            refusal["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnIndexedColumnIsNotDroppedUntilItsIndexIs()
    {
        var id = await CreateProductsAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", new { columns = new[] { new { name = "label" } } }),
            HttpStatusCode.OK);

        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new { drop = new[] { "label" } }),
            HttpStatusCode.Conflict,
            $"Cannot drop columns of reference.{id} that an index or foreign key uses: label.");

        await ReadAsync(await Client.DeleteAsync($"/api/references/{id}/indexes/{id}__ix_1"), HttpStatusCode.OK);
        var altered = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new { drop = new[] { "label" } }), HttpStatusCode.OK);
        Assert.Equal(3, altered["columns"]!.AsArray().Count);
    }

    [Fact]
    public async Task AReferenceIsCreatedWithoutIndexesAndAMissingOneHasNoneToChange()
    {
        var id = Unique();
        var withIndexes = $$"""
            {
              "id": "{{id}}",
              "columns": [{ "name": "code", "dataKind": "String", "isNullable": false }],
              "keyColumns": ["code"],
              "indexes": [{ "name": "ix_code", "columns": [{ "name": "code" }] }]
            }
            """;

        await AssertProblemAsync(
            await Client.PostAsync("/api/references", Json(withIndexes)),
            HttpStatusCode.BadRequest,
            $"Reference '{id}' is created without indexes. They are added to it once it exists.");
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);

        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/indexes", new { columns = new[] { new { name = "code" } } }),
            HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{id}/indexes/{id}__ix_1"), HttpStatusCode.NotFound);
    }
}
