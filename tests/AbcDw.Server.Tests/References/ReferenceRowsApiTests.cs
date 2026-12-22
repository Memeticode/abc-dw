using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Reading and changing the rows of a reference through the API.</summary>
public sealed class ReferenceRowsApiTests(ApiFixture api) : ApiTests(api)
{
    private async Task<string> CreateNordicsAsync()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(
            id, ("SE", "Sweden", 2), ("NO", "Norway", 1), ("DK", "Denmark", 3), ("FI", "Finland", null), ("IS", null, 5));
        return id;
    }

    // Reading

    [Fact]
    public async Task RowsAreReadInKeyOrderWithTheirColumnsAndATotal()
    {
        var id = await CreateNordicsAsync();

        var rows = await GetAsync($"/api/references/{id}/rows");

        Assert.Equal(
            new[] { "code", "label", "rank" },
            rows["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()).ToArray());
        Assert.Equal(new[] { "DK", "FI", "IS", "NO", "SE" }, Column(rows, "code"));
        Assert.Equal(new[] { "Denmark", "Finland", null, "Norway", "Sweden" }, Column(rows, "label"));
        Assert.Equal(5, rows["totalRowCount"]!.GetValue<long>());
    }

    [Fact]
    public async Task RowsArePagedAndTheTotalCountsEveryMatchingRow()
    {
        var id = await CreateNordicsAsync();

        var page = await GetAsync($"/api/references/{id}/rows?limit=2&offset=2");
        var beyond = await GetAsync($"/api/references/{id}/rows?limit=2&offset=10");

        Assert.Equal(new[] { "IS", "NO" }, Column(page, "code"));
        Assert.Equal(5, page["totalRowCount"]!.GetValue<long>());
        Assert.Empty(beyond["rows"]!.AsArray());
        Assert.Equal(5, beyond["totalRowCount"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("sort=rank", "FI,NO,SE,DK,IS")]
    [InlineData("sort=-rank", "IS,DK,SE,NO,FI")]
    [InlineData("sort=-label", "SE,NO,FI,DK,IS")]
    [InlineData("filter=label:Contains:land", "FI")]
    [InlineData("filter=label:contains:N", "DK,FI,NO,SE")]
    [InlineData("filter=label:StartsWith:s", "SE")]
    [InlineData("filter=rank:GreaterThanOrEqual:2", "DK,IS,SE")]
    [InlineData("filter=rank:IsNull", "FI")]
    [InlineData("filter=label:IsNotNull&filter=rank:LessThan:3", "NO,SE")]
    [InlineData("filter=code:Equal:NO", "NO")]
    [InlineData("filter=code:NotEqual:NO&sort=-code", "SE,IS,FI,DK")]
    [InlineData("filter=label:Equal:a:b", "")]
    public async Task RowsAreSortedAndFiltered(string query, string expectedCodes)
    {
        var id = await CreateNordicsAsync();

        var rows = await GetAsync($"/api/references/{id}/rows?{query}");

        Assert.Equal(expectedCodes, string.Join(",", Column(rows, "code")));
        Assert.Equal(Column(rows, "code").Length, rows["totalRowCount"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=1001", "limit")]
    [InlineData("limit=ten", "limit")]
    [InlineData("offset=-1", "offset")]
    [InlineData("sort=missing", "missing")]
    [InlineData("filter=missing:Equal:1", "missing")]
    [InlineData("filter=rank", "column:operator:value")]
    [InlineData("filter=rank:Above:1", "Above")]
    [InlineData("filter=rank:0:1", "operator")]
    [InlineData("filter=rank:Equal", "needs a value")]
    [InlineData("filter=rank:Equal:one", "one")]
    [InlineData("filter=rank:Contains:1", "rank")]
    public async Task ReadThatIsNotValidIsABadRequest(string query, string detailContains)
    {
        var id = await CreateNordicsAsync();

        var response = await Client.GetAsync($"/api/references/{id}/rows?{query}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, detailContains);
    }

    [Fact]
    public async Task EveryKindOfValueIsWrittenAndReadBackInItsJsonForm()
    {
        var id = Unique();
        string[] kinds =
        [
            "Boolean", "Int16", "Int32", "Int64", "Float32", "Float64", "Decimal", "String", "Uuid", "Binary",
            "Date", "Time", "DateTime", "DateTimeOffset", "JSON", "Geography", "Geometry",
        ];
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = kinds
                    .Select(kind => new { name = $"a_{kind.ToLowerInvariant()}", dataKind = kind, isNullable = true })
                    .Prepend(new { name = "id", dataKind = "Int32", isNullable = false }),
                keyColumns = new[] { "id" },
            }),
            HttpStatusCode.Created);

        // The first row gives each value in the form it is read back in. The second gives the
        // other forms that are accepted. The third leaves every value null.
        var written = await Client.PostAsync($"/api/references/{id}/rows", JsonContent.Create(System.Text.Json.Nodes.JsonNode.Parse(
            """
            { "rows": [
              { "id": 1, "a_boolean": true, "a_int16": 12, "a_int32": -34, "a_int64": "9007199254740993",
                "a_float32": 1.5, "a_float64": -2.25, "a_decimal": "12.5", "a_string": "Ærø \"quoted\"",
                "a_uuid": "0f8fad5b-d9cb-469f-a165-70867728950e", "a_binary": "AQID", "a_date": "2026-03-31",
                "a_time": "13:45:00", "a_datetime": "2026-03-31T13:45:00", "a_datetimeoffset": "2026-03-31T13:45:00+00:00",
                "a_json": "{\"capital\": \"Oslo\"}", "a_geography": "POINT (4.47917 51.9225)",
                "a_geometry": "SRID=28992;LINESTRING (0 0, 3 4)" },
              { "id": 2, "a_boolean": "false", "a_int16": "12", "a_int32": "-34", "a_int64": 56,
                "a_float32": "1.5", "a_float64": "-2.25", "a_decimal": 12.50, "a_string": "",
                "a_uuid": "0F8FAD5B-D9CB-469F-A165-70867728950E", "a_binary": "", "a_date": "2026-03-31",
                "a_time": "13:45:00.5", "a_datetime": "2026-03-31T13:45:00.25", "a_datetimeoffset": "2026-03-31T15:45:00+02:00",
                "a_json": { "capital": "Oslo" }, "a_geography": "polygon((4 51,4 52,5 52,5 51,4 51))",
                "a_geometry": "point(1 2 3)" },
              { "id": 3, "a_boolean": null, "a_int16": null, "a_int32": null, "a_int64": null,
                "a_float32": null, "a_float64": null, "a_decimal": null, "a_string": null,
                "a_uuid": null, "a_binary": null, "a_date": null,
                "a_time": null, "a_datetime": null, "a_datetimeoffset": null,
                "a_json": null, "a_geography": null, "a_geometry": null }
            ] }
            """)));
        await ReadAsync(written, HttpStatusCode.OK);

        var rows = (await GetAsync($"/api/references/{id}/rows"))["rows"]!.AsArray();

        Assert.Equal(
            """[1,true,12,-34,"9007199254740993",1.5,-2.25,"12.5","Ærø \"quoted\"","0f8fad5b-d9cb-469f-a165-70867728950e","AQID","2026-03-31","13:45:00","2026-03-31T13:45:00","2026-03-31T13:45:00+00:00","{\"capital\": \"Oslo\"}","POINT (4.47917 51.9225)","SRID=28992;LINESTRING (0 0, 3 4)"]""",
            Readable(rows[0]!));
        Assert.Equal(
            """[2,false,12,-34,"56",1.5,-2.25,"12.5","","0f8fad5b-d9cb-469f-a165-70867728950e","","2026-03-31","13:45:00.5","2026-03-31T13:45:00.25","2026-03-31T13:45:00+00:00","{\"capital\": \"Oslo\"}","POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))","POINT Z (1 2 3)"]""",
            Readable(rows[1]!));
        Assert.Equal("[3,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null]", Readable(rows[2]!));

        // What is no shape is refused with how one is written.
        var refused = await ReadAsync(
            await Client.PostAsync($"/api/references/{id}/rows", JsonContent.Create(System.Text.Json.Nodes.JsonNode.Parse(
                """{ "rows": [ { "id": 4, "a_geography": "4.47917, 51.9225" } ] }"""))),
            HttpStatusCode.BadRequest);
        Assert.Contains("written like POINT (4.47917 51.9225)", refused["detail"]!.GetValue<string>());

        static string Readable(System.Text.Json.Nodes.JsonNode row) => row.ToJsonString(
            new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    // Adding

    [Fact]
    public async Task AddedRowsAreCountedAndCanLeaveColumnsOut()
    {
        var id = await CreateCountriesAsync();

        var added = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows", new
            {
                rows = new[] { new { label = "Norway", code = "NO" }, new { label = "Sweden", code = "SE" } },
            }),
            HttpStatusCode.OK);

        Assert.Equal(2, added["rows"]!.GetValue<int>());
        var rows = await GetAsync($"/api/references/{id}/rows");
        Assert.Equal(new[] { "Norway", "Sweden" }, Column(rows, "label"));
        Assert.Equal(new string?[] { null, null }, Column(rows, "rank"));
    }

    [Fact]
    public async Task RowsThatAreNotValidAreABadRequestAndNoneIsAdded()
    {
        var id = await CreateCountriesAsync();
        var path = $"/api/references/{id}/rows";

        await AssertProblemAsync(await Client.PostAsJsonAsync(path, new { }), HttpStatusCode.BadRequest, "No rows");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = Array.Empty<object>() }), HttpStatusCode.BadRequest, "No rows");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { code = "NO", capital = "Oslo" } } }),
            HttpStatusCode.BadRequest,
            "capital");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { code = "NO", rank = "first" } } }),
            HttpStatusCode.BadRequest,
            "first");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { code = "NO", rank = 1.5 } } }),
            HttpStatusCode.BadRequest,
            "rank");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { code = "NO", label = 5 } } }),
            HttpStatusCode.BadRequest,
            "label");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { label = "Norway" } } }),
            HttpStatusCode.BadRequest,
            "code");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new object[] { new { code = "NO" }, new { code = "SE", label = "Sweden" } } }),
            HttpStatusCode.BadRequest,
            "Row 2");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { code = (string?)null, label = "Nowhere" } } }),
            HttpStatusCode.BadRequest,
            "null");

        Assert.Empty((await GetAsync(path))["rows"]!.AsArray());
    }

    [Fact]
    public async Task RowWhoseKeyIsAlreadyThereIsAConflictAndNoneOfItsRowsIsAdded()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1));

        var response = await Client.PostAsJsonAsync($"/api/references/{id}/rows", new
        {
            rows = new[] { new { code = "SE", label = "Sweden" }, new { code = "NO", label = "Again" } },
        });

        await AssertProblemAsync(response, HttpStatusCode.Conflict);
        Assert.Equal(new[] { "NO" }, Column(await GetAsync($"/api/references/{id}/rows"), "code"));
    }

    [Fact]
    public async Task UpsertAddsNewRowsAndChangesTheRowsWhoseKeyIsThere()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norge", 1));

        var changed = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/references/{id}/rows", new
            {
                rows = new[] { new { code = "NO", label = "Norway" }, new { code = "SE", label = "Sweden" } },
            }),
            HttpStatusCode.OK);

        Assert.Equal(2, changed["rows"]!.GetValue<int>());
        var rows = await GetAsync($"/api/references/{id}/rows");
        Assert.Equal(new[] { "Norway", "Sweden" }, Column(rows, "label"));
        // A column the upsert does not name keeps its value.
        Assert.Equal(new[] { "1", null }, Column(rows, "rank"));
    }

    // Changing and removing one row

    [Fact]
    public async Task OneRowIsChangedByItsKey()
    {
        var id = await CreateNordicsAsync();

        var changed = await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "NO" },
                values = new { label = "Kingdom of Norway", rank = (int?)null },
            }),
            HttpStatusCode.OK);

        Assert.Equal(1, changed["rows"]!.GetValue<int>());
        var rows = await GetAsync($"/api/references/{id}/rows?filter=code:Equal:NO");
        Assert.Equal(new[] { "Kingdom of Norway" }, Column(rows, "label"));
        Assert.Equal(new string?[] { null }, Column(rows, "rank"));
        Assert.Equal(5, (await GetAsync($"/api/references/{id}/rows"))["totalRowCount"]!.GetValue<long>());
    }

    [Fact]
    public async Task KeyOfARowCanBeChanged()
    {
        var id = await CreateNordicsAsync();

        await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "DK" },
                values = new { code = "DA" },
            }),
            HttpStatusCode.OK);

        Assert.Equal(new[] { "DA", "FI", "IS", "NO", "SE" }, Column(await GetAsync($"/api/references/{id}/rows"), "code"));
    }

    [Fact]
    public async Task ChangeToARowThatIsNotThereIsAConflict()
    {
        var id = await CreateNordicsAsync();

        var response = await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
        {
            key = new { code = "XX" },
            values = new { label = "Nowhere" },
        });

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "matched 0");
    }

    [Fact]
    public async Task ChangeThatIsNotValidIsABadRequestAndChangesNothing()
    {
        var id = await CreateNordicsAsync();
        var path = $"/api/references/{id}/rows";
        var before = (await GetAsync(path)).ToJsonString();

        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" } }), HttpStatusCode.BadRequest, "No values");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { values = new { label = "x" } }), HttpStatusCode.BadRequest, "key");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { label = "Norway" }, values = new { label = "x" } }),
            HttpStatusCode.BadRequest,
            "key");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { code = "NO", rank = 1 }, values = new { label = "x" } }),
            HttpStatusCode.BadRequest,
            "key");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" }, values = new { capital = "Oslo" } }),
            HttpStatusCode.BadRequest,
            "capital");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" }, values = new { rank = "first" } }),
            HttpStatusCode.BadRequest,
            "first");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" }, values = new { code = (string?)null } }),
            HttpStatusCode.BadRequest,
            "null");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" }, values = new { code = "SE" } }),
            HttpStatusCode.Conflict);

        Assert.Equal(before, (await GetAsync(path)).ToJsonString());
    }

    [Fact]
    public async Task OneRowIsRemovedByItsKeyAndRemovingItAgainIsAConflict()
    {
        var id = await CreateNordicsAsync();
        var path = $"/api/references/{id}/rows/delete";

        var removed = await ReadAsync(
            await Client.PostAsJsonAsync(path, new { key = new { code = "NO" } }), HttpStatusCode.OK);

        Assert.Equal(1, removed["rows"]!.GetValue<int>());
        Assert.Equal(new[] { "DK", "FI", "IS", "SE" }, Column(await GetAsync($"/api/references/{id}/rows"), "code"));
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { key = new { code = "NO" } }), HttpStatusCode.Conflict, "matched 0");
        await AssertProblemAsync(await Client.PostAsJsonAsync(path, new { }), HttpStatusCode.BadRequest, "key");
    }
}
