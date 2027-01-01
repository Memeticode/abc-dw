using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What a page of a query asks of the database beside its rows: the commands it sends, held
/// to a number, so that a look-up that comes back is noticed.
/// </summary>
/// <remarks>
/// <para>
/// A page is read from the database as it is then, and nothing is kept from one page to the
/// next, so every page looks the same things up again. These tests say how many commands
/// that is for the customers of the cases a selection is routed along a path in
/// (<see cref="PathFilterFixture"/>), whose four populations are mapped to four references,
/// and that the number does not grow with what the database holds beside them.
/// </para>
/// <para>
/// The number is each engine's own, and the tests name it: a change that makes a page send
/// another number changes it here, with its reason.
/// </para>
/// </remarks>
public abstract class PageLookupContractTests(SqlEngineFixture engine) : SalesContractBase(engine)
{
    protected override string Database => nameof(PageLookupContractTests);

    /// <summary>
    /// How many commands a page sends on the engine at hand, the one that reads its rows among
    /// them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On both engines: two ask whether the two tables of the semantic layer are there, the
    /// definitions are read, one asks whether the consumer's routine is there, two ask
    /// whether the tables that record the transformations and the datasets are there, one
    /// lists the tables of the references, each of the four mapped tables is asked after for
    /// its columns, its keys, and whether the consumer can read it, and one reads the rows.
    /// </para>
    /// <para>
    /// PostgreSQL reads the definitions in four commands (the columns of their table, its
    /// key, how many there are, and the rows) and asks after a table in three: 23 in all.
    /// </para>
    /// <para>
    /// SQL Server counts the definitions in the statement that reads them, which makes three,
    /// asks whether a table is there before it asks for its keys, which makes four for each
    /// table, and is asked twice whether a statement sees one state of the data, once before
    /// the page is planned and once as it is read: 28 in all.
    /// </para>
    /// </remarks>
    private int CommandsOfAPage => Controller.EngineName == "PostgreSQL" ? 23 : 28;

    private async Task<SqlCommandCount> SentByAsync(Func<Task<QueryPage>> read)
    {
        using var count = SqlCommandCount.Begin();
        var page = await read();
        Assert.True(page.IsRead, page.Failure?.Message);
        return count;
    }

    [Fact]
    public async Task APageSendsTheCommandsItNeedsAndNoOthers()
    {
        await SeedAsync();

        var sent = await SentByAsync(() => PageAsync(PathFilterFixture.Sales, context: null));

        Assert.True(
            sent.Sent.Count == CommandsOfAPage,
            $"A page of the customers is to send {CommandsOfAPage} commands on {Controller.EngineName} and sent {sent.Sent.Count}:{Environment.NewLine}{sent.Listed}");
    }

    [Fact]
    public async Task EveryPageOfAQuerySendsAsManyWhicheverNodeItIsOfAndWhateverNarrowsIt()
    {
        await SeedAsync();
        var customers = await PageAsync(PathFilterFixture.Sales, context: null);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        var alice = RowAt(customers, 0);

        // The orders a customer opens into, and the same customers with a selection routed along a path.
        var opened = await SentByAsync(() => OpenAsync(PathFilterFixture.Sales, "orders", [alice], context: null, customers.Version));
        var narrowed = await SentByAsync(() => PageAsync(PathFilterFixture.Sales, PathFilterFixture.ContextOf("base-required")));

        Assert.True(opened.Sent.Count == CommandsOfAPage, $"Opening a customer sent {opened.Sent.Count} commands:{Environment.NewLine}{opened.Listed}");
        Assert.True(narrowed.Sent.Count == CommandsOfAPage, $"A narrowed page sent {narrowed.Sent.Count} commands:{Environment.NewLine}{narrowed.Listed}");
    }

    [Fact]
    public async Task APageSendsNoMoreForWhatTheDatabaseHoldsThatNoPopulationIsMappedTo()
    {
        await SeedAsync();
        var before = await SentByAsync(() => PageAsync(PathFilterFixture.Sales, context: null));

        // Ten more references, which an input of a transformation may read and no population is mapped to.
        for (var more = 0; more < 10; more++)
        {
            await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{Unique("other")} (id int NOT NULL PRIMARY KEY, title varchar(40))");
        }

        var after = await SentByAsync(() => PageAsync(PathFilterFixture.Sales, context: null));

        Assert.True(
            after.Sent.Count == before.Sent.Count,
            $"With ten more references a page sent {after.Sent.Count} commands where it had sent {before.Sent.Count}:{Environment.NewLine}{after.Listed}");
    }
}
