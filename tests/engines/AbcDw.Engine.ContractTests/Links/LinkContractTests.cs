using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What every engine does with links to other servers, whether or not it can make any: it
/// says which kinds it can make, applies the same rules before the database is asked, and
/// treats a link that is not there the same way.
/// </summary>
/// <remarks>
/// Making a link and reaching through it are tested with the engine that can, in that
/// engine's own tests.
/// </remarks>
public abstract class LinkContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlLink Link(
        string? name = null, string server = "db01.example.com", int port = 5432, string database = "erp", string user = "reader") =>
        new()
        {
            Name = name ?? Unique("link"),
            Kind = SqlLinkKind.Postgres,
            Server = server,
            Port = port,
            Database = database,
            User = user,
        };

    private static readonly SqlSecret Password = new("a-password");

    [Fact]
    public async Task EveryKindOfLinkSaysWhetherItCanBeMadeAndWhyNotWhenItCannot()
    {
        var kinds = await Controller.QueryAsync(new GetLinkKindsQuery());

        Assert.Equal(Enum.GetValues<SqlLinkKind>(), kinds.Select(state => state.Kind));
        Assert.All(kinds, state =>
        {
            Assert.True(Enum.IsDefined(state.Availability));
            Assert.Equal(state.Availability == SqlLinkAvailability.Available, state.Reason is null);

            // Whether the constraints and indexes at the other end can be read is told the same way.
            Assert.True(Enum.IsDefined(state.Definitions));
            Assert.Equal(state.Definitions == SqlLinkAvailability.Available, state.DefinitionsReason is null);

            // A link is encrypted in at least one way, and a kind that cannot be encrypted every way says why.
            Assert.NotEmpty(state.Encryptions);
            Assert.DoesNotContain(SqlLinkEncryption.Other, state.Encryptions);
            Assert.Equal(state.Encryptions.Count < 3, state.EncryptionNote is not null);
        });
    }

    [Fact]
    public async Task ALinkThatIsNotThereReadsBackAsNullAndDroppingItDoesNothing()
    {
        var name = Unique("link");

        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(name)));
        await Controller.ExecuteAsync(new DropLinkCommand(name));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new DropLinkCommand(name)]));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal($"Drop link {name} if it exists", Assert.Single(preview.Steps).Description);
    }

    [Fact]
    public async Task ALinkThatIsNotThereCannotBeTriedOrChanged()
    {
        var link = Link();

        var untried = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new TestLinkQuery(link.Name)));
        var unchanged = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new AlterLinkCommand(link, Password)));

        Assert.Equal($"Link {link.Name} does not exist.", untried.Message);
        Assert.Equal($"Link {link.Name} does not exist.", unchanged.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("semi;colon")]
    [InlineData("quote\"d")]
    [InlineData("a_name_that_is_longer_than_the_sixty_three_characters_a_link_can_have")]
    public async Task ALinkNameThatBreaksTheRulesIsRefusedWhateverIsAsked(string name)
    {
        var expected =
            $"The link name '{name}' must be 1 to 63 characters, start with a letter or underscore, and contain " +
            "only ASCII letters, digits, and underscores.";

        var refusals = new[]
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new GetLinkQuery(name))),
            await Assert.ThrowsAsync<ArgumentException>(() => Controller.QueryAsync(new TestLinkQuery(name))),
            await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new DropLinkCommand(name))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.ExecuteAsync(new CreateLinkCommand(Link(name), Password))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.ExecuteAsync(new AlterLinkCommand(Link(name), Password))),
        };

        Assert.All(refusals, refusal => Assert.Equal(expected, refusal.Message));
    }

    [Theory]
    [InlineData("")]
    [InlineData("db01 example")]
    [InlineData("/var/run/postgresql")]
    [InlineData("db01;drop")]
    [InlineData("db01'")]
    public async Task AServerThatIsNotAHostNameOrAnAddressIsRefused(string server)
    {
        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkCommand(Link(server: server), Password)));

        Assert.Equal(
            $"The server '{server}' is not a host name or an address. It can hold ASCII letters, digits, dots, " +
            "hyphens, underscores, and colons, and at most 255 characters.",
            refusal.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public async Task APortOutOfRangeIsRefused(int port)
    {
        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkCommand(Link(port: port), Password)));

        Assert.Equal($"The port {port} is not between 1 and 65535.", refusal.Message);
    }

    [Theory]
    [InlineData("", "reader", "database name")]
    [InlineData(" erp", "reader", "database name")]
    [InlineData("erp\n", "reader", "database name")]
    [InlineData("erp", "", "login")]
    [InlineData("erp", "reader ", "login")]
    [InlineData("erp", "rea\tder", "login")]
    public async Task ADatabaseNameOrALoginThatIsSurelyAMistakeIsRefused(string database, string user, string what)
    {
        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkCommand(Link(database: database, user: user), Password)));

        Assert.StartsWith($"The {what} '", refusal.Message);
        Assert.EndsWith(
            "must be 1 to 128 characters, have no line break or other control character, and not start or end " +
            "with a space.",
            refusal.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("two\nlines")]
    [InlineData("a-tab\t-inside")]
    public async Task APasswordThatIsEmptyOrHasAControlCharacterIsRefusedWithoutBeingRepeated(string password)
    {
        var link = Link();

        var refusals = new[]
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.ExecuteAsync(new CreateLinkCommand(link, new SqlSecret(password)))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.ExecuteAsync(new AlterLinkCommand(link, new SqlSecret(password)))),
        };

        Assert.All(refusals, refusal =>
        {
            Assert.Equal(
                "The password must be 1 to 1000 characters and have no line break or other control character.",
                refusal.Message);
            if (password.Length > 0)
            {
                Assert.DoesNotContain(password, refusal.ToString());
            }
        });
    }

    [Fact]
    public async Task ALinkThatBreaksARuleInsideABatchUndoesTheBatch()
    {
        var schema = Unique("with_link");

        var failure = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand(
        [
            new CreateSchemaCommand(schema),
            new CreateLinkCommand(Link(port: 0), Password),
        ])));

        Assert.Equal("The port 0 is not between 1 and 65535.", failure.Failure.Reason);
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(schema)));
    }
    // Reading through a link

    [Fact]
    public async Task NothingIsReadCopiedOrMadeThroughALinkThatIsNotThere()
    {
        var name = Unique("link");
        var relation = new SqlObjectName("sales", "orders");
        var table = new SqlObjectName(Unique("linked"), "orders");

        var relations = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationsQuery(name)));
        var columns = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationColumnsQuery(name, relation)));
        var constraints = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationConstraintsQuery(name, relation)));
        var indexes = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationIndexesQuery(name, relation)));
        var keys = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationKeysQuery(name, [relation])));
        var copy = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CopyLinkCommand(name, Unique("link"), "erp")));
        var linked = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(table, name, relation, [new SqlColumnName("id")])));

        Assert.All(
            new[] { relations, columns, constraints, indexes, keys, copy, linked },
            refusal => Assert.Equal($"Link {name} does not exist.", refusal.Message));
    }

    [Fact]
    public async Task ConstraintsAndIndexesAreNotReadThroughALinkUnderNamesThatBreakTheRules()
    {
        var relation = new SqlObjectName("sales", "orders");
        var unwritable = new SqlObjectName("sales", "orders'; --");

        var refusals = new[]
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.QueryAsync(new GetLinkRelationConstraintsQuery("has space", relation))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.QueryAsync(new GetLinkRelationIndexesQuery("has space", relation))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.QueryAsync(new GetLinkRelationKeysQuery("has space", [relation]))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.QueryAsync(new GetLinkRelationConstraintsQuery(Unique("link"), unwritable))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.QueryAsync(new GetLinkRelationIndexesQuery(Unique("link"), unwritable))),
            await Assert.ThrowsAsync<ArgumentException>(
                () => Controller.QueryAsync(new GetLinkRelationKeysQuery(Unique("link"), [relation, unwritable]))),
        };

        Assert.All(refusals[..3], refusal => Assert.StartsWith("The link name 'has space' must be", refusal.Message));
        Assert.All(refusals[3..], refusal => Assert.StartsWith("The name 'orders'; --' must be", refusal.Message));
    }

    [Fact]
    public async Task ALinkIsNotCopiedOntoItselfOrUnderANameThatBreaksTheRules()
    {
        var name = Unique("link");

        var itself = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CopyLinkCommand(name, name, "erp")));
        var badName = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CopyLinkCommand(name, "not a name", "erp")));

        Assert.Equal($"Link {name} cannot be copied onto itself.", itself.Message);
        Assert.StartsWith("The link name 'not a name' must be 1 to 63 characters", badName.Message);
    }

    [Fact]
    public async Task ALinkedTableNeedsColumnsEachOnceUnderNamesThatCanBeWritten()
    {
        var link = Unique("link");
        var table = new SqlObjectName(Unique("linked"), "orders");
        var relation = new SqlObjectName("sales", "orders");

        var none = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, relation, [])));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                table, link, relation, [new SqlColumnName("id"), new SqlColumnName("id")])));
        var badName = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                table, link, new SqlObjectName("sales", "order lines"), [new SqlColumnName("id")])));

        Assert.Equal($"Linked table {table.Schema}.orders has no columns.", none.Message);
        Assert.Equal($"Linked table {table.Schema}.orders lists a column more than once.", twice.Message);
        Assert.Equal(
            "The name 'order lines' must be 1 to 128 characters, start with a letter or underscore, and contain " +
            "only ASCII letters, digits, and underscores.",
            badName.Message);
    }

    [Fact]
    public async Task DroppingALinkedTableThatIsNotThereDoesNothing()
    {
        var table = new SqlObjectName(Unique("linked"), "orders");

        await Controller.ExecuteAsync(new DropLinkedTableCommand(table));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery([new DropLinkedTableCommand(table)]));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal($"Drop linked table {table.Schema}.orders if it exists", Assert.Single(preview.Steps).Description);
    }
}
