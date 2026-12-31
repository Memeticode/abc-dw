using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Connections to directories, and the data sources that are a directory of one: making and
/// dropping them, and what the deployment lets be read.
/// </summary>
public abstract class DirectoryConnectionContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IDisposable
{
    /// <summary>The directory the deployment of a test lets be read, with nothing else in it.</summary>
    private readonly DirectoryInfo _allowed = Directory.CreateTempSubdirectory("abcdw-directories-");

    public void Dispose()
    {
        _allowed.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }

    private DirectoryConnectionController Connections => new(Controller, new AllowedDirectories([_allowed.FullName]));

    private DataSourceController Sources => new(Controller);

    private DatabaseSourceController Databases => new(Controller);

    private async Task<DirectoryConnection> CreateConnectionAsync(string? directory = null)
    {
        var connection = new DirectoryConnection
        {
            Id = Unique("share"),
            Path = directory is null ? _allowed.FullName : Path.Combine(_allowed.FullName, directory),
        };
        await Connections.CreateAsync(connection);
        return connection;
    }

    // Connections

    [Fact]
    public async Task CreatedConnectionIsReadBackAndListedAndSaysWhatItsDirectoryHolds()
    {
        _allowed.CreateSubdirectory("finance").CreateSubdirectory("exports");
        _allowed.CreateSubdirectory(Path.Combine("finance", "budgets"));
        File.WriteAllText(Path.Combine(_allowed.FullName, "finance", "readme.txt"), "");
        var connection = await CreateConnectionAsync("finance");

        var read = (await Connections.GetAsync(connection.Id))!;
        var state = await Connections.GetStateAsync(connection.Id);

        Assert.Equal((connection.Id, connection.Path), (read.Id, read.Path));
        Assert.Contains(connection.Id, (await Connections.ListAsync()).Select(each => each.Id));
        Assert.True(state.Reached);
        Assert.Equal(new[] { "budgets", "exports" }, state.Directories);
        Assert.Equal(1, state.Files);
    }

    [Fact]
    public async Task ConnectionToADirectoryThatIsNotThereIsMadeAndSaysSoWhenItIsLookedInto()
    {
        var connection = await CreateConnectionAsync("not-yet");

        var state = await Connections.GetStateAsync(connection.Id);

        Assert.False(state.Reached);
        Assert.Equal($"The directory {connection.Path} is not there, as the host sees it.", state.Error);
        Assert.Empty(state.Directories);
    }

