using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Many entities as something an expression gives, answered from a database: the open orders
/// are said once, as a subset of the orders, and are taken of whichever orders are at hand.
/// All orders, the orders of one customer, the orders a query lets through, and the orders
/// under one value of a segment each have their own open ones, counted and added up the same
/// way, and a row opens into the very orders a total was made of.
/// </summary>
/// <remarks>
/// <para>
/// Six orders. Four are Ada's: two open, one of them overdue, one paid, and one whose status
/// and amount are not known. One paid order is Grace's, and one open and overdue order is
/// nobody's. Edsger has no order. Ada and Grace are in the East, Edsger in the West. So no
/// order, nothing where a value would be, and an order with no customer each show by
/// themselves.
/// </para>
/// <para>
/// The tests have a database of their own, and so a layer of their own. Every test finds the
/// same definitions there, and tables of its own to read them from.
/// </para>
/// </remarks>
public abstract class PopulationExpressionContractTests(SqlEngineFixture engine) : SemanticQueryContractBase(engine)
{
    protected override string Database => nameof(PopulationExpressionContractTests);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();

        // A customer is there before the orders and the tickets that name it, and has them only once they are.
        if ((await Semantic.GetAsync()).Model.FindBySingular("customer") is null)
        {
            await Semantic.SaveAsync(OpenOrderFixture.CustomerAlone);
        }

