using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What every engine does with connections, whether or not it can make any: the rules that
/// are applied before the database is asked, a connection that is not there, and a database
/// that is not set up.
/// </summary>
/// <remarks>
/// Making a connection and reaching through it are tested with the engine that can, in that
/// engine's own tests.
/// </remarks>
public abstract class DataConnectionContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private DataConnectionController Connections => new(Controller);

    private static readonly SqlSecret Password = new("a-password");

    private static DataConnection Connection(
        string? id = null, string server = "db01.example.com", int port = 5432, string database = "postgres", string login = "reader") =>
        new() { Id = id ?? Unique("pg"), Server = server, Port = port, Database = database, Login = login };

    [Fact]
    public async Task AConnectionThatDoesNotExistReadsBackAsNullAndIsNotListed()
    {
        var id = Unique("missing");

        Assert.Null(await Connections.GetAsync(id));
        Assert.DoesNotContain(id, (await Connections.ListAsync()).Select(connection => connection.Id));
    }

    [Fact]
    public async Task AConnectionThatDoesNotExistCannotBeChangedDroppedOrTried()
    {
        var connection = Connection();
        var expected = $"Connection '{connection.Id}' does not exist.";

        var refusals = new[]
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.ChangeAsync(connection, Password)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.PlanChangeAsync(connection)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.DropAsync(connection.Id)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.PlanDropAsync(connection.Id)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => Connections.GetStateAsync(connection.Id)),
        };

        Assert.All(refusals, refusal => Assert.Equal(expected, refusal.Message));
    }

    [Theory]
    [InlineData("")]
    [InlineData("PG01")]
    [InlineData("Pg01")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("pg-01")]
    [InlineData("a_connection_id_that_is_longer_than_the_fifty_two_characters_it_can_have")]
    public async Task AConnectionIdThatBreaksTheRulesIsRefusedWhateverIsAsked(string id)
    {
        var expected =
            $"The connection ID '{id}' must be 1 to 52 characters, start with a lower-case letter or underscore, " +
            "and contain only lower-case ASCII letters, digits, and underscores.";

        var refusals = new[]
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Connections.GetAsync(id)),
            await Assert.ThrowsAsync<ArgumentException>(() => Connections.CreateAsync(Connection(id), Password)),
            await Assert.ThrowsAsync<ArgumentException>(() => Connections.ChangeAsync(Connection(id))),
            await Assert.ThrowsAsync<ArgumentException>(() => Connections.DropAsync(id)),
            await Assert.ThrowsAsync<ArgumentException>(() => Connections.GetStateAsync(id)),
        };

        Assert.All(refusals, refusal => Assert.Equal(expected, refusal.Message));
    }

    [Fact]
    public void TheLongestConnectionIdGivesALinkNameOfTheLongestLengthALinkCanHave()
    {
        var longest = new string('a', DataConnection.MaxIdLength);

        DataConnection.CheckId(longest);

        Assert.Equal(SqlLinkRules.MaxNameLength, DataConnection.LinkOf(longest).Length);
        Assert.Equal("connection_pg01", Connection("pg01").Link);
    }

    [Fact]
    public async Task WhereAConnectionGoesAndItsPasswordAreCheckedBeforeTheDatabaseIsAsked()
    {
        var server = await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(Connection(server: "not a host"), Password));
        var port = await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(Connection(port: 0), Password));
        var database = await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(Connection(database: ""), Password));
        var login = await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(Connection(login: " reader"), Password));
        var password = await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.CreateAsync(Connection(), new SqlSecret("")));
        var tried = await Assert.ThrowsAsync<ArgumentException>(
            () => Connections.TestAsync(Connection(port: 70000), Password));

        Assert.StartsWith("The server 'not a host' is not a host name or an address.", server.Message);
        Assert.Equal("The port 0 is not between 1 and 65535.", port.Message);
        Assert.StartsWith("The database name '' must be 1 to 128 characters", database.Message);
        Assert.StartsWith("The login ' reader' must be 1 to 128 characters", login.Message);
        Assert.Equal(
            "The password must be 1 to 1000 characters and have no line break or other control character.",
            password.Message);
        Assert.Equal("The port 70000 is not between 1 and 65535.", tried.Message);
    }

    [Fact]
    public async Task NothingCanBeDoneWithConnectionsUntilTheDatabaseIsSetUp()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var connections = new DataConnectionController(empty);

        var refusals = new[]
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => connections.ListAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => connections.GetAsync("pg01")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => connections.CreateAsync(Connection("pg01"), Password)),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => connections.ChangeAsync(Connection("pg01"))),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => connections.DropAsync("pg01")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => connections.GetStateAsync("pg01")),
        };

        Assert.All(refusals, refusal => Assert.Equal("table 'data_source_registry.connection'", refusal.Missing));

        // Nothing was created on the way, and once the database is set up there are none.
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery("data_source_registry")));
        await new AbcDwDatabase(empty).SetUpAsync();
        Assert.Empty(await connections.ListAsync());
    }
}