    [Fact]
    public async Task ConnectionIsTriedWithoutBeingMadeAndIsChangedToAnotherDirectoryTheDeploymentLetsBeRead()
    {
        _allowed.CreateSubdirectory("finance").CreateSubdirectory("exports");
        var connection = await CreateConnectionAsync("finance");
        var untried = new DirectoryConnection { Id = "", Path = Path.Combine(_allowed.FullName, "finance") };

        var tried = Connections.Test(untried);
        var outside = Connections.Test(new DirectoryConnection { Id = "", Path = Path.GetTempPath() });
        await Connections.ChangeAsync(new DirectoryConnection { Id = connection.Id, Path = _allowed.FullName });

        Assert.True(tried.Reached);
        Assert.Equal(new[] { "exports" }, tried.Directories);
        Assert.False(outside.Reached);
        Assert.Contains("is not one this deployment lets be read", outside.Error);
        Assert.Throws<ArgumentException>(() => Connections.Test(new DirectoryConnection { Id = "", Path = "finance" }));
        Assert.Equal(_allowed.FullName, (await Connections.GetAsync(connection.Id))!.Path);
        Assert.Equal(new[] { "finance" }, (await Connections.GetStateAsync(connection.Id)).Directories);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Connections.ChangeAsync(new DirectoryConnection { Id = connection.Id, Path = Path.GetTempPath() }));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Connections.ChangeAsync(new DirectoryConnection { Id = Unique("missing"), Path = _allowed.FullName }));
        Assert.Contains("is not one this deployment lets be read", refused.Message);
        Assert.EndsWith("does not exist.", missing.Message);
        Assert.Equal(_allowed.FullName, (await Connections.GetAsync(connection.Id))!.Path);
    }

    [Fact]
    public async Task UnderALimitAConnectionIsMadeOnlyToADirectoryTheLimitTakesIn()
    {
        var outside = new DirectoryConnection { Id = Unique("share"), Path = Path.GetTempPath() };
        var upAndOut = new DirectoryConnection { Id = Unique("share"), Path = Path.Combine(_allowed.FullName, "..") };
        var beside = new DirectoryConnection { Id = Unique("share"), Path = _allowed.FullName + "-other" };

        foreach (var refused in new[] { outside, upAndOut, beside })
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.CreateAsync(refused));
            Assert.Contains("is not one this deployment lets be read", refusal.Message);
            Assert.Null(await Connections.GetAsync(refused.Id));
        }
    }

    [Fact]
    public async Task WithoutALimitAConnectionIsMadeToAnyDirectoryButTheHostsOwnFolders()
    {
        var host = _allowed.CreateSubdirectory("host").FullName;
        Directory.CreateDirectory(Path.Combine(_allowed.FullName, "finance", "exports"));
        var unlimited = new DirectoryConnectionController(Controller, new AllowedDirectories(hostFolders: [host]));
        var finance = new DirectoryConnection { Id = Unique("share"), Path = Path.Combine(_allowed.FullName, "finance") };
        DirectoryConnection[] ofTheHost =
        [
            new() { Id = Unique("share"), Path = host },
            new() { Id = Unique("share"), Path = Path.Combine(host, "secrets") },
            new() { Id = Unique("share"), Path = _allowed.FullName },
        ];

        // Making the connection is what lets the directory be read: nothing lists it beforehand.
        await unlimited.CreateAsync(finance);
        var state = await unlimited.GetStateAsync(finance.Id);
        Assert.Null(state.Error);
        Assert.Equal(["exports"], state.Directories);

        foreach (var refused in ofTheHost)
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => unlimited.CreateAsync(refused));
            Assert.Contains("it is one of the host's own folders, is in one, or holds one", refusal.Message);
            Assert.Null(await unlimited.GetAsync(refused.Id));

            // Trying says the same, as a state and not as a failure.
            var tried = unlimited.Test(refused);
            Assert.False(tried.Reached);
            Assert.Equal(refusal.Message, tried.Error);
        }

        // A folder that became the host's own after a connection was made to it is no longer read.
        var later = new DirectoryConnectionController(
            Controller, new AllowedDirectories(hostFolders: [Path.Combine(_allowed.FullName, "finance")]));
        Assert.Contains("one of the host's own folders", (await later.GetStateAsync(finance.Id)).Error);
        await unlimited.DropAsync(finance.Id);
    }

    [Theory]
    [InlineData("Share", "an ID with a capital")]
    [InlineData("", "no ID")]
    public async Task ConnectionWithAnIdThatBreaksTheRulesIsRefused(string id, string scenario)
    {
        _ = scenario;

        await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(new DirectoryConnection { Id = id, Path = _allowed.FullName }));
    }

    [Theory]
    [InlineData("exports")]
    [InlineData("")]
    public async Task ConnectionWhosePathIsNotAWholePathIsRefused(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(new DirectoryConnection { Id = Unique("share"), Path = path }));
    }

    [Fact]
    public async Task ConnectionToADirectoryAndOneToAServerNeverShareAnId()
    {
        var directory = await CreateConnectionAsync();
        var toServer = new DataConnection
        {
            Id = Unique("erp"), Server = "db01.example.com", Port = 5432, Database = "postgres", Login = "reader",
        };
        await Controller.ExecuteAsync(new InsertRowsCommand(
            new SqlObjectName("data_source_registry", "connection"),
            [new("id"), new("kind"), new("server"), new("port"), new("database_name"), new("login"), new("created_at")],
            [[toServer.Id, "Postgres", toServer.Server, toServer.Port, toServer.Database, toServer.Login, DateTimeOffset.UtcNow]]));

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.CreateAsync(directory));
        var asServer = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Connections.CreateAsync(new DirectoryConnection { Id = toServer.Id, Path = _allowed.FullName }));
        var asDirectory = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new DataConnectionController(Controller).PlanCreateAsync(
                new DataConnection
                {
                    Id = directory.Id, Server = toServer.Server, Port = toServer.Port, Database = toServer.Database,
                    Login = toServer.Login,
                },
                new SqlSecret("a-password")));

        Assert.Equal($"Connection '{directory.Id}' already exists.", again.Message);
        Assert.Equal($"Connection '{toServer.Id}' already exists, as a connection to a server.", asServer.Message);
        Assert.Equal($"Connection '{directory.Id}' already exists, as a connection to a directory.", asDirectory.Message);
    }

    [Fact]
    public async Task ConnectionThatDoesNotExistReadsBackAsNullAndCannotBeDroppedOrLookedInto()
    {
        var id = Unique("missing");

        Assert.Null(await Connections.GetAsync(id));
        var dropped = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.DropAsync(id));
        var looked = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.GetStateAsync(id));
        Assert.Equal($"Connection '{id}' does not exist.", dropped.Message);
        Assert.Equal(dropped.Message, looked.Message);
    }

    // Data sources of files on a connection

    private FileSourceController Files => new(Controller, new AllowedDirectories([_allowed.FullName]));

    /// <summary>Makes a data source of the files a pattern takes, each with one column.</summary>
    private Task CreateAsync(DataSource source, string pattern = "*.csv") => Files.CreateAsync(
        source,
        new FileSource
        {
            SourceId = source.Id,
            Pattern = pattern,
            Columns = [new(new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String }, Header: "Code")],
        });

    [Fact]
    public async Task SourceOfFilesIsReadBackAndListedWithItsConnectionAndDirectory()
    {
        var connection = await CreateConnectionAsync();
        _allowed.CreateSubdirectory("finance/exports");
        var source = new DataSource
        {
            Id = Unique("exports"), DirectoryConnectionId = connection.Id, Directory = "finance/exports",
            Description = "What finance exports.",
        };

        await CreateAsync(source);

        var read = (await Sources.GetAsync(source.Id))!;
        Assert.Equal(
            (DataSourceType.Directory, connection.Id, "finance/exports", "What finance exports."),
            (read.Type, read.DirectoryConnectionId, read.Directory, read.Description));
        Assert.Null(read.ConnectionId);
        Assert.Null(read.Database);
        var listed = Assert.Single(await Sources.ListAsync(), each => each.Id == source.Id);
        Assert.Equal((DataSourceType.Directory, "finance/exports"), (listed.Type, listed.Directory));
        Assert.Null((await Files.GetStateAsync(source.Id)).Error);
    }

    [Fact]
    public async Task ConnectionStaysWhileASourceReadsFilesOfItAndADirectoryIsReadBySeveral()
    {
        var connection = await CreateConnectionAsync();
        _allowed.CreateSubdirectory("exports");
        var whole = new DataSource { Id = Unique("all"), DirectoryConnectionId = connection.Id, Directory = "" };
        var orders = new DataSource { Id = Unique("orders"), DirectoryConnectionId = connection.Id, Directory = "exports" };
        var stores = new DataSource { Id = Unique("stores"), DirectoryConnectionId = connection.Id, Directory = "exports" };
        await CreateAsync(whole);
        await CreateAsync(orders, "orders_*.csv");
        await CreateAsync(stores, "stores.csv");

        var inUse = await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.DropAsync(connection.Id));

        Assert.StartsWith($"Connection '{connection.Id}' is still used by data sources ", inUse.Message);

        await Files.DropAsync(whole.Id);
        await Files.DropAsync(orders.Id);
        await Files.DropAsync(stores.Id);
        await Connections.DropAsync(connection.Id);
        Assert.Null(await Connections.GetAsync(connection.Id));
        Assert.Null(await Sources.GetAsync(orders.Id));
    }

    [Theory]
    [InlineData("../elsewhere")]
    [InlineData("exports/..")]
    [InlineData("/exports")]
    [InlineData("exports/")]
    [InlineData("C:exports")]
    [InlineData("exports\\2026")]
    public async Task SourceWhoseDirectoryLeadsOutOfItsConnectionsIsRefused(string directory)
    {
        var connection = await CreateConnectionAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync(
            new DataSource { Id = Unique("exports"), DirectoryConnectionId = connection.Id, Directory = directory }));
    }

    [Fact]
    public async Task SourceOnAConnectionThatDoesNotExistOrOfADirectoryThatIsNotThereIsRefused()
    {
        var connection = await CreateConnectionAsync();
        var missing = Unique("missing");
        var nowhere = new DataSource { Id = Unique("exports"), DirectoryConnectionId = connection.Id, Directory = "nowhere" };

        var noConnection = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAsync(
            new DataSource { Id = Unique("exports"), DirectoryConnectionId = missing, Directory = "exports" }));
        var noDirectory = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAsync(nowhere));

        Assert.Equal($"Connection '{missing}' does not exist.", noConnection.Message);
        Assert.StartsWith($"Data source '{nowhere.Id}' cannot be made. The directory ", noDirectory.Message);
        Assert.EndsWith(" is not there, as the host sees it.", noDirectory.Message);
        Assert.Null(await Sources.GetAsync(nowhere.Id));
    }
}
