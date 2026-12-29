using System.Text.Json;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What a population says of the members a row leads to, answered from a database: customers
/// with how many orders each has and what they come to, read through the field that leads to
/// its orders or through a field of the customer that is worked out as that way, and used as
/// a value of the customer in conditions, in an order, and in a rank.
/// </summary>
/// <remarks>
/// <para>
/// The customers and the orders are those of the fixture the tests of the core keep, in
/// tables whose columns are named nothing like the fields, each with a key the database
/// holds, unless a test says otherwise. An order names its customer, and need not name one.
/// </para>
/// <para>
/// The tests have a database of their own, and so a layer of their own. Every test finds the
/// same definitions there, put back before it runs, and tables of its own to read them from.
/// </para>
/// </remarks>
public abstract class RelatedPopulationContractTests(SqlEngineFixture engine) : SemanticQueryContractBase(engine)
{
    protected override string Database => nameof(RelatedPopulationContractTests);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await DefineAsync();
    }

    private static FieldExpression Field(params string[] path) => CallFixture.Field(path);

    private static ValueExpression Value(ValueKind kind, string text) => CallFixture.Value(kind, text);

    private static FunctionExpression Apply(string function, params Expression[] arguments) => CallFixture.Apply(function, arguments);

    // The definitions

    /// <summary>
    /// The customer: its spend and its purchases are what its orders come to and how many
    /// there are, each worked out as the way to what all its orders say. It leads to all its
    /// orders, to its open ones, to those of March 2026, and to its tickets. All customers
    /// are told apart by the quarter their spend falls in, and by how many orders they made.
    /// </summary>
    private static readonly Entity Customer = new()
    {
        Id = "customer",
        AttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "name", Kind = ValueKind.Text },
            new() { Id = "spend", Kind = ValueKind.Number, Expression = Field("orders", "total-amount") },
            new() { Id = "purchases", Kind = ValueKind.Integer, Expression = Field("orders", "order-count") },
        ],
        PopulationFields =
        [
            new() { Id = "orders", Target = "orders", Relation = "customer" },
            new() { Id = "open-orders", Target = "open-orders", Relation = "customer" },
            new() { Id = "march-orders", Target = "march-orders", Relation = "customer" },
            new() { Id = "tickets", Target = "tickets", Relation = "customer" },
        ],
        KeyFields = ["id"],
        UniversalPopulation = new()
        {
            Name = "Customers",
            SegmentFields =
            [
                new() { Id = "spend-band", Kind = ValueKind.Integer, Expression = Apply("quartile", Field("spend")) },
                new() { Id = "orders-made", Kind = ValueKind.Integer, Expression = Field("purchases") },
            ],
            AttributeFields = [new() { Id = "customer-count", Kind = ValueKind.Integer, Expression = Apply("count") }],
        },
    };

    private static readonly Entity Order = new()
    {
        Id = "order",
        AttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "amount", Kind = ValueKind.Number },
            new() { Id = "placed-on", Kind = ValueKind.Date },
        ],
        RelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
        UniversalPopulation = new()
        {
            Name = "Orders",
            SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = Field("status") }],
            AttributeFields =
            [
                new() { Id = "order-count", Kind = ValueKind.Integer, Expression = Apply("count") },
                new() { Id = "total-amount", Kind = ValueKind.Number, Expression = Apply("sum", Field("amount")) },
                new() { Id = "average-amount", Kind = ValueKind.Number, Expression = Apply("average", Field("amount")) },
                new() { Id = "first-order", Kind = ValueKind.Date, Expression = Apply("minimum", Field("placed-on")) },
                new() { Id = "last-order", Kind = ValueKind.Date, Expression = Apply("maximum", Field("placed-on")) },
            ],
        },
    };

    private static readonly Entity Ticket = new()
    {
        Id = "ticket",
        AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
        RelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
        UniversalPopulation = new() { AttributeFields = [new() { Id = "ticket-count", Kind = ValueKind.Integer, Expression = Apply("count") }] },
    };

    private static readonly Population OpenOrders = new()
    {
        Id = "open-orders",
        ComprisedOf = "order",
        Condition = Apply("equals", Field("status"), Value(ValueKind.Text, "open")),
    };

    /// <summary>What a customer leads to: every order, the open ones, those placed in March 2026, and every ticket.</summary>
    private static readonly Population[] LedTo =
    [
        new() { Id = "orders", ComprisedOf = "order" },
        OpenOrders,
        new()
        {
            Id = "march-orders",
            ComprisedOf = "order",
            Condition = Apply(
                "and",
                Apply("greater-than-or-equals", Field("placed-on"), Value(ValueKind.Date, "2026-03-01")),
                Apply("less-than", Field("placed-on"), Value(ValueKind.Date, "2026-04-01"))),
        },
        new() { Id = "tickets", ComprisedOf = "ticket" },
    ];

    /// <summary>The customers that spent more than ten, and those with no order: each by what a customer has of its orders.</summary>
    private static readonly Population[] OfCustomers =
    [
        new() { Id = "buyers", ComprisedOf = "customer", Condition = Apply("greater-than", Field("spend"), Value(ValueKind.Integer, "10")) },
        new() { Id = "idle", ComprisedOf = "customer", Condition = Apply("equals", Field("purchases"), Value(ValueKind.Integer, "0")) },
    ];

    /// <summary>
    /// Puts the definitions back as they are meant, whatever a test before left of them. A
    /// customer leads to its orders and an order back to its customer, so the first time the
    /// customer is defined without what it has of its orders, which comes last.
    /// </summary>
    private async Task DefineAsync()
    {
        if ((await Semantic.GetAsync()).Model.FindEntity("customer") is null)
        {
            await Semantic.SaveAsync(new Entity { Id = "customer", AttributeFields = [.. Customer.AttributeFields.Take(2)], KeyFields = ["id"] });
        }

        await Semantic.SaveAsync(Order);
        await Semantic.SaveAsync(Ticket);
        foreach (var population in LedTo)
        {
            await Semantic.SaveAsync(population);
        }

        await Semantic.SaveAsync(Customer);
        foreach (var population in OfCustomers)
        {
            await Semantic.SaveAsync(population);
        }
    }

    // The data

    /// <summary>The tables of one test, with the plain names a kept statement has for them.</summary>
    private sealed record Shop(SqlObjectName Customers, SqlObjectName Orders, SqlObjectName Tickets)
    {
        public (string Given, string Plain)[] Names => [(Customers.Name, "account"), (Orders.Name, "sale"), (Tickets.Name, "ticket")];
    }

    /// <summary>The customers and the orders the tests of the core keep with the rows they are to give.</summary>
    private static (object?[][] Customers, object?[][] Orders) Kept()
    {
        using var kept = JsonDocument.Parse(Fixture("customer-orders.rows.json"));
        return (
            kept.RootElement.GetProperty("customers").EnumerateArray()
                .Select(customer => new object?[] { customer.GetProperty("id").GetInt32(), customer.GetProperty("name").GetString() })
                .ToArray(),
            kept.RootElement.GetProperty("orders").EnumerateArray()
                .Select(order => new object?[]
                {
                    order.GetProperty("id").GetInt32(), order.GetProperty("status").GetString(), order.GetProperty("amount").GetDecimal(), null,
                    order.GetProperty("customer").ValueKind is JsonValueKind.Null ? null : order.GetProperty("customer").GetInt32(),
                })
                .ToArray());
    }

    /// <summary>
    /// Makes the tables of a test, fills them, lets the consumer read them, and maps the
    /// entities to them. Left to itself, the customers and the orders are the fixture's.
    /// </summary>
    /// <param name="customers">Each with its number and its name.</param>
    /// <param name="orders">Each with its number, its status, its amount, the day it was placed on, and the number of its customer.</param>
    /// <param name="tickets">Each with its number and the number of its customer.</param>
    /// <param name="ordersHaveAKey">Whether the database holds the orders to one row for each number.</param>
    private async Task<Shop> SeedAsync(object?[][]? customers = null, object?[][]? orders = null, object?[][]? tickets = null, bool ordersHaveAKey = true)
    {
        var shop = new Shop(new("reference", Unique("account")), new("reference", Unique("sale")), new("reference", Unique("ticket")));
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Customers.Name} (account_no int NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{shop.Orders.Name} (sale_key int NOT NULL{(ordersHaveAKey ? " PRIMARY KEY" : "")}, state varchar(10), " +
            "net decimal(12, 2), gross decimal(12, 2), booked date, account_ref int)");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Tickets.Name} (ticket_key int NOT NULL PRIMARY KEY, account_ref int)");
        foreach (var table in new[] { shop.Customers, shop.Orders, shop.Tickets })
        {
            await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{table.Name} TO abcdw_consumer");
        }

        var kept = Kept();
        await InsertAsync(shop.Customers, ["account_no", "title"], customers ?? kept.Customers);
        if ((orders ?? kept.Orders) is { Length: > 0 } placed)
        {
            await InsertAsync(shop.Orders, ["sale_key", "state", "net", "booked", "account_ref"], placed);
        }

        if (tickets is { Length: > 0 })
        {
            await InsertAsync(shop.Tickets, ["ticket_key", "account_ref"], tickets);
        }

        await Semantic.SaveAsync(Mapped("customer", shop.Customers, ("id", "account_no"), ("name", "title")));
        await Semantic.SaveAsync(Mapped(
            "order", shop.Orders, ("id", "sale_key"), ("status", "state"), ("amount", "net"), ("placed-on", "booked"), ("customer", "account_ref")));
        await Semantic.SaveAsync(Mapped("ticket", shop.Tickets, ("id", "ticket_key"), ("customer", "account_ref")));
        return shop;
    }

    /// <summary>A query of the customers, each a row, with the fields given.</summary>
    private static string Customers(string fields, string rest = "", string source = """{ "universalOf": "customer" }""") =>
        $$"""{ "root": { "id": "customers", "kind": "members", "source": {{source}}, "fields": [{{fields}}]{{rest}} } }""";

    /// <summary>The name of a customer, how many orders it has, and what they come to.</summary>
    private const string WithSpend = """{ "id": "name", "path": "name" }, { "id": "orders", "path": "purchases" }, { "id": "spend", "path": "spend" }""";

    private static QueryContext Restricted(string id, Expression condition) => new() { Restrictions = [Condition(id, "customer", condition)] };

    // The fixture

    [Fact]
    public async Task TheCustomersOfTheFixtureAreReadWithWhatEachHasOfItsOrders()
    {
        var shop = await SeedAsync();
        var query = Fixture("customer-orders.query.json");

        var page = await PageAsync(query);

        // The rows the tests of the core keep, and work out again from the orders: by the way through the field and
        // by the customer's own field alike, with all orders and the open ones side by side.
        Assert.True(page.IsRead, page.Failure?.Message);
        using var kept = JsonDocument.Parse(Fixture("customer-orders.rows.json"));
        static object? Number(JsonElement row, string name) =>
            row.GetProperty(name).ValueKind is JsonValueKind.Null ? null : row.GetProperty(name).GetDecimal();
        Assert.Equal(
            kept.RootElement.GetProperty("rows").EnumerateArray()
                .Select(row => new object?[]
                {
                    row.GetProperty("name").GetString(), row.GetProperty("orders").GetInt64(), Number(row, "direct"), Number(row, "spend"),
                    row.GetProperty("open-orders").GetInt64(), Number(row, "open-amount"),
                })
                .ToArray(),
            Shown(page, "name", "orders", "direct", "spend", "open-orders", "open-amount"));

        // A customer is one row whatever number of orders it has, told by its key, which the page does not show. A
        // count is a whole number for every customer, and a sum is exact and may be nothing.
        Assert.Equal(new object?[] { 1L, 2L, 3L }, page.Rows.Select(row => row.Identity["id"]));
        Assert.Equal(
            [
                ("name", ValueKind.Text, true), ("orders", ValueKind.Integer, false), ("direct", ValueKind.Number, true),
                ("spend", ValueKind.Number, true), ("open-orders", ValueKind.Integer, false), ("open-amount", ValueKind.Number, true),
            ],
            page.Columns.Select(column => (column.Id, column.Kind!.Value, column.Nullable)));
        Assert.All(page.Rows, row => Assert.IsType<long>(row.Values["orders"]));
        Assert.All(page.Rows.Take(2), row => Assert.IsType<decimal>(row.Values["spend"]));

        // Opening a customer shows the orders that were counted and added up, and no others.
        var opened = Customers(
            WithSpend,
            """
            , "children": [
              { "scope": "related", "through": "orders", "node": {
                "id": "orders", "kind": "members", "source": { "universalOf": "order" }, "fields": [{ "id": "amount", "path": "amount" }] } },
              { "scope": "related", "through": "open-orders", "node": {
                "id": "open", "kind": "members", "source": { "universalOf": "order" }, "fields": [{ "id": "amount", "path": "amount" }] } }
            ]
            """);
        var customers = await PageAsync(opened);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        foreach (var (customer, at) in customers.Rows.Select((customer, at) => (customer, at)))
        {
            var own = await OpenAsync(opened, "orders", [new("customers", customer.Identity)], version: customers.Version);
            Assert.True(own.IsRead, own.Failure?.Message);
            Assert.Equal(customer.Values["orders"], (long)own.Rows.Count);
            Assert.Equal(customer.Values["spend"], own.Rows.Count == 0 ? null : own.Rows.Sum(order => (decimal)order.Values["amount"]!));
            var open = await OpenAsync(opened, "open", [new("customers", customer.Identity)], version: customers.Version);
            Assert.Equal(page.Rows[at].Values["open-orders"], (long)open.Rows.Count);
        }

        AssertStatement("customer-orders", await StatementAsync(shop.Names, query, null, null));
    }

    [Fact]
    public async Task ASecondKindOfThingACustomerLeadsToMultipliesNeitherWhatItComesTo()
    {
        // Ada has three orders and two tickets, Edsger no order and three tickets, and a ticket names no customer.
        await SeedAsync(tickets: [[1, 1], [2, 1], [3, 3], [4, 3], [5, 3], [6, null]]);

        var page = await PageAsync(Customers(
            WithSpend + """, { "id": "tickets", "path": "tickets.ticket-count" }, { "id": "open", "path": "open-orders.total-amount" }"""));

        // Each is read for itself and is one row for a customer before it is set beside the others: three orders
        // beside two tickets are three orders and two tickets, and not six of either.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [["Ada", 3L, 50.00m, 2L, 30.00m], ["Grace", 1L, 5.00m, 0L, 5.00m], ["Edsger", 0L, null, 3L, null]],
            Shown(page, "name", "orders", "spend", "tickets", "open"));
    }

    // What is worked out

    [Fact]
    public async Task TheFirstTheLastTheAverageAndThoseOfAPeriodAreWorkedOutFromACustomersOwnOrders()
    {
        // Ada's three orders are of the first of February, the second of March, and the third of April. Grace's one
        // order says no day, and the order of no customer is of March.
        await SeedAsync(orders:
        [
            [101, "open", 10.00m, new DateOnly(2026, 2, 1), 1], [102, "open", 20.00m, new DateOnly(2026, 3, 2), 1],
            [103, "shipped", 20.00m, new DateOnly(2026, 4, 3), 1], [104, "open", 5.00m, null, 2], [105, "open", 7.00m, new DateOnly(2026, 3, 15), null],
        ]);
        const string fields =
            """
            { "id": "name", "path": "name" }, { "id": "first", "path": "orders.first-order" }, { "id": "last", "path": "orders.last-order" },
            { "id": "average", "path": "orders.average-amount" }, { "id": "march", "path": "march-orders.total-amount" },
            { "id": "in-march", "path": "march-orders.order-count" }
            """;

        var page = await PageAsync(Customers(fields));

        // The earliest and the latest day, the average to ten places as any exact division has them, and March alone,
        // which is the orders of a population of its own. An order with no day has neither a first nor a last.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                ["Ada", new DateOnly(2026, 2, 1), new DateOnly(2026, 4, 3), 16.6666666667m, 20.00m, 1L],
                ["Grace", null, null, 5m, null, 0L],
                ["Edsger", null, null, null, null, 0L],
            ],
            Shown(page, "name", "first", "last", "average", "march", "in-march"));
        Assert.Equal(
            [ValueKind.Text, ValueKind.Date, ValueKind.Date, ValueKind.Number, ValueKind.Number, ValueKind.Integer],
            page.Columns.Select(column => column.Kind!.Value));

        // A part of such a day is asked as of any day, and the rows are ordered by it with nothing last.
        var ofApril = await PageAsync(Customers(fields, """, "filter": "equals(month(orders.last-order), 4)" """));
        Assert.True(ofApril.IsRead, ofApril.Failure?.Message);
        Assert.Equal(new object?[] { "Ada" }, Of(ofApril, "name"));
        var latestFirst = await PageAsync(Customers(fields, """, "sorts": [{ "output": "last", "direction": "descending" }] """));
        Assert.Equal(new object?[] { "Ada", "Grace", "Edsger" }, Of(latestFirst, "name"));
    }

    [Fact]
    public async Task AllOfACustomersOrdersAndThoseOfAPeriodStandSideBySideAndBothEndsOfThePeriodCount()
    {
        // One customer, with 9,500 outside March and 500 inside it: orders on the last day before, the first day
        // of, the last day of, and the first day after the month.
        await SeedAsync(
            customers: [[1, "Linus"]],
            orders:
            [
                [201, "open", 4000.00m, new DateOnly(2026, 2, 28), 1], [202, "open", 200.00m, new DateOnly(2026, 3, 1), 1],
                [203, "open", 300.00m, new DateOnly(2026, 3, 31), 1], [204, "open", 5500.00m, new DateOnly(2026, 4, 1), 1],
            ]);

        var page = await PageAsync(Customers(
            WithSpend + """, { "id": "march", "path": "march-orders.total-amount" }, { "id": "in-march", "path": "march-orders.order-count" }"""));

        // Both on the one row: what all its orders come to is not narrowed by the period, which is asked for by name.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>([["Linus", 4L, 10000.00m, 500.00m, 2L]], Shown(page, "name", "orders", "spend", "march", "in-march"));
    }

    [Fact]
    public async Task ACustomerWithNoOrderHasNoneAndAnOrderWithNoAmountIsCountedAndAddsNothing()
    {
        // Ada has an order of ten and one that says no amount. Barbara's one order says none. Edsger has no order.
        await SeedAsync(
            customers: [[1, "Ada"], [3, "Edsger"], [4, "Barbara"]],
            orders: [[101, "open", 10.00m, null, 1], [102, "open", null, null, 1], [106, "open", null, null, 4]]);

        var page = await PageAsync(Customers(WithSpend + """, { "id": "average", "path": "orders.average-amount" }"""));

        // No order is a count of zero. An order with no amount is an order: it is counted, and is no part of the sum
        // or of the average, which are nothing where no order has an amount.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>(
            [["Ada", 2L, 10.00m, 10m], ["Edsger", 0L, null, null], ["Barbara", 1L, null, null]], Shown(page, "name", "orders", "spend", "average"));
    }

    // A value of the customer

    [Fact]
    public async Task WhatACustomerHasOfItsOrdersIsAConditionOnTheCustomers()
    {
        await SeedAsync();
        var all = Customers(WithSpend);

        // The filter of a node. Ada is the one that spent more than ten, and still has all three of her orders: a
        // condition on customers says which customers there are, and takes no order away from one.
        var spent = await PageAsync(Customers(WithSpend, """, "filter": "greater-than(spend, 10)" """));
        Assert.True(spent.IsRead, spent.Failure?.Message);
        Assert.Equal<object?[]>([["Ada", 3L, 50.00m]], Shown(spent, "name", "orders", "spend"));
        var none = await PageAsync(Customers(WithSpend, """, "filter": "equals(purchases, 0)" """));
        Assert.Equal<object?[]>([["Edsger", 0L, null]], Shown(none, "name", "orders", "spend"));
        Assert.Equal(new object?[] { "Edsger" }, Of(await PageAsync(Customers(WithSpend, """, "filter": "is-empty(spend)" """)), "name"));

        // A named population of customers whose condition is the same gives the same customers.
        Assert.Equal<object?[]>(
            [["Ada", 3L, 50.00m]], Shown(await PageAsync(Customers(WithSpend, source: """{ "population": "buyers" }""")), "name", "orders", "spend"));
        Assert.Equal(new object?[] { "Edsger" }, Of(await PageAsync(Customers(WithSpend, source: """{ "population": "idle" }""")), "name"));

        // And a measure counts among them: one buyer and one idle customer of three.
        var counted = await PageAsync(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "universalOf": "customer" },
                "calculations": [
                  { "id": "customers", "measure": { "attribute": "customer-count", "scope": "current" } },
                  { "id": "buyers", "measure": { "attribute": "customer-count", "scope": "current", "population": "buyers" } },
                  { "id": "idle", "measure": { "attribute": "customer-count", "scope": "current", "population": "idle" } }
                ]
              }
            }
            """);
        Assert.True(counted.IsRead, counted.Failure?.Message);
        Assert.Equal<object?[]>([[3L, 1L, 1L]], Shown(counted, "customers", "buyers", "idle"));

        // What the application requires, and what the person filtered, are conditions on the customers the same way.
        var toGrace = await PageAsync(all, Restricted("mine", Apply("equals", Field("name"), Value(ValueKind.Text, "Grace"))));
        Assert.Equal<object?[]>([["Grace", 1L, 5.00m]], Shown(toGrace, "name", "orders", "spend"));
        var withOrders = await PageAsync(all, Restricted("active", Apply("greater-than", Field("purchases"), Value(ValueKind.Integer, "0"))));
        Assert.Equal(new object?[] { "Ada", "Grace" }, Of(withOrders, "name"));
        var filtered = await PageAsync(
            all,
            new()
            {
                Restrictions = [Condition("active", "customer", Apply("greater-than", Field("purchases"), Value(ValueKind.Integer, "0")))],
                Filters = [Condition("small", "customer", Apply("less-than", Field("orders", "total-amount"), Value(ValueKind.Integer, "10")))],
            });
        Assert.Equal<object?[]>([["Grace", 1L, 5.00m]], Shown(filtered, "name", "orders", "spend"));

        // A condition about the orders, given with a query of customers, is not taken for one on the orders a customer
        // leads to. The query is refused before anything is read, as a restriction and as a filter.
        var open = Apply("equals", Field("status"), Value(ValueKind.Text, "open"));
        foreach (var context in new QueryContext[] { new() { Restrictions = [Condition("open", "order", open)] }, new() { Filters = [Condition("open", "order", open)] } })
        {
            var refused = await PageAsync(all, context);
            Assert.False(refused.IsRead);
            Assert.Empty(refused.Rows);
            Assert.Equal(QueryPageFailureCode.InvalidQuery, refused.Failure?.Code);
            Assert.Equal(QueryErrorCode.IncompatibleContext, Assert.Single(refused.Failure!.Errors).Code);
        }
    }

    [Fact]
    public async Task CustomersAreToldApartAndOpenedByWhatTheyHaveOfTheirOrders()
    {
        await SeedAsync();
        static string ByOrders(string rest = "") =>
            $$"""
            {
              "root": {
                "id": "groups", "kind": "aggregate", "source": { "universalOf": "customer" },
                "segments": [{ "id": "orders", "segment": "orders-made" }],
                "attributes": [{ "id": "customers", "attribute": "customer-count" }],
                "calculations": [
                  { "id": "share", "divide": [{ "attribute": "customer-count", "scope": "current" }, { "attribute": "customer-count", "scope": "total" }] }
                ],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "customers", "kind": "members", "source": { "universalOf": "customer" }, "fields": [{ "id": "name", "path": "name" }] } }]{{rest}}
              }
            }
            """;

        var groups = await PageAsync(ByOrders());

        // The customers by how many orders each made: none, one, and three, each a third of all the customers.
        Assert.True(groups.IsRead, groups.Failure?.Message);
        Assert.Equal<object?[]>(
            [[0L, 1L, 0.3333333333m], [1L, 1L, 0.3333333333m], [3L, 1L, 0.3333333333m]], Shown(groups, "orders", "customers", "share"));

        // A row opens into the customers that made that many, by the number as the row gave it. No row is of two orders.
        Assert.Equal(new object?[] { "Ada" }, Of(await OpenAsync(ByOrders(), "customers", [RowAt(groups, 2)], version: groups.Version), "name"));
        Assert.Equal(new object?[] { "Edsger" }, Of(await OpenAsync(ByOrders(), "customers", [RowAt(groups, 0)], version: groups.Version), "name"));
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(ByOrders(), "customers", [Row("groups", "orders-made", 2L)])).Failure?.Code);

        // With the customers narrowed by what they spent, what a row is a share of is of the customers that are left:
        // it is worked out from rows of its own, which meet the same condition on what a customer has of its orders.
        var spent = await PageAsync(ByOrders(""", "filter": "greater-than(spend, 4)" """));
        Assert.True(spent.IsRead, spent.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 1L, 0.5m], [3L, 1L, 0.5m]], Shown(spent, "orders", "customers", "share"));

        // A customer the filter leaves out is no row to open its orders under, whoever knows its key.
        var buyers = Customers(
            WithSpend,
            """
            , "filter": "greater-than(spend, 10)",
              "children": [{ "scope": "related", "through": "orders", "node": {
                "id": "orders", "kind": "members", "source": { "universalOf": "order" }, "fields": [{ "id": "amount", "path": "amount" }] } }]
            """);
        Assert.Equal(new object?[] { 10.00m, 20.00m, 20.00m }, Of(await OpenAsync(buyers, "orders", [Row("customers", "id", 1L)]), "amount"));
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(buyers, "orders", [Row("customers", "id", 2L)])).Failure?.Code);
    }

    [Fact]
    public async Task TheCustomersAreOrderedByWhatTheirOrdersComeToAndEachIsOnOnePage()
    {
        // Two customers whose orders come to the same, one that spent more, and two with no order.
        var shop = await SeedAsync(
            customers: [[1, "A"], [2, "B"], [3, "C"], [4, "D"], [5, "E"]],
            orders: [[101, "open", 10.00m, null, 1], [102, "open", 4.00m, null, 2], [103, "open", 6.00m, null, 2], [104, "open", 20.00m, null, 3]]);
        var bySpend = Customers(WithSpend, """, "sorts": [{ "output": "spend", "direction": "descending" }] """);
        Task<QueryPage> OneAsync(string json, long offset) =>
            Semantic.ExecuteAsync(Query(json), null, new() { Node = "customers", Limit = 1, Offset = offset, IncludeTotal = true });

        // A page of one customer at a time: the largest first, those that are equal in the order of their key, and
        // those with nothing last. No customer is skipped and none comes twice.
        var pages = new List<QueryPage>();
        for (var offset = 0; offset < 5; offset++)
        {
            pages.Add(await OneAsync(bySpend, offset));
            Assert.True(pages[^1].IsRead, pages[^1].Failure?.Message);
        }

        Assert.Equal(new object?[] { "C", "A", "B", "D", "E" }, pages.Select(page => Assert.Single(page.Rows).Values["name"]));
        Assert.Equal([true, true, true, true, false], pages.Select(page => page.HasMore));
        Assert.All(pages, page => Assert.Equal(5, page.Total));
        Assert.Equal(new object?[] { "A", "B", "C", "D", "E" }, Of(await PageAsync(Customers(WithSpend, """, "sorts": [{ "output": "spend" }] """)), "name"));

        // How many there are in all is of the customers the filter leaves.
        var filtered = Customers(WithSpend, """, "filter": "greater-than-or-equals(spend, 10)", "sorts": [{ "output": "spend", "direction": "descending" }] """);
        var first = await OneAsync(filtered, 0);
        Assert.Equal(("C", 3L, true), (first.Rows[0].Values["name"], first.Total, first.HasMore));
        Assert.Equal(("B", 3L, false), ((await OneAsync(filtered, 2)).Rows[0].Values["name"], (await OneAsync(filtered, 2)).Total, (await OneAsync(filtered, 2)).HasMore));
        Assert.Empty((await OneAsync(filtered, 3)).Rows);

        AssertStatement("customers-by-spend", await StatementAsync(shop.Names, filtered, null, null));
    }

    // A rank

    /// <summary>The customers told apart by the quarter their spend falls in, each row with how many there are, opening into its customers.</summary>
    private static string Bands(string rest = "") =>
        $$"""
        {
          "root": {
            "id": "bands", "kind": "aggregate", "source": { "universalOf": "customer" },
            "segments": [{ "id": "band", "segment": "spend-band" }],
            "attributes": [{ "id": "customers", "attribute": "customer-count" }],
            "children": [{ "scope": "parentMembers", "node": {
              "id": "customers", "kind": "members", "source": { "universalOf": "customer" },
              "fields": [{ "id": "name", "path": "name" }, { "id": "spend", "path": "spend" }] } }]{{rest}}
          }
        }
        """;

    [Fact]
    public async Task CustomersAreRankedByWhatTheirOrdersComeToAmongTheCustomersThatAreLeft()
    {
        // Eight customers that each spent another amount, from ten to eighty, and one with no order.
        var shop = await SeedAsync(
            customers: Enumerable.Range(1, 9).Select(number => new object?[] { number, $"c{number}" }).ToArray(),
            orders: Enumerable.Range(1, 8).Select(number => new object?[] { 100 + number, "open", 10.00m * number, null, number }).ToArray());

        var bands = await PageAsync(Bands());

        // Four quarters of two, the smallest spend first. The customer with no order has no spend, so it has no
        // rank, takes no place among the others, and is a row of its own, which comes last.
        Assert.True(bands.IsRead, bands.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 2L], [2L, 2L], [3L, 2L], [4L, 2L], [null, 1L]], Shown(bands, "band", "customers"));

        // A quarter opens into its customers, each with the spend it was ranked by, and the row of no rank into the one with none.
        var third = await OpenAsync(Bands(), "customers", [RowAt(bands, 2)], version: bands.Version);
        Assert.True(third.IsRead, third.Failure?.Message);
        Assert.Equal<object?[]>([["c5", 50.00m], ["c6", 60.00m]], Shown(third, "name", "spend"));
        Assert.Equal(new object?[] { 5L, 6L }, third.Rows.Select(row => row.Identity["id"]));
        Assert.Equal<object?[]>([["c9", null]], Shown(await OpenAsync(Bands(), "customers", [RowAt(bands, 4)]), "name", "spend"));
        for (var at = 0; at < bands.Rows.Count; at++)
        {
            Assert.Equal(bands.Rows[at].Values["customers"], (long)(await OpenAsync(Bands(), "customers", [RowAt(bands, at)])).Rows.Count);
        }

        // With the application letting through four of them, they are ranked among those four: one in each quarter.
        var four = Restricted("mine", Apply("less-than", Field("id"), Value(ValueKind.Integer, "5")));
        var restricted = await PageAsync(Bands(), four);
        Assert.True(restricted.IsRead, restricted.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 1L], [2L, 1L], [3L, 1L], [4L, 1L]], Shown(restricted, "band", "customers"));
        Assert.Equal<object?[]>([["c4", 40.00m]], Shown(await OpenAsync(Bands(), "customers", [RowAt(restricted, 3)], four), "name", "spend"));

        // A filter by what they spent does the same: the four that spent more than forty are one in each quarter.
        var large = await PageAsync(Bands(""", "filter": "greater-than(spend, 40)" """));
        Assert.Equal<object?[]>([[1L, 1L], [2L, 1L], [3L, 1L], [4L, 1L]], Shown(large, "band", "customers"));
        Assert.Equal(
            new object?[] { "c5" }, Of(await OpenAsync(Bands(""", "filter": "greater-than(spend, 40)" """), "customers", [RowAt(large, 0)]), "name"));

        // A quarter there is not is no row to open, and neither is the fourth quarter of the four for one who is let through them alone.
        Assert.Equal(QueryPageFailureCode.PathNotFound, (await OpenAsync(Bands(), "customers", [Row("bands", "spend-band", 9L)])).Failure?.Code);

        // What the engine is asked: the orders are taken together for each customer where the customers are ranked,
        // and what a row shows of them is handed on from there.
        AssertStatement("spend-bands", await StatementAsync(shop.Names, Bands(), null, null));
        AssertStatement("customers-under-spend-band", await StatementAsync(shop.Names, Bands(), null, "customers", RowAt(bands, 2)));
    }

    // Who may read, and whether a key holds

    [Fact]
    public async Task TheOrdersOfACustomerAreNotReadWhereTheConsumerMayNotReadThemOrTheirKeyDoesNotHold()
    {
        var shop = await SeedAsync();
        var query = Customers(WithSpend);

        // The consumer may no longer read the orders. Nothing of the page is read, and no customer is given a count of
        // zero in place of what cannot be read.
        await Engine.RunSqlAsync(Controller, Engine.RefuseReadSql(shop.Orders, "abcdw_consumer"));
        var closed = await PageAsync(query);
        Assert.False(closed.IsRead);
        Assert.Empty(closed.Rows);
        Assert.Equal(QueryPageFailureCode.NotBound, closed.Failure?.Code);
        Assert.Equal(
            [(BindingDiagnosticCode.DatasetNotReadable, "$.root.fields[1].path", "entity 'order'"), (BindingDiagnosticCode.DatasetNotReadable, "$.root.fields[2].path", "entity 'order'")],
            closed.Failure!.Diagnostics.Select(told => (told.Code, told.Path, told.Reference)));
        Assert.All(closed.Failure.Diagnostics, told => Assert.DoesNotContain("sale", told.Message));

        // The customers themselves are still read, by a query that asks nothing of their orders.
        Assert.Equal(new object?[] { "Ada", "Grace", "Edsger" }, Of(await PageAsync(Customers("""{ "id": "name", "path": "name" }""")), "name"));

        // Orders in a table the database holds to no key, where one order is there twice: it would be counted twice
        // and added up twice. The key is made sure of with the rows, and nothing is read while it does not hold.
        var kept = Kept();
        var twice = await SeedAsync(orders: [.. kept.Orders, kept.Orders[0]], ordersHaveAKey: false);
        var broken = await PageAsync(query);
        Assert.False(broken.IsRead);
        Assert.Empty(broken.Rows);
        Assert.Equal(QueryPageFailureCode.KeyDoesNotHold, broken.Failure?.Code);
        Assert.Contains("entity 'order'", broken.Failure!.Message);

        // With the order there once, the same table is read, its key still made sure of each time.
        await Engine.RunSqlAsync(Controller, $"DELETE FROM reference.{twice.Orders.Name} WHERE sale_key = 101");
        await InsertAsync(twice.Orders, ["sale_key", "state", "net", "booked", "account_ref"], kept.Orders[0]);
        var mended = await PageAsync(query);
        Assert.True(mended.IsRead, mended.Failure?.Message);
        Assert.Equal<object?[]>([["Ada", 3L, 50.00m], ["Grace", 1L, 5.00m], ["Edsger", 0L, null]], Shown(mended, "name", "orders", "spend"));
    }

    [Fact]
    public async Task ACustomerToldByATextHasTheOrdersThatNameItCharacterForCharacter()
    {
        // Members told by a code, and the visits that name a member by it. Codes differ in a capital and in a space
        // at the end, a visit names no member, and one names a code no member has.
        var member = new Entity
        {
            Id = "member",
            AttributeFields = [new() { Id = "code", Kind = ValueKind.Text }, new() { Id = "name", Kind = ValueKind.Text }],
            KeyFields = ["code"],
        };
        if ((await Semantic.GetAsync()).Model.FindEntity("member") is null)
        {
            await Semantic.SaveAsync(member);
        }

        await Semantic.SaveAsync(new Entity
        {
            Id = "visit",
            AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            RelationFields = [new() { Id = "member", Target = "member" }],
            KeyFields = ["id"],
            UniversalPopulation = new() { AttributeFields = [new() { Id = "visit-count", Kind = ValueKind.Integer, Expression = Apply("count") }] },
        });
        await Semantic.SaveAsync(new Population { Id = "visits", ComprisedOf = "visit" });
        await Semantic.SaveAsync(new Entity
        {
            Id = "member",
            AttributeFields = member.AttributeFields,
            PopulationFields = [new() { Id = "visits", Target = "visits", Relation = "member" }],
            KeyFields = ["code"],
        });

        // The members are in a table the database holds to no key: under a database that takes capitals for the same,
        // such codes could not be a key of it. Their key is made sure of with the rows, character for character.
        var members = new SqlObjectName("reference", Unique("member"));
        var visits = new SqlObjectName("reference", Unique("visit"));
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{members.Name} (code varchar(10) NOT NULL, title varchar(40))");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{visits.Name} (visit_key int NOT NULL PRIMARY KEY, member_ref varchar(10))");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{members.Name} TO abcdw_consumer");
        await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{visits.Name} TO abcdw_consumer");
        await InsertAsync(members, ["code", "title"], ["A1", "first"], ["a1", "second"], ["A1 ", "third"], ["B2", "fourth"]);
        await InsertAsync(visits, ["visit_key", "member_ref"], [1, "A1"], [2, "A1"], [3, "a1"], [4, "A1 "], [5, null], [6, "b2"]);
        await Semantic.SaveAsync(Mapped("member", members, ("code", "code"), ("name", "title")));
        await Semantic.SaveAsync(Mapped("visit", visits, ("id", "visit_key"), ("member", "member_ref")));
        static string Members(string rest = "") =>
            $$"""
            {
              "root": {
                "id": "members", "kind": "members", "source": { "universalOf": "member" },
                "fields": [{ "id": "code", "path": "code" }, { "id": "name", "path": "name" }, { "id": "visits", "path": "visits.visit-count" }],
                "children": [{ "scope": "related", "through": "visits", "node": {
                  "id": "visits", "kind": "members", "source": { "universalOf": "visit" }, "fields": [{ "id": "id", "path": "id" }] } }]{{rest}}
              }
            }
            """;

        var page = await PageAsync(Members());

        // Each member has the visits that name its code as it is written: a capital and a space at the end count,
        // on either engine. The visit of a code no member has, and the one that names none, are visits of nobody.
        Assert.True(page.IsRead, page.Failure?.Message);
        Assert.Equal<object?[]>([["A1", "first", 2L], ["A1 ", "third", 1L], ["B2", "fourth", 0L], ["a1", "second", 1L]], Shown(page, "code", "name", "visits"));

        // Opening a member shows those visits, and a condition on how many there are picks members.
        Assert.Equal(new object?[] { 3L }, Of(await OpenAsync(Members(), "visits", [Row(page, "second", "name")], version: page.Version), "id"));
        Assert.Equal(new object?[] { 4L }, Of(await OpenAsync(Members(), "visits", [Row(page, "third", "name")], version: page.Version), "id"));
        Assert.Equal(new object?[] { "first" }, Of(await PageAsync(Members(""", "filter": "greater-than(visits.visit-count, 1)" """)), "name"));

        AssertStatement("visits-of-members", await StatementAsync([(members.Name, "member"), (visits.Name, "visit")], Members(), null, null));
    }

    // What a page was read from

    [Fact]
    public async Task APageBelowIsRefusedOnceTheOrdersACustomerLeadsToAreOtherOrdersOrAreReadFromElsewhere()
    {
        var shop = await SeedAsync();
        var query = Customers(
            """{ "id": "name", "path": "name" }, { "id": "open", "path": "open-orders.order-count" }, { "id": "spend", "path": "spend" }""",
            """
            , "children": [{ "scope": "related", "through": "open-orders", "node": {
                "id": "open", "kind": "members", "source": { "universalOf": "order" }, "fields": [{ "id": "amount", "path": "amount" }] } }]
            """);

        var customers = await PageAsync(query);
        var ada = Row(customers, "Ada", "name");
        Assert.Equal<object?[]>([["Ada", 2L, 50.00m], ["Grace", 1L, 5.00m], ["Edsger", 0L, null]], Shown(customers, "name", "open", "spend"));
        Assert.Equal(new object?[] { 10.00m, 20.00m }, Of(await OpenAsync(query, "open", [ada], version: customers.Version), "amount"));

        // The open orders become the shipped ones: the definition of the customers is as it was, and what a customer
        // has of its open orders is not. A page asked under a row of the earlier state is refused, and the customers
        // are read again for what holds now.
        await Semantic.SaveAsync(new Population
        {
            Id = "open-orders", ComprisedOf = "order", Condition = Apply("equals", Field("status"), Value(ValueKind.Text, "shipped")),
        });
        Assert.Equal(QueryPageFailureCode.StaleRequest, (await OpenAsync(query, "open", [ada], version: customers.Version)).Failure?.Code);
        var redefined = await PageAsync(query);
        Assert.NotEqual(customers.Version, redefined.Version);
        Assert.Equal<object?[]>([["Ada", 1L, 50.00m], ["Grace", 0L, 5.00m], ["Edsger", 0L, null]], Shown(redefined, "name", "open", "spend"));
        Assert.Equal(new object?[] { 20.00m }, Of(await OpenAsync(query, "open", [ada], version: redefined.Version), "amount"));

        // The amount of an order is read from another column: the same holds, though no definition changed at all.
        await Engine.RunSqlAsync(Controller, $"UPDATE reference.{shop.Orders.Name} SET gross = net * 2");
        await Semantic.SaveAsync(Mapped(
            "order", shop.Orders, ("id", "sale_key"), ("status", "state"), ("amount", "gross"), ("placed-on", "booked"), ("customer", "account_ref")));
        Assert.Equal(QueryPageFailureCode.StaleRequest, (await OpenAsync(query, "open", [ada], version: redefined.Version)).Failure?.Code);
        var remapped = await PageAsync(query);
        Assert.NotEqual(redefined.Version, remapped.Version);
        Assert.Equal<object?[]>([["Ada", 1L, 100.00m], ["Grace", 0L, 10.00m], ["Edsger", 0L, null]], Shown(remapped, "name", "open", "spend"));

        // What would be worked out from itself is not saved: an order's share as its customer's spend, added up as
        // what all orders come to, which is what the spend of a customer is.
        var round = await Assert.ThrowsAsync<ArgumentException>(() => Semantic.SaveAsync(new Entity
        {
            Id = "order",
            AttributeFields = [.. Order.AttributeFields, new() { Id = "share", Kind = ValueKind.Number, Expression = Field("customer", "spend") }],
            RelationFields = Order.RelationFields,
            KeyFields = Order.KeyFields,
            UniversalPopulation = new()
            {
                SegmentFields = Order.UniversalPopulation!.SegmentFields,
                AttributeFields =
                [
                    .. Order.UniversalPopulation.AttributeFields.Where(attribute => attribute.Id != "total-amount"),
                    new() { Id = "total-amount", Kind = ValueKind.Number, Expression = Apply("sum", Field("share")) },
                ],
            },
        }));
        Assert.StartsWith("Nothing can be worked out from itself: ", round.Message);
        Assert.True((await PageAsync(query)).IsRead);
    }
}
