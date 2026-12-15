using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Creating a reference through the API with the indexes, foreign keys, and checks it is to
/// have, in the document a reference is read as.
/// </summary>
public sealed class ReferenceCreationApiTests(ApiFixture api) : ApiTests(api)
{
    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>A reference of regions keyed on a text <c>code</c> of at most 10 characters.</summary>
    private async Task<string> CreateRegionsAsync()
    {
        var id = Unique("reg");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", isNullable = false, maxLength = 10 },
                    new { name = "label", dataKind = "String", maxLength = 60 },
                },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.Created);
        return id;
    }

    /// <summary>
    /// The request that creates a reference of products keyed on <c>code</c>, with what is
    /// given here beside its columns, as JSON that is put in after them.
    /// </summary>
    private static string Products(string id, string more) => $$"""
        {
          "id": "{{id}}",
          "description": "What we sell.",
          "comment": "The catalogue starts here",
          "columns": [
            { "name": "code", "dataKind": "String", "isNullable": false, "maxLength": 20 },
            { "name": "region", "dataKind": "String", "maxLength": 10 },
            { "name": "label", "dataKind": "String", "maxLength": 60 },
            { "name": "notes", "dataKind": "String" },
            { "name": "price", "dataKind": "Decimal", "precision": 10, "scale": 2 },
            { "name": "status", "dataKind": "String", "maxLength": 20 },
            { "name": "rank", "dataKind": "Int32" }
          ],
          "keyColumns": ["code"]{{(more == "" ? "" : ", " + more)}}
        }
        """;

    private static string Everything(string regions) => $$"""
        "indexes": [
          { "columns": [{ "name": "region" }, { "name": "label" }] },
          { "columns": [{ "name": "rank", "isDescending": true }], "isUnique": true }
        ],
        "foreignKeys": [{ "columns": ["region"], "referencedReference": "{{regions}}" }],
        "checks": [
          { "condition": { "kind": "Compare", "column": "price", "comparison": "GreaterThanOrEqual", "values": ["0"] } },
          { "condition": { "kind": "OneOf", "column": "status", "values": ["active", "retired"] } }
        ]
        """;

    /// <summary>What a reference has beyond its columns, a line for each, as the API returns it.</summary>
    private static string[] Has(JsonNode reference) =>
    [
        .. reference["indexes"]!.AsArray().Select(index =>
            $"{index!["name"]!.GetValue<string>()}: " +
            string.Join(", ", index["columns"]!.AsArray().Select(column =>
                column!["name"]!.GetValue<string>() + (column["isDescending"]!.GetValue<bool>() ? " descending" : ""))) +
            (index["isUnique"]!.GetValue<bool>() ? " (unique)" : "")),
        .. reference["foreignKeys"]!.AsArray().Select(foreignKey =>
            $"{foreignKey!["name"]!.GetValue<string>()}: " +
            $"{string.Join(", ", foreignKey["columns"]!.AsArray().Select(column => column!.GetValue<string>()))} -> " +
            $"{foreignKey["referencedReference"]!.GetValue<string>()} " +
            $"({string.Join(", ", foreignKey["referencedColumns"]!.AsArray().Select(column => column!.GetValue<string>()))})"),
        .. reference["checks"]!.AsArray().Select(check =>
            $"{check!["name"]!.GetValue<string>()}: {check["description"]!.GetValue<string>()}"),
    ];

    [Fact]
    public async Task AReferenceIsCreatedWithItsIndexesForeignKeysAndChecksAndItsHistoryHasOneEntryForIt()
    {
        var regions = await CreateRegionsAsync();
        var id = Unique("prod");

        var created = await ReadAsync(
            await Client.PostAsync("/api/references", Json(Products(id, Everything(regions)))), HttpStatusCode.Created);

        string[] everything =
        [
            $"{id}__ix_1: region, label",
            $"{id}__ix_2: rank descending (unique)",
            $"{id}__fk_1: region -> {regions} (code)",
            $"{id}__ck_1: price is at least 0",
            $"{id}__ck_2: status is one of \"active\", \"retired\"",
        ];
        Assert.Equal(everything, Has(created));
        Assert.Equal(everything, Has(await GetAsync($"/api/references/{id}")));
        Assert.Equal("Compare", created["checks"]![0]!["condition"]!["kind"]!.GetValue<string>());

        var history = (await GetAsync($"/api/references/{id}/definition-changes")).AsArray();
        var entry = Assert.Single(history)!;
        Assert.Equal("Created", entry["kind"]!.GetValue<string>());
        Assert.Equal(
            [
                $"Foreign key: region to reference '{regions}' (code)",
                "Check: price is at least 0",
                "Check: status is one of \"active\", \"retired\"",
                "Index: ordered by region, label",
                "Index: unique, ordered by rank descending",
            ],
            entry["detail"]!.GetValue<string>().Split('\n'));
        Assert.Equal("The catalogue starts here", entry["comment"]!.GetValue<string>());
        Assert.Equal("What we sell.", entry["description"]!.GetValue<string>());

        // The rows are held to it from the first one on.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                $"/api/references/{id}/rows", new { rows = new[] { new { code = "A1", price = -1m } } }),
            HttpStatusCode.Conflict,
            "price is at least 0");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                $"/api/references/{id}/rows", new { rows = new[] { new { code = "A1", region = "nowhere" } } }),
            HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ThePreviewOfCreatingAReferenceListsWhatItIsGivenAndCreatesNothing()
    {
        var regions = await CreateRegionsAsync();
        var id = Unique("prod");

        var preview = await ReadAsync(
            await Client.PostAsync("/api/references?preview=true", Json(Products(id, Everything(regions)))),
            HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>(), preview["failureReason"]?.ToString());
        var steps = preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()).ToArray();
        Assert.Contains($"Create an index on table reference.{id}, ordered by region, label", steps);
        Assert.Contains($"Create a unique index on table reference.{id}, ordered by rank descending", steps);
        Assert.Contains(
            $"Create a foreign key from region of table reference.{id} to code of table reference.{regions}", steps);
        Assert.Contains($"Create a check on table reference.{id} that price is at least 0", steps);
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AReferenceAsItIsReadCanBePostedToCreateItAgain()
    {
        var regions = await CreateRegionsAsync();
        var id = Unique("prod");
        await ReadAsync(
            await Client.PostAsync("/api/references", Json(Products(id, Everything(regions)))), HttpStatusCode.Created);
        await ReadAsync(await Client.DeleteAsync($"/api/references/{id}/indexes/{id}__ix_1"), HttpStatusCode.OK);
        var read = await GetAsync($"/api/references/{id}");
        await Client.DeleteAsync($"/api/references/{id}");
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);

        // As it was read: names, the SQL of the checks, and their words included, none of which is kept.
        var again = await ReadAsync(
            await Client.PostAsync("/api/references", Json(read.ToJsonString())), HttpStatusCode.Created);

        Assert.Equal(
            [
                $"{id}__ix_1: rank descending (unique)",
                $"{id}__fk_1: region -> {regions} (code)",
                $"{id}__ck_1: price is at least 0",
                $"{id}__ck_2: status is one of \"active\", \"retired\"",
            ],
            Has(again));
        Assert.Equal("What we sell.", again["description"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(
        """ "indexes": [{ "columns": [{ "name": "colour" }] }] """,
        HttpStatusCode.BadRequest, "has no column named 'colour' to order an index by")]
    [InlineData(
        """ "indexes": [{ "columns": [{ "name": "notes" }] }] """,
        HttpStatusCode.BadRequest, "cannot be ordered by column 'notes': it holds text of any length")]
    [InlineData(
        """ "indexes": [{ "columns": [{ "name": "label" }], "includedColumns": ["region"] }] """,
        HttpStatusCode.BadRequest, "cannot be created with an index that keeps columns beyond the ones it is ordered by (region)")]
    [InlineData(
        """ "indexes": [{ "columns": [{ "name": "label" }] }, { "columns": [{ "name": "label" }], "isUnique": true }] """,
        HttpStatusCode.Conflict, "already has an index ordered by label")]
    [InlineData(
        """ "foreignKeys": [{ "columns": ["label"], "referencedReference": "REGIONS" }] """,
        HttpStatusCode.BadRequest, "it holds at most 60 characters and 'code' holds at most 10")]
    [InlineData(
        """ "foreignKeys": [{ "columns": ["region"], "referencedReference": "REGIONS", "cascadesDeletes": true }] """,
        HttpStatusCode.BadRequest, "cannot be created with a foreign key that removes its rows along with the row they refer to")]
    [InlineData(
        """ "foreignKeys": [{ "columns": ["region"], "referencedReference": "no_such_reference" }] """,
        HttpStatusCode.Conflict, "Reference 'no_such_reference', which reference")]
    [InlineData(
        """ "foreignKeys": [{ "columns": ["region"] }] """,
        HttpStatusCode.BadRequest, "needs a reference to refer to")]
    [InlineData(
        """ "checks": [{ "definition": "price >= 0" }] """,
        HttpStatusCode.BadRequest, "cannot be created with a check that is given as SQL")]
    [InlineData(
        """ "checks": [{ "condition": { "kind": "NotBlank", "column": "price" } }] """,
        HttpStatusCode.BadRequest, "because it holds Decimal values, not text")]
    [InlineData(
        """ "checks": [{ "condition": { "kind": "NotBlank", "column": "label" } }, { "condition": { "kind": "NotBlank", "column": "label" } }] """,
        HttpStatusCode.Conflict, "already has the check that label is not blank")]
    public async Task WhatAReferenceCannotBeGivenIsRefusedWithAndWithoutPreviewAndNothingIsCreated(
        string more, HttpStatusCode status, string detailContains)
    {
        var regions = await CreateRegionsAsync();
        var id = Unique("prod");
        var body = Products(id, more.Replace("REGIONS", regions));

        foreach (var path in new[] { "/api/references?preview=true", "/api/references" })
        {
            await AssertProblemAsync(await Client.PostAsync(path, Json(body)), status, detailContains);
            await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
        }

        // The reference that was to be referred to is as free to go as it was.
        await ReadAsync(await Client.DeleteAsync($"/api/references/{regions}?preview=true"), HttpStatusCode.OK);
    }
}
