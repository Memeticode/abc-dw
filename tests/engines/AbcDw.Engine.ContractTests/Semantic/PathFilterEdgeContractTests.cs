using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A selection routed along a path where the cases of the file do not reach: what is on no
/// path, what leads nowhere, more than one line of a product, what the consumer may not read,
/// and rows above that are no rows under the selection, answered from a database.
/// </summary>
/// <remarks>
/// <para>
/// The customers, orders, lines, and products of the cases, with more beside them. A customer
/// also has returns, each of one product, and tickets. Order 105 is nobody's and has a widget.
/// Order 106 is Dana's and has no line. Order 107 is Bob's and has two widgets. Charlie's
/// order has, beside its gadget, a line of no product and a line of a product that is not
/// among the products. Eve has nothing at all.
/// </para>
/// <para>
/// The tests have a database of their own, and so a layer of their own. Every test finds the
/// same definitions there, and tables of its own to read them from.
/// </para>
/// </remarks>
public abstract class PathFilterEdgeContractTests(SqlEngineFixture engine) : SemanticQueryContractBase(engine)
{
    protected override string Database => nameof(PathFilterEdgeContractTests);

    private static Expression Said(string text) => ExpressionText.Read(text);

    private static EntityAttributeField Worked(string id, ValueKind kind, string expression) => new() { Id = id, Kind = kind, Expression = Said(expression) };

