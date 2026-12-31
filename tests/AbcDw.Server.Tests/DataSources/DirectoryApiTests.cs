using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Directories and files through the API: connecting to a directory, making a directory a data
/// source, looking at its files, registering files as a dataset, and loading it.
/// </summary>
public sealed class DirectoryApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Header = "Order ID,Customer,Amount,Ordered On\n";

    private static string[] Texts(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]!.GetValue<string>()).ToArray();

    /// <summary>A directory of its own under the one the API lets be read, with a directory <c>exports</c> in it.</summary>
    private string CreateDirectory()
    {
        var path = Path.Combine(Api.AllowedDirectory, Unique("share"));
        Directory.CreateDirectory(Path.Combine(path, "exports"));
        return path;
    }

    /// <summary>
    /// A connection to a directory of its own, with the ID a data source of the orders in its
    /// directory <c>exports</c> is to have.
    /// </summary>
    private async Task<(string Connection, string Source, string Directory)> CreateConnectionAsync()
    {
        var path = CreateDirectory();
        var connection = Unique("share");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/directory-connections", new { id = connection, path }), HttpStatusCode.Created);
        return (connection, Unique("orders"), Path.Combine(path, "exports"));
    }

    /// <summary>The request that makes a data source of the orders in the directory <c>exports</c> of a connection.</summary>
    private static object Orders(string id, string connection, string pattern = "orders_*.csv") => new
    {
        id,
        connectionId = connection,
        directory = "exports",
        description = "What finance exports each night.",
        files = new
        {
            pattern,
            columns = new object[]
            {
                new { name = "order_id", dataKind = "Int64", isNullable = false, header = "Order ID" },
                new { name = "customer", dataKind = "String", header = "Customer" },
                new { name = "amount", dataKind = "Decimal", header = "Amount" },
                new { name = "ordered_on", dataKind = "Date", header = "Ordered On" },
            },
        },
    };

    [Fact]
    public async Task ADirectoryTheDeploymentAllowsIsTriedConnectedToChangedAndDropped()
    {
        var path = CreateDirectory();
        var id = Unique("share");

        var allowed = await GetAsync("/api/administration/directories");
        Assert.Equal("AbcDw:Directories:Allowed", allowed["setting"]!.GetValue<string>());
        Assert.True(allowed["limited"]!.GetValue<bool>());
        Assert.Equal([Api.AllowedDirectory], allowed["directories"]!.AsArray().Select(each => each!.GetValue<string>()));

        // Trying looks into the directory and makes nothing, and a preview says what would be made.
        var tried = await ReadAsync(
            await Client.PostAsJsonAsync("/api/directory-connections?test=true", new { path }), HttpStatusCode.OK);
        Assert.True(tried["reached"]!.GetValue<bool>());
        Assert.Equal(["exports"], tried["directories"]!.AsArray().Select(each => each!.GetValue<string>()));
        var preview = await ReadAsync(
            await Client.PostAsJsonAsync("/api/directory-connections?preview=true", new { id, path }), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        await ReadAsync(await Client.GetAsync($"/api/directory-connections/{id}"), HttpStatusCode.NotFound);

        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/directory-connections", new { id, path }), HttpStatusCode.Created);
        Assert.Equal((id, path), (created["id"]!.GetValue<string>(), created["path"]!.GetValue<string>()));
        Assert.Equal(created.ToJsonString(), (await GetAsync($"/api/directory-connections/{id}")).ToJsonString());
        Assert.Contains(id, Texts(await GetAsync("/api/directory-connections"), "id"));
        var state = await GetAsync($"/api/directory-connections/{id}/state");
        Assert.Equal((true, 0), (state["reached"]!.GetValue<bool>(), state["files"]!.GetValue<int>()));

        // It goes where the deployment lets it, and nowhere else.
        var inner = Path.Combine(path, "exports");
        var changed = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/directory-connections/{id}", new { path = inner }), HttpStatusCode.OK);
        Assert.Equal(inner, changed["path"]!.GetValue<string>());
        await AssertProblemAsync(
            await Client.PutAsJsonAsync($"/api/directory-connections/{id}", new { path = Path.GetTempPath() }),
            HttpStatusCode.Conflict,
            "is not one this deployment lets be read");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/directory-connections", new { id = Unique("share"), path = Path.GetTempPath() }),
            HttpStatusCode.Conflict,
            "is not one this deployment lets be read");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/directory-connections", new { id = Unique("share"), path = "exports" }),
            HttpStatusCode.BadRequest,
            "not a whole path");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/directory-connections", new { id, path }), HttpStatusCode.Conflict, "already exists");

        // The host's own folders are refused whatever the limit says, and trying one says why.
        var own = AppContext.BaseDirectory;
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/directory-connections", new { id = Unique("share"), path = own }),
            HttpStatusCode.Conflict,
            "one of the host's own folders");
        var triedOwn = await ReadAsync(
            await Client.PostAsJsonAsync("/api/directory-connections?test=true", new { path = own }), HttpStatusCode.OK);
        Assert.False(triedOwn["reached"]!.GetValue<bool>());
        Assert.Contains("one of the host's own folders", triedOwn["error"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/directory-connections/{id}")).StatusCode);
        await ReadAsync(await Client.GetAsync($"/api/directory-connections/{id}"), HttpStatusCode.NotFound);
        await ReadAsync(await Client.GetAsync($"/api/directory-connections/{id}/state"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FilesOfADirectoryAreLookedAtMadeADataSourceOfLoadedAndReadAsADatasetIs()
    {
        var (connection, source, directory) = await CreateConnectionAsync();

        // What the directory holds is looked at before any source reads it: its directories, its files, and what a file says.
        File.WriteAllText(Path.Combine(directory, "orders_01.csv"), Header + "1,acme,10.5,2026-01-02\n2,globex,20,2026-01-03\n");
        var top = await GetAsync($"/api/directory-connections/{connection}/contents");
        Assert.Equal(("", "exports"), (top["directory"]!.GetValue<string>(), Assert.Single(top["directories"]!.AsArray())!.GetValue<string>()));
        Assert.Empty(top["files"]!.AsArray());
        var contents = await GetAsync($"/api/directory-connections/{connection}/contents?directory=exports");
        var file = Assert.Single(contents["files"]!.AsArray())!;
        Assert.Equal("orders_01.csv", file["name"]!.GetValue<string>());
        Assert.Null(file["sourceId"]);
        var preview = await GetAsync($"/api/directory-connections/{connection}/files/orders_01.csv/preview?directory=exports&limit=1");
        Assert.Equal((",", "\"", true, true), (
            preview["delimiter"]!.GetValue<string>(), preview["quote"]!.GetValue<string>(), preview["hasHeader"]!.GetValue<bool>(),
            preview["hasMoreRows"]!.GetValue<bool>()));
        Assert.Equal(["Order ID", "Customer", "Amount", "Ordered On"], Texts(preview["columns"], "header"));
        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], Texts(preview["columns"], "name"));
        Assert.Equal(["Int64", "String", "Decimal", "Date"], Texts(preview["columns"], "dataKind"));
        Assert.Equal(
            ["1", "acme", "10.5", "2026-01-02"],
            Assert.Single(preview["rows"]!.AsArray())!.AsArray().Select(cell => cell!.GetValue<string>()));
        Assert.Empty(preview["problems"]!.AsArray());

        // Making the source says what it would do, and then makes it whole: the source and its one table, with no row in it.
        var plan = await ReadAsync(
            await Client.PostAsJsonAsync("/api/data-sources?preview=true", Orders(source, connection)), HttpStatusCode.OK);
        Assert.True(plan["wouldSucceed"]!.GetValue<bool>(), plan.ToJsonString());
        Assert.Contains(
            Texts(plan["steps"], "description"),
            step => step.StartsWith($"Create table ingest_{source}.{source} ", StringComparison.Ordinal));
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{source}"), HttpStatusCode.NotFound);
        var made = await ReadAsync(
            await Client.PostAsJsonAsync("/api/data-sources", Orders(source, connection)), HttpStatusCode.Created);
        Assert.Equal(
            ("Directory", connection, "exports", "What finance exports each night."),
            (made["type"]!.GetValue<string>(), made["connectionId"]!.GetValue<string>(), made["directory"]!.GetValue<string>(),
                made["description"]!.GetValue<string>()));
        Assert.Equal([source], Texts(made["datasets"], "id"));

        // The source says what it is wherever it is read.
        var read = await GetAsync($"/api/data-sources/{source}");
        Assert.Equal(made.ToJsonString(), read.ToJsonString());
        Assert.Null(read["database"]);
        var listed = (await GetAsync("/api/data-sources")).AsArray().Single(each => each!["id"]!.GetValue<string>() == source)!;
        Assert.Equal(("Directory", "exports"), (listed["type"]!.GetValue<string>(), listed["directory"]!.GetValue<string>()));
        Assert.True((await GetAsync($"/api/data-sources/{source}/state"))["reached"]!.GetValue<bool>());

        // It reads no database, so it has no tables and views to look at or to register.
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations"), HttpStatusCode.Conflict, "is a data source of files");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/ingest_{source}/{source}/constraints"),
            HttpStatusCode.Conflict,
            "is a data source of files");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/data-sources/{source}/diagram"), HttpStatusCode.Conflict, "is a data source of files");
        var files = await GetAsync($"/api/data-sources/{source}/files");
        Assert.Equal(("orders_*.csv", ",", true), (
            files["pattern"]!.GetValue<string>(), files["delimiter"]!.GetValue<string>(), files["hasHeader"]!.GetValue<bool>()));
        Assert.Equal(["Order ID", "Customer", "Amount", "Ordered On"], Texts(files["columns"], "header"));
        Assert.Equal(["New"], Texts(files["files"], "state"));
        Assert.Equal(
            source,
            (await GetAsync($"/api/directory-connections/{connection}/contents?directory=exports"))["files"]![0]!["sourceId"]!
            .GetValue<string>());

        // Its table is a dataset like any other, of the source's own ID: read with its columns, two of them its own.
        var dataset = await GetAsync($"/api/data-sources/{source}/datasets/{source}");
        Assert.Equal(
            ["order_id", "customer", "amount", "ordered_on", "_source_file", "_loaded_at"], Texts(dataset["columns"], "name"));
        Assert.Equal($"ingest_{source}", dataset["backingRelation"]!["schema"]!.GetValue<string>());
        Assert.Empty(dataset["problems"]!.AsArray());
        Assert.Null(dataset["readRefusal"]);

        // A load copies the rows, under the name of whoever started it.
        var load = await ReadAsync(await Client.PostAsJsonAsync($"/api/data-sources/{source}/loads", new { }), HttpStatusCode.OK);
        Assert.Equal((1, "Incremental", "Succeeded", 1, 2L, ApiFixture.UserName), (
            load["number"]!.GetValue<int>(), load["type"]!.GetValue<string>(), load["status"]!.GetValue<string>(),
            load["filesLoaded"]!.GetValue<int>(), load["rowsAdded"]!.GetValue<long>(), load["startedBy"]!.GetValue<string>()));
        var rows = await GetAsync($"/api/data-sources/{source}/datasets/{source}/rows?sort=order_id&filter=customer:Equal:globex");
        Assert.Equal(["2"], Column(rows, "order_id"));
        Assert.Equal(["orders_01.csv"], Column(rows, "_source_file"));

        // A file that is refused fails the load, which is answered and recorded all the same, and copies nothing.
        File.WriteAllText(Path.Combine(directory, "orders_02.csv"), Header + "3,initech,thirty,2026-01-04\n");
        var failed = await ReadAsync(await Client.PostAsJsonAsync($"/api/data-sources/{source}/loads", new { }), HttpStatusCode.OK);
        Assert.Equal((2, "Failed", 0L), (
            failed["number"]!.GetValue<int>(), failed["status"]!.GetValue<string>(), failed["rowsAdded"]!.GetValue<long>()));
        Assert.StartsWith("Line 2 of file orders_02.csv was refused. Column 'Amount': ", failed["error"]!.GetValue<string>());
        Assert.Equal(new[] { "Failed", "Succeeded" }, Texts(await GetAsync($"/api/data-sources/{source}/loads"), "status"));
        Assert.Equal(new[] { "Loaded", "New" }, Texts((await GetAsync($"/api/data-sources/{source}/files"))["files"], "state"));

        // Put right, a reload leaves the table holding what the directory holds, and why is kept.
        File.WriteAllText(Path.Combine(directory, "orders_02.csv"), Header + "3,initech,30,2026-01-04\n");
        var reload = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/loads", new { type = "Reload", comment = "The export was fixed" }),
            HttpStatusCode.OK);
        Assert.Equal(("Reload", "Succeeded", 2, 3L, 2L, "The export was fixed"), (
            reload["type"]!.GetValue<string>(), reload["status"]!.GetValue<string>(), reload["filesLoaded"]!.GetValue<int>(),
            reload["rowsAdded"]!.GetValue<long>(), reload["rowsRemoved"]!.GetValue<long>(), reload["comment"]!.GetValue<string>()));
        Assert.Equal(3, (await GetAsync($"/api/data-sources/{source}/datasets/{source}/rows"))["totalRowCount"]!.GetValue<int>());

        // Another kind of file of the same directory is a source of its own, and a file is read by one source.
        var returns = Unique("returns");
        File.WriteAllText(Path.Combine(directory, "returns.csv"), Header);
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/data-sources", Orders(returns, connection, "returns.csv")), HttpStatusCode.Created);
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", Orders(Unique("all"), connection, "*.csv")),
            HttpStatusCode.Conflict,
            "A file is read by one data source.");

        // The source is dropped whole, with its table, its connection stays while a source reads it, and the files stay.
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/directory-connections/{connection}"), HttpStatusCode.Conflict, "still used by data sources");
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/data-sources/{source}/datasets/{source}"),
            HttpStatusCode.Conflict,
            "It goes when the data source is dropped.");
        var dropping = await ReadAsync(await Client.DeleteAsync($"/api/data-sources/{source}?preview=true"), HttpStatusCode.OK);
        Assert.True(dropping["wouldSucceed"]!.GetValue<bool>(), dropping.ToJsonString());
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{source}")).StatusCode);
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{source}/files"), HttpStatusCode.NotFound);
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{source}/datasets/{source}"), HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/data-sources/{returns}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/directory-connections/{connection}")).StatusCode);
        Assert.True(File.Exists(Path.Combine(directory, "orders_01.csv")));
    }

    [Fact]
    public async Task AFileIsShownAsItIsWrittenWhateverItsDelimiterAndWhetherOrNotItNamesItsColumns()
    {
        var (connection, _, directory) = await CreateConnectionAsync();
        File.WriteAllText(
            Path.Combine(directory, "stock.txt"),
            "0042;Bolt, M8;true;2026-03-31T13:45:00\n0043;'Nut; M8';false;\n",
            new UTF8Encoding(true));

        var preview = await GetAsync(
            $"/api/directory-connections/{connection}/files/stock.txt/preview?directory=exports&quote=%27&hasHeader=false");

        Assert.Equal((";", "'", false, false), (
            preview["delimiter"]!.GetValue<string>(), preview["quote"]!.GetValue<string>(), preview["hasHeader"]!.GetValue<bool>(),
            preview["hasMoreRows"]!.GetValue<bool>()));
        Assert.Equal(["column_1", "column_2", "column_3", "column_4"], Texts(preview["columns"], "name"));
        Assert.All(preview["columns"]!.AsArray(), column => Assert.Null(column!["header"]));

        // Digits that start with a zero are a code and stay text, and a cell with nothing in it says nothing of the kind.
        Assert.Equal(["String", "String", "Boolean", "DateTime"], Texts(preview["columns"], "dataKind"));
        Assert.Equal("Nut; M8", preview["rows"]![1]![1]!.GetValue<string>());
        Assert.Null(preview["rows"]![1]![3]);
    }

    [Fact]
    public async Task WhatIsAskedOfWhatIsNotThereOrIsNoSourceOfFilesIsRefused()
    {
        var (connection, source, _) = await CreateConnectionAsync();
        var database = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = database }), HttpStatusCode.Created);

        // A source that reads a database has no files and no loads, and neither has one that is not there.
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{database}/files"), HttpStatusCode.NotFound);
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{database}/loads"), HttpStatusCode.NotFound);
        await ReadAsync(await Client.PostAsJsonAsync($"/api/data-sources/{database}/loads", new { }), HttpStatusCode.NotFound);
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{Unique("missing")}/files"), HttpStatusCode.NotFound);

        // A directory is looked into under a connection that is there, and no further than its own.
        await ReadAsync(await Client.GetAsync($"/api/directory-connections/{Unique("missing")}/contents"), HttpStatusCode.NotFound);
        await AssertProblemAsync(
            await Client.GetAsync($"/api/directory-connections/{connection}/contents?directory=../elsewhere"),
            HttpStatusCode.BadRequest,
            "cannot be the directory of a data source");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/directory-connections/{connection}/contents?directory=nowhere"),
            HttpStatusCode.Conflict,
            "is not there, as the host sees it");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/directory-connections/{connection}/files/missing.csv/preview?directory=exports"),
            HttpStatusCode.NotFound,
            $"Directory exports of connection '{connection}' has no file named missing.csv.");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/directory-connections/{connection}/files/missing.csv/preview?delimiter=ab"),
            HttpStatusCode.BadRequest,
            "The delimiter is one character");

        // A source of files is made whole, under a connection to a directory, and of nothing else.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id = source, connectionId = connection, directory = "exports" }),
            HttpStatusCode.BadRequest,
            "'files' says which files of the directory it reads and how. It is missing.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", new { id = source, files = new { pattern = "*.csv" } }),
            HttpStatusCode.BadRequest,
            "is given 'files' and no directory");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources", new { id = source, directory = "exports", files = new { pattern = "*.csv", columns = Array.Empty<object>() } }),
            HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources",
                new
                {
                    id = source, connectionId = connection, directory = "../elsewhere",
                    files = new { pattern = "orders.csv", columns = new[] { new { name = "code", dataKind = "String", header = "Code" } } },
                }),
            HttpStatusCode.BadRequest,
            "cannot be the directory of a data source");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/data-sources", Orders(source, Unique("missing"))), HttpStatusCode.Conflict, "does not exist");

        // What is wrong with how the files are read is said before anything is made.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources",
                new
                {
                    id = source, connectionId = connection, directory = "exports",
                    files = new { pattern = "orders.csv", columns = new[] { new { name = "_loaded_at", dataKind = "String", header = "When" } } },
                }),
            HttpStatusCode.BadRequest,
            "of its own");
        await ReadAsync(await Client.GetAsync($"/api/data-sources/{source}"), HttpStatusCode.NotFound);
    }
}
