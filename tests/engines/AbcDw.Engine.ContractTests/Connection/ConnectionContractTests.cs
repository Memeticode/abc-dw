using Xunit;

namespace AbcDw.Engine.ContractTests;

public abstract class ConnectionContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    [Fact]
    public async Task ServerSaysItsVersionInOneLineWithoutTheEngineName()
    {
        var version = await Controller.QueryAsync(new GetServerVersionQuery());

        Assert.Matches(@"\d+\.\d+", version);
        Assert.Equal(version.Trim(), version);
        Assert.DoesNotContain('\n', version);
        Assert.DoesNotContain(Controller.EngineName, version, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VersionCanBeAskedInsideABatch()
    {
        await using var batch = await Controller.BeginBatchAsync();

        var inside = await batch.QueryAsync(new GetServerVersionQuery());

        Assert.Equal(await Controller.QueryAsync(new GetServerVersionQuery()), inside);
    }

    [Fact]
    public void SettingsNameTheServerTheDatabaseAndTheLogin()
    {
        var connection = Controller.Connection;

        Assert.False(string.IsNullOrWhiteSpace(Controller.EngineName));
        Assert.False(string.IsNullOrWhiteSpace(connection.Server));
        Assert.False(string.IsNullOrWhiteSpace(connection.Database));
        Assert.False(string.IsNullOrWhiteSpace(connection.User));
    }
}