    /// <summary>What a customer sent back, each of one product.</summary>
    private static readonly Population Returns = new()
    {
        SingularId = "return",
        PluralId = "returns",
        PluralName = "Returns",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "amount", Kind = ValueKind.Number }],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }, new() { Id = "product", Target = "product" }],
        KeyFields = ["id"],
    };

    /// <summary>What a customer asked about.</summary>
    private static readonly Population Tickets = new()
    {
        SingularId = "ticket",
        PluralId = "tickets",
        PluralName = "Tickets",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
    };

    /// <summary>The customers of the cases, each also with its returns and its tickets, and told apart by the half their revenue falls in.</summary>
    private static readonly Population Customers = PathFilterFixture.Customers with
    {
        EntityAttributeFields =
        [
            .. PathFilterFixture.Customers.EntityAttributeFields,
            Worked("returned", ValueKind.Number, "returns.sum(amount)"),
            Worked("ticket-count", ValueKind.Integer, "tickets.count()"),
        ],
        EntityPopulationFields =
        [
            .. PathFilterFixture.Customers.EntityPopulationFields,
            new() { Id = "returns", Target = "returns", Relation = "customer" },
            new() { Id = "tickets", Target = "tickets", Relation = "customer" },
        ],
        PopulationSegmentFields =
        [
            .. PathFilterFixture.Customers.PopulationSegmentFields,
            new() { Id = "revenue-half", Kind = ValueKind.Integer, Expression = Said("ntile(revenue, 2)") },
        ],
    };

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        if ((await Semantic.GetAsync()).Model.FindBySingular("ticket") is not null)
        {
            return;
        }

        // Each population is there before what names it, and has what it reads of the others only once they are there.
        await Semantic.SaveAsync(PathFilterFixture.Products);
        await Semantic.SaveAsync(PathFilterFixture.Customers with
        {
            EntityAttributeFields = [.. PathFilterFixture.Customers.EntityAttributeFields.Where(field => field.Expression is null)],
            EntityPopulationFields = [],
            PopulationAttributeFields = [],
        });
        await Semantic.SaveAsync(PathFilterFixture.Orders with
        {
            EntityAttributeFields = [.. PathFilterFixture.Orders.EntityAttributeFields.Where(field => field.Expression is null || field.Id == "is-open")],
            EntityPopulationFields = [],
            PopulationAttributeFields = [],
        });
        await Semantic.SaveAsync(PathFilterFixture.Lines);
        await Semantic.SaveAsync(PathFilterFixture.Orders);
        await Semantic.SaveAsync(Returns);
        await Semantic.SaveAsync(Tickets);
        await Semantic.SaveAsync(Customers);
    }

    /// <summary>Makes the tables of a test, fills them, lets the consumer read them, and maps the populations to them.</summary>
    /// <param name="productsAreRead">Whether the consumer is let to read the products.</param>
    /// <param name="rules">
    /// The rules the database compares two columns by, as the engine at hand names them: the code of a product, and
    /// the column in which a line names its product. Null for the rule it has for text as it comes, for both.
    /// </param>
    private async Task SeedAsync(bool productsAreRead = true, (string Code, string Product)? rules = null)
    {
        SqlObjectName products = new("reference", Unique("product")), customers = new("reference", Unique("customer")), orders = new("reference", Unique("sale"));
        SqlObjectName lines = new("reference", Unique("sale_item")), returns = new("reference", Unique("refund")), tickets = new("reference", Unique("ticket"));
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{products.Name} (code varchar(10){(rules is null ? "" : $" COLLATE {rules.Value.Code}")} NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{customers.Name} (customer_no int NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{orders.Name} (sale_no int NOT NULL PRIMARY KEY, customer_ref int, placed date, state varchar(10), header_net decimal(12, 2))");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{lines.Name} (item_no int NOT NULL PRIMARY KEY, sale_ref int, " +
            $"product_ref varchar(10){(rules is null ? "" : $" COLLATE {rules.Value.Product}")}, net decimal(12, 2))");
        await Engine.RunSqlAsync(
            Controller, $"CREATE TABLE reference.{returns.Name} (refund_no int NOT NULL PRIMARY KEY, customer_ref int, product_ref varchar(10), net decimal(12, 2))");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{tickets.Name} (ticket_no int NOT NULL PRIMARY KEY, customer_ref int)");
        foreach (var table in new[] { products, customers, orders, lines, returns, tickets })
        {
            await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{table.Name} TO abcdw_consumer");
        }

        if (!productsAreRead)
        {
            await Engine.RunSqlAsync(Controller, Engine.RefuseReadSql(products, "abcdw_consumer"));
        }

        await InsertAsync(products, ["code", "title"], ["W", "Widget"], ["G", "Gadget"], ["X", "Gizmo"]);
        await InsertAsync(customers, ["customer_no", "title"], [1, "Alice"], [2, "Bob"], [3, "Charlie"], [4, "Dana"], [5, "Eve"]);
        await InsertAsync(
            orders,
            ["sale_no", "customer_ref", "placed", "state", "header_net"],
            [101, 1, new DateOnly(2026, 11, 5), "open", 300m],
            [102, 1, new DateOnly(2026, 12, 1), "paid", 300m],
            [103, 2, new DateOnly(2026, 12, 5), "paid", 400m],
            [104, 3, new DateOnly(2026, 12, 1), "open", 411m],
            [105, null, new DateOnly(2026, 12, 2), "open", 70m],    // of nobody
            [106, 4, new DateOnly(2026, 12, 3), "paid", 50m],       // with no line
            [107, 2, new DateOnly(2026, 12, 4), "open", 30m]);      // with two widgets
        await InsertAsync(
            lines,
            ["item_no", "sale_ref", "product_ref", "net"],
            [1, 101, "W", 100m],
            [2, 101, "G", 200m],
            [3, 102, "G", 300m],
            [4, 103, "W", 150m],
            [5, 103, "X", 250m],
            [6, 104, "G", 400m],
            [7, 105, "W", 70m],
            [8, 107, "W", 10m],
            [9, 107, "W", 20m],
            [10, 104, null, 5m],      // of no product
            [11, 104, "Z", 6m]);      // of a product that is not among the products
        await InsertAsync(returns, ["refund_no", "customer_ref", "product_ref", "net"], [1, 1, "W", 15m], [2, 3, "G", 25m]);
        await InsertAsync(tickets, ["ticket_no", "customer_ref"], [1, 1], [2, 1], [3, 2]);

        await Semantic.SaveAsync(Mapped("products", products, ("code", "code"), ("name", "title")));
        await Semantic.SaveAsync(Mapped("customers", customers, ("id", "customer_no"), ("name", "title")));
        await Semantic.SaveAsync(Mapped(
            "orders", orders, ("id", "sale_no"), ("customer", "customer_ref"), ("placed-on", "placed"), ("status", "state"), ("header-amount", "header_net")));
        await Semantic.SaveAsync(Mapped("lines", lines, ("id", "item_no"), ("order", "sale_ref"), ("product", "product_ref"), ("amount", "net")));
        await Semantic.SaveAsync(Mapped("returns", returns, ("id", "refund_no"), ("customer", "customer_ref"), ("product", "product_ref"), ("amount", "net")));
        await Semantic.SaveAsync(Mapped("tickets", tickets, ("id", "ticket_no"), ("customer", "customer_ref")));
    }

    private static string Branch(string through, string orders, string lines) =>
        $$"""
        {
          "scope": "related", "through": "{{through}}",
          "node": {
            "id": "{{orders}}", "kind": "members", "source": { "population": "orders" },
            "fields": [{ "id": "id", "path": "id" }, { "id": "lines", "path": "line-count" }, { "id": "revenue", "path": "revenue" }],
            "children": [{
              "scope": "related", "through": "lines",
              "node": {
                "id": "{{lines}}", "kind": "members", "source": { "population": "lines" },
                "fields": [{ "id": "id", "path": "id" }, { "id": "product", "path": "product" }, { "id": "amount", "path": "amount" }]
              }
            }]
          }
        }
        """;

    /// <summary>The customers, each with what it has of its orders, of its returns, and of its tickets, in an order of the columns and of the rows.</summary>
    private static string Shop(string sorts = "", bool reversed = false)
    {
        string[] fields =
        [
            """{ "id": "id", "path": "id" }""", """{ "id": "orders", "path": "order-count" }""", """{ "id": "revenue", "path": "revenue" }""",
            """{ "id": "large", "path": "large-count" }""", """{ "id": "returned", "path": "returned" }""", """{ "id": "tickets", "path": "ticket-count" }""",
        ];
        return $$"""
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" },
                "fields": [{{string.Join(", ", reversed ? Enumerable.Reverse(fields) : fields)}}],{{sorts}}
                "children": [
                  {{Branch("orders", "orders", "lines")}},
                  {{Branch("open-orders", "open-orders", "open-lines")}},
                  {{Branch("large-orders", "large-orders", "large-lines")}}
                ]
              }
            }
            """;
    }

    /// <summary>The orders themselves, each with its customer, what it has of its lines, and how many orders its customer has.</summary>
    private const string Orders =
        """
        {
          "root": {
            "id": "orders", "kind": "members", "source": { "population": "orders" },
            "fields": [
              { "id": "id", "path": "id" }, { "id": "customer", "path": "customer" }, { "id": "lines", "path": "line-count" },
              { "id": "revenue", "path": "revenue" }, { "id": "of-customer", "path": "customer.order-count" }
            ]
          }
        }
        """;

    /// <summary>The names of the customers, with nothing of what they lead to.</summary>
    private const string Names =
        """{ "root": { "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }] } }""";

    /// <summary>The customers by the half their revenue falls in, counted.</summary>
    private const string Halves =
        """
        {
          "root": {
            "id": "halves", "kind": "aggregate", "source": { "population": "customers" },
            "segments": [{ "id": "half", "segment": "revenue-half" }],
            "attributes": [{ "id": "customers", "attribute": "customer-count" }]
          }
        }
        """;

    private static QueryPathFilter Lines(string product, bool requireMatch = true, params string[] through) => new(
        "chosen", through.Length > 0 ? through : ["orders", "lines"], Said($"equals(product.code, \"{product}\")"), requireMatch);

    private static QueryContext Chosen(params QueryPathFilter[] filters) => new() { PathFilters = filters };

    private async Task<object?[][]> RowsAsync(string json, QueryContext? context)
    {
        var page = await PageAsync(json, context);
        Assert.True(page.IsRead, page.Failure?.Message);
        return page.Rows.Select(row => row.Values.Values.ToArray()).ToArray();
    }

    // What is on no path, and what a selection never multiplies

    [Fact]
    public async Task ASelectionOfTheLinesNarrowsTheOrdersAndLeavesTheReturnsAndTheTicketsAsTheyAre()
    {
        await SeedAsync();

        // As they are: Bob's two orders are both large, Charlie's order comes to all three of its lines, Dana's has
        // no line and comes to nothing, and Eve has no order at all.
        Assert.Equal<object?[]>(
            [
                [1L, 2L, 600m, 1L, 15m, 2L],
                [2L, 2L, 430m, 2L, null, 1L],
                [3L, 1L, 411m, 1L, 25m, 0L],
                [4L, 1L, null, 0L, null, 0L],
                [5L, 0L, null, 0L, null, 0L],
            ],
            await RowsAsync(Shop(), null));

        // The widget: Alice's open order with its one widget, and Bob's two orders, one of which has two widgets and is
        // still large, counted once and added up once. What Alice sent back is a widget too, and is on no path: it
        // is there as before, and so are her two tickets, which double nothing.
        Assert.Equal<object?[]>(
            [
                [1L, 1L, 100m, 0L, 15m, 2L],
                [2L, 2L, 180m, 1L, null, 1L],
            ],
            await RowsAsync(Shop(), Chosen(Lines("W"))));

        // Where no match is asked for, the others keep their rows: no order left, and what they sent back as it was.
        // Dana's order had no line to begin with, and is no order under a selection of lines.
        Assert.Equal<object?[]>(
            [
                [1L, 1L, 100m, 0L, 15m, 2L],
                [2L, 2L, 180m, 1L, null, 1L],
                [3L, 0L, null, 0L, 25m, 0L],
                [4L, 0L, null, 0L, null, 0L],
                [5L, 0L, null, 0L, null, 0L],
            ],
            await RowsAsync(Shop(), Chosen(Lines("W", requireMatch: false))));
    }

    [Fact]
    public async Task AProductIsFoundByItsCodeWhereTheDatabaseComparesTheTwoColumnsByDifferentRules()
    {
        // A line names its product in a column the database compares by another rule than the code of a product, and
        // neither is the rule a database has for text as it comes. Set against each other as they stand, the database
        // would have to choose between the two, which both engines refuse. They are compared character for
        // character, as every text is, and in no other way.
        await SeedAsync(rules: Controller.EngineName == "PostgreSQL" ? ("\"C\"", "\"und-x-icu\"") : ("Latin1_General_CS_AS", "Latin1_General_100_CS_AS"));

        // The widget and the gadget, as where both columns have one rule.
        Assert.Equal<object?[]>(
            [
                [1L, 1L, 100m, 0L, 15m, 2L],
                [2L, 2L, 180m, 1L, null, 1L],
            ],
            await RowsAsync(Shop(), Chosen(Lines("W"))));
        Assert.Equal<object?[]>(
            [
                [1L, 2L, 500m, 0L, 15m, 2L],
                [3L, 1L, 400m, 0L, 25m, 0L],
            ],
            await RowsAsync(Shop(), Chosen(Lines("G"))));

        // A small letter is another code: no product has it, under either rule.
        Assert.Empty(await RowsAsync(Shop(), Chosen(Lines("w"))));
    }

    [Fact]
    public async Task ALineOfNoProductOrOfAProductThatIsNotThereMatchesNoSelection()
    {
        await SeedAsync();

        // The gadget: Charlie's order comes to its gadget alone, without the line of no product and the line whose
        // product is not among the products.
        Assert.Equal<object?[]>(
            [
                [1L, 2L, 500m, 0L, 15m, 2L],
                [3L, 1L, 400m, 0L, 25m, 0L],
            ],
            await RowsAsync(Shop(), Chosen(Lines("G"))));

        // A line names Z, and there is no such product: a selection is of a product that is there, so it matches nothing.
        Assert.Empty(await RowsAsync(Shop(), Chosen(Lines("Z"))));
        Assert.Equal<object?[]>(
            [
                [1L, 0L, null, 0L, 15m, 2L],
                [2L, 0L, null, 0L, null, 1L],
                [3L, 0L, null, 0L, 25m, 0L],
                [4L, 0L, null, 0L, null, 0L],
                [5L, 0L, null, 0L, null, 0L],
            ],
            await RowsAsync(Shop(), Chosen(Lines("Z", requireMatch: false))));
    }

    [Fact]
    public async Task TwoLinesOfOneProductInAnOrderAreTwoLinesOfOneOrder()
    {
        await SeedAsync();

        // The widget chosen of the large orders alone: an order is large by the widgets it has, and Bob's order with
        // two of them is the only one. Everything else is as it was.
        var large = Chosen(Lines("W", requireMatch: false, "large-orders", "lines"));
        Assert.Equal<object?[]>(
            [
                [1L, 2L, 600m, 0L, 15m, 2L],
                [2L, 2L, 430m, 1L, null, 1L],
                [3L, 1L, 411m, 0L, 25m, 0L],
                [4L, 1L, null, 0L, null, 0L],
                [5L, 0L, null, 0L, null, 0L],
            ],
            await RowsAsync(Shop(), large));

        // Bob opens into that one order, with its two widgets, and the order into the two lines.
        var customers = await PageAsync(Shop(), large);
        var bob = RowAt(customers, 1);
        var orders = await OpenAsync(Shop(), "large-orders", [bob], large, customers.Version);
        Assert.True(orders.IsRead, orders.Failure?.Message);
        Assert.Equal<object?[]>([[107L, 2L, 30m]], orders.Rows.Select(row => row.Values.Values.ToArray()));
        var lines = await OpenAsync(Shop(), "large-lines", [bob, RowAt(orders, 0)], large, customers.Version);
        Assert.Equal([8L, 9L], Of(lines, "id"));
    }

    [Fact]
    public async Task AnOrderOfNobodyIsAnOrderAndWhatItsCustomerHasIsOnNoPath()
    {
        await SeedAsync();
        var page = await PageAsync(Orders, null);
        Assert.True(page.IsRead, page.Failure?.Message);

        // The orders as they are. An order with no line has none, which is a number, and comes to nothing. An order
        // of nobody has no customer, and so nothing for how many orders its customer has.
        Assert.Equal<object?[]>(
            [
                [101L, 1L, 2L, 300m, 2L],
                [102L, 1L, 1L, 300m, 2L],
                [103L, 2L, 2L, 400m, 2L],
                [104L, 3L, 3L, 411m, 1L],
                [105L, null, 1L, 70m, null],
                [106L, 4L, 0L, null, 1L],
                [107L, 2L, 2L, 30m, 2L],
            ],
            page.Rows.Select(row => row.Values.Values.ToArray()));

        // What a row can be empty for is said with the page: a count of what the order itself leads to never, a count
        // behind the customer it leads to where there is no customer.
        Assert.Equal(
            [("id", false), ("customer", true), ("lines", false), ("revenue", true), ("of-customer", true)],
            page.Columns.Select(column => (column.Id, column.Nullable)));

        // The widget, chosen of the lines of the orders themselves: the orders that have one, nobody's among them,
        // each with its widgets. How many orders the customer has is not narrowed: a path is followed from the row,
        // and not back through the customer it leads to.
        var widget = Chosen(Lines("W", requireMatch: true, "lines"));
        Assert.Equal<object?[]>(
            [
                [101L, 1L, 1L, 100m, 2L],
                [103L, 2L, 1L, 150m, 2L],
                [105L, null, 1L, 70m, null],
                [107L, 2L, 2L, 30m, 2L],
            ],
            await RowsAsync(Orders, widget));

        // Where no match is asked for, the other orders keep their rows, with no line left.
        Assert.Equal<object?[]>(
            [[102L, 1L, 0L, null, 2L], [104L, 3L, 0L, null, 1L], [106L, 4L, 0L, null, 1L]],
            (await RowsAsync(Orders, Chosen(Lines("W", requireMatch: false, "lines")))).Where(row => (long)row[2]! == 0));
    }

    [Fact]
    public async Task EachBranchIsNarrowedByWhatNamesItAndACustomerNeedsAMatchOfEachThatAsksForOne()
    {
        await SeedAsync();
        QueryPathFilter Returned(string product) => new("sent-back", ["returns"], Said($"equals(product.code, \"{product}\")"));

        // The gadget chosen of what was sent back: Charlie alone, with what he sent back, and his order as it is.
        Assert.Equal<object?[]>([[3L, 1L, 411m, 1L, 25m, 0L]], await RowsAsync(Shop(), Chosen(Returned("G"))));

        // A widget among the lines and a gadget among what was sent back: Alice has the first and Charlie the second,
        // and nobody both.
        Assert.Empty(await RowsAsync(Shop(), Chosen(Lines("W"), Returned("G"))));

        // A widget in both: Alice.
        Assert.Equal<object?[]>([[1L, 1L, 100m, 0L, 15m, 2L]], await RowsAsync(Shop(), Chosen(Lines("W"), Returned("W"))));
    }

    // Whatever the query shows, and in whichever order

    [Fact]
    public async Task APathThatAsksForAMatchHoldsWhateverIsShownAndTheOrderOfTheColumnsChangesNoValue()
    {
        await SeedAsync();
        var widget = Chosen(Lines("W"));

        // Nothing of the orders is shown, and the customers are those that have a widget all the same.
        Assert.Equal<object?[]>([["Alice"], ["Bob"]], await RowsAsync(Names, widget));
        Assert.Equal(5, (await RowsAsync(Names, null)).Length);

        // The same columns the other way round hold the same values.
        var forward = await RowsAsync(Shop(), widget);
        var backward = await RowsAsync(Shop(reversed: true), widget);
        Assert.Equal<object?[]>([[2L, 15m, 0L, 100m, 1L, 1L], [1L, null, 1L, 180m, 2L, 2L]], backward);
        Assert.Equal(forward.Select(row => Enumerable.Reverse(row).ToArray()), backward);
    }

    [Fact]
    public async Task RowsAreOrderedAndPagedByWhatTheSelectionLeaves()
    {
        await SeedAsync();
        var widget = Chosen(Lines("W", requireMatch: false));
        var byRevenue = Shop(sorts: """ "sorts": [{ "output": "revenue", "direction": "descending" }],""");

        // The most first, by what the widgets come to and not by what the orders came to: Bob before Alice. Those with
        // nothing come last, in the order of what tells them apart, on every engine.
        Assert.Equal([2L, 1L, 3L, 4L, 5L], (await RowsAsync(byRevenue, widget)).Select(row => row[0]));
        Assert.Equal([1L, 2L, 3L, 4L, 5L], (await RowsAsync(byRevenue, null)).Select(row => row[0]));

        // A page at a time, each customer on one page.
        var first = await PageAsync(byRevenue, widget, limit: 2);
        var second = await PageAsync(byRevenue, widget, limit: 2, offset: 2);
        var third = await PageAsync(byRevenue, widget, limit: 2, offset: 4);
        Assert.Equal([2L, 1L], Of(first, "id"));
        Assert.Equal([3L, 4L], Of(second, "id"));
        Assert.Equal([5L], Of(third, "id"));
        Assert.Equal([true, true, false], new[] { first.HasMore, second.HasMore, third.HasMore });
    }

    [Fact]
    public async Task ARankIsAmongTheMembersThatAreLeftByWhatIsLeftOfEach()
    {
        await SeedAsync();

        // As they are: Charlie and Bob in the lower half, Alice in the upper, and two customers that come to nothing
        // and so have no rank.
        Assert.Equal<object?[]>([[1L, 2L], [2L, 1L], [null, 2L]], await RowsAsync(Halves, null));

        // The widget: the two customers that have one are told apart by what their widgets come to, and nobody else
        // takes a place among them.
        Assert.Equal<object?[]>([[1L, 1L], [2L, 1L]], await RowsAsync(Halves, Chosen(Lines("W"))));

        // Where no match is asked for, the others are there with nothing to be ranked by.
        Assert.Equal<object?[]>([[1L, 1L], [2L, 1L], [null, 3L]], await RowsAsync(Halves, Chosen(Lines("W", requireMatch: false))));
    }

    // Who may read, and which rows there are

    [Fact]
    public async Task ASelectionReadsNothingTheConsumerMayNotRead()
    {
        await SeedAsync(productsAreRead: false);

        // The customers are counted without the products, which the consumer may not read.
        Assert.Equal<object?[]>([[5L]], await RowsAsync(PathFilterFixture.Count, null));

        // A selection is of a product, and reads the products as the consumer: it is refused, whether or not a match
        // is asked for and whatever the query shows. What was chosen gives nobody leave to read.
        foreach (var requireMatch in new[] { true, false })
        {
            var page = await PageAsync(PathFilterFixture.Count, Chosen(Lines("W", requireMatch)));
            Assert.False(page.IsRead);
            Assert.Equal(QueryPageFailureCode.NotBound, page.Failure!.Code);
            var told = Assert.Single(page.Failure.Diagnostics);
            Assert.Equal((BindingDiagnosticCode.DatasetNotReadable, "$context.pathFilters[0].condition", "population 'products'"), (told.Code, told.Path, told.Reference));
        }
    }

    [Fact]
    public async Task ARowAboveThatIsNoRowUnderTheSelectionOpensIntoNothing()
    {
        await SeedAsync();
        var json = Shop();
        var alice = Row("customers", "id", 1L);
        var charlie = Row("customers", "id", 3L);

        // The widget chosen of the open orders. Alice's open order has one and opens into it.
        var open = Chosen(Lines("W", requireMatch: false, "open-orders", "lines"));
        var lines = await OpenAsync(json, "open-lines", [alice, Row("open-orders", "id", 101L)], open);
        Assert.True(lines.IsRead, lines.Failure?.Message);
        Assert.Equal([1L], Of(lines, "id"));

        // Charlie's order is open and has no widget: under the selection it is no open order of his, and a request
        // that names it all the same reads nothing. Neither does one that names an order that is not open.
        var none = await OpenAsync(json, "open-lines", [charlie, Row("open-orders", "id", 104L)], open);
        Assert.Equal(QueryPageFailureCode.PathNotFound, none.Failure?.Code);
        Assert.Empty(none.Rows);
        var paid = await OpenAsync(json, "open-lines", [alice, Row("open-orders", "id", 102L)], open);
        Assert.Equal(QueryPageFailureCode.PathNotFound, paid.Failure?.Code);

        // With nothing chosen it is an open order of his, with its three lines.
        var asItIs = await OpenAsync(json, "open-lines", [charlie, Row("open-orders", "id", 104L)]);
        Assert.Equal([6L, 10L, 11L], Of(asItIs, "id"));

        // Where a match is asked for, a customer without one is no row, and opens into nothing either.
        var widget = Chosen(Lines("W"));
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(json, "orders", [charlie], widget)).Failure?.Code);
        Assert.Equal([101L], Of(await OpenAsync(json, "orders", [alice], widget), "id"));
    }

    // What a row can be empty for

    [Fact]
    public async Task ACountOfWhatAMemberLeadsToIsANumberForEveryMemberAndIsSaidToBe()
    {
        await SeedAsync();

        var page = await PageAsync(Shop(), null);
        Assert.True(page.IsRead, page.Failure?.Message);

        // How many orders, large orders, and tickets a customer has is never empty, and what they come to may be.
        Assert.Equal(
            [("id", false), ("orders", false), ("revenue", true), ("large", false), ("returned", true), ("tickets", false)],
            page.Columns.Select(column => (column.Id, column.Nullable)));

        // Eve has nothing: none of each, and nothing for what they come to.
        Assert.Equal(new object?[] { 5L, 0L, null, 0L, null, 0L }, page.Rows[4].Values.Values.ToArray());
    }
}
