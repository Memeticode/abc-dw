using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// A database on SQL Server can make none of the kinds of link the model knows so far, and
/// says so wherever one is asked for.
/// </summary>
public sealed class SqlServerLinkTests(SqlServerFixture sqlServer)
{
    private const string Reason = "A database on SQL Server cannot make a link to a PostgreSQL server.";

    private ISqlDbController Controller => sqlServer.Controller;

    private static SqlLink Link() => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.Postgres,
        Server = "db01.example.com",
        Port = 5432,
        Database = "erp",
        User = "reader",
    };

    [Fact]
    public async Task ALinkToAPostgreSqlServerIsNotAvailableAndSaysWhy()
    {
        var kinds = await Controller.QueryAsync(new GetLinkKindsQuery());
        var kind = Assert.Single(kinds, each => each.Kind == SqlLinkKind.Postgres);

        // Nor a link to a SQL Server, for now.
        var sqlServer = Assert.Single(kinds, each => each.Kind == SqlLinkKind.SqlServer);
        Assert.Equal(SqlLinkAvailability.NotAvailable, sqlServer.Availability);
        Assert.Equal("A database on SQL Server cannot make a link to a SQL Server.", sqlServer.Reason);

        Assert.Equal(SqlLinkKind.Postgres, kind.Kind);
        Assert.Equal(SqlLinkAvailability.NotAvailable, kind.Availability);
        Assert.Equal(Reason, kind.Reason);

        // Where no link can be made, nothing is read through one either, for the same reason.
        Assert.Equal(SqlLinkAvailability.NotAvailable, kind.Definitions);
        Assert.Equal(Reason, kind.DefinitionsReason);
    }

    [Fact]
    public async Task MakingOrEnablingALinkIsRefusedWithThatReasonAndNothingIsSent()
    {
        var link = Link();
        var password = new SqlSecret("a-password");

        var made = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkCommand(link, password)));
        var enabled = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres)));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new CreateLinkCommand(link, password)]));

        Assert.Equal($"A link to a PostgreSQL server cannot be made here. {Reason}", made.Message);
        Assert.Equal($"Links to a PostgreSQL server cannot be enabled here. {Reason}", enabled.Message);
        Assert.False(preview.WouldSucceed);
        Assert.Equal(made.Message, preview.Failure!.Reason);
        Assert.Empty(Assert.Single(preview.Steps).Statements);
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link.Name)));
    }

    [Fact]
    public async Task AConnectionIsNotMadeOrTriedAndNothingIsRecorded()
    {
        var connections = new DataConnectionController(Controller);
        var password = new SqlSecret("a-password");
        var connection = new DataConnection
        {
            Id = SqlEngineFixture.Unique("pg"),
            Server = "db01.example.com",
            Port = 5432,
            Database = "postgres",
            Login = "reader",
        };

        var made = await Assert.ThrowsAsync<SqlBatchException>(() => connections.CreateAsync(connection, password));
        var tried = await Assert.ThrowsAsync<InvalidOperationException>(() => connections.TestAsync(connection, password));

        Assert.Equal($"A link to a PostgreSQL server cannot be made here. {Reason}", made.Failure.Reason);
        Assert.Equal(made.Failure.Reason, tried.Message);
        Assert.Null(await connections.GetAsync(connection.Id));
        Assert.DoesNotContain(connection.Id, (await connections.ListAsync()).Select(each => each.Id));
    }
}
