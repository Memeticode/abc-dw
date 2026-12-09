using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Bringing many rows into a reference in one go through the API.</summary>
public sealed class ReferenceImportApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Countries3 = "code;label;rank\nNO;Norway;1\nSE;Sweden;2\nFI;Suomi;\n";

    /// <summary>A reference holding Norway under its own name, and Sweden.</summary>
    private async Task<string> CreateNorwayAndSwedenAsync()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norge", 1), ("SE", "Sweden", 2));
        return id;
    }

    private Task<HttpResponseMessage> ImportAsync(string id, object body, bool preview = false) =>
        Client.PostAsJsonAsync($"/api/references/{id}/rows/import{(preview ? "?preview=true" : "")}", body);

    private static int[] Counts(JsonNode answer) =>
    [
        answer["added"]!.GetValue<int>(),
        answer["changed"]!.GetValue<int>(),
        answer["unchanged"]!.GetValue<int>(),
        answer["removed"]!.GetValue<int>(),
    ];

    private static string?[][] Cells(JsonNode rows) =>
        rows.AsArray().Select(row => row!.AsArray().Select(cell => cell?.GetValue<string>()).ToArray()).ToArray();

    private async Task<string[]> CodesAndLabelsAsync(string id)
    {
        var rows = await GetAsync($"/api/references/{id}/rows");
        return Column(rows, "code").Zip(Column(rows, "label"), (code, label) => $"{code} {label}").ToArray();
    }

    [Fact]
    public async Task APreviewSaysWhatAnImportWouldDoAndHowTheTextWasReadAndChangesNothing()
    {
        var id = await CreateNorwayAndSwedenAsync();

        var answer = await ReadAsync(
            await ImportAsync(id, new { mode = "AddOrChange", csv = new { text = Countries3 } }, preview: true),
            HttpStatusCode.OK);

        Assert.False(answer["imported"]!.GetValue<bool>());
        Assert.Equal(3, answer["rows"]!.GetValue<int>());
        Assert.Equal(new[] { 1, 1, 1, 0 }, Counts(answer));
        Assert.Empty(answer["problems"]!.AsArray());
        Assert.False(answer["hasMoreProblems"]!.GetValue<bool>());
        Assert.Equal(
            new[] { "code", "label", "rank" },
            answer["columns"]!.AsArray().Select(column => column!.GetValue<string>()).ToArray());
        Assert.Equal(";", answer["delimiter"]!.GetValue<string>());
        Assert.Equal(
            new string?[][] { ["NO", "Norway", "1"], ["SE", "Sweden", "2"], ["FI", "Suomi", null] },
            Cells(answer["sample"]!));
        Assert.Equal(new[] { "NO Norge", "SE Sweden" }, await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task TheTextOfAFileIsImportedAndTheCommentIsKeptWithEveryRowItTouches()
    {
        var id = await CreateNorwayAndSwedenAsync();

        var answer = await ReadAsync(
            await ImportAsync(id, new { mode = "AddOrChange", comment = "The spring list.", csv = new { text = Countries3 } }),
            HttpStatusCode.OK);

        Assert.True(answer["imported"]!.GetValue<bool>());
        Assert.Equal(new[] { 1, 1, 1, 0 }, Counts(answer));
        Assert.Equal(new[] { "FI Suomi", "NO Norway", "SE Sweden" }, await CodesAndLabelsAsync(id));

        var changes = await GetAsync($"/api/references/{id}/changes");
        var commented = Column(changes, "code")
            .Zip(Column(changes, "__audit_event_comment"), (code, comment) => (code, comment))
            .Where(change => change.comment is not null)
            .Select(change => $"{change.code}: {change.comment}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Sweden came as the reference holds it, so nothing is recorded for it.
        Assert.Equal(new[] { "FI: The spring list.", "NO: The spring list." }, commented);
    }

    [Fact]
    public async Task RowsThatWereTypedAreImportedFromTheirCells()
    {
        var id = await CreateNorwayAndSwedenAsync();
        var body = new
        {
            mode = "Add",
            columns = new[] { "code", "label", "rank" },
            rows = new[] { new[] { "DK", "Denmark", "3" }, new string?[] { null, null, null }, new[] { "FI", null, "" } },
        };
        var faulty = new
        {
            mode = "Add",
            columns = new[] { "code", "label", "rank" },
            rows = new[] { new string?[] { null, null, null }, new[] { "IS", "Iceland", "five" } },
        };

        var refused = await ReadAsync(await ImportAsync(id, faulty, preview: true), HttpStatusCode.OK);
        var answer = await ReadAsync(await ImportAsync(id, body), HttpStatusCode.OK);

        // A row with nothing in it is no row, and the row after it is still the second.
        Assert.Equal(1, refused["rows"]!.GetValue<int>());
        Assert.Equal(2, refused["problems"]![0]!["line"]!.GetValue<int>());
        Assert.True(answer["imported"]!.GetValue<bool>());
        Assert.Equal(2, answer["rows"]!.GetValue<int>());
        Assert.Equal(new[] { 2, 0, 0, 0 }, Counts(answer));
        Assert.Null(answer["delimiter"]);
        Assert.Empty(answer["sample"]!.AsArray());
        Assert.Equal(new[] { "DK Denmark", "FI ", "NO Norge", "SE Sweden" }, await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task ReplacingEverythingRemovesTheRowsThatAreNotGiven()
    {
        var id = await CreateNorwayAndSwedenAsync();
        var body = new { mode = "Replace", csv = new { text = "code,label,rank\nNO,Norway,1\nFI,Suomi,4\n" } };

        var preview = await ReadAsync(await ImportAsync(id, body, preview: true), HttpStatusCode.OK);
        var answer = await ReadAsync(await ImportAsync(id, body), HttpStatusCode.OK);

        Assert.Equal(new[] { 1, 1, 0, 1 }, Counts(preview));
        Assert.Equal(new[] { 1, 1, 0, 1 }, Counts(answer));
        Assert.Equal(new[] { "FI Suomi", "NO Norway" }, await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task APreviewListsEveryProblemAndAnImportThatHasOneIsRefusedWithThemAll()
    {
        var id = await CreateNorwayAndSwedenAsync();
        var body = new { mode = "AddOrChange", csv = new { text = "code,label,rank\nNO,Norway,1\nDK,Denmark,three\n,Suomi,4\n" } };

        var preview = await ReadAsync(await ImportAsync(id, body, preview: true), HttpStatusCode.OK);
        var response = await ImportAsync(id, body);
        var refusal = await ReadAsync(response, HttpStatusCode.Conflict);

        var problems = preview["problems"]!.AsArray();
        Assert.Equal(new[] { 3, 4 }, problems.Select(problem => problem!["line"]!.GetValue<int>()).ToArray());
        Assert.Equal(new[] { "rank", "code" }, problems.Select(problem => problem!["column"]!.GetValue<string>()).ToArray());
        Assert.Equal(
            "'three' is not a valid value for column 'rank', which holds Int32 values, written in digits, like 42.",
            problems[0]!["message"]!.GetValue<string>());
        Assert.Equal(new[] { 0, 0, 0, 0 }, Counts(preview));
        Assert.False(preview["imported"]!.GetValue<bool>());

        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("The rows were not imported", refusal["title"]!.GetValue<string>());
        Assert.Equal(
            "Nothing was imported. Line 3: 'three' is not a valid value for column 'rank', which holds Int32 values, " +
            "written in digits, like 42. There is 1 more problem.",
            refusal["detail"]!.GetValue<string>());
        Assert.False(refusal["import"]!["imported"]!.GetValue<bool>());
        Assert.Equal(2, refusal["import"]!["problems"]!.AsArray().Count);
        Assert.Equal(4, refusal["import"]!["problems"]![1]!["line"]!.GetValue<int>());
        Assert.Equal(new[] { "NO Norge", "SE Sweden" }, await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task AddingOnlyIsRefusedWhenAKeyIsAlreadyThere()
    {
        var id = await CreateNorwayAndSwedenAsync();
        var body = new { mode = "Add", csv = new { text = "code,label,rank\nDK,Denmark,3\nSE,Sverige,2\n" } };

        var refusal = await ReadAsync(await ImportAsync(id, body), HttpStatusCode.Conflict);

        Assert.Equal("Nothing was imported. Line 3: A row with code = SE is already there.", refusal["detail"]!.GetValue<string>());
        Assert.Equal(new[] { "NO Norge", "SE Sweden" }, await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task TheDelimiterTheQuoteAndWhetherTheFirstLineNamesTheColumnsCanBeSaid()
    {
        var id = await CreateCountriesAsync();
        var unnamed = new
        {
            mode = "Add",
            csv = new { text = "NO|'Norway | Norge'|1\n", delimiter = "|", quote = "'", hasHeader = false },
            columns = new[] { "code", "label", "rank" },
        };
        var tabs = new { mode = "Add", csv = new { text = "code\tlabel\nDK\tDenmark, the kingdom\n", delimiter = "\t" } };
        var noQuotes = new { mode = "Add", csv = new { text = "code,label\nSE,\"Sweden\"\n", quote = "" } };

        var first = await ReadAsync(await ImportAsync(id, unnamed), HttpStatusCode.OK);
        var second = await ReadAsync(await ImportAsync(id, tabs), HttpStatusCode.OK);
        await ReadAsync(await ImportAsync(id, noQuotes), HttpStatusCode.OK);

        Assert.Equal("|", first["delimiter"]!.GetValue<string>());
        Assert.Equal("\t", second["delimiter"]!.GetValue<string>());
        Assert.Equal(
            new[] { "DK Denmark, the kingdom", "NO Norway | Norge", "SE \"Sweden\"" }, await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task ARequestThatDoesNotSayWhatToImportOrSaysItTwiceIsNotValid()
    {
        var id = await CreateCountriesAsync();
        var columns = new[] { "code", "label" };
        var rows = new[] { new[] { "NO", "Norway" } };
        var csv = new { text = "code,label\nNO,Norway\n" };

        await AssertProblemAsync(await ImportAsync(id, new { mode = "Add" }), HttpStatusCode.BadRequest, "gives no rows");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", csv, columns, rows }), HttpStatusCode.BadRequest, "one of the two");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", rows }), HttpStatusCode.BadRequest, "does not name the columns");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", csv, columns }), HttpStatusCode.BadRequest, "names them as well");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", csv = new { text = "NO,Norway\n", hasHeader = false } }),
            HttpStatusCode.BadRequest,
            "has to name them itself");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", csv = new { text = csv.text, delimiter = "::" } }),
            HttpStatusCode.BadRequest,
            "The delimiter has to be one character");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", csv = new { text = csv.text, delimiter = "\"" } }),
            HttpStatusCode.BadRequest,
            "cannot be the same character");
        await AssertProblemAsync(
            await ImportAsync(id, new { mode = "Add", csv = new { delimiter = "," } }), HttpStatusCode.BadRequest, "has no text");
        await AssertProblemAsync(await ImportAsync(id, new { csv }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await ImportAsync(id, new { mode = "Sideways", csv }), HttpStatusCode.BadRequest);

        // Nothing of all that was imported.
        Assert.Empty(await CodesAndLabelsAsync(id));
    }

    [Fact]
    public async Task ImportingIntoAReferenceThatDoesNotExistIsNotFound()
    {
        var body = new { mode = "Add", csv = new { text = "code,label\nNO,Norway\n" } };

        await AssertProblemAsync(await ImportAsync(Unique(), body), HttpStatusCode.NotFound, "does not exist");
        await AssertProblemAsync(await ImportAsync(Unique(), body, preview: true), HttpStatusCode.NotFound, "does not exist");
    }

    [Fact]
    public async Task ADateOrATimeIsReadInOneWayWhereverItIsTyped()
    {
        var id = Unique();
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", isNullable = false },
                    new { name = "seen", dataKind = "DateTime" },
                    new { name = "born", dataKind = "Date" },
                },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.Created);
        Task<HttpResponseMessage> AddAsync(string code, string? seen, string? born) =>
            Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows = new[] { new { code, seen, born } } });

        await ReadAsync(await AddAsync("A", "2026-03-31T13:45:00", "2026-03-31"), HttpStatusCode.OK);
        await ReadAsync(await AddAsync("B", "2026-04-01 08:00", null), HttpStatusCode.OK);

        // A day and a month that could be taken for each other are not guessed at, in a row or in a filter.
        await AssertProblemAsync(await AddAsync("C", "03/04/2026", null), HttpStatusCode.BadRequest, "written like 2026-03-31T13:45:00");
        await AssertProblemAsync(await AddAsync("C", null, "31.03.2026"), HttpStatusCode.BadRequest, "written like 2026-03-31");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/references/{id}/rows?filter=seen:GreaterThan:03/31/2026"),
            HttpStatusCode.BadRequest,
            "written like 2026-03-31T13:45:00");

        var later = await GetAsync($"/api/references/{id}/rows?filter=seen:GreaterThan:2026-04-01");
        var imported = await ReadAsync(
            await ImportAsync(id, new { mode = "AddOrChange", csv = new { text = "code,seen,born\nA,03/04/2026,\n" } }, preview: true),
            HttpStatusCode.OK);

        Assert.Equal(new[] { "B" }, Column(later, "code"));
        Assert.Equal(new[] { "2026-03-31T13:45:00", "2026-04-01T08:00:00" }, Column(await GetAsync($"/api/references/{id}/rows"), "seen"));
        Assert.Equal("seen", imported["problems"]![0]!["column"]!.GetValue<string>());
    }
}
