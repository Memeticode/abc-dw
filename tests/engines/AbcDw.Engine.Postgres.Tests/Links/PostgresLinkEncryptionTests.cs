using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// How a link to another PostgreSQL server is encrypted: what each of the three ways reaches,
/// what a link says of itself, and that changing and copying a link keep to what was asked.
/// </summary>
/// <remarks>
/// There are two "other servers" here. The container's own server offers no encryption, as a
/// PostgreSQL server does not as it comes. A second server offers it, with a certificate that
/// no authority issued and that is for another name than its address, so a link that checks
/// the certificate does not get in.
/// </remarks>
public sealed class PostgresLinkEncryptionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private (string Address, string Login, string Password) _encrypted;

    private ISqlDbController Controller => postgres.Controller;

    public async ValueTask InitializeAsync()
    {
        _reader = await postgres.CreateLoginAsync();
        _encrypted = await postgres.GetEncryptedServerAsync();
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A link to the server that offers no encryption.</summary>
    private SqlLink ToThePlainServer(SqlLinkEncryption encryption) => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.Postgres,
        Server = postgres.ServerAddress,
        Port = PostgresFixture.ServerPort,
        Database = postgres.DatabaseName,
        User = _reader.Name,
        Encryption = encryption,
    };

    /// <summary>A link to the server that offers encryption.</summary>
    private SqlLink ToTheEncryptedServer(SqlLinkEncryption encryption) => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.Postgres,
        Server = _encrypted.Address,
        Port = 5432,
        Database = "postgres",
        User = _encrypted.Login,
        Encryption = encryption,
    };

    private async Task<SqlLinkTest> MakeAndTryAsync(SqlLink link)
    {
        var password = link.Server == _encrypted.Address ? _encrypted.Password : _reader.Password;
        await Controller.ExecuteAsync(new CreateLinkCommand(link, new SqlSecret(password)));
        return await Controller.QueryAsync(new TestLinkQuery(link.Name));
    }

    /// <summary>The options of a link's server as the database keeps them, in order.</summary>
    private async Task<string[]> OptionsAsync(SqlLink link) =>
        (await postgres.ReadAsync(
            $"SELECT option FROM pg_foreign_server, unnest(srvoptions) AS option WHERE srvname = '{link.Name}' ORDER BY 1"))
        .Select(option => option!)
        .ToArray();

    [Fact]
    public async Task ALinkThatSaysNothingIsEncryptedWhenTheServerOffersIt()
    {
        var link = ToThePlainServer(SqlLinkEncryption.Prefer) with { Encryption = default };

        Assert.Equal(SqlLinkEncryption.Prefer, link.Encryption);
        Assert.True((await MakeAndTryAsync(link)).Reached);
        Assert.Equal(SqlLinkEncryption.Prefer, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);
        Assert.Contains("sslmode=prefer", await OptionsAsync(link));
        Assert.True((await MakeAndTryAsync(ToTheEncryptedServer(SqlLinkEncryption.Prefer))).Reached);
    }

    [Fact]
    public async Task ALinkThatIsAlwaysEncryptedReachesOnlyAServerThatOffersEncryption()
    {
        var plain = ToThePlainServer(SqlLinkEncryption.Require);
        var encrypted = ToTheEncryptedServer(SqlLinkEncryption.Require);

        var refused = await MakeAndTryAsync(plain);
        var reached = await MakeAndTryAsync(encrypted);

        Assert.False(refused.Reached);
        Assert.Contains("server does not support SSL, but SSL was required", refused.Error);
        Assert.True(reached.Reached, reached.Error);
        Assert.Contains("postgres", reached.Databases);
        Assert.Equal(SqlLinkEncryption.Require, (await Controller.QueryAsync(new GetLinkQuery(encrypted.Name)))!.Encryption);
        Assert.Contains("sslmode=require", await OptionsAsync(encrypted));
        Assert.DoesNotContain(await OptionsAsync(encrypted), option => option.StartsWith("sslrootcert="));

        // And it is encrypted: the other server says so of every connection it has, which
        // are the ones links made, this one among them.
        await Controller.ExecuteAsync(new CreateSchemaCommand(encrypted.Name));
        await postgres.ExecuteAsync(
            $"""
            CREATE FOREIGN TABLE "{encrypted.Name}".connections (pid integer, ssl boolean)
                SERVER "{encrypted.Name}" OPTIONS (schema_name 'pg_catalog', table_name 'pg_stat_ssl');
            """);
        Assert.Equal(
            ["true"],
            await postgres.ReadAsync($"SELECT bool_and(ssl)::text FROM \"{encrypted.Name}\".connections"));
    }

    [Fact]
    public async Task ALinkThatChecksTheCertificateDoesNotGetInWhereTheCertificateDoesNotProveTheServer()
    {
        var link = ToTheEncryptedServer(SqlLinkEncryption.VerifyFull);

        var test = await MakeAndTryAsync(link);

        // The certificate the image comes with was issued by no authority, and for another
        // name than the address the link connects to. Either is reason enough, and which one
        // the database names first is its own business.
        Assert.False(test.Reached);
        Assert.Matches("certificate verify failed|does not match host name", test.Error);
        Assert.Equal(SqlLinkEncryption.VerifyFull, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);
        Assert.Contains("sslmode=verify-full", await OptionsAsync(link));
        Assert.Contains("sslrootcert=system", await OptionsAsync(link));

        // Nor where no encryption is offered at all.
        Assert.False((await MakeAndTryAsync(ToThePlainServer(SqlLinkEncryption.VerifyFull))).Reached);
    }

    [Fact]
    public async Task ChangingALinkSetsHowItIsEncryptedWhateverItWasBefore()
    {
        var link = ToTheEncryptedServer(SqlLinkEncryption.Prefer);
        Assert.True((await MakeAndTryAsync(link)).Reached);

        await Controller.ExecuteAsync(new AlterLinkCommand(link with { Encryption = SqlLinkEncryption.VerifyFull }));
        Assert.Equal(SqlLinkEncryption.VerifyFull, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);
        Assert.False((await Controller.QueryAsync(new TestLinkQuery(link.Name))).Reached);

        // Back to one that does not check, the place to look for authorities goes with it.
        await Controller.ExecuteAsync(new AlterLinkCommand(link with { Encryption = SqlLinkEncryption.Require }));
        Assert.Equal(SqlLinkEncryption.Require, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);
        Assert.DoesNotContain(await OptionsAsync(link), option => option.StartsWith("sslrootcert="));
        Assert.True((await Controller.QueryAsync(new TestLinkQuery(link.Name))).Reached);

        // A link that was made before this could be said has no such option, and is given one.
        await postgres.ExecuteAsync($"ALTER SERVER \"{link.Name}\" OPTIONS (DROP sslmode)");
        Assert.Equal(SqlLinkEncryption.Prefer, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);
        await Controller.ExecuteAsync(new AlterLinkCommand(link with { Encryption = SqlLinkEncryption.Require }));
        Assert.Contains("sslmode=require", await OptionsAsync(link));
    }

    [Fact]
    public async Task ALinkThatWasToldOtherwiseByOtherMeansIsReadAsThatAndCannotBeAskedFor()
    {
        var link = ToThePlainServer(SqlLinkEncryption.Prefer);
        await MakeAndTryAsync(link);
        await postgres.ExecuteAsync($"ALTER SERVER \"{link.Name}\" OPTIONS (SET sslmode 'disable')");

        Assert.Equal(SqlLinkEncryption.Other, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateLinkCommand(ToThePlainServer(SqlLinkEncryption.Other), new SqlSecret(_reader.Password))));
        Assert.Contains("A link is encrypted in one of three ways", refusal.Message);

        // Changing it sets it to one of them again.
        await Controller.ExecuteAsync(new AlterLinkCommand(link with { Encryption = SqlLinkEncryption.Prefer }));
        Assert.Equal(SqlLinkEncryption.Prefer, (await Controller.QueryAsync(new GetLinkQuery(link.Name)))!.Encryption);
    }

    [Fact]
    public async Task ACopyOfALinkIsEncryptedAsTheLinkIs()
    {
        var link = ToTheEncryptedServer(SqlLinkEncryption.Require);
        Assert.True((await MakeAndTryAsync(link)).Reached);
        var copy = SqlEngineFixture.Unique("link");

        await Controller.ExecuteAsync(new CopyLinkCommand(link.Name, copy, "template1"));

        var copied = (await Controller.QueryAsync(new GetLinkQuery(copy)))!;
        Assert.Equal(SqlLinkEncryption.Require, copied.Encryption);
        Assert.Equal("template1", copied.Database);
        Assert.True((await Controller.QueryAsync(new TestLinkQuery(copy))).Reached);

        // When the link is changed and copied again, the copy follows.
        await Controller.ExecuteAsync(new AlterLinkCommand(link with { Encryption = SqlLinkEncryption.VerifyFull }));
        await Controller.ExecuteAsync(new CopyLinkCommand(link.Name, copy, "template1"));
        Assert.Equal(SqlLinkEncryption.VerifyFull, (await Controller.QueryAsync(new GetLinkQuery(copy)))!.Encryption);
        Assert.Contains("sslrootcert=system", await OptionsAsync(link with { Name = copy }));
    }
}