        await Semantic.SaveAsync(OpenOrderFixture.Orders);
        await Semantic.SaveAsync(OpenOrderFixture.Tickets);
        await Semantic.SaveAsync(OpenOrderFixture.Customers);
    }

    /// <summary>The tables of one test, with the plain names a kept statement has for them.</summary>
    private sealed record Shop(SqlObjectName Customers, SqlObjectName Orders, SqlObjectName Tickets)
    {
        public (string Given, string Plain)[] Names => [(Customers.Name, "account"), (Orders.Name, "sale"), (Tickets.Name, "ticket")];
    }

    /// <summary>Makes the tables of a test, fills them, lets the consumer read them, and maps the populations to them.</summary>
    private async Task<Shop> SeedAsync()
    {
        var shop = new Shop(new("reference", Unique("account")), new("reference", Unique("sale")), new("reference", Unique("ticket")));
        string Flag(string name) => Controller.Dialect.ColumnSql(new SqlColumn { Name = new(name), DataKind = SqlDataKind.Boolean }, isKey: false, isIndexed: false);
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Customers.Name} (account_no int NOT NULL PRIMARY KEY, title varchar(40), area varchar(10))");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{shop.Orders.Name} (sale_no int NOT NULL PRIMARY KEY, state varchar(10), net decimal(12, 2), {Flag("late")}, account_ref int)");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Tickets.Name} (ticket_no int NOT NULL PRIMARY KEY, {Flag("urgent")}, account_ref int)");
        foreach (var table in new[] { shop.Customers, shop.Orders, shop.Tickets })
        {
            await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{table.Name} TO abcdw_consumer");
        }

        await InsertAsync(shop.Customers, ["account_no", "title", "area"], [1, "Ada", "East"], [2, "Grace", "East"], [3, "Edsger", "West"]);
        await InsertAsync(
            shop.Orders,
            ["sale_no", "state", "net", "late", "account_ref"],
            [101, "open", 10m, true, 1],
            [102, "open", 20m, false, 1],
            [103, "paid", 20m, false, 1],
            [104, "paid", 5m, false, 2],
            [105, "open", 7m, true, null],      // of nobody
            [106, null, null, false, 1]);      // neither its status nor its amount is known
        await InsertAsync(shop.Tickets, ["ticket_no", "urgent", "account_ref"], [1, true, 1], [2, false, 1], [3, true, null]);

        await Semantic.SaveAsync(Mapped("customers", shop.Customers, ("id", "account_no"), ("name", "title"), ("region", "area")));
        await Semantic.SaveAsync(Mapped(
            "orders", shop.Orders, ("id", "sale_no"), ("status", "state"), ("amount", "net"), ("is-overdue", "late"), ("customer", "account_ref")));
        await Semantic.SaveAsync(Mapped("tickets", shop.Tickets, ("id", "ticket_no"), ("is-urgent", "urgent"), ("customer", "account_ref")));
        return shop;
    }

    private static readonly string OpenRates = Fixture("open-rates.query.json");

    private static readonly string OrdersByCustomer = Fixture("orders-by-customer.query.json");

    private static readonly string CustomersOpenOrders = Fixture("customers-open-orders.query.json");

    private static readonly string CustomersByRegion = Fixture("customers-by-region.query.json");

    private static object?[][] Values(QueryPage page) => page.Rows.Select(row => row.Values.Values.ToArray()).ToArray();

    [Fact]
    public async Task TheOpenOrdersAreTakenOfWhicheverOrdersAreAtHandAndEachTotalCountsItsOwn()
    {
        var shop = await SeedAsync();

        // All orders: six, which come to 62 over the five that have an amount. Three are open and come to 37, and
        // half are open, said by two names and by two counts that are each taken where they stand. The open and
        // overdue ones come to 17.
        var all = await PageAsync(OpenRates);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal(["all", "total", "average", "open", "open-amount", "rate", "at-once", "overdue"], all.Rows[0].Values.Keys);
        Assert.Equal<object?[]>([[6L, 62m, 12.4m, 3L, 37m, 0.5m, 0.5m, 17m]], Values(all));
        AssertStatement("open-rates", await StatementAsync(shop.Names, OpenRates, null, null));

        // Where only two orders are let through, the open ones are those of the two: nothing an expression takes
        // brings back an order that was left out before it.
        var two = new QueryContext
        {
            Restrictions = [Condition("two-orders", "order", ExpressionText.Read("or(equals(id, 102), equals(id, 103))"))],
        };
        var ofTwo = await PageAsync(OpenRates, two);
        Assert.True(ofTwo.IsRead, ofTwo.Failure?.Message);
        Assert.Equal<object?[]>([[2L, 40m, 20m, 1L, 20m, 0.5m, 0.5m, null]], Values(ofTwo));

        // Narrowed further to the open ones, there is the one, and every total is of it.
        var openOfTwo = await PageAsync(
            OpenRates, new() { Restrictions = two.Restrictions, Filters = [Condition("open", "order", ExpressionText.Read("is-open"))] });
        Assert.True(openOfTwo.IsRead, openOfTwo.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 20m, 20m, 1L, 20m, 1m, 1m, null]], Values(openOfTwo));
    }

    [Fact]
    public async Task ASelectionOfTheOrdersNarrowsWhatACustomerHasOfThemAndLeavesItsTicketsAsTheyAre()
    {
        await SeedAsync();

        // Of Ada's four orders one is overdue: an open one of 10. Everything a customer has of its orders is of that
        // one, the open orders among it, which are worked out from the orders. Her tickets are on no path, and are
        // two with one urgent as before. Grace and Edsger have no overdue order, and so no row.
        var overdue = new QueryPathFilter("overdue", ["orders"], ExpressionText.Read("is-overdue"));
        var required = await PageAsync(CustomersOpenOrders, new() { PathFilters = [overdue] });
        Assert.True(required.IsRead, required.Failure?.Message);
        Assert.Equal<object?[]>([["Ada", 1L, 10m, 10m, 1L, 10m, 10m, 1m, 1m, 10m, 2L, 1L]], Values(required));

        // Where no match is asked for, they keep their rows: no order, nothing for what orders would come to, and
        // their tickets counted all the same.
        var kept = await PageAsync(CustomersOpenOrders, new() { PathFilters = [overdue with { RequireMatch = false }] });
        Assert.True(kept.IsRead, kept.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                ["Ada", 1L, 10m, 10m, 1L, 10m, 10m, 1m, 1m, 10m, 2L, 1L],
                ["Grace", 0L, null, null, 0L, null, null, null, null, null, 0L, 0L],
                ["Edsger", 0L, null, null, 0L, null, null, null, null, null, 0L, 0L],
            ],
            Values(kept));

        // A path that cannot be followed is what is wrong with the query, and is told before anything is read.
        var lost = await PageAsync(CustomersOpenOrders, new() { PathFilters = [new("lost", ["orders", "status"], ExpressionText.Read("is-overdue"))] });
        Assert.Equal(QueryPageFailureCode.InvalidQuery, lost.Failure!.Code);
        var wrong = Assert.Single(lost.Failure.Errors);
        Assert.Equal((QueryErrorCode.PathStepNotCollection, "$context.pathFilters[0].through[1]"), (wrong.Code, wrong.Path));
    }

    [Fact]
    public async Task OrdersToldApartByTheirCustomerKeepTheRowOfACustomerWithNoOpenOrder()
    {
        var shop = await SeedAsync();

        // Ada has two open orders of four, Grace none of one, and one open order is nobody's. Grace keeps her row:
        // the open ones are counted among the orders of a row, and take no row away. Three are open in all.
        var page = await PageAsync(OrdersByCustomer);
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(["customer", "open", "all", "rate", "open-of-all", "share"], page.Rows[0].Values.Keys);
        Assert.Equal<object?[]>(
            [
                [1L, 2L, 4L, 0.5m, 3L, 0.6666666667m],
                [2L, 0L, 1L, 0m, 3L, 0m],
                [null, 1L, 1L, 1m, 3L, 0.3333333333m],
            ],
            Values(page));
        AssertStatement("orders-by-customer", await StatementAsync(shop.Names, OrdersByCustomer, null, null));
    }

    [Fact]
    public async Task ACustomerHasWhatItsOrdersAndItsOpenOrdersComeToBesideItsTicketsAndARowOpensIntoTheOrdersATotalWasMadeOf()
    {
        var shop = await SeedAsync();

        // Ada has four orders that come to 50, 50 over 3 on average, two open ones that come to 30, said by the field
        // and at once, half open, all of the open ones open, 10 open and overdue, and two tickets of which one is
        // urgent. Grace has one order and none open: no open order is 0, what none come to is nothing, and no part
        // of none can be told. Edsger has no order at all. Nothing an order is counted for is counted again for a
        // ticket.
        var customers = await PageAsync(CustomersOpenOrders);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal(
            ["name", "orders", "spend", "average", "open", "open-spend", "at-once", "rate", "rate-of-open", "overdue", "tickets", "urgent"],
            customers.Rows[0].Values.Keys);
        Assert.Equal<object?[]>(
            [
                ["Ada", 4L, 50m, 16.6666666667m, 2L, 30m, 30m, 0.5m, 1m, 10m, 2L, 1L],
                ["Grace", 1L, 5m, 5m, 0L, null, null, 0m, null, null, 0L, 0L],
                ["Edsger", 0L, null, null, 0L, null, null, null, null, null, 0L, 0L],
            ],
            Values(customers));
        AssertStatement("customers-open-orders", await StatementAsync(shop.Names, CustomersOpenOrders, null, null));

        // A row opens into the orders a total was made of: Ada's open orders are 101 and 102, a page at a time too,
        // and her open and overdue one is 101.
        var ada = RowAt(customers, 0);
        var open = await OpenAsync(CustomersOpenOrders, "open-orders", [ada], version: customers.Version);
        Assert.True(open.IsRead, open.Failure?.Message);
        Assert.Equal<object?[]>([[101L, "open", 10m], [102L, "open", 20m]], Values(open));
        var first = await OpenAsync(CustomersOpenOrders, "open-orders", [ada], version: customers.Version, limit: 1);
        var second = await OpenAsync(CustomersOpenOrders, "open-orders", [ada], version: customers.Version, limit: 1, offset: 1);
        Assert.Equal<object?[]>([[101L, "open", 10m]], Values(first));
        Assert.Equal<object?[]>([[102L, "open", 20m]], Values(second));
        Assert.True(first.HasMore);
        Assert.False(second.HasMore);
        AssertStatement("open-orders-of-a-customer", await StatementAsync(shop.Names, CustomersOpenOrders, null, "open-orders", ada));

        var overdue = await OpenAsync(CustomersOpenOrders, "overdue-open", [ada], version: customers.Version);
        Assert.Equal<object?[]>([[101L, 10m]], Values(overdue));
        Assert.Empty((await OpenAsync(CustomersOpenOrders, "open-orders", [RowAt(customers, 1)], version: customers.Version)).Rows);
        Assert.Empty((await OpenAsync(CustomersOpenOrders, "open-orders", [RowAt(customers, 2)], version: customers.Version)).Rows);

        // A condition about the orders, given with a query of customers, is not taken for one on the orders a customer
        // leads to, whichever of them an expression takes. The query is refused before anything is read, as a
        // restriction and as a filter.
        var late = ExpressionText.Read("is-overdue");
        foreach (var context in new QueryContext[] { new() { Restrictions = [Condition("late", "order", late)] }, new() { Filters = [Condition("late", "order", late)] } })
        {
            var refused = await PageAsync(CustomersOpenOrders, context);
            Assert.False(refused.IsRead);
            Assert.Empty(refused.Rows);
            Assert.Equal(QueryPageFailureCode.InvalidQuery, refused.Failure?.Code);
            Assert.Equal(QueryErrorCode.IncompatibleContext, Assert.Single(refused.Failure!.Errors).Code);
        }
    }

    [Fact]
    public async Task ARowOpensIntoWhatTheEntitiesAnExpressionTakesComeToTogetherAndIntoGroupsThatKeepTheirRows()
    {
        await SeedAsync();
        const string summed =
            """
            {"root":{"id":"customers","kind":"members","source":{"population":"customers"},"fields":[{"id":"name","path":"name"}],
             "children":[
              {"scope":"related","through":"open-orders","node":{"id":"open-summary","kind":"aggregate","source":{"population":"orders"},
               "attributes":[{"id":"count","attribute":"order-count"},{"id":"total","attribute":"total-amount"},{"id":"open","attribute":"open-count"},
                             {"id":"rate","attribute":"open-rate"},{"id":"late","attribute":"overdue-open-amount"}]}},
              {"scope":"related","through":"orders","node":{"id":"by-status","kind":"aggregate","source":{"population":"orders"},
               "segments":[{"id":"status","segment":"status"}],
               "attributes":[{"id":"count","attribute":"order-count"},{"id":"open","attribute":"open-count"}]}}]}}
            """;
        var customers = await PageAsync(summed);
        Assert.True(customers.IsRead, customers.Failure?.Message);

        // Under the open orders of a customer, the members at hand are those: Ada's two come to 30, both are open, so
        // all of them are, and the overdue one comes to 10. Grace has none, and what none come to is still one row.
        var ofAda = await OpenAsync(summed, "open-summary", [RowAt(customers, 0)], version: customers.Version);
        Assert.True(ofAda.IsRead, ofAda.Failure?.Message);
        Assert.Equal<object?[]>([[2L, 30m, 2L, 1m, 10m]], Values(ofAda));
        var ofGrace = await OpenAsync(summed, "open-summary", [RowAt(customers, 1)], version: customers.Version);
        Assert.Equal<object?[]>([[0L, null, 0L, null, null]], Values(ofGrace));

        // Under all her orders, told apart by their status, a status with no open order keeps its row, and so does
        // the order whose status is not known.
        var byStatus = await OpenAsync(summed, "by-status", [RowAt(customers, 0)], version: customers.Version);
        Assert.True(byStatus.IsRead, byStatus.Failure?.Message);
        Assert.Equal<object?[]>([["open", 2L, 2L], ["paid", 1L, 0L], [null, 1L, 0L]], Values(byStatus));
    }

    [Fact]
    public async Task AFilterOfAMeasureOrOfANodeSaysWhichMembersThereAreAndTheOpenOnesAreTakenOfThose()
    {
        await SeedAsync();

        // A measure with a filter of its own counts among the members that meet it: of Ada's two open orders one is
        // overdue, of the three open ones in all two are, and Grace, who has none, keeps her row.
        const string filtered =
            """
            {"root":{"id":"by-customer","kind":"aggregate","source":{"population":"orders"},
             "segments":[{"id":"customer","segment":"customer"}],
             "attributes":[{"id":"open","attribute":"open-count"}],
             "calculations":[
              {"id":"late-open","measure":{"attribute":"open-count","filter":{"piece":"field","path":["is-overdue"]}}},
              {"id":"late-open-of-all","measure":{"attribute":"open-count","scope":"total","filter":{"piece":"field","path":["is-overdue"]}}},
              {"id":"late-amount","measure":{"attribute":"open-amount","filter":{"piece":"field","path":["is-overdue"]}}}]}}
            """;
        var page = await PageAsync(filtered);
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal(["customer", "open", "late-open", "late-open-of-all", "late-amount"], page.Rows[0].Values.Keys);
        Assert.Equal<object?[]>([[1L, 2L, 1L, 2L, 10m], [2L, 0L, 0L, 2L, null], [null, 1L, 1L, 2L, 7m]], Values(page));

        // A node with a filter has the members that meet it, and the open ones are those of them: both overdue
        // orders are open, and come to 17.
        const string late =
            """
            {"root":{"id":"late","kind":"aggregate","source":{"population":"orders"},"filter":{"piece":"field","path":["is-overdue"]},
             "attributes":[{"id":"all","attribute":"order-count"},{"id":"open","attribute":"open-count"},
                           {"id":"open-amount","attribute":"open-amount"},{"id":"rate","attribute":"open-rate"}]}}
            """;
        var overdue = await PageAsync(late);
        Assert.True(overdue.IsRead, overdue.Failure?.Message);
        Assert.Equal<object?[]>([[2L, 2L, 17m, 1m]], Values(overdue));
    }

    [Fact]
    public async Task UnderARowTheOpenOnesAreThoseOfTheRowAndWhatIsAskedOfTheRowAboveOrOfAllRowsCountsItsOwn()
    {
        await SeedAsync();
        const string under =
            """
            {"root":{"id":"by-customer","kind":"aggregate","source":{"population":"orders"},
             "segments":[{"id":"customer","segment":"customer"}],
             "attributes":[{"id":"open","attribute":"open-count"}],
             "children":[{"scope":"parentMembers","node":{"id":"by-status","kind":"aggregate","source":{"population":"orders"},
               "segments":[{"id":"status","segment":"status"}],
               "attributes":[{"id":"all","attribute":"order-count"},{"id":"open","attribute":"open-count"},{"id":"late","attribute":"overdue-open-amount"}],
               "calculations":[{"id":"open-of-customer","measure":{"attribute":"open-count","scope":"parent"}},
                               {"id":"open-of-all","measure":{"attribute":"open-count","scope":"total"}}]}}]}}
            """;
        var customers = await PageAsync(under);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 2L], [2L, 0L], [null, 1L]], Values(customers));

        // Under Ada, her orders told apart by their status: the open ones are both open and one is overdue, the paid
        // one and the one whose status is not known keep their rows with no open order, two of her orders are open
        // whichever row says so, and three of all orders are.
        var ofAda = await OpenAsync(under, "by-status", [RowAt(customers, 0)], version: customers.Version);
        Assert.True(ofAda.IsRead, ofAda.Failure?.Message);
        Assert.Equal(["status", "all", "open", "late", "open-of-customer", "open-of-all"], ofAda.Rows[0].Values.Keys);
        Assert.Equal<object?[]>(
            [["open", 2L, 2L, 10m, 2L, 3L], ["paid", 1L, 0L, null, 2L, 3L], [null, 1L, 0L, null, 2L, 3L]],
            Values(ofAda));

        // Under Grace, who has no open order, and under the row of the order that is nobody's.
        var ofGrace = await OpenAsync(under, "by-status", [RowAt(customers, 1)], version: customers.Version);
        Assert.Equal<object?[]>([["paid", 1L, 0L, null, 0L, 3L]], Values(ofGrace));
        var ofNobody = await OpenAsync(under, "by-status", [RowAt(customers, 2)], version: customers.Version);
        Assert.Equal<object?[]>([["open", 1L, 1L, 7m, 1L, 3L]], Values(ofNobody));

        // A node of one row that asks nothing of its own members, only of the row above and of all rows: its own
        // members, the overdue orders of the customer, are not read at all, and it is one row also where there are none.
        const string beside =
            """
            {"root":{"id":"by-customer","kind":"aggregate","source":{"population":"orders"},
             "segments":[{"id":"customer","segment":"customer"}],
             "attributes":[{"id":"open","attribute":"open-count"}],
             "children":[{"scope":"parentMembers","node":{"id":"beside","kind":"aggregate","source":{"population":"orders"},
               "filter":{"piece":"field","path":["is-overdue"]},
               "calculations":[{"id":"open-of-customer","measure":{"attribute":"open-count","scope":"parent"}},
                               {"id":"open-of-all","measure":{"attribute":"open-count","scope":"total"}}]}}]}}
            """;
        var rows = await PageAsync(beside);
        Assert.True(rows.IsRead, rows.Failure?.Message);
        var besideAda = await OpenAsync(beside, "beside", [RowAt(rows, 0)], version: rows.Version);
        Assert.True(besideAda.IsRead, besideAda.Failure?.Message);
        Assert.Equal<object?[]>([[2L, 2L]], Values(besideAda));
        Assert.Equal<object?[]>([[0L, 2L]], Values(await OpenAsync(beside, "beside", [RowAt(rows, 1)], version: rows.Version)));
        Assert.Equal<object?[]>([[1L, 2L]], Values(await OpenAsync(beside, "beside", [RowAt(rows, 2)], version: rows.Version)));
        var statement = await StatementAsync([], beside, null, "beside", RowAt(rows, 0));
        Assert.DoesNotContain("g0", statement);
        Assert.Contains("CROSS JOIN", statement);
    }

    [Fact]
    public async Task ASubsetIsAskedForHowManyOfTheMembersOfARowItHoldsAndCountsNoOthers()
    {
        await SeedAsync();

        // Of all orders three are open, and two of those are overdue. Among two orders that are let through, one is
        // open, and among the overdue ones both are: a subset is counted among the members at hand.
        const string together =
            """
            {"root":{"id":"all","kind":"aggregate","source":{"population":"orders"},
             "subsets":[{"id":"open","subset":"open-orders"},{"id":"overdue","subset":"overdue-open-orders"}]}}
            """;
        var all = await PageAsync(together);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal(["open", "overdue"], all.Rows[0].Values.Keys);
        Assert.Equal<object?[]>([[3L, 2L]], Values(all));
        var two = new QueryContext { Restrictions = [Condition("two-orders", "order", ExpressionText.Read("or(equals(id, 102), equals(id, 103))"))] };
        Assert.Equal<object?[]>([[1L, 0L]], Values(await PageAsync(together, two)));
        var late = new QueryContext { Filters = [Condition("late", "order", ExpressionText.Read("is-overdue"))] };
        Assert.Equal<object?[]>([[2L, 2L]], Values(await PageAsync(together, late)));

        // Told apart by customer, each row counts its own, after what else it shows, and one that has none says zero.
        // The rows are put in the order of a count like any other output.
        const string apart =
            """
            {"root":{"id":"by-customer","kind":"aggregate","source":{"population":"orders"},
             "segments":[{"id":"customer","segment":"customer"}],
             "attributes":[{"id":"all","attribute":"order-count"}],
             "subsets":[{"id":"open","subset":"open-orders"},{"id":"overdue","subset":"overdue-open-orders"}],
             "sorts":[{"output":"open","direction":"descending"}],
             "children":[{"scope":"parentMembers","node":{"id":"of-the-row","kind":"aggregate","source":{"population":"orders"},
               "filter":{"piece":"field","path":["is-overdue"]},
               "subsets":[{"id":"open","subset":"open-orders"}]}}]}}
            """;
        var rows = await PageAsync(apart);
        Assert.True(rows.IsRead, rows.Failure?.Message);
        Assert.Equal(["customer", "all", "open", "overdue"], rows.Rows[0].Values.Keys);
        Assert.Equal<object?[]>([[1L, 4L, 2L, 1L], [null, 1L, 1L, 1L], [2L, 1L, 0L, 0L]], Values(rows));

        // Under a row, among the overdue orders of the customer: Ada's one is open, and Grace has none, which is still a row.
        Assert.Equal<object?[]>([[1L]], Values(await OpenAsync(apart, "of-the-row", [RowAt(rows, 0)], version: rows.Version)));
        Assert.Equal<object?[]>([[0L]], Values(await OpenAsync(apart, "of-the-row", [RowAt(rows, 2)], version: rows.Version)));
    }

    [Fact]
    public async Task AnOrderWhoseStatusIsNotKnownIsAmongNeitherTheOpenOnesNorTheOnesThatAreNot()
    {
        await SeedAsync();

        // Only what a condition holds for is taken. For the order whose status is not known it cannot be told whether
        // it is open, nor whether it is not, so it is counted among the orders and among neither kind.
        var orders = OpenOrderFixture.Orders with
        {
            PopulationAttributeFields =
            [
                .. OpenOrderFixture.Orders.PopulationAttributeFields,
                new() { Id = "settled-count", Kind = ValueKind.Integer, Expression = ExpressionText.Read("members().where(not(is-open)).count()") },
                new() { Id = "told-count", Kind = ValueKind.Integer, Expression = ExpressionText.Read("members().where(or(is-open, not(is-open))).count()") },
            ],
        };
        var customers = OpenOrderFixture.Customers with
        {
            EntityAttributeFields =
            [
                .. OpenOrderFixture.Customers.EntityAttributeFields,
                new() { Id = "settled-count", Kind = ValueKind.Integer, Expression = ExpressionText.Read("orders.where(not(is-open)).count()") },
            ],
        };
        await Semantic.SaveAsync(orders);
        await Semantic.SaveAsync(customers);
        try
        {
            const string together =
                """
                {"root":{"id":"all","kind":"aggregate","source":{"population":"orders"},
                 "attributes":[{"id":"all","attribute":"order-count"},{"id":"open","attribute":"open-count"},
                               {"id":"settled","attribute":"settled-count"},{"id":"told","attribute":"told-count"}]}}
                """;
            var all = await PageAsync(together);
            Assert.True(all.IsRead, all.Failure?.Message);
            Assert.Equal<object?[]>([[6L, 3L, 2L, 5L]], Values(all));

            const string apart =
                """
                {"root":{"id":"by-customer","kind":"aggregate","source":{"population":"orders"},
                 "segments":[{"id":"customer","segment":"customer"}],
                 "attributes":[{"id":"all","attribute":"order-count"},{"id":"open","attribute":"open-count"},
                               {"id":"settled","attribute":"settled-count"},{"id":"told","attribute":"told-count"}]}}
                """;
            var byCustomer = await PageAsync(apart);
            Assert.True(byCustomer.IsRead, byCustomer.Failure?.Message);
            Assert.Equal<object?[]>([[1L, 4L, 2L, 1L, 3L], [2L, 1L, 0L, 1L, 1L], [null, 1L, 1L, 0L, 1L]], Values(byCustomer));

            const string each =
                """
                {"root":{"id":"customers","kind":"members","source":{"population":"customers"},
                 "fields":[{"id":"name","path":"name"},{"id":"orders","path":"order-count"},{"id":"open","path":"open-count"},{"id":"settled","path":"settled-count"}]}}
                """;
            var ofEach = await PageAsync(each);
            Assert.True(ofEach.IsRead, ofEach.Failure?.Message);
            Assert.Equal<object?[]>([["Ada", 4L, 2L, 1L], ["Grace", 1L, 0L, 1L], ["Edsger", 0L, 0L, 0L]], Values(ofEach));
        }
        finally
        {
            await Semantic.SaveAsync(OpenOrderFixture.Customers);
            await Semantic.SaveAsync(OpenOrderFixture.Orders);
        }
    }

    [Fact]
    public async Task WhatAllCustomersHaveOfTheirOpenOrdersIsAddedUpForEachRegionAndARegionWithNoneKeepsItsRow()
    {
        var shop = await SeedAsync();

        // The East has Ada and Grace: 30 of open orders between them, two open orders, and one customer who has any.
        // The West has Edsger, who has no order: no open order is 0 of them, and what none come to is nothing. The
        // open order that is nobody's is no customer's, so it is counted where the orders are asked and not here.
        var regions = await PageAsync(CustomersByRegion);
        Assert.True(regions.IsRead, regions.Failure?.Message);
        Assert.Equal(["region", "customers", "open-spend", "open", "with-open"], regions.Rows[0].Values.Keys);
        Assert.Equal<object?[]>([["East", 2L, 30m, 2L, 1L], ["West", 1L, null, 0L, 0L]], Values(regions));
        AssertStatement("customers-by-region", await StatementAsync(shop.Names, CustomersByRegion, null, null));

        // Of all the customers together: three, 30, two, and one.
        const string together =
            """
            {"root":{"id":"all","kind":"aggregate","source":{"population":"customers"},
             "attributes":[{"id":"customers","attribute":"customer-count"},{"id":"open-spend","attribute":"open-spend-total"},
                           {"id":"open","attribute":"open-count-total"},{"id":"with-open","attribute":"with-open-orders"}]}}
            """;
        var all = await PageAsync(together);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal<object?[]>([[3L, 30m, 2L, 1L]], Values(all));
    }

    [Fact]
    public async Task ASubsetThatIsChangedChangesEveryTotalMadeOfItAndTurnsAwayARowOpenedUnderWhatWasReadBefore()
    {
        await SeedAsync();
        var before = await PageAsync(CustomersOpenOrders);
        Assert.True(before.IsRead, before.Failure?.Message);
        var ada = RowAt(before, 0);

        // The open orders are said once. Said otherwise, as the orders that are paid, every total that was made of
        // them is of the others: what all orders say, what a customer has, the orders a row opens into, and what
        // the rows of a query that takes orders or customers together say.
        var paid = OpenOrderFixture.Orders with
        {
            PopulationSubsetFields =
            [
                new() { Id = "open-orders", Target = "orders", Expression = ExpressionText.Read("members().where(equals(status, \"paid\"))") },
                OpenOrderFixture.Orders.PopulationSubsetFields[1],
            ],
        };
        await Semantic.SaveAsync(paid);
        try
        {
            // A row that was read before the change is not opened as if nothing had happened.
            var stale = await OpenAsync(CustomersOpenOrders, "open-orders", [ada], version: before.Version);
            Assert.False(stale.IsRead);
            Assert.Equal(QueryPageFailureCode.StaleRequest, stale.Failure!.Code);

            var all = await PageAsync(OpenRates);
            Assert.True(all.IsRead, all.Failure?.Message);
            Assert.Equal<object?[]>([[6L, 62m, 12.4m, 2L, 25m, 0.3333333333m, 0.5m, null]], Values(all));

            var after = await PageAsync(CustomersOpenOrders);
            Assert.True(after.IsRead, after.Failure?.Message);
            Assert.NotEqual(before.Version, after.Version);
            Assert.Equal<object?[]>(
                [
                    ["Ada", 4L, 50m, 16.6666666667m, 1L, 20m, 30m, 0.25m, 1m, null, 2L, 1L],
                    ["Grace", 1L, 5m, 5m, 1L, 5m, null, 1m, 1m, null, 0L, 0L],
                    ["Edsger", 0L, null, null, 0L, null, null, null, null, null, 0L, 0L],
                ],
                Values(after));
            var opened = await OpenAsync(CustomersOpenOrders, "open-orders", [RowAt(after, 0)], version: after.Version);
            Assert.Equal<object?[]>([[103L, "paid", 20m]], Values(opened));

            // The orders told apart by their customer: Ada and Grace have one each of the two, and the order that is
            // nobody's is not among them, and keeps its row. The customers by region: the two are both in the East.
            var byCustomer = await PageAsync(OrdersByCustomer);
            Assert.True(byCustomer.IsRead, byCustomer.Failure?.Message);
            Assert.Equal<object?[]>(
                [[1L, 1L, 4L, 0.25m, 2L, 0.5m], [2L, 1L, 1L, 1m, 2L, 0.5m], [null, 0L, 1L, 0m, 2L, 0m]],
                Values(byCustomer));
            var byRegion = await PageAsync(CustomersByRegion);
            Assert.True(byRegion.IsRead, byRegion.Failure?.Message);
            Assert.Equal<object?[]>([["East", 2L, 25m, 2L, 2L], ["West", 1L, null, 0L, 0L]], Values(byRegion));
        }
        finally
        {
            await Semantic.SaveAsync(OpenOrderFixture.Orders);
        }

        Assert.Equal<object?[]>([[6L, 62m, 12.4m, 3L, 37m, 0.5m, 0.5m, 17m]], Values(await PageAsync(OpenRates)));
    }
}
