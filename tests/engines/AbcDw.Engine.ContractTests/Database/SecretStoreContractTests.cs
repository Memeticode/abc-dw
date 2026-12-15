using System.Text;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The secrets a deployment keeps, as its database keeps them: sealed with a key that is not
/// in the database, read back only with it, and never there as they were given. Each test has
/// a database of its own, since a deployment has one store of secrets.
/// </summary>
public abstract class SecretStoreContractTests(SqlEngineFixture engine)
{
    private const string Password = "S3cret-pässword 市場!";

    private static readonly SqlObjectName Table = new("deployment_registry", "secret");

    private static SecretStoreSettings WithKey(SecretKey key, params SecretKey[] previous) =>
        new() { Key = key, PreviousKeys = previous };

    /// <summary>Runs a test over a database of its own that has been set up, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database);
    }

    /// <summary>Everything the table of secrets holds, each value as text and as the bytes it is.</summary>
    private static async Task<(string Text, byte[] Bytes)> EverythingKeptAsync(ISqlDbController database)
    {
        var rows = await database.QueryAsync(new GetRowsQuery(Table, 100, 0));
        var text = new StringBuilder();
        var bytes = new List<byte>();
        foreach (var value in rows.Rows.SelectMany(row => row))
        {
            if (value is byte[] binary)
            {
                bytes.AddRange(binary);
                text.Append(Encoding.UTF8.GetString(binary)).Append(Encoding.Latin1.GetString(binary));
            }
            else
            {
                text.Append(value).Append('\n');
            }
        }

        return (text.ToString(), bytes.ToArray());
    }

    [Fact]
    public Task ASecretIsKeptSealedAndReadBackWithTheKeyAndListedWithoutItsValue() => WithDatabaseAsync(async database =>
    {
        var key = SecretKey.Create();
        var store = new SecretStore(database, WithKey(key));
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        Assert.True(store.CanKeep);
        Assert.Equal(key.Id, store.KeyId);
        Assert.Empty(await store.ListAsync());
        Assert.Null(await store.FindAsync("erp_reader"));

        await store.KeepAsync(
            "erp_reader", new SqlSecret(Password), "  The login the ERP is read with.  ", new SqlContext { User = "ada" });

        Assert.Equal(Password, (await store.GetAsync("erp_reader")).Reveal());
        var listed = Assert.Single(await store.ListAsync());
        Assert.Equal(
            ("erp_reader", SecretOrigin.Kept, "The login the ERP is read with.", "ada", key.Id),
            (listed.Name, listed.Origin, listed.Description!, listed.ChangedBy!, listed.KeyId!));
        Assert.InRange(listed.ChangedAt!.Value, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.DoesNotContain(Password, listed.ToString());

        // What the database holds of it is not the secret, in any column, as text or as bytes.
        var (text, bytes) = await EverythingKeptAsync(database);
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("S3cret", text);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Password)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Password)));
        Assert.Contains("erp_reader", text);
    });

    [Fact]
    public Task ADeploymentWithoutAKeyKeepsNoSecretAndSaysHowItIsGivenOne() => WithDatabaseAsync(async database =>
    {
        var store = new SecretStore(database, SecretStoreSettings.None);
        Assert.False(store.CanKeep);
        Assert.Null(store.KeyId);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.KeepAsync("erp_reader", new SqlSecret(Password)));

        Assert.Equal(
            "This deployment has no key to encrypt secrets with, so it keeps none. A key is given to the host, apart " +
            "from the database, in the setting AbcDw:Secrets:Key or as a file named in AbcDw:Secrets:KeyFile.",
            refusal.Message);
        Assert.Empty(await store.ListAsync());
        Assert.Equal(0L, (await database.QueryAsync(new GetRowsQuery(Table, 10, 0))).TotalRowCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SealAgainAsync());
    });

    [Fact]
    public Task ASecretThatIsGivenAnotherValueKeepsNothingOfTheOneItHad() => WithDatabaseAsync(async database =>
    {
        var store = new SecretStore(database, WithKey(SecretKey.Create()));
        await store.KeepAsync("erp_reader", new SqlSecret("the-first-value"), "The ERP.", new SqlContext { User = "ada" });
        var (_, first) = await EverythingKeptAsync(database);

        await store.KeepAsync("erp_reader", new SqlSecret("the-second-value"), null, new SqlContext { User = "grace" });

        Assert.Equal("the-second-value", (await store.GetAsync("erp_reader")).Reveal());
        var listed = Assert.Single(await store.ListAsync());
        Assert.Equal(("grace", (string?)null), (listed.ChangedBy!, listed.Description));
        Assert.Equal(1L, (await database.QueryAsync(new GetRowsQuery(Table, 10, 0))).TotalRowCount);
        var (text, second) = await EverythingKeptAsync(database);
        Assert.NotEqual(first, second);
        Assert.DoesNotContain("the-first-value", text);

        // The same value again is sealed anew: what is kept never says that two values are one.
        await store.KeepAsync("erp_reader", new SqlSecret("the-second-value"));
        Assert.NotEqual(second, (await EverythingKeptAsync(database)).Bytes);
    });

    [Fact]
    public Task ASecretIsForgottenAndOneThatIsNotKeptCannotBe() => WithDatabaseAsync(async database =>
    {
        var store = new SecretStore(database, WithKey(SecretKey.Create()));
        await store.KeepAsync("erp_reader", new SqlSecret(Password));
        await store.KeepAsync("crm_reader", new SqlSecret("another"));

        await store.ForgetAsync("erp_reader");

        Assert.Null(await store.FindAsync("erp_reader"));
        Assert.Equal(["crm_reader"], (await store.ListAsync()).Select(secret => secret.Name));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ForgetAsync("erp_reader"));
        Assert.Equal("There is no secret named 'erp_reader'.", missing.Message);
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync("erp_reader"));
        Assert.Equal("There is no secret named 'erp_reader'.", unknown.Message);
    });

    [Fact]
    public Task WhatBreaksARuleIsNotKeptAndTheRefusalNeverRepeatsTheSecret() => WithDatabaseAsync(async database =>
    {
        var store = new SecretStore(database, WithKey(SecretKey.Create()));

        var name = await Assert.ThrowsAsync<ArgumentException>(() => store.KeepAsync("ERP Reader", new SqlSecret(Password)));
        var empty = await Assert.ThrowsAsync<ArgumentException>(() => store.KeepAsync("erp_reader", new SqlSecret("")));
        var described = await Assert.ThrowsAsync<ArgumentException>(
            () => store.KeepAsync("erp_reader", new SqlSecret(Password), new string('x', DescriptionRules.MaxLength + 1)));

        Assert.Contains("The secret name 'ERP Reader' must be", name.Message);
        Assert.Equal("A secret must be 1 to 8000 characters and hold no null character.", empty.Message);
        Assert.Contains("The description of secret 'erp_reader' has 2001 characters", described.Message);
        Assert.All(new[] { name, empty, described }, refusal => Assert.DoesNotContain(Password, refusal.Message));
        Assert.Empty(await store.ListAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => store.FindAsync("../outside"));
    });

    [Fact]
    public Task ADeploymentThatIsGivenANewKeyStillOpensWhatTheOldOneSealedUntilItIsSealedAgain() => WithDatabaseAsync(async database =>
    {
        var old = SecretKey.Create();
        var current = SecretKey.Create();
        await new SecretStore(database, WithKey(old)).KeepAsync("erp_reader", new SqlSecret(Password));
        await new SecretStore(database, WithKey(old)).KeepAsync("crm_reader", new SqlSecret("another"));

        // With the new key and the old one beside it, everything is read, and what is kept now is sealed with the new.
        var both = new SecretStore(database, WithKey(current, old));
        Assert.Equal(Password, (await both.GetAsync("erp_reader")).Reveal());
        await both.KeepAsync("crm_reader", new SqlSecret("another, changed"));
        Assert.Equal(
            [("crm_reader", current.Id), ("erp_reader", old.Id)],
            (await both.ListAsync()).Select(secret => (secret.Name, secret.KeyId!)));

        // Without the old key, what it sealed cannot be read, and that is said without anything being lost.
        var alone = new SecretStore(database, WithKey(current));
        var lost = await Assert.ThrowsAsync<InvalidOperationException>(() => alone.GetAsync("erp_reader"));
        Assert.Equal(
            $"Secret 'erp_reader' was encrypted with a key this deployment no longer has ({old.Id}). It has to be given " +
            "that key again, or the secret a new value.",
            lost.Message);
        Assert.Equal("another, changed", (await alone.GetAsync("crm_reader")).Reveal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => alone.SealAgainAsync());

        // Sealed again while both keys are there, the old one is needed no longer.
        Assert.Equal(1, await both.SealAgainAsync());
        Assert.Equal(0, await both.SealAgainAsync());
        Assert.All(await alone.ListAsync(), secret => Assert.Equal(current.Id, secret.KeyId));
        Assert.Equal(Password, (await alone.GetAsync("erp_reader")).Reveal());
    });

    [Fact]
    public Task WhatIsKeptOfASecretIsNotReadOnceItWasChangedOrPutUnderAnotherName() => WithDatabaseAsync(async database =>
    {
        var store = new SecretStore(database, WithKey(SecretKey.Create()));
        await store.KeepAsync("erp_reader", new SqlSecret(Password));
        await store.KeepAsync("crm_reader", new SqlSecret("another"));
        var rows = await database.QueryAsync(new GetRowsQuery(Table, 10, 0) { Sorts = [new SqlSort(new("name"))] });
        var at = rows.Columns.Select(column => column.Name.Name).ToList().IndexOf("sealed_value");
        var ofCrm = (byte[])rows.Rows[0][at]!;

        // Someone who can write to the database puts what was kept of one secret in the place of another.
        await database.ExecuteAsync(new UpdateRowsCommand(Table, [new SqlColumnValue(new("sealed_value"), ofCrm)])
        {
            Filters = [new SqlFilter(new("name"), SqlFilterOperator.Equal, "erp_reader")],
        });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync("erp_reader"));
        Assert.Equal(
            "What is kept of secret 'erp_reader' is not as it was encrypted, so it cannot be read. Give the secret " +
            "its value again.",
            refused.Message);
        Assert.Equal("another", (await store.GetAsync("crm_reader")).Reveal());
    });

    [Fact]
    public Task ASecretTheDeploymentIsGivenFromOutsideIsTheOneThatIsHadAndIsNotKept() => WithDatabaseAsync(async database =>
    {
        var key = SecretKey.Create();
        await new SecretStore(database, WithKey(key)).KeepAsync("erp_reader", new SqlSecret("the one that is kept"));
        var given = new SecretStoreSettings
        {
            Key = key,
            Provided = new ProvidedSecrets(variables:
            [
                KeyValuePair.Create("ABCDW_SECRET_ERP_READER", "the one that is given"),
                KeyValuePair.Create("ABCDW_SECRET_WAREHOUSE_LOGIN", "also given"),
            ]),
        };
        var store = new SecretStore(database, given);

        Assert.Equal("the one that is given", (await store.GetAsync("erp_reader")).Reveal());
        Assert.Equal(
            [("erp_reader", SecretOrigin.Provided), ("warehouse_login", SecretOrigin.Provided)],
            (await store.ListAsync()).Select(secret => (secret.Name, secret.Origin)));
        Assert.All(await store.ListAsync(), secret => Assert.Null(secret.KeyId));

        var kept = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.KeepAsync("warehouse_login", new SqlSecret("typed over it")));
        Assert.Equal(
            "The deployment is given a secret named 'warehouse_login' from outside, which is the one that is had. It is " +
            "changed where it is given.",
            kept.Message);
        var forgotten = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ForgetAsync("warehouse_login"));
        Assert.Equal(
            "Secret 'warehouse_login' is given to the deployment from outside, and is taken away there.", forgotten.Message);

        // A deployment without a key still has the secrets it is given.
        var keyless = new SecretStore(database, new SecretStoreSettings { Provided = given.Provided });
        Assert.Equal("also given", (await keyless.GetAsync("warehouse_login")).Reveal());
    });

    [Fact]
    public Task KeepingIsOneStepThatAPreviewShowsWithoutTheSecret() => WithDatabaseAsync(async database =>
    {
        var store = new SecretStore(database, WithKey(SecretKey.Create()));

        var plan = await store.PlanKeepAsync("erp_reader", new SqlSecret(Password));
        var preview = await database.QueryAsync(new PreviewBatchQuery(plan.Commands));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        var step = Assert.Single(preview.Steps);
        Assert.Equal("Insert or update 1 row in table deployment_registry.secret, matched on its key", step.Description);
        Assert.All(step.Statements, statement => Assert.DoesNotContain(Password, statement));
        Assert.DoesNotContain(Password, SqlCommandDescriptions.Describe(Assert.Single(plan.Commands)));
        Assert.Empty(await store.ListAsync());
    });

    [Fact]
    public async Task ADatabaseThatIsNotSetUpKeepsNoSecretsAndOneThatLacksOnlyTheirTableStillSaysWhatItIsCalled()
    {
        var empty = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var store = new SecretStore(empty, WithKey(SecretKey.Create()));

        var listing = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => store.ListAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => store.KeepAsync("erp_reader", new SqlSecret(Password)));
        Assert.Contains("deployment_registry.secret", listing.Message);

        // A database that was set up before secrets were kept lacks their table and nothing else.
        await new AbcDwDatabase(empty).SetUpAsync();
        await empty.ExecuteAsync(new DropObjectCommand(Table, SqlObjectKind.Table));
        var environments = new DeploymentEnvironmentController(empty);
        await environments.SetAsync(new DeploymentEnvironment { Name = "Marketing DW" });
        Assert.Equal("Marketing DW", (await environments.GetAsync()).Name);
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => store.ListAsync());

        // A secret the deployment is given is still not found there: the answer is that it is not set up.
        await new AbcDwDatabase(empty).SetUpAsync();
        await store.KeepAsync("erp_reader", new SqlSecret(Password));
        Assert.Equal(Password, (await store.GetAsync("erp_reader")).Reveal());
    }
}
