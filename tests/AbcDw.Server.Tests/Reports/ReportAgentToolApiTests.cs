using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The agent's tools for reports: it checks a definition and reads its pages at once, saves
/// and removes by proposing, which is made when the person confirms it, and reads what the
/// API answers its user. What answers is a script: nobody is asked over the network.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class ReportAgentToolApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Reports = "/api/reports";

    /// <summary>The tools that read what is kept, which every role has.</summary>
    private static readonly string[] ReportReadingTools = ["report_list", "report_get", "report_history"];

    /// <summary>The tools that carry a definition to check it, to read a page of it, or to list what can be chosen of a selection of it, which save nothing and every role has.</summary>
    private static readonly string[] ReportAskingTools = ["report_describe", "report_page", "report_options"];

    /// <summary>An API that offers the agent over a database of its own, with the calls defined, mapped, and filled.</summary>
    private async Task<TestApi> StartWithCallsAsync(IAgentProvider script)
    {
        var connection = await Api.CreateSetUpDatabaseAsync();
        var own = await StartAsync(script, connection);
        await CallReport.DefineAsync(own);
        await CallReport.SeedAsync(Api, own, new NpgsqlConnectionStringBuilder(connection).Database!);
        return own;
    }

    private static string?[] Of(JsonNode page, string output) =>
        page["rows"]!.AsArray().Select(row => row!["values"]![output]?.ToString()).ToArray();

    [Fact]
    public async Task TheAgentChecksAReportAndReadsItsPagesAtOnceAndSavesAndRemovesItByProposing()
    {
        var script = Script();
        await using var own = await StartWithCallsAsync(script);
        var definition = CallReport.Definition().ToJsonString();

        // The agent is told what the area covers, lists its tools, checks a definition, reads a page of it, and proposes to save it.
        script
            .Says(null, List("l1", "reports"))
            .Says(
                null,
                Use("d1", "report_describe", $$"""{"definition":{{definition}}}"""),
                Use("p1", "report_page", $$"""{"definition":{{definition}},"query":"geography","node":"countries"}"""))
            .Says(null, Use("s1", "report_save", $$"""{"id":"call-performance","definition":{{definition}}}"""))
            .Says("I have proposed the report.")
            .Says("It is saved.");
        var chat = await AskAsync(own.Client, "Please make a report of how the calls went.");
        var id = chat["id"]!.GetValue<Guid>();

        Assert.Contains("- Reports: what to show a person of the answers the semantic layer gives.", script.Requests[0].Instructions);
        // Before it lists anything it is told that a report can be narrowed by whoever reads it, and that a path says what is narrowed.
        Assert.Contains(
            "It can declare parameters that whoever reads it sets, a period and a choice of entities of a population, each bound " +
            "to queries by a path of fields, such as orders.lines.product, which says what of a row it narrows.",
            script.Requests[0].Instructions);
        var listed = JsonNode.Parse(Assert.Single(Results(script.Requests[1])).Content)!["tools"]!.AsArray();
        Assert.Equal(
            [.. ReportReadingTools, .. ReportAskingTools, "report_save", "report_remove"],
            listed.Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.Equal(
            ["report_save", "report_remove"],
            listed.Where(tool => tool!["changes"]?.GetValue<bool>() == true).Select(tool => tool!["name"]!.GetValue<string>()));

        // How a report is written is said once, with the tool that checks one, and the other tools point there.
        var whole = listed.ToJsonString();
        var describe = listed.Single(tool => tool!["name"]!.GetValue<string>() == "report_describe")!["how"]!.GetValue<string>();
        Assert.Contains("An aggregate node gives a row for each combination of the values of its", describe, StringComparison.Ordinal);
        Assert.Contains("The first level shows the root of the query", describe, StringComparison.Ordinal);
        Assert.Equal(1, whole.Split("An aggregate node gives a row for each combination").Length - 1);
        Assert.Contains("is said with report_describe", listed.Single(tool => tool!["name"]!.GetValue<string>() == "report_save")!.ToJsonString(), StringComparison.Ordinal);

        // It comes with an example, which is a report that holds: over the calls it is written for, it is checked and read.
        const string followedBy = " The same report with a period";
        const string inPlaceOf = "says in place of its schemaVersion: ";
        var example = JsonNode.Parse(describe[describe.IndexOf("{\"schemaVersion\"", StringComparison.Ordinal)..describe.IndexOf(followedBy, StringComparison.Ordinal)])!;
        var exampleChecked = await ReadAsync(await own.Client.PostAsJsonAsync($"{Reports}/describe", new { definition = example }), HttpStatusCode.OK);
        Assert.True(exampleChecked["holds"]!.GetValue<bool>(), exampleChecked.ToJsonString());
        var exampleRows = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Reports}/pages", new { definition = example, query = "by-country", node = "countries" }), HttpStatusCode.OK);
        Assert.Equal(["0.2", "0.6"], Of(exampleRows, "hot-rate"));

        // So is what the listing says turns it into a report with a period and a selection: it holds, and its pages are narrowed by what is set.
        Assert.Contains(
            "A report can declare parameters that whoever reads it sets: a period, and some entities of a population chosen by their keys.",
            describe, StringComparison.Ordinal);
        var dated = example.DeepClone().AsObject();
        foreach (var (name, value) in JsonNode.Parse($"{{{describe[(describe.IndexOf(inPlaceOf, StringComparison.Ordinal) + inPlaceOf.Length)..]}}}")!.AsObject())
        {
            dated[name] = value!.DeepClone();
        }

        var datedChecked = await ReadAsync(await own.Client.PostAsJsonAsync($"{Reports}/describe", new { definition = dated }), HttpStatusCode.OK);
        Assert.True(datedChecked["holds"]!.GetValue<bool>(), datedChecked.ToJsonString());
        var march = new { period = new { from = "2026-03-02", through = "2026-03-06" } };
        var datedRows = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Reports}/pages", new { definition = dated, query = "by-country", node = "countries", values = march }), HttpStatusCode.OK);
        Assert.Equal(["1", "0.5"], Of(datedRows, "hot-rate"));
        var datedTotal = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Reports}/pages", new { definition = dated, query = "total", node = "all", values = march }), HttpStatusCode.OK);
        Assert.Equal(["5"], Of(datedTotal, "calls"));

        // The example is of version 3, and its selection is of the people a call goes to: what can be chosen is listed, and
        // chosen, it narrows the calls to those that went to them, alone and with the period.
        Assert.Equal(3, dated["schemaVersion"]!.GetValue<int>());
        var people = await ReadAsync(await own.Client.PostAsJsonAsync($"{Reports}/options", new { definition = dated, parameter = "person" }), HttpStatusCode.OK);
        var keys = people["options"]!.AsArray().Select(option => option!["key"]!.GetValue<long>()).ToArray();
        Assert.True(keys.Length > 1);
        var chosen = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Reports}/pages", new { definition = dated, query = "total", node = "all", values = new { person = new[] { keys[0] } } }),
            HttpStatusCode.OK);
        var ofOne = int.Parse(Of(chosen, "calls")[0]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(ofOne, 1, 9);
        var ofAll = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Reports}/pages", new { definition = dated, query = "total", node = "all", values = new { person = keys } }), HttpStatusCode.OK);
        Assert.Equal(["10"], Of(ofAll, "calls"));

        // Checking and reading a page save nothing, so they are run and not proposed.
        var asked = Results(script.Requests[2]);
        Assert.All(asked, result => Assert.False(result.IsError || result.IsProposal, result.Content));
        var described = JsonNode.Parse(asked[0].Content)!;
        Assert.True(described["holds"]!.GetValue<bool>());
        Assert.Equal(["overview", "geography"], described["queries"]!.AsArray().Select(query => query!["id"]!.GetValue<string>()));
        var countries = JsonNode.Parse(asked[1].Content)!;
        Assert.Equal(["CA", "US"], Of(countries, "label"));
        Assert.Equal(["0.2", "0.6"], Of(countries, "hot-rate"));

        // Saving is proposed. Nothing is kept until the person confirms, and then it is under their name, with why they said.
        Assert.True(Results(script.Requests[3])[^1].IsProposal);
        Assert.Empty((await ReadAsync(await own.Client.GetAsync(Reports), HttpStatusCode.OK)).AsArray());
        var decided = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/s1", new { comment = "What sales looks at each morning." }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(own.Client, id);
        var history = await ReadAsync(await own.Client.GetAsync($"{Reports}/call-performance/history"), HttpStatusCode.OK);
        Assert.Equal(
            (1, "Registered", ApiFixture.UserName, "What sales looks at each morning."),
            (history[0]!["revision"]!.GetValue<int>(), history[0]!["change"]!.GetValue<string>(), history[0]!["changedBy"]!.GetValue<string>(),
                history[0]!["comment"]!.GetValue<string>()));

        // What a tool reads is what the API answers the same user, and a row is opened with the identity a page gave it.
        var before = script.Requests.Count;
        var us = countries["rows"]![1]!["identity"]!.ToJsonString();
        script
            .Says(
                null,
                Use("r1", "report_list"),
                Use("r2", "report_get", """{"id":"call-performance"}"""),
                Use("r3", "report_history", """{"id":"call-performance"}"""),
                Use("r4", "report_page", $$"""{"report":"call-performance","revision":1,"query":"geography","node":"states","ancestors":[{"node":"countries","identity":{{us}}}],"limit":1,"offset":1}"""),
                Use("r5", "report_page", """{"report":"call-performance","revision":1,"query":"geography","node":"states","ancestors":[{"node":"countries","identity":{"country":"ZZ"}}]}"""),
                Use("r6", "report_get", """{"id":"never-there"}"""),
                Use("r7", "report_page", """{"report":"call-performance","query":"overview","node":"summary"}"""),
                Use("r8", "report_page", """{"report":"call-performance","revision":2,"query":"overview","node":"summary"}"""))
            .Says("New Hampshire has two of the five calls of the United States.");
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "What share of the calls is New Hampshire's?" }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);

        var read = Results(script.Requests[before + 1]);
        string[] paths = [Reports, $"{Reports}/call-performance", $"{Reports}/call-performance/history"];
        for (var at = 0; at < paths.Length; at++)
        {
            Assert.False(read[at].IsError, read[at].Content);
            Assert.Equal(
                (await ReadAsync(await own.Client.GetAsync(paths[at]), HttpStatusCode.OK)).ToJsonString(),
                JsonNode.Parse(read[at].Content)!.ToJsonString());
        }

        Assert.False(read[3].IsError, read[3].Content);
        var second = JsonNode.Parse(read[3].Content)!;
        Assert.Equal(["NH"], Of(second, "label"));
        Assert.Equal(["0.4"], Of(second, "share-of-parent"));

        // What the API refuses its user is told to the agent as it is told to them.
        Assert.True(read[4].IsError);
        Assert.Contains("is not a row of that node now", read[4].Content, StringComparison.Ordinal);
        Assert.True(read[5].IsError);
        Assert.Contains("There is no report 'never-there'.", read[5].Content, StringComparison.Ordinal);

        // A page of a kept report says the revision it was read at, and one the report is not at is told as such.
        Assert.True(read[6].IsError);
        Assert.Contains("says the revision the report was read at", read[6].Content, StringComparison.Ordinal);
        Assert.True(read[7].IsError);
        Assert.Contains("is at revision 1, and the page was asked of revision 2", read[7].Content, StringComparison.Ordinal);

        // A change says the revision it was made from. One made from another is proposed, and refused when it is confirmed.
        before = script.Requests.Count;
        script
            .Says(
                null,
                Use("s2", "report_save", $$"""{"id":"call-performance","definition":{{definition.Replace("Call performance", "How the calls went", StringComparison.Ordinal)}},"basedOn":7}"""))
            .Says("I have proposed the new title.")
            .Says("The report is not at that revision.")
            .Says(null, Use("x1", "report_remove", """{"id":"call-performance","basedOn":1}"""))
            .Says("I have proposed to remove it.")
            .Says("It is removed.");
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "Give it a better title." }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);
        var stale = await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/s2", new { }), HttpStatusCode.Accepted);
        Assert.True(stale["decisions"]![0]!["isError"]!.GetValue<bool>());
        Assert.Contains("is at revision 1, and has no revision 7", stale["decisions"]![0]!["content"]!.ToString(), StringComparison.Ordinal);
        await ReadOnceAnsweredAsync(own.Client, id);
        Assert.Equal(1, (await ReadAsync(await own.Client.GetAsync($"{Reports}/call-performance"), HttpStatusCode.OK))["revision"]!.GetValue<int>());

        // Removing is proposed too, with the revision that is removed, and why goes where the history keeps it.
        await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "Then remove it." }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(own.Client, id);
        Assert.NotNull(await ReadAsync(await own.Client.GetAsync($"{Reports}/call-performance"), HttpStatusCode.OK));
        var removed = await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/x1", new { comment = "No one reads it." }), HttpStatusCode.Accepted);
        Assert.False(removed["decisions"]![0]!["isError"]!.GetValue<bool>(), removed["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(own.Client, id);
        await AssertProblemAsync(await own.Client.GetAsync($"{Reports}/call-performance"), HttpStatusCode.NotFound);
        var after = await ReadAsync(await own.Client.GetAsync($"{Reports}/call-performance/history"), HttpStatusCode.OK);
        Assert.Equal(("Removed", "No one reads it."), (after[0]!["change"]!.GetValue<string>(), after[0]!["comment"]!.GetValue<string>()));
    }

    [Fact]
    public async Task AConsumersAgentSavesAReportForThemAndHasNoToolThatRemovesOne()
    {
        var script = Script();
        await using var own = await StartWithCallsAsync(script);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var definition = CallReport.Definition().ToJsonString();

        script
            .Says(
                null,
                List("l1", "reports"),
                Use("p1", "report_page", $$"""{"definition":{{definition}},"query":"overview","node":"summary"}"""),
                Use("x1", "report_remove", """{"id":"call-performance","basedOn":1}"""),
                Use("s1", "report_save", $$"""{"id":"call-performance","definition":{{definition}}}"""))
            .Says("I have proposed the report.")
            .Says("It is saved.");
        var chat = await AskAsync(consumer, "Please make a report of how the calls went.");

        var results = Results(script.Requests[1]);
        Assert.Equal([.. ReportReadingTools, .. ReportAskingTools, "report_save"], Listed(results[0].Content));
        Assert.False(results[1].IsError, results[1].Content);
        Assert.Equal(["10"], Of(JsonNode.Parse(results[1].Content)!, "calls"));
        Assert.Equal((true, false), (results[2].IsError, results[2].IsProposal));
        Assert.Equal("There is no tool 'report_remove'. Call list_tools for the tools there are.", results[2].Content);
        Assert.True(results[3].IsProposal);

        // Confirmed, the report is theirs to have saved.
        var decided = await ReadAsync(
            await consumer.PostAsJsonAsync($"{Chats}/{chat["id"]!.GetValue<Guid>()}/proposals/s1", new { }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(consumer, chat["id"]!.GetValue<Guid>());
        var history = await ReadAsync(await consumer.GetAsync($"{Reports}/call-performance/history"), HttpStatusCode.OK);
        Assert.Equal("carla", history[0]!["changedBy"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhatTheAgentWritesForOneReportIsNotSavedOverAnother()
    {
        var script = Script();
        await using var own = await StartWithCallsAsync(script);
        var other = CallReport.Definition(report =>
        {
            report["id"] = "other-calls";
            report["title"] = "Other calls";
        });
        foreach (var each in new[] { CallReport.Definition(), other })
        {
            await ReadAsync(await own.Client.PutAsJsonAsync($"{Reports}/{each["id"]}", new { definition = each }), HttpStatusCode.OK);
        }

        // The tool names the report it saves apart from the definition. Both are at revision 1, so the revision tells nothing of which was read.
        other["title"] = "Written for the other";
        script
            .Says(null, Use("s1", "report_save", $$"""{"id":"call-performance","definition":{{other.ToJsonString()}},"basedOn":1}"""))
            .Says("I have proposed the change.")
            .Says("It was refused: the definition is of another report.");
        var chat = await AskAsync(own.Client, "Give the call report another title.");
        var id = chat["id"]!.GetValue<Guid>();
        var decided = await ReadAsync(await own.Client.PostAsJsonAsync($"{Chats}/{id}/proposals/s1", new { }), HttpStatusCode.Accepted);
        Assert.True(decided["decisions"]![0]!["isError"]!.GetValue<bool>());
        Assert.Contains(
            "The definition is of 'other-calls', and the address names 'call-performance'", decided["decisions"]![0]!["content"]!.ToString(),
            StringComparison.Ordinal);
        await ReadOnceAnsweredAsync(own.Client, id);

        foreach (var (report, title) in new[] { ("call-performance", "Call performance"), ("other-calls", "Other calls") })
        {
            var kept = await ReadAsync(await own.Client.GetAsync($"{Reports}/{report}"), HttpStatusCode.OK);
            Assert.Equal((1, title), (kept["revision"]!.GetValue<int>(), kept["definition"]!["title"]!.GetValue<string>()));
            Assert.Single((await ReadAsync(await own.Client.GetAsync($"{Reports}/{report}/history"), HttpStatusCode.OK)).AsArray());
        }
    }

    [Fact]
    public async Task TheAgentDraftsAReportWithAPeriodLooksAtItNarrowedAndProposesTheReportWithoutWhatWasSet()
    {
        var script = Script();
        await using var own = await StartWithCallsAsync(script);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer, "carla");
        var definition = CallReport.Dated().ToJsonString();
        const string march = """{"period":{"from":"2026-03-02","through":"2026-03-06"}}""";
        const string reversed = """{"period":{"from":"2026-03-06","through":"2026-03-02"}}""";
        const string undeclared = """{"region":{"from":"2026-03-02","through":"2026-03-06"}}""";
        const string nothing = "{}";

        // A draft with a period is checked, looked at with the period set, and proposed. Checking and looking save nothing, so they are run.
        script
            .Says(
                null,
                Use("d1", "report_describe", $$"""{"definition":{{definition}}}"""),
                Use("p1", "report_page", $$"""{"definition":{{definition}},"query":"overview","node":"summary","values":{{march}}}"""),
                Use("p2", "report_page", $$"""{"definition":{{definition}},"query":"geography","node":"countries","values":{{march}}}"""),
                Use("p3", "report_page", $$"""{"definition":{{definition}},"query":"geography","node":"countries"}"""),
                Use("p4", "report_page", $$"""{"definition":{{definition}},"query":"overview","node":"summary","values":{{reversed}}}"""),
                Use("p5", "report_page", $$"""{"definition":{{definition}},"query":"overview","node":"summary","values":{{undeclared}}}"""),
                Use("s1", "report_save", $$"""{"id":"call-performance","definition":{{definition}}}"""))
            .Says("I have proposed the report. With the 2nd to the 6th of March set it shows five calls.")
            .Says("It is saved.");
        var chat = await AskAsync(consumer, "Please make the call report, with a way to pick the days.");
        var id = chat["id"]!.GetValue<Guid>();

        var results = Results(script.Requests[1]);
        Assert.All(results.Take(4), result => Assert.False(result.IsError || result.IsProposal, result.Content));
        Assert.True(JsonNode.Parse(results[0].Content)!["holds"]!.GetValue<bool>());
        Assert.Equal(["5"], Of(JsonNode.Parse(results[1].Content)!, "calls"));
        Assert.Equal(["1", "0.5"], Of(JsonNode.Parse(results[2].Content)!, "hot-rate"));
        Assert.Equal(["0.2", "0.6"], Of(JsonNode.Parse(results[3].Content)!, "hot-rate"));

        // What is wrong with what was set is told to the agent as it is told to anyone: where it is, and what to put right.
        Assert.True(results[4].IsError);
        Assert.Contains("$.values.period", results[4].Content, StringComparison.Ordinal);
        Assert.Contains("ends on 2026-03-02, before it starts on 2026-03-06", results[4].Content, StringComparison.Ordinal);
        Assert.True(results[5].IsError);
        Assert.Contains("declares no such parameter. It declares: period.", results[5].Content, StringComparison.Ordinal);

        // What is proposed, and saved once the person confirms, is the report with its period declared, and no day anyone set.
        Assert.True(results[6].IsProposal);
        Assert.Empty((await ReadAsync(await consumer.GetAsync(Reports), HttpStatusCode.OK)).AsArray());
        var decided = await ReadAsync(await consumer.PostAsJsonAsync($"{Chats}/{id}/proposals/s1", new { }), HttpStatusCode.Accepted);
        Assert.False(decided["decisions"]![0]!["isError"]!.GetValue<bool>(), decided["decisions"]![0]!["content"]!.ToString());
        await ReadOnceAnsweredAsync(consumer, id);
        var kept = await ReadAsync(await consumer.GetAsync($"{Reports}/call-performance"), HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(CallReport.Dated(), kept["definition"]));
        var history = await ReadAsync(await consumer.GetAsync($"{Reports}/call-performance/history"), HttpStatusCode.OK);
        Assert.Equal("carla", history[0]!["changedBy"]!.GetValue<string>());
        Assert.DoesNotContain("2026-03", kept.ToJsonString() + history.ToJsonString(), StringComparison.Ordinal);

        // The kept report is read by the agent with the same values, and gives what the API gives the same person with them.
        var before = script.Requests.Count;
        script
            .Says(
                null,
                Use("k1", "report_page", $$"""{"report":"call-performance","revision":1,"query":"geography","node":"countries","values":{{march}}}"""),
                Use("k2", "report_page", $$"""{"report":"call-performance","revision":1,"query":"overview","node":"summary","values":{{nothing}}}"""))
            .Says("In those days the United States had four calls, two of them hot.");
        await ReadAsync(await consumer.PostAsJsonAsync($"{Chats}/{id}/messages", new { text = "And from the 2nd to the 6th of March?" }), HttpStatusCode.Accepted);
        await ReadOnceAnsweredAsync(consumer, id);
        var read = Results(script.Requests[before + 1]);
        Assert.All(read, result => Assert.False(result.IsError, result.Content));
        var same = await ReadAsync(
            await consumer.PostAsJsonAsync(
                $"{Reports}/pages",
                new { report = "call-performance", revision = 1, query = "geography", node = "countries", values = new { period = new { from = "2026-03-02", through = "2026-03-06" } } }),
            HttpStatusCode.OK);
        Assert.Equal(same.ToJsonString(), JsonNode.Parse(read[0].Content)!.ToJsonString());
        Assert.Equal(["1", "0.5"], Of(same, "hot-rate"));
        Assert.Equal(["10"], Of(JsonNode.Parse(read[1].Content)!, "calls"));
    }
}
