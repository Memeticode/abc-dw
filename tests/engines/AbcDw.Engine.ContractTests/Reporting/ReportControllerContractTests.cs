using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The reports as their database keeps them: what is saved is read back, a report that does
/// not hold is not saved, a change is made from the latest revision or not at all, and every
/// report has its history. Each test has a database of its own, with the model of the calls
/// in its semantic layer.
/// </summary>
public abstract class ReportControllerContractTests(SqlEngineFixture engine)
{
    private static readonly SqlContext ByAda = new() { User = "ada", Comment = "First cut of the call report." };
    private static readonly SqlContext ByGrace = new() { User = "grace", Comment = "A title that says more." };

    private const string Id = "call-performance";

    /// <summary>The call report as the core's tests keep it, with line ends as the documents write them and none at its end.</summary>
    private static string CallPerformance { get; } = ReadFixture();

    private static string ReadFixture()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return File
                    .ReadAllText(Path.Combine(folder.FullName, "tests", "AbcDw.Core.Tests", "Reporting", "Fixtures", "call-performance.report.json"))
                    .Replace("\r\n", "\n")
                    .TrimEnd('\n');
            }
        }

        throw new InvalidOperationException("These tests read a fixture file of the solution, and no folder above the one they run in holds AbcDw.slnx.");
    }

    /// <summary>The call report, after something of it was changed.</summary>
    private static ReportDefinition Report(Action<JsonObject>? change = null)
    {
        var said = JsonNode.Parse(CallPerformance)!.AsObject();
        change?.Invoke(said);
        var report = ReportDocument.Read(said.ToJsonString(), out var errors);
        Assert.Empty(errors);
        return report!;
    }

    private static ReportDefinition Titled(string title) => Report(report => report["title"] = title);

    /// <summary>Runs a test over a database of its own and disposes it afterwards.</summary>
    /// <param name="test">The test.</param>
    /// <param name="withTables">Whether the database is set up. One that is has the calls in its semantic layer.</param>
    private async Task WithDatabaseAsync(Func<ISqlDbController, ReportController, Task> test, bool withTables = true)
    {
        var database = withTables ? await engine.CreateSetUpDatabaseAsync() : await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        if (withTables)
        {
            var semantic = new SemanticController(database);
            await semantic.SaveAsync(CallFixture.Person);
            await semantic.SaveAsync(CallFixture.Call(CallFixture.OfAllCalls));
            await semantic.SaveAsync(CallFixture.HotLeads());
        }

        await test(database, new ReportController(database));
    }

    private static async Task<SavedReport> SavedAsync(Task<ReportSaveResult> saving)
    {
        var result = await saving;
        Assert.Empty(result.Errors);
        Assert.True(result.IsSaved);
        return result.Saved!;
    }

    [Fact]
    public Task ADatabaseWithoutItsTablesSaysItIsNotSetUp() => WithDatabaseAsync(
        async (_, reports) =>
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => reports.GetAllAsync());
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => reports.GetAsync(Id));
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => reports.GetRevisionsAsync(Id));
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => reports.SaveAsync(Report(), basedOn: null));
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => reports.RemoveAsync(Id, basedOn: 1));
        },
        withTables: false);

    [Fact]
    public Task WhatIsSavedIsReadBackAsItWasSaid() => WithDatabaseAsync(async (_, reports) =>
    {
        Assert.Empty(await reports.GetAllAsync());
        Assert.Null(await reports.GetAsync(Id));
        Assert.Empty(await reports.GetRevisionsAsync(Id));

        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var saved = await reports.SaveAsync(Report(), basedOn: null, ByAda);
        Assert.True(saved.IsSaved);
        Assert.True(saved.IsChanged);
        Assert.Equal(1, saved.Saved!.Revision);

        // What is kept is the report whole, as the document writes it.
        var kept = Assert.IsType<SavedReport>(await reports.GetAsync(Id));
        Assert.Equal(1, kept.Revision);
        Assert.Equal(CallPerformance, ReportDocument.Write(kept.Definition));
        Assert.True(kept.Definition.Describe(CallFixture.CallModel()).IsValid);

        // Its history starts with that it was registered, by whom, when, and why.
        var entry = Assert.Single(await reports.GetRevisionsAsync(Id));
        Assert.Equal((Id, 1, ReportChange.Registered, CallPerformance, "ada", "First cut of the call report."),
            (entry.Id, entry.Revision, entry.Change, entry.Document, entry.ChangedBy, entry.Comment));
        Assert.InRange(entry.ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));

        // Another report is kept beside it, and all are listed by their IDs. One saved by no one known says no one.
        var count = Report(report =>
        {
            report["id"] = "all-calls";
            report["title"] = "All calls";
            report["root"] = report["root"]!["children"]![0]!.DeepClone();
        });
        await SavedAsync(reports.SaveAsync(count, basedOn: null));
        Assert.Equal([("all-calls", "All calls", 1), (Id, "Call performance", 1)],
            (await reports.GetAllAsync()).Select(each => (each.Definition.Id, each.Definition.Title, each.Revision)));
        var unsigned = Assert.Single(await reports.GetRevisionsAsync("all-calls"));
        Assert.Equal((null, null), (unsigned.ChangedBy, unsigned.Comment));

        // IDs are told apart exactly.
        Assert.Null(await reports.GetAsync("call"));
        Assert.Null(await reports.GetAsync("Call-Performance "));
    });

    [Fact]
    public Task AChangeIsTheNextRevisionAndSavingWhatIsKeptIsNone() => WithDatabaseAsync(async (_, reports) =>
    {
        var first = await SavedAsync(reports.SaveAsync(Report(), basedOn: null, ByAda));

        var changed = await reports.SaveAsync(Titled("How the calls went"), basedOn: first.Revision, ByGrace);
        Assert.True(changed.IsChanged);
        Assert.Equal(2, changed.Saved!.Revision);
        Assert.Equal("How the calls went", (await reports.GetAsync(Id))!.Definition.Title);

        // What the report says already is no change, whoever saves it and however it was written.
        var again = await reports.SaveAsync(Titled("How the calls went"), basedOn: 2, ByAda);
        Assert.True(again.IsSaved);
        Assert.False(again.IsChanged);
        Assert.Equal(2, again.Saved!.Revision);

        var history = await reports.GetRevisionsAsync(Id);
        Assert.Equal(
            [(2, ReportChange.Changed, "grace", "A title that says more."), (1, ReportChange.Registered, "ada", "First cut of the call report.")],
            history.Select(entry => (entry.Revision, entry.Change, entry.ChangedBy, entry.Comment)));
        Assert.Equal(ReportDocument.Write(Titled("How the calls went")), history[0].Document);
        Assert.Equal(CallPerformance, history[1].Document);
    });

    [Fact]
    public Task AChangeMadeFromARevisionThatIsNoLongerTheLatestIsRefused() => WithDatabaseAsync(async (_, reports) =>
    {
        await SavedAsync(reports.SaveAsync(Report(), basedOn: null, ByAda));

        // Two read the report at revision 1. One saves, and the other is told that it changed under them.
        await SavedAsync(reports.SaveAsync(Titled("How the calls went"), basedOn: 1, ByGrace));
        var stale = await Assert.ThrowsAsync<ReportConflictException>(() => reports.SaveAsync(Titled("Calls"), basedOn: 1, ByAda));
        Assert.Equal((Id, 1, 2), (stale.Report, stale.BasedOn, stale.Latest));
        Assert.Equal(
            "Report 'call-performance' was changed since revision 1, and is at revision 2 now. Read it again, and make the change to " +
            "what it says now. Nothing was saved.",
            stale.Message);

        // Nor is a stale change let through because it says what is kept already.
        await Assert.ThrowsAsync<ReportConflictException>(() => reports.SaveAsync(Titled("How the calls went"), basedOn: 1, ByAda));

        // A report that is to be new does not take the place of one that is there.
        var taken = await Assert.ThrowsAsync<ReportConflictException>(() => reports.SaveAsync(Titled("Calls"), basedOn: null, ByAda));
        Assert.Equal((null, 2), (taken.BasedOn, taken.Latest));
        Assert.StartsWith("There is a report 'call-performance' already, at revision 2.", taken.Message, StringComparison.Ordinal);

        // A revision the report never had, and a report there never was.
        var ahead = await Assert.ThrowsAsync<ReportConflictException>(() => reports.SaveAsync(Titled("Calls"), basedOn: 7, ByAda));
        Assert.Equal("Report 'call-performance' is at revision 2, and has no revision 7. Nothing was saved.", ahead.Message);
        var never = await Assert.ThrowsAsync<ReportConflictException>(
            () => reports.SaveAsync(Report(report => report["id"] = "calls"), basedOn: 1, ByAda));
        Assert.Equal(("calls", 1, null), (never.Report, never.BasedOn, never.Latest));
        Assert.Equal("There is no report 'calls', and never was. Nothing was saved.", never.Message);

        // Nothing of that was written.
        var kept = (await reports.GetAsync(Id))!;
        Assert.Equal((2, "How the calls went"), (kept.Revision, kept.Definition.Title));
        Assert.Equal(2, (await reports.GetRevisionsAsync(Id)).Count);
        Assert.Single(await reports.GetAllAsync());
    });

    [Fact]
    public Task OfTwoChangesMadeAtOnceFromTheSameRevisionOnlyOneIsKept() => WithDatabaseAsync(async (database, reports) =>
    {
        var revision = (await SavedAsync(reports.SaveAsync(Report(), basedOn: null, ByAda))).Revision;
        for (var round = 1; round <= 6; round++)
        {
            // Each from a controller of its own, as two hosts would.
            var (one, other) = ($"Round {round}, by ada", $"Round {round}, by grace");
            var from = revision;
            var changes = new[]
            {
                Task.Run(() => new ReportController(database).SaveAsync(Titled(one), from, ByAda)),
                Task.Run(() => new ReportController(database).SaveAsync(Titled(other), from, ByGrace)),
            };
            var refusals = new List<ReportConflictException>();
            var kept = new List<SavedReport>();
            foreach (var change in changes)
            {
                try
                {
                    kept.Add((await change).Saved!);
                }
                catch (ReportConflictException refusal)
                {
                    refusals.Add(refusal);
                }
            }

            var refused = Assert.Single(refusals);
            var winner = Assert.Single(kept);
            Assert.Equal((from, from + 1), (refused.BasedOn, refused.Latest));
            Assert.Equal(from + 1, winner.Revision);

            var now = (await reports.GetAsync(Id))!;
            Assert.Equal((winner.Revision, winner.Definition.Title), (now.Revision, now.Definition.Title));
            Assert.Contains(now.Definition.Title, new[] { one, other });
            revision = now.Revision;
        }

        // One entry for each round, and the first: no number twice, and none left out.
        Assert.Equal(Enumerable.Range(1, 7).Reverse(), (await reports.GetRevisionsAsync(Id)).Select(entry => entry.Revision));
    });

    [Fact]
    public Task AReportThatDoesNotHoldIsNotSavedAndIsToldEverythingThatIsWrongWithIt() => WithDatabaseAsync(async (_, reports) =>
    {
        // The hot rate of one call, and a count that the query does not give.
        var wrong = Report(report =>
        {
            report["root"]!["children"]![0]!["output"] = "cals";
            report["root"]!["children"]![1]!["levels"]![2]!["columns"]![2]!["output"] = "hot-rate";
        });
        var refused = await reports.SaveAsync(wrong, basedOn: null, ByAda);
        Assert.False(refused.IsSaved);
        Assert.False(refused.IsChanged);
        Assert.Null(refused.Saved);
        Assert.Equal(
            [(ReportErrorCode.UnknownOutput, "$.root.children[0].output", "count"),
                (ReportErrorCode.UnknownOutput, "$.root.children[1].levels[2].columns[2].output", "breakdown")],
            refused.Errors.Select(error => (error.Code, error.Path, error.Element)));
        Assert.Null(await reports.GetAsync(Id));
        Assert.Empty(await reports.GetRevisionsAsync(Id));

        // What is wrong inside a query is told as the semantic layer tells it, against the model the database keeps.
        var unknown = await reports.SaveAsync(
            Report(report => report["queries"]![0]!["query"]!["root"]!["attributes"]![0]!["attribute"] = "calls-made"), basedOn: null, ByAda);
        var error = Assert.Single(unknown.Errors);
        Assert.Equal(
            (QueryErrorCode.UnknownAttribute, "$.queries[0].query.root.attributes[0].attribute", "overview"), (error.Code, error.Path, error.Query));

        // A report whose ID is not one is told of that, and not looked for.
        var unnamed = await reports.SaveAsync(Report(report => report["id"] = "Call Performance"), basedOn: null, ByAda);
        Assert.Equal([(ReportErrorCode.InvalidId, "$.id")], unnamed.Errors.Select(each => (each.Code, each.Path)));
        Assert.Empty(await reports.GetAllAsync());

        // A change that does not hold leaves the report as it was kept, at the revision it had.
        await SavedAsync(reports.SaveAsync(Report(), basedOn: null, ByAda));
        Assert.False((await reports.SaveAsync(wrong, basedOn: 1, ByGrace)).IsSaved);
        var kept = (await reports.GetAsync(Id))!;
        Assert.Equal((1, CallPerformance), (kept.Revision, ReportDocument.Write(kept.Definition)));
        Assert.Single(await reports.GetRevisionsAsync(Id));
    });

    [Fact]
    public Task TheSemanticLayerChangesFreelyUnderAReportWhichThenTellsWhatItNoLongerFinds() => WithDatabaseAsync(async (database, reports) =>
    {
        await SavedAsync(reports.SaveAsync(Report(), basedOn: null, ByAda));

        // The count of all calls gets another ID. Nothing holds the semantic layer to the report that names the old one.
        var semantic = new SemanticController(database);
        await semantic.SaveAsync(CallFixture.Call(new UniversalPopulation
        {
            Name = CallFixture.OfAllCalls.Name,
            SegmentFields = CallFixture.OfAllCalls.SegmentFields,
            AttributeFields = [new() { Id = "calls-made", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }],
        }));
        var model = (await semantic.GetAsync()).Model;

        // The report is kept as it was, and is read. Described against the model as it is now, it tells what it no longer finds.
        var kept = (await reports.GetAsync(Id))!;
        Assert.Equal((1, CallPerformance), (kept.Revision, ReportDocument.Write(kept.Definition)));
        var description = kept.Definition.Describe(model);
        Assert.False(description.IsValid);
        Assert.All(description.Errors, error => Assert.Equal(QueryErrorCode.UnknownAttribute, error.Code));
        Assert.Equal("$.queries[0].query.root.attributes[0].attribute", description.Errors[0].Path);

        // Saved as it is, it is told the same and nothing is recorded: it is not kept anew while it does not hold.
        var asItIs = await reports.SaveAsync(kept.Definition, basedOn: 1, ByAda);
        Assert.False(asItIs.IsSaved);
        Assert.Equal(description.Errors.Select(error => (error.Code, error.Path)), asItIs.Errors.Select(error => (error.Code, error.Path)));
        Assert.Single(await reports.GetRevisionsAsync(Id));

        // Put right, it is saved as the next revision.
        var putRight = ReportDocument.Read(CallPerformance.Replace("\"total-calls\"", "\"calls-made\"", StringComparison.Ordinal), out _)!;
        Assert.Equal(2, (await SavedAsync(reports.SaveAsync(putRight, basedOn: 1, ByGrace))).Revision);
        Assert.True((await reports.GetAsync(Id))!.Definition.Describe(model).IsValid);
    });

    [Fact]
    public Task ARemovedReportKeepsItsHistoryAndGoesOnFromItWhenItIsRegisteredAgain() => WithDatabaseAsync(async (_, reports) =>
    {
        await SavedAsync(reports.SaveAsync(Report(), basedOn: null, ByAda));
        await SavedAsync(reports.SaveAsync(Titled("How the calls went"), basedOn: 1, ByGrace));

        // A removal is a change, and is made from the latest revision or not at all.
        var stale = await Assert.ThrowsAsync<ReportConflictException>(() => reports.RemoveAsync(Id, basedOn: 1, ByAda));
        Assert.Equal((1, 2), (stale.BasedOn, stale.Latest));
        Assert.EndsWith("Nothing was removed.", stale.Message, StringComparison.Ordinal);
        Assert.NotNull(await reports.GetAsync(Id));

        await reports.RemoveAsync(Id, basedOn: 2, new SqlContext { User = "ada", Comment = "No one reads it." });
        Assert.Null(await reports.GetAsync(Id));
        Assert.Empty(await reports.GetAllAsync());
        var history = await reports.GetRevisionsAsync(Id);
        Assert.Equal(
            [(3, ReportChange.Removed, "ada", "No one reads it."), (2, ReportChange.Changed, "grace", "A title that says more."),
                (1, ReportChange.Registered, "ada", "First cut of the call report.")],
            history.Select(entry => (entry.Revision, entry.Change, entry.ChangedBy, entry.Comment)));
        Assert.Null(history[0].Document);
        Assert.NotNull(history[1].Document);

        // What is gone is not removed again, nor changed.
        var gone = await Assert.ThrowsAsync<ReportConflictException>(() => reports.RemoveAsync(Id, basedOn: 2, ByAda));
        Assert.Equal((2, null), (gone.BasedOn, gone.Latest));
        Assert.Equal("Report 'call-performance' was removed, at revision 3. Nothing was removed.", gone.Message);
        await Assert.ThrowsAsync<ReportConflictException>(() => reports.RemoveAsync(Id, basedOn: 3, ByAda));
        await Assert.ThrowsAsync<ReportConflictException>(() => reports.SaveAsync(Report(), basedOn: 2, ByAda));
        var never = await Assert.ThrowsAsync<ReportConflictException>(() => reports.RemoveAsync("calls", basedOn: 1, ByAda));
        Assert.Equal("There is no report 'calls', and never was. Nothing was removed.", never.Message);

        // Registered again, it is new, and its history goes on where it stopped.
        var again = await reports.SaveAsync(Report(), basedOn: null, ByGrace);
        Assert.Equal(4, again.Saved!.Revision);
        Assert.Equal(
            [(4, ReportChange.Registered), (3, ReportChange.Removed), (2, ReportChange.Changed), (1, ReportChange.Registered)],
            (await reports.GetRevisionsAsync(Id)).Select(entry => (entry.Revision, entry.Change)));
        Assert.Equal((4, "Call performance"), ((await reports.GetAsync(Id))!.Revision, (await reports.GetAsync(Id))!.Definition.Title));
    });
}
