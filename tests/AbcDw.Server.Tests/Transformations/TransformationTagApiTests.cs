using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The tags transformations can be marked with, through the API: one is created, listed,
/// given another name, and deleted, each with what the change would do first, and what is no
/// tag is refused in words. And transformations marked with them: where one is defined, and
/// by an endpoint that changes nothing else.
/// </summary>
public sealed class TransformationTagApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Tags = "/api/transformation-tags";

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    private static async Task<JsonNode> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync(path), HttpStatusCode.OK);

    /// <summary>The names of the tags that are listed, in the order they are listed in.</summary>
    private static async Task<string[]> NamesAsync(HttpClient client) =>
        (await GetAsync(client, Tags)).AsArray().Select(tag => Text(tag!["name"])).ToArray();

    [Fact]
    public async Task ATagIsCreatedListedGivenAnotherNameAndDeleted()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync());
        var client = own.Client;
        var gold = new { name = "  gold ", description = "Ready for reports.", color = "Yellow" };

        // There is none to begin with.
        Assert.Empty((await GetAsync(client, Tags)).AsArray());

        // What creating one would do is said first, and creates nothing.
        var would = await ReadAsync(await client.PostAsJsonAsync($"{Tags}?preview=true", gold), HttpStatusCode.OK);
        Assert.True(would["wouldSucceed"]!.GetValue<bool>());
        Assert.Single(would["steps"]!.AsArray());
        Assert.Empty((await GetAsync(client, Tags)).AsArray());

        // Created, it has a number, its name without the spaces around it, and who created it.
        var response = await client.PostAsJsonAsync(Tags, gold);
        var created = await ReadAsync(response, HttpStatusCode.Created);
        Assert.Equal(
            (1, "gold", "Ready for reports.", "Yellow", ApiFixture.UserName),
            (created["id"]!.GetValue<int>(), Text(created["name"]), Text(created["description"]), Text(created["color"]),
                Text(created["changedBy"])));
        Assert.NotNull(created["changedAt"]);
        Assert.EndsWith($"{Tags}/1", response.Headers.Location!.ToString());

        // A tag needs only a name. The tags are listed by name, whatever their capitals.
        var silver = await ReadAsync(await client.PostAsJsonAsync(Tags, new { name = "Silver" }), HttpStatusCode.Created);
        await ReadAsync(await client.PostAsJsonAsync(Tags, new { name = "bronze", description = "  " }), HttpStatusCode.Created);
        Assert.Equal((2, (JsonNode?)null, (JsonNode?)null), (silver["id"]!.GetValue<int>(), silver["description"], silver["color"]));
        Assert.Equal(["bronze", "gold", "Silver"], await NamesAsync(client));
        Assert.Null((await GetAsync(client, $"{Tags}/3"))["description"]);

        // An engineer gives it another name, and it stays the same tag. What is left out is taken away.
        var engineer = await own.SignedInAsAsync(UserRole.Engineer);
        var renamed = new { name = "Gold layer", color = "Orange" };
        Assert.True(
            (await ReadAsync(await engineer.PutAsJsonAsync($"{Tags}/1?preview=true", renamed), HttpStatusCode.OK))["wouldSucceed"]!
                .GetValue<bool>());
        Assert.Equal("gold", Text((await GetAsync(client, $"{Tags}/1"))["name"]));
        var changed = await ReadAsync(await engineer.PutAsJsonAsync($"{Tags}/1", renamed), HttpStatusCode.OK);
        Assert.Equal(
            (1, "Gold layer", "Orange", "test_engineer"),
            (changed["id"]!.GetValue<int>(), Text(changed["name"]), Text(changed["color"]), Text(changed["changedBy"])));
        Assert.Null(changed["description"]);
        Assert.Equal(["bronze", "Gold layer", "Silver"], await NamesAsync(client));

        // A consumer reads the tags and changes none.
        var consumer = await own.SignedInAsAsync(UserRole.Consumer);
        Assert.Equal(3, (await GetAsync(consumer, Tags)).AsArray().Count);
        await GetAsync(consumer, $"{Tags}/1");
        await AssertProblemAsync(await consumer.PostAsJsonAsync(Tags, new { name = "platinum" }), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await consumer.PutAsJsonAsync($"{Tags}/1", renamed), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await consumer.DeleteAsync($"{Tags}/1"), HttpStatusCode.Forbidden);

        // Deleted, once what that would do was said, it is gone.
        Assert.True((await ReadAsync(await client.DeleteAsync($"{Tags}/1?preview=true"), HttpStatusCode.OK))["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(3, (await GetAsync(client, Tags)).AsArray().Count);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Tags}/1")).StatusCode);
        Assert.Equal(["bronze", "Silver"], await NamesAsync(client));
        await AssertProblemAsync(await client.GetAsync($"{Tags}/1"), HttpStatusCode.NotFound, "There is no tag with the number 1.");
        await AssertProblemAsync(await client.PutAsJsonAsync($"{Tags}/1", renamed), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.DeleteAsync($"{Tags}/1"), HttpStatusCode.NotFound);
    }

    /// <summary>The names of the tags something says it is marked with, or was given or lost, in the order it says them.</summary>
    private static string[] Named(JsonNode? tags) =>
        tags!.AsArray().Select(tag => tag is JsonValue ? Text(tag) : Text(tag!["name"])).ToArray();

    [Fact]
    public async Task ATransformationIsMarkedWithTagsWhereItIsDefinedAndByThemselves()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync());
        var client = own.Client;
        const string One = "/api/transformations/one";
        object Definition(string? name, int[]? tagIds, string id = "one") => new
        {
            id,
            name,
            sql = "SELECT 1 AS n",
            columns = new[] { new { name = "n", dataKind = "Int32", isNullable = false } },
            mergeKeyColumns = new[] { "n" },
            tagIds,
        };
        foreach (var name in new[] { "gold", "silver", "bronze" })
        {
            await ReadAsync(await client.PostAsJsonAsync(Tags, new { name, color = "Gray" }), HttpStatusCode.Created);
        }

        // Registered with tags, it says them in order of their names, and its first entry says it was given them.
        var registered = await ReadAsync(
            await client.PostAsJsonAsync("/api/transformations", Definition(null, [2, 1])), HttpStatusCode.Created);
        Assert.Equal(["gold", "silver"], Named(registered["tags"]));
        Assert.Equal((1, "Gray"), (registered["tags"]![0]!["id"]!.GetValue<int>(), Text(registered["tags"]![0]!["color"])));
        var first = Assert.Single((await GetAsync(client, $"{One}/changes")).AsArray())!;
        Assert.Equal(("Registered", "gold,silver", ""), (
            Text(first["kind"]), string.Join(",", Named(first["tagsAdded"])), string.Join(",", Named(first["tagsRemoved"]))));

        // The list of transformations says the tags of each, and the list of tags how many each marks.
        Assert.Equal(["gold", "silver"], Named((await GetAsync(client, "/api/transformations"))[0]!["tags"]));
        Assert.Equal(
            [("bronze", 0), ("gold", 1), ("silver", 1)],
            (await GetAsync(client, Tags)).AsArray().Select(tag => (Text(tag!["name"]), tag["transformationCount"]!.GetValue<int>())));

        // Marked with other tags by themselves, once what that would do was said: its definition stays at its revision.
        var marking = new { tagIds = new[] { 3, 2 }, comment = "Reclassified" };
        var would = await ReadAsync(await client.PutAsJsonAsync($"{One}/tags?preview=true", marking), HttpStatusCode.OK);
        Assert.True(would["wouldSucceed"]!.GetValue<bool>());
        Assert.NotEmpty(would["steps"]!.AsArray());
        Assert.Equal(["gold", "silver"], Named((await GetAsync(client, One))["tags"]));
        var marked = await ReadAsync(await client.PutAsJsonAsync($"{One}/tags", marking), HttpStatusCode.OK);
        Assert.Equal(["bronze", "silver"], Named(marked["tags"]));
        Assert.Equal(1, marked["revision"]!.GetValue<int>());
        var latest = (await GetAsync(client, $"{One}/changes"))[0]!;
        Assert.Equal(("TagsChanged", "bronze", "gold", "Reclassified", ApiFixture.UserName), (
            Text(latest["kind"]), string.Join(",", Named(latest["tagsAdded"])), string.Join(",", Named(latest["tagsRemoved"])),
            Text(latest["comment"]), Text(latest["changedBy"])));

        // Marked with what it has, nothing is done.
        Assert.Empty(
            (await ReadAsync(await client.PutAsJsonAsync($"{One}/tags?preview=true", marking), HttpStatusCode.OK))["steps"]!.AsArray());

        // A change that does not say the tags keeps them, and one that says them changes them in the same entry.
        var renamed = await ReadAsync(await client.PutAsJsonAsync(One, Definition("One", null)), HttpStatusCode.OK);
        Assert.Equal(["bronze", "silver"], Named(renamed["tags"]));
        var untagged = await ReadAsync(await client.PutAsJsonAsync(One, Definition("The one", [])), HttpStatusCode.OK);
        Assert.Empty(untagged["tags"]!.AsArray());
        latest = (await GetAsync(client, $"{One}/changes"))[0]!;
        Assert.Equal(("Changed", "The one", "bronze,silver"), (
            Text(latest["kind"]), Text(latest["name"]), string.Join(",", Named(latest["tagsRemoved"]))));

        // What is no tag, a tag twice, and what is no transformation are refused in words.
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{One}/tags", new { tagIds = new[] { 1, 99 } }),
            HttpStatusCode.Conflict,
            "There is no tag with the number 99.");
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{One}/tags", new { tagIds = new[] { 1, 1 } }),
            HttpStatusCode.BadRequest,
            "lists the tag with the number 1 more than once");
        await AssertProblemAsync(
            await client.PutAsJsonAsync("/api/transformations/none/tags", new { tagIds = new[] { 1 } }), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await client.PostAsJsonAsync("/api/transformations", Definition(null, [99], "two")),
            HttpStatusCode.Conflict,
            "There is no tag with the number 99.");
        await AssertProblemAsync(await client.GetAsync("/api/transformations/two"), HttpStatusCode.NotFound);

        // An engineer marks it, and a consumer reads its tags and marks nothing.
        var engineer = await own.SignedInAsAsync(UserRole.Engineer);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer);
        await ReadAsync(await engineer.PutAsJsonAsync($"{One}/tags", new { tagIds = new[] { 1 } }), HttpStatusCode.OK);
        Assert.Equal(["gold"], Named((await GetAsync(consumer, One))["tags"]));
        await AssertProblemAsync(await consumer.PutAsJsonAsync($"{One}/tags", new { tagIds = new[] { 2 } }), HttpStatusCode.Forbidden);

        // Deleting a tag warns which transformations lose it, and takes it from them with an entry that says so.
        var deleting = await ReadAsync(await client.DeleteAsync($"{Tags}/1?preview=true"), HttpStatusCode.OK);
        Assert.Equal("1 transformation is marked with it, and loses it: one.", Text(Assert.Single(deleting["warnings"]!.AsArray())));
        Assert.Empty((await ReadAsync(await client.DeleteAsync($"{Tags}/2?preview=true"), HttpStatusCode.OK))["warnings"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Tags}/1")).StatusCode);
        Assert.Empty((await GetAsync(client, One))["tags"]!.AsArray());
        latest = (await GetAsync(client, $"{One}/changes"))[0]!;
        Assert.Equal(("TagsChanged", "gold"), (Text(latest["kind"]), string.Join(",", Named(latest["tagsRemoved"]))));

        // A transformation that is marked is removed like any other, and leaves its tags behind.
        await ReadAsync(await client.PutAsJsonAsync($"{One}/tags", new { tagIds = new[] { 2 } }), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(One)).StatusCode);
        Assert.Equal(
            [("bronze", 0), ("silver", 0)],
            (await GetAsync(client, Tags)).AsArray().Select(tag => (Text(tag!["name"]), tag["transformationCount"]!.GetValue<int>())));
    }

    [Fact]
    public async Task WhatIsNoTagIsRefusedInWords()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync());
        var client = own.Client;
        await ReadAsync(await client.PostAsJsonAsync(Tags, new { name = "gold" }), HttpStatusCode.Created);
        await ReadAsync(await client.PostAsJsonAsync(Tags, new { name = "silver" }), HttpStatusCode.Created);

        // A tag needs a name, of one line that is not too long.
        await AssertProblemAsync(await client.PostAsJsonAsync(Tags, new { }), HttpStatusCode.BadRequest, "A tag needs a name.");
        await AssertProblemAsync(await client.PostAsJsonAsync(Tags, new { name = "   " }), HttpStatusCode.BadRequest, "A tag needs a name.");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Tags, new { name = new string('n', 41) }),
            HttpStatusCode.BadRequest,
            "The name of the tag has 41 characters. The most allowed is 40.");
        await AssertProblemAsync(await client.PutAsJsonAsync($"{Tags}/1", new { name = "gold\nsilver" }), HttpStatusCode.BadRequest);

        // No two tags have names that count as the same, and a preview refuses what the change would.
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Tags, new { name = "Gold" }),
            HttpStatusCode.Conflict,
            "There is a tag 'gold' already. Names that differ only in their capitals count as the same.");
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Tags}/2", new { name = "gold" }), HttpStatusCode.Conflict, "There is a tag 'gold' already.");
        await AssertProblemAsync(await client.PostAsJsonAsync($"{Tags}?preview=true", new { name = "GOLD" }), HttpStatusCode.Conflict);

        // A tag can take its own name in other capitals, and giving it what it says changes nothing.
        var capitals = await ReadAsync(await client.PutAsJsonAsync($"{Tags}/1", new { name = "Gold" }), HttpStatusCode.OK);
        var same = await ReadAsync(await client.PutAsJsonAsync($"{Tags}/1?preview=true", new { name = "Gold" }), HttpStatusCode.OK);
        Assert.Equal("Gold", Text(capitals["name"]));
        Assert.Empty(same["steps"]!.AsArray());

        // What is no number names no tag.
        await AssertProblemAsync(await client.GetAsync($"{Tags}/gold"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.GetAsync($"{Tags}/99"), HttpStatusCode.NotFound, "There is no tag with the number 99.");
        Assert.Equal(["Gold", "silver"], await NamesAsync(client));
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpSaysSoInPlaceOfItsTags()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        foreach (var response in new[]
                 {
                     await own.Client.GetAsync(Tags),
                     await own.Client.PostAsJsonAsync(Tags, new { name = "gold" }),
                     await own.Client.PostAsJsonAsync($"{Tags}?preview=true", new { name = "gold" }),
                     await own.Client.DeleteAsync($"{Tags}/1"),
                 })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", Text(problem["code"]));
            Assert.Contains("transformation_registry.transformation_tag", Text(problem["detail"]));
        }
    }
}
