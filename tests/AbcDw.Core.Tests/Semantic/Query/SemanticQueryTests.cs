using System.Text.Json;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Query;

/// <summary>
/// A query described against a model: what its answer will look like, which members each row
/// and each measure is made from, and what is refused. No database is asked.
/// </summary>
public sealed class SemanticQueryTests
{
    private static readonly PopulationRef AllCalls = PopulationRef.Of("calls");

    private static QueryNodeDescription Described(string json, SemanticModel model, QueryContext? context = null)
    {
        var description = QueryFixtures.Parse(json).Describe(model, context);
        Assert.Empty(description.Errors);
        Assert.True(description.IsValid);
        return Assert.IsType<QueryNodeDescription>(description.Root);
    }

    /// <summary>What is wrong with a query, as its text is read or as it is described: the code, the path, and the node of each.</summary>
    private static (string Code, string Path, string? Node)[] Faults(string json, SemanticModel model, QueryContext? context = null)
    {
        var query = SemanticQueryDocument.ReadQuery(json, out var errors);
        if (query is not null)
        {
            var description = query.Describe(model, context);
            Assert.Null(description.Root);
            Assert.False(description.IsValid);
            errors = description.Errors;
        }

        Assert.NotEmpty(errors);
        return errors.Select(error => (error.Code, error.Path, error.Node)).ToArray();
    }

    private static QueryNodeDescription Child(QueryNodeDescription node, string id) =>
        node.Children.Single(child => child.Node.Id == id).Node;

    private static QueryColumn Column(QueryNodeDescription node, string id) => node.Columns.Single(column => column.Id == id);

    /// <summary>The rows members are within, as the node and the segments of each, or the node and nothing for one member.</summary>
    private static string[] Within(QueryMembers members) =>
        members.Within.Select(row => row.IsMember ? $"{row.Node}: the member" : $"{row.Node}: {string.Join("+", row.Segments)}").ToArray();

    // The fixtures

    [Theory]
    [InlineData("calls-by-country")]
    [InlineData("hot-leads")]
    public void AQueryIsReadWrittenAndDescribedAsItsFixturesSay(string name)
    {
        var text = QueryFixtures.Read($"{name}.query.json");

        var query = QueryFixtures.Parse(text);
        var description = query.Describe(QueryFixtures.Calls);

        // Writing what was read gives the text back, character for character.
        Assert.Equal(text, SemanticQueryDocument.Write(query));
        Assert.True(description.IsValid);
        Assert.Equal(QueryFixtures.Read($"{name}.description.json"), SemanticQueryDocument.Write(description));
    }

    [Fact]
    public void TheColumnsOfEachNodeAreOfTheKindsTheModelGives()
    {
        var countries = Described(QueryFixtures.Read("calls-by-country.query.json"), QueryFixtures.Calls);
        var states = Child(countries, "states");
        var calls = Child(states, "calls");

        static (string, ValueKind?, bool)[] Columns(QueryNodeDescription node) =>
            node.Columns.Select(column => (column.Id, column.Kind, column.Nullable)).ToArray();

        // A count is never nothing, a rate is nothing where there is nothing to divide by, and a segment may be empty.
        (string, ValueKind?, bool)[] ofACountry =
        [
            ("label", ValueKind.Text, true), ("calls", ValueKind.Integer, false), ("hot", ValueKind.Integer, false), ("hot-rate", ValueKind.Number, true),
        ];
        Assert.Equal(ofACountry, Columns(countries));
        Assert.Equal([.. ofACountry, ("share-of-parent", ValueKind.Number, true)], Columns(states));

        // Of a member only its own key is known to be filled: the model does not say that any other field is.
        Assert.Equal(
            [("call-id", ValueKind.Integer, false), ("person", ValueKind.Text, true), ("status", ValueKind.Text, true)], Columns(calls));
        Assert.Equal(["id", "person.name", "status"], calls.Columns.Select(column => column.Path));
        Assert.All(countries.Columns.Concat(states.Columns).Concat(calls.Columns), column => Assert.Empty(column.Forms));

        Assert.Equal(
            [(QueryNodeKind.Aggregate, QueryRows.EachCombination), (QueryNodeKind.Aggregate, QueryRows.EachCombination), (QueryNodeKind.Members, QueryRows.EachMember)],
            new[] { countries, states, calls }.Select(node => (node.Kind, node.Rows)));
        Assert.All(new[] { countries, states, calls }, node => Assert.Equal(("call", AllCalls), (node.Entity, node.Source)));
    }

    [Fact]
    public void ARowIsToldFromEveryOtherByTheRowsItIsUnder()
    {
        var countries = Described(QueryFixtures.Read("calls-by-country.query.json"), QueryFixtures.Calls);
        var states = Child(countries, "states");
        var calls = Child(states, "calls");

        // A state is told from another under the same country by its value, and from one of the same name elsewhere by its country.
        Assert.Equal(["countries"], countries.RowPath);
        Assert.Equal(["countries", "states"], states.RowPath);
        Assert.Equal(["countries", "states", "calls"], calls.RowPath);
        Assert.Equal(new QueryIdentity("label", "country", null, ValueKind.Text, null), Assert.Single(countries.Identity));
        Assert.Equal(new QueryIdentity("label", "state", null, ValueKind.Text, null), Assert.Single(states.Identity));

        // A member is told by the key of its entity, never by a name it is shown under or where it stands on a page.
        Assert.Equal(new QueryIdentity("call-id", null, "id", ValueKind.Integer, null), Assert.Single(calls.Identity));
    }

    [Fact]
    public void TheKeyTellsAMemberApartAlsoWhenItIsNotShown()
    {
        var hidden = Described(
            """{ "root": { "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "status", "path": "status" }] } }""",
            QueryFixtures.Calls);

        Assert.Equal(new QueryIdentity(null, null, "id", ValueKind.Integer, null), Assert.Single(hidden.Identity));
        Assert.Equal(["status"], hidden.Columns.Select(column => column.Id));
    }

    // Which members a row and a measure are made from

    [Fact]
    public void TheMembersOfARowAreThoseOfEveryRowItWasOpenedFrom()
    {
        var countries = Described(QueryFixtures.Read("calls-by-country.query.json"), QueryFixtures.Calls);
        var states = Child(countries, "states");
        var calls = Child(states, "calls");

        Assert.Empty(Within(countries.Members));
        Assert.Equal(["countries: country"], Within(states.Members));
        Assert.Equal(["countries: country", "states: state"], Within(calls.Members));
        Assert.All(new[] { countries, states, calls }, node =>
        {
            Assert.Equal("call", node.Members.Entity);
            Assert.Null(node.Members.Start);
            Assert.Empty(node.Members.Context);
            Assert.Empty(node.Members.Filters);
        });
    }

    [Fact]
    public void AMeasureCountsAmongTheMembersOfItsScopeThatItsFilterLetsIn()
    {
        var states = Child(Described(QueryFixtures.Read("calls-by-country.query.json"), QueryFixtures.Calls), "states");

        // The hot leads of a state are counted by what all calls say of themselves, among the calls of that state whose status is hot.
        var hot = Column(states, "hot").Measure!;
        Assert.Equal(("total-calls", QueryMeasureScope.Current), (hot.Attribute, hot.Scope));
        Assert.Equal("equals(status, \"hot\")", ExpressionText.Write(hot.Filter!));
        Assert.Equal((AllCalls, true), (hot.DeclaredBy, hot.IsWorkedOut));
        Assert.Equal(["countries: country", "states: state"], Within(hot.Members));

        // A rate is two counts, each counted where it is said to be: the hot calls of the state over all its calls.
        var rate = Column(states, "hot-rate").Divide!;
        Assert.Equal("equals(status, \"hot\")", ExpressionText.Write(rate[0].Filter!));
        Assert.Null(rate[1].Filter);
        Assert.All(rate, part => Assert.Equal(["countries: country", "states: state"], Within(part.Members)));

        // The share of the row above: the state's calls over the calls of its country.
        var share = Column(states, "share-of-parent").Divide!;
        Assert.Equal([QueryMeasureScope.Current, QueryMeasureScope.Parent], share.Select(part => part.Scope));
        Assert.Equal(["countries: country", "states: state"], Within(share[0].Members));
        Assert.Equal(["countries: country"], Within(share[1].Members));
        Assert.All(share, part => Assert.Null(part.Filter));
    }

    private const string StatesWithSharesOfTheRowAboveAndOfAll =
        """
        {
          "root": {
            "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
            "segments": [{ "id": "label", "segment": "country" }],
            "children": [{
              "scope": "parentMembers",
              "node": {
                "id": "states", "kind": "aggregate", "source": { "population": "calls" },
                "filter": "greater-than(duration, 60)",
                "segments": [{ "id": "label", "segment": "state" }],
                "calculations": [
                  { "id": "of-country", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "parent" }] },
                  { "id": "of-all", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "total" }] }
                ]
              }
            }]
          }
        }
        """;

    private static readonly QueryContext ThisYearAndAnswered = new()
    {
        Restrictions =
        [
            new("answered", "call", CallFixture.Apply("not-equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "missed"))),
        ],
        Filters =
        [
            new("period", "call", CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-01-01"))),
        ],
    };

    [Fact]
    public void TheRowAboveKeepsItsGroupsAndATotalDropsEveryGroupAndKeepsEveryFilter()
    {
        var states = Child(Described(StatesWithSharesOfTheRowAboveAndOfAll, QueryFixtures.Calls, ThisYearAndAnswered), "states");
        var ofCountry = Column(states, "of-country").Divide!;
        var ofAll = Column(states, "of-all").Divide!;

        // What is divided is of the row itself: its country, its state, and the long calls the node filters for.
        Assert.Equal(["countries: country", "states: state"], Within(ofCountry[0].Members));
        Assert.Equal(["states"], ofCountry[0].Members.Filters);

        // The row above has its country, and neither the state nor the filter of the node below it.
        Assert.Equal(["countries: country"], Within(ofCountry[1].Members));
        Assert.Empty(ofCountry[1].Members.Filters);

        // A total drops both groups, and keeps the filter of the node: the long calls there are in all.
        Assert.Empty(Within(ofAll[1].Members));
        Assert.Equal(["states"], ofAll[1].Members.Filters);

        // What narrows the query from outside narrows every one of them, the total too.
        Assert.All(ofCountry.Concat(ofAll), part => Assert.Equal(["answered", "period"], part.Members.Context));
        Assert.Equal(["answered", "period"], states.Members.Context);
    }

    [Fact]
    public void WhatOneChildFiltersIsNothingToItsSibling()
    {
        static QueryNodeDescription With(string filterOfTheFirst) => Described(
            $$"""
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [
                  { "scope": "parentMembers", "node": {
                      "id": "long-calls", "kind": "members", "source": { "population": "calls" }, "filter": "{{filterOfTheFirst}}",
                      "fields": [{ "id": "duration", "path": "duration" }] } },
                  { "scope": "parentMembers", "node": {
                      "id": "short-by-state", "kind": "aggregate", "source": { "population": "calls" },
                      "filter": "less-than(duration, 10)",
                      "segments": [{ "id": "label", "segment": "state" }], "attributes": [{ "id": "calls", "attribute": "total-calls" }] } }
                ]
              }
            }
            """,
            QueryFixtures.Calls);

        var one = With("greater-than(duration, 60)");
        var other = With("greater-than(duration, 600)");

        Assert.Equal(["long-calls"], Child(one, "long-calls").Members.Filters);
        Assert.Equal(["short-by-state"], Child(one, "short-by-state").Members.Filters);

        // Another filter on the first child leaves everything about the second as it was.
        Assert.Equal(
            SemanticQueryDocument.Write(new QueryDescription { Root = Child(one, "short-by-state") }),
            SemanticQueryDocument.Write(new QueryDescription { Root = Child(other, "short-by-state") }));
    }

    [Fact]
    public void WhatIsSaidOfAllCallsIsWorkedOutOverTheOnesTheFilterOfTheNodeLetsIn()
    {
        var hot = Described(
            $$"""
            {
              "root": {
                "id": "hot", "kind": "aggregate", "source": { "population": "calls" }, "filter": "{{CallFixture.IsHotText}}",
                "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "average", "attribute": "average-duration" }]
              }
            }
            """,
            QueryFixtures.Calls);

        // No segments: one row, for all the hot leads, with nothing to tell it from another.
        Assert.Equal(QueryRows.One, hot.Rows);
        Assert.Empty(hot.Identity);
        Assert.Equal(AllCalls, hot.Source);

        // Where the attribute is declared and which members it is worked out over are two things.
        var calls = Column(hot, "calls").Measure!;
        Assert.Equal(AllCalls, calls.DeclaredBy);
        Assert.Equal(["hot"], calls.Members.Filters);
        Assert.Null(calls.Filter);
        Assert.Empty(Within(calls.Members));
        Assert.Equal((ValueKind.Integer, false), (Column(hot, "calls").Kind, Column(hot, "calls").Nullable));

        // An average of no members is nothing, where a count of none is zero.
        Assert.Equal((ValueKind.Number, true), (Column(hot, "average").Kind, Column(hot, "average").Nullable));
    }

    [Fact]
    public void AFieldWithNoExpressionIsDescribedAndSaidNotToBeWorkedOut()
    {
        var withTarget = CallFixture.CallModel(
            CallFixture.PlainCalls with
            {
                PopulationSegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
                PopulationAttributeFields =
                [
                    new() { Id = "target", Kind = ValueKind.Integer },
                    new() { Id = "top-topics", Kind = ValueKind.Text, Forms = [ValueForm.List] },
                ],
            });

        var calls = Described(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "channel", "segment": "channel" }],
                "attributes": [{ "id": "target", "attribute": "target" }, { "id": "topics", "attribute": "top-topics" }]
              }
            }
            """,
            withTarget);

        Assert.False(Column(calls, "channel").Segment!.IsWorkedOut);
        Assert.Equal((AllCalls, false), (Column(calls, "target").Measure!.DeclaredBy, Column(calls, "target").Measure!.IsWorkedOut));
        Assert.True(Column(calls, "target").Nullable);

        // A list is described as a list.
        Assert.Equal(AllCalls, Column(calls, "topics").Measure!.DeclaredBy);
        Assert.Equal(ValueKind.Text, Column(calls, "topics").Kind);
        Assert.Equal([ValueForm.List], Column(calls, "topics").Forms);
    }

    // From one entity to another

    private const string CustomersWithTheirOrders =
        """
        {
          "root": {
            "id": "customers", "kind": "members", "source": { "population": "customers" },
            "fields": [{ "id": "name", "path": "name" }],
            "children": [
              { "scope": "related", "through": "orders", "node": {
                  "id": "orders", "kind": "members", "source": { "population": "orders" },
                  "fields": [{ "id": "amount", "path": "amount" }, { "id": "buyer", "path": "customer" }] } },
              { "scope": "related", "through": "open-orders", "node": {
                  "id": "open-by-status", "kind": "aggregate", "source": { "population": "orders" },
                  "segments": [{ "id": "status", "segment": "status" }],
                  "attributes": [{ "id": "orders", "attribute": "order-count" }],
                  "calculations": [
                    { "id": "share", "divide": [{ "attribute": "total-amount", "scope": "current" }, { "attribute": "total-amount", "scope": "total" }] }
                  ] } }
            ]
          }
        }
        """;

    [Fact]
    public void AChildThatFollowsAFieldStartsFromWhatTheRowLeadsTo()
    {
        var customers = Described(CustomersWithTheirOrders, QueryFixtures.Shop);
        var orders = Child(customers, "orders");
        var open = Child(customers, "open-by-status");

        Assert.Equal((QueryChildScope.Related, "orders"), (customers.Children[0].Scope, customers.Children[0].Through));

        // The orders of a customer: the entities of the population the field leads to, which is the one the child asks.
        Assert.Equal("order", orders.Entity);
        Assert.Equal(new QueryStart("customers", "orders"), orders.Members.Start);
        Assert.Empty(Within(orders.Members));
        Assert.Equal(["customers", "orders"], orders.RowPath);
        Assert.Equal(new QueryIdentity(null, null, "id", ValueKind.Integer, null), Assert.Single(orders.Identity));

        // A field that leads to one thing is shown as that thing, told by its entity's key.
        Assert.Null(Column(orders, "buyer").Kind);
        Assert.Equal(("customer", true), (Column(orders, "buyer").Entity, Column(orders, "buyer").Nullable));

        // Another field leads to some of them: the open orders of the customer, which its expression takes of the orders.
        Assert.Equal((QueryChildScope.Related, "open-orders"), (customers.Children[1].Scope, customers.Children[1].Through));
        Assert.Equal(("order", new QueryStart("customers", "open-orders")), (open.Entity, open.Members.Start));
        Assert.Empty(open.Members.Filters);
    }

    [Fact]
    public void ATotalStopsWhereAFieldWasFollowed()
    {
        var open = Child(Described(CustomersWithTheirOrders, QueryFixtures.Shop), "open-by-status");
        var share = Column(open, "share").Divide!;

        Assert.Equal(["open-by-status: status"], Within(share[0].Members));

        // All the open orders of the customer, before they are told apart by status: not all orders there are.
        Assert.Empty(Within(share[1].Members));
        Assert.Equal(new QueryStart("customers", "open-orders"), share[1].Members.Start);
    }

    [Fact]
    public void AFieldThatLeadsToOneEntityIsFollowedToo()
    {
        var orders = Described(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "orders" }, "filter": "equals(status, \"open\")",
                "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "related", "through": "customer", "node": {
                    "id": "buyer", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }] } }]
              }
            }
            """,
            QueryFixtures.Shop);

        var buyer = Child(orders, "buyer");
        Assert.Equal(new QueryStart("orders", "customer"), buyer.Members.Start);
        Assert.Equal("customer", buyer.Entity);
    }

    [Fact]
    public void WhatNarrowsAQueryFromOutsideDoesNotReachPastAFieldThatWasFollowed()
    {
        var context = new QueryContext
        {
            Filters = [new("named", "customer", CallFixture.Apply("not-equals", CallFixture.Field("name"), CallFixture.Value(ValueKind.Text, "")))],
        };

        var customers = Described(CustomersWithTheirOrders, QueryFixtures.Shop, context);

        // It narrows the customers. Their orders are those of the customers that are left.
        Assert.Equal(["named"], customers.Members.Context);
        Assert.Empty(Child(customers, "orders").Members.Context);
    }

    // What a population says of the members a member leads to

    private static readonly string CustomerOrders = QueryFixtures.Read("customer-orders.query.json");

    private static string OfCustomers(string rest, string source = """{ "population": "customers" }""") =>
        $$"""{ "root": { "id": "customers", "kind": "members", "source": {{source}}, {{rest}} } }""";

    [Fact]
    public void TheCustomersWithWhatTheyHaveOfTheirOrdersAreReadWrittenAndDescribedAsTheirFixturesSay()
    {
        QueryFixtures.Spending.Check();
        var query = QueryFixtures.Parse(CustomerOrders);

        var description = query.Describe(QueryFixtures.Spending);

        Assert.Equal(CustomerOrders, SemanticQueryDocument.Write(query));
        Assert.True(description.IsValid);
        Assert.Equal(QueryFixtures.Read("customer-orders.description.json"), SemanticQueryDocument.Write(description));
    }

    [Fact]
    public void ACountOfWhatAMemberItselfLeadsToIsNeverEmptyByWhicheverWayItIsSaid()
    {
        static Expression Said(string text) => ExpressionText.Read(text);
        static EntityAttributeField Worked(string id, string expression) => new() { Id = id, Kind = ValueKind.Integer, Expression = Said(expression) };
        var customers = OpenOrderFixture.Customers with
        {
            EntityAttributeFields =
            [
                .. OpenOrderFixture.Customers.EntityAttributeFields,
                Worked("read-off", "orders.where(is-overdue).order-count"),
                Worked("named", "order-count"),
                Worked("and-one", "add(orders.count(), 1)"),
            ],
        };
        var orders = OpenOrderFixture.Orders with
        {
            EntityAttributeFields = [.. OpenOrderFixture.Orders.EntityAttributeFields, Worked("of-its-customer", "customer.orders.count()")],
            PopulationAttributeFields =
            [
                .. OpenOrderFixture.Orders.PopulationAttributeFields,
                new() { Id = "how-many", Kind = ValueKind.Integer, Expression = Said("order-count") },
                new() { Id = "open-many", Kind = ValueKind.Integer, Expression = Said("members().open-orders.order-count") },
            ],
        };
        var model = new SemanticModel { Populations = [customers, orders, OpenOrderFixture.Tickets] };
        model.Check();
        static string Members(string population, params string[] paths) =>
            $$"""{ "root": { "id": "asked", "kind": "members", "source": { "population": "{{population}}" }, "fields": [{{string.Join(", ", paths.Select((path, at) => $$"""{ "id": "f{{at}}", "path": "{{path}}" }"""))}}] } }""";
        (string Path, bool Nullable)[] Told(string population, params string[] paths) =>
            Described(Members(population, paths), model).Columns.Select(column => (column.Path!, column.Nullable)).ToArray();

        // How many orders a customer has is a number for every customer, zero for one with none: counted where it
        // stands, of all its orders or of those a condition or a subset takes, read off them as what their population
        // says, by the way through the field, through a field worked out from it, and as a field that is the way to
        // such a field.
        Assert.All(
            Told(
                "customers",
                "order-count", "open-count", "urgent-tickets", "read-off", "named", "orders.order-count", "orders.open-orders.order-count",
                "open-orders.order-count", "orders.open-many", "orders.how-many"),
            told => Assert.False(told.Nullable, told.Path));

        // A calculation with a count in it is told as any calculation, and what the orders come to may be nothing.
        Assert.All(Told("customers", "and-one", "spend", "open-rate", "name"), told => Assert.True(told.Nullable, told.Path));

        // Behind a field that leads to one entity there may be no entity to count for: an order with no customer has
        // nothing there, however the count is said.
        Assert.All(
            Told("orders", "customer.order-count", "customer.open-count", "of-its-customer", "customer.orders.order-count"),
            told => Assert.True(told.Nullable, told.Path));

        // What a population says of all its members is a count where it is one, by its own expression, by the name of
        // another that is one, or read off some of the members.
        var all = Described(
            """
            {
              "root": {
                "id": "asked", "kind": "aggregate", "source": { "population": "orders" },
                "attributes": [
                  { "id": "count", "attribute": "order-count" }, { "id": "open", "attribute": "open-count" }, { "id": "named", "attribute": "how-many" },
                  { "id": "read-off", "attribute": "open-many" }, { "id": "rate", "attribute": "open-rate" }, { "id": "total", "attribute": "total-amount" }
                ]
              }
            }
            """,
            model);
        Assert.Equal(
            [("count", false), ("open", false), ("named", false), ("read-off", false), ("rate", true), ("total", true)],
            all.Columns.Select(column => (column.Id, column.Nullable)));
    }

    [Fact]
    public void WhatAPopulationSaysOfTheMembersAMemberLeadsToIsAColumnOfThatMember()
    {
        var customers = Described(CustomerOrders, QueryFixtures.Spending);

        // A row for each customer, told by its key, which no field shows.
        Assert.Equal((QueryRows.EachMember, "customer"), (customers.Rows, customers.Entity));
        Assert.Equal(new QueryIdentity(null, null, "id", ValueKind.Integer, null), Assert.Single(customers.Identity));

        // Each is one value of the kind the population gives it. A count is a number for every customer, zero for one
        // with no order, and a sum may be nothing.
        Assert.Equal(
            [
                ("name", ValueKind.Text, true), ("orders", ValueKind.Integer, false), ("direct", ValueKind.Number, true),
                ("spend", ValueKind.Number, true), ("open-orders", ValueKind.Integer, false), ("open-amount", ValueKind.Number, true),
            ],
            customers.Columns.Select(column => (column.Id, column.Kind!.Value, column.Nullable)));
        Assert.All(customers.Columns, column => Assert.Empty(column.Forms));

        // The way through the field, and the field of the customer that is worked out as that way, come to one thing:
        // the total that all orders declare, over the orders of the customer.
        var direct = Column(customers, "direct").Related!;
        var spend = Column(customers, "spend").Related!;
        Assert.Equal(
            ("orders", "total-amount", PopulationRef.Of("orders"), true),
            (direct.Through, direct.Attribute, direct.DeclaredBy, direct.IsWorkedOut));
        Assert.Equal(
            (direct.Through, direct.Attribute, direct.DeclaredBy, direct.IsWorkedOut),
            (spend.Through, spend.Attribute, spend.DeclaredBy, spend.IsWorkedOut));
        Assert.Equal(("orders.total-amount", "spend"), (Column(customers, "direct").Path, Column(customers, "spend").Path));

        // Its members are the things the field leads to that lead back to the row.
        Assert.All(
            new[] { direct, spend },
            related => Assert.Equal(("order", new QueryStart("customers", "orders")), (related.Members.Entity, related.Members.Start)));

        // Another field leads to some of the entities of the same population, which is other members: what all orders
        // say of themselves, over the open ones of the customer.
        var open = Column(customers, "open-orders").Related!;
        Assert.Equal(("open-orders", "order-count", PopulationRef.Of("orders")), (open.Through, open.Attribute, open.DeclaredBy));
        Assert.Equal(new QueryStart("customers", "open-orders"), open.Members.Start);

        // A field that is read from the customer itself comes to nothing of the kind.
        Assert.Null(Column(customers, "name").Related);
    }

    [Fact]
    public void WhatNarrowsTheMembersOfANodeNarrowsNoneOfTheMembersTheyLeadTo()
    {
        var context = new QueryContext
        {
            Restrictions = [new("without", "customer", CallFixture.Apply("equals", CallFixture.Field("purchases"), CallFixture.Value(ValueKind.Integer, "0")))],
            Filters = [new("named", "customer", CallFixture.Apply("not-equals", CallFixture.Field("name"), CallFixture.Value(ValueKind.Text, "")))],
        };

        var buyers = Described(
            OfCustomers(
                """
                "filter": "greater-than(spend, 10)",
                "fields": [{ "id": "spend", "path": "spend" }, { "id": "purchases", "path": "purchases" }, { "id": "march", "path": "march-orders.total-amount" }],
                "sorts": [{ "output": "spend", "direction": "descending" }]
                """),
            QueryFixtures.Spending,
            context);

        // The customers are the ones the application lets through, that the person and the node filtered to.
        Assert.Equal(["without", "named"], buyers.Members.Context);
        Assert.Equal(["customers"], buyers.Members.Filters);

        // The orders of each are still all its orders: a condition on customers says which customers there are.
        Assert.All(buyers.Columns, column =>
        {
            var members = column.Related!.Members;
            Assert.Empty(members.Context);
            Assert.Empty(members.Filters);
            Assert.Empty(Within(members));
            Assert.Equal(new QueryStart("customers", column.Related.Through), members.Start);
        });
        Assert.Equal(["orders", "orders", "march-orders"], buyers.Columns.Select(column => column.Related!.Through));

        // A field worked out as a count is a number for every customer too, and the rows are ordered by what they show.
        Assert.Equal((ValueKind.Integer, false), (Column(buyers, "purchases").Kind, Column(buyers, "purchases").Nullable));
        Assert.Equal(new QuerySort("spend", QuerySortDirection.Descending), Assert.Single(buyers.Sorts));
    }

    [Fact]
    public void WhatNarrowsAQueryFromOutsideIsAboutItsRootAlsoWhereTheQueryReadsWhatItsMembersLeadTo()
    {
        var open = CallFixture.Apply("equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "open"));

        // A condition on orders is not one on customers, and is not taken for one on the orders a customer leads to:
        // the query is refused, as a restriction and as a filter, and nothing is read wider than was meant.
        var restricted = QueryFixtures.Parse(CustomerOrders).Describe(QueryFixtures.Spending, new() { Restrictions = [new("open", "order", open)] });
        var filtered = QueryFixtures.Parse(CustomerOrders).Describe(QueryFixtures.Spending, new() { Filters = [new("open", "order", open)] });

        Assert.Null(restricted.Root);
        Assert.Null(filtered.Root);
        Assert.Equal((QueryErrorCode.IncompatibleContext, "$context.restrictions[0].entity"), (Assert.Single(restricted.Errors).Code, restricted.Errors[0].Path));
        Assert.Equal((QueryErrorCode.IncompatibleContext, "$context.filters[0].entity"), (Assert.Single(filtered.Errors).Code, filtered.Errors[0].Path));
        Assert.Equal(
            "The restriction 'open' of the context is about entity 'order', and the query starts from entity 'customer'. For now, " +
            "what narrows a query from outside is about the entity its root asks.",
            restricted.Errors[0].Message);
    }

    [Fact]
    public void AWayThroughAFieldThatLeadsToAPopulationEndsAtOneValueThatPopulationSays()
    {
        var query = QueryFixtures.Parse(OfCustomers(
            """
            "fields": [
              { "id": "bare", "path": "orders" }, { "id": "unknown", "path": "orders.margin" }, { "id": "segment", "path": "orders.status" },
              { "id": "past", "path": "orders.order-count.digits" }, { "id": "second", "path": "orders.customer.name" },
              { "id": "ok", "path": "orders.order-count" }
            ]
            """));

        var errors = query.Describe(QueryFixtures.Spending).Errors;

        Assert.Equal(
            Enumerable.Range(0, 5).Select(at => (QueryErrorCode.InvalidPath, $"$.root.fields[{at}].path", "customers")),
            errors.Select(error => (error.Code, error.Path, error.Node!)));
        Assert.Equal(
            [
                "Field 'bare' of node 'customers' cannot be read. The path 'orders' ends at field 'orders' of entity 'customer', which " +
                "leads to a population. Go on to something population 'orders' says of all its members.",
                "Field 'unknown' of node 'customers' cannot be read. The path 'orders.margin' cannot be followed: population " +
                "'orders' has no field 'margin'.",
                "Field 'segment' of node 'customers' cannot be read. The path 'orders.status' cannot be followed: field 'status' of " +
                "population 'orders' is a segment, which each member has, and not something the population " +
                "says of all its members.",
                "Field 'past' of node 'customers' cannot be read. The path 'orders.order-count.digits' goes on after field " +
                "'order-count' of population 'orders'. What a population says of all its members is where " +
                "a path ends.",
                "Field 'second' of node 'customers' cannot be read. 'customer' is a field of each entity of population 'orders', and " +
                "what stands before it gives many of them, so it has no one value there. Go on to something population 'orders' " +
                "says of all its members. Going on from many entities to what each of them leads to is not something an " +
                "expression does yet. (At character 8.)",
            ],
            errors.Select(error => error.Message));
    }

    [Fact]
    public void ARowOpensIntoTheEntitiesAFieldLeadsToByAnExpressionAsIntoThoseOfAnyOtherSuchField()
    {
        // The large orders of a customer are what a condition takes of its orders: a field with an expression in
        // place of a relation field that leads back.
        var customers = QueryFixtures.Spending.Populations[0] with
        {
            EntityPopulationFields =
            [
                .. QueryFixtures.Spending.Populations[0].EntityPopulationFields,
                new() { Id = "large-orders", Target = "orders", Expression = ExpressionText.Read("orders.where(greater-than(amount, 100))") },
            ],
        };
        var model = new SemanticModel { Populations = [customers, QueryFixtures.Spending.Populations[1]] };
        model.Check();
        static string Opening(string source) => OfCustomers(
            $$"""
            "fields": [{ "id": "name", "path": "name" }, { "id": "large", "path": "large-orders.order-count" }],
            "children": [{ "scope": "related", "through": "large-orders", "node": {
              "id": "theirs", "kind": "members", "source": { "population": "{{source}}" }, "fields": [{ "id": "id", "path": "id" }] } }]
            """);

        var description = QueryFixtures.Parse(Opening("orders")).Describe(model);

        // What a customer has of them is one value of the customer, and a row opens into them: orders, from that row.
        Assert.True(description.IsValid);
        var large = description.Root!.Columns[1];
        Assert.Equal(ValueKind.Integer, large.Kind);
        Assert.Equal(("large-orders", "order-count", "order"), (large.Related!.Through, large.Related.Attribute, large.Related.Members.Entity));
        var child = Assert.Single(description.Root.Children);
        Assert.Equal((QueryChildScope.Related, "large-orders"), (child.Scope, child.Through));
        Assert.Equal(("order", new QueryStart("customers", "large-orders")), (child.Node.Members.Entity, child.Node.Members.Start));

        // They are orders and nothing else, so a node that asks the customers there is refused as under any field.
        var error = Assert.Single(QueryFixtures.Parse(Opening("customers")).Describe(model).Errors);
        Assert.Equal((QueryErrorCode.IncompatibleChildSource, "$.root.children[0].node.source", "theirs"), (error.Code, error.Path, error.Node));
        Assert.Equal(
            "Node 'theirs' follows field 'large-orders' of entity 'customer', which leads to entity 'order', and asks population " +
            "'customers', whose entities go by 'customer'.",
            error.Message);
    }

    [Fact]
    public void AFieldThatLeadsToAPopulationTheModelDoesNotHaveIsRefused()
    {
        // A model that was never checked: what is saved never names a population that is not there.
        var model = new SemanticModel { Populations = [QueryFixtures.Spending.Populations[0]] };

        var error = Assert.Single(QueryFixtures.Parse(OfCustomers(""" "fields": [{ "id": "orders", "path": "orders.order-count" }] """)).Describe(model).Errors);

        Assert.Equal((QueryErrorCode.InvalidPath, "$.root.fields[0].path", "customers"), (error.Code, error.Path, error.Node));
        Assert.Equal(
            "Field 'orders' of node 'customers' cannot be read. The path 'orders.order-count' cannot be followed: field 'orders' of " +
            "entity 'customer' leads to population 'orders', which the model does not have.",
            error.Message);
    }

    [Fact]
    public void TheRowsKeptForTheCustomersAreWhatTheirOwnOrdersComeTo()
    {
        using var kept = JsonDocument.Parse(QueryFixtures.Read("customer-orders.rows.json"));
        var customers = kept.RootElement.GetProperty("customers").EnumerateArray()
            .Select(customer => (Id: customer.GetProperty("id").GetInt32(), Name: customer.GetProperty("name").GetString()!))
            .ToArray();
        var orders = kept.RootElement.GetProperty("orders").EnumerateArray()
            .Select(order => (
                Status: order.GetProperty("status").GetString()!,
                Amount: order.GetProperty("amount").GetDecimal(),
                Customer: order.GetProperty("customer").ValueKind is JsonValueKind.Null ? (int?)null : order.GetProperty("customer").GetInt32()))
            .ToArray();
        static decimal? Number(JsonElement row, string name) => row.GetProperty(name).ValueKind is JsonValueKind.Null ? null : row.GetProperty(name).GetDecimal();
        static decimal? Total(IReadOnlyCollection<decimal> amounts) => amounts.Count == 0 ? null : amounts.Sum();

        // A customer in the order of its key: its orders counted and added up, and its open ones. One with no
        // order has a count of zero and no sum, and an order that names no customer is among the orders of none.
        var worked = customers.OrderBy(customer => customer.Id).Select(customer =>
        {
            var own = orders.Where(order => order.Customer == customer.Id).ToArray();
            var open = own.Where(order => order.Status == "open").ToArray();
            return (
                customer.Name, Orders: own.Length, Direct: Total(own.Select(order => order.Amount).ToArray()),
                Open: open.Length, OpenAmount: Total(open.Select(order => order.Amount).ToArray()));
        }).ToArray();
        var rows = kept.RootElement.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(
            worked.Select(row => (row.Name, row.Orders, row.Direct, row.Direct, row.Open, row.OpenAmount)),
            rows.Select(row => (
                row.GetProperty("name").GetString()!, row.GetProperty("orders").GetInt32(), Number(row, "direct"), Number(row, "spend"),
                row.GetProperty("open-orders").GetInt32(), Number(row, "open-amount"))));

        // What is said beside the rows: no order is counted twice, none of no customer at all, and a condition on
        // what a customer has of its orders picks customers.
        Assert.Equal(orders.Count(order => order.Customer is not null), worked.Sum(row => row.Orders));
        Assert.Equal(["Ada"], worked.Where(row => row.Direct > 10).Select(row => row.Name));
        Assert.Equal(["Edsger"], worked.Where(row => row.Orders == 0).Select(row => row.Name));
        Assert.Equal(3, worked.Single(row => row.Name == "Ada").Orders);

        // The rows are of the columns the description gives, by the same IDs.
        Assert.Equal(
            Described(CustomerOrders, QueryFixtures.Spending).Columns.Select(column => column.Id),
            rows[0].EnumerateObject().Select(member => member.Name));
    }

    // What a population says, made one of again a level up

    private static readonly string CustomerOrderLines = QueryFixtures.Read("customer-order-lines.query.json");

    [Fact]
    public void TheCustomersWithTheLinesOfTheirOrdersAreReadWrittenAndDescribedAsTheirFixturesSay()
    {
        QueryFixtures.Lines.Check();
        var query = QueryFixtures.Parse(CustomerOrderLines);

        var description = query.Describe(QueryFixtures.Lines);

        Assert.Equal(CustomerOrderLines, SemanticQueryDocument.Write(query));
        Assert.True(description.IsValid);
        Assert.Equal(QueryFixtures.Read("customer-order-lines.description.json"), SemanticQueryDocument.Write(description));
    }

    [Fact]
    public void WhatIsWorkedOutALevelFurtherDownIsDescribedAsWhatThePopulationSaysOfItsOwnMembers()
    {
        var all = Described(CustomerOrderLines, QueryFixtures.Lines);
        var customers = Child(all, "customers");

        // What all customers come to is a measure like any other: an attribute of all customers, over the customers.
        // That each customer's part of it is worked out from its orders is how the attribute is defined, not what is asked.
        Assert.Equal(QueryRows.One, all.Rows);
        Assert.Equal(
            [
                ("customers", "customer-count", false), ("spend", "total-spend", true), ("average", "average-spend", true),
                ("most", "most-purchases", true), ("worth", "total-worth", true),
            ],
            all.Columns.Select(column => (column.Id, column.Measure!.Attribute, column.Nullable)));
        Assert.All(all.Columns, column => Assert.Equal(("customer", PopulationRef.Of("customers")), (column.Measure!.Members.Entity, column.Measure.DeclaredBy)));

        // What a customer has of its orders is described one level deep: the attribute all orders declare, over the
        // orders the customer leads to. What an order has of its lines is inside that attribute.
        var worth = Column(customers, "worth").Related!;
        var direct = Column(customers, "direct").Related!;
        Assert.Equal(("orders", "total-worth", PopulationRef.Of("orders")), (worth.Through, worth.Attribute, worth.DeclaredBy));
        Assert.Equal((worth.Through, worth.Attribute, worth.DeclaredBy), (direct.Through, direct.Attribute, direct.DeclaredBy));
        Assert.Equal(("order", new QueryStart("customers", "orders")), (worth.Members.Entity, worth.Members.Start));

        // The most lines an order has is nothing for a customer with no order, and a count of orders is never nothing,
        // also where the orders are those a condition on their lines lets in.
        Assert.Equal(
            [
                ("most-lines", ValueKind.Integer, true), ("average-lines", ValueKind.Number, true), ("large-orders", ValueKind.Integer, false),
                ("large-amount", ValueKind.Number, true),
            ],
            customers.Columns.Skip(5).Select(column => (column.Id, column.Kind!.Value, column.Nullable)));
        Assert.Equal(new QueryStart("customers", "large-orders"), Column(customers, "large-orders").Related!.Members.Start);
    }

    [Fact]
    public void TheRowsKeptForTheCustomersAndTheLinesOfTheirOrdersAreWhatEachLevelComesTo()
    {
        using var shop = JsonDocument.Parse(QueryFixtures.Read("customer-orders.rows.json"));
        using var kept = JsonDocument.Parse(QueryFixtures.Read("customer-order-lines.rows.json"));
        static int? Whole(JsonElement of, string name) => of.GetProperty(name).ValueKind is JsonValueKind.Null ? null : of.GetProperty(name).GetInt32();
        static decimal? Number(JsonElement of, string name) => of.GetProperty(name).ValueKind is JsonValueKind.Null ? null : of.GetProperty(name).GetDecimal();
        static decimal? Total(IEnumerable<decimal?> values) => values.Any(value => value is not null) ? values.Sum() : null;
        static decimal? Average(IReadOnlyCollection<decimal> values) => values.Count == 0 ? null : Math.Round(values.Sum() / values.Count, 10);

        var customers = shop.RootElement.GetProperty("customers").EnumerateArray()
            .Select(customer => (Id: customer.GetProperty("id").GetInt32(), Name: customer.GetProperty("name").GetString()!))
            .ToArray();
        var lines = kept.RootElement.GetProperty("lines").EnumerateArray().Select(line => (Order: Whole(line, "order"), Value: Number(line, "value"))).ToArray();

        // The lines of an order, for each order: how many there are, and what they come to.
        var orders = shop.RootElement.GetProperty("orders").EnumerateArray()
            .Select(order =>
            {
                var own = lines.Where(line => line.Order == order.GetProperty("id").GetInt32()).ToArray();
                return (Customer: Whole(order, "customer"), Amount: order.GetProperty("amount").GetDecimal(), Lines: own.Length, Worth: Total(own.Select(line => line.Value)));
            })
            .ToArray();

        // The orders of a customer, for each customer, from what each order has: never from the lines themselves.
        var worked = customers.OrderBy(customer => customer.Id)
            .Select(customer =>
            {
                var own = orders.Where(order => order.Customer == customer.Id).ToArray();
                var large = own.Where(order => order.Lines > 1).ToArray();
                return (
                    customer.Name, Orders: own.Length, Spend: Total(own.Select(order => (decimal?)order.Amount)), Worth: Total(own.Select(order => order.Worth)),
                    MostLines: own.Length == 0 ? (int?)null : own.Max(order => order.Lines), AverageLines: Average(own.Select(order => (decimal)order.Lines).ToArray()),
                    LargeOrders: large.Length, LargeAmount: Total(large.Select(order => (decimal?)order.Amount)));
            })
            .ToArray();
        var rows = kept.RootElement.GetProperty("rows");
        Assert.Equal(
            worked.Select(row => (row.Name, row.Orders, row.Spend, row.Worth, row.Worth, row.MostLines, row.AverageLines, row.LargeOrders, row.LargeAmount)),
            rows.GetProperty("customers").EnumerateArray().Select(row => (
                row.GetProperty("name").GetString()!, row.GetProperty("orders").GetInt32(), Number(row, "spend"), Number(row, "worth"), Number(row, "direct"),
                Whole(row, "most-lines"), Number(row, "average-lines"), row.GetProperty("large-orders").GetInt32(), Number(row, "large-amount"))));

        // All customers, from what each customer has.
        var all = Assert.Single(rows.GetProperty("all").EnumerateArray());
        Assert.Equal(
            (worked.Length, Total(worked.Select(row => row.Spend)), Average(worked.Where(row => row.Spend is not null).Select(row => row.Spend!.Value).ToArray()),
                worked.Max(row => row.Orders), Total(worked.Select(row => row.Worth))),
            (all.GetProperty("customers").GetInt32(), Number(all, "spend"), Number(all, "average"), all.GetProperty("most").GetInt32(), Number(all, "worth")));

        // What is said beside the rows: the grain of each level is kept, and what belongs to no row above is in none.
        var ada = worked.Single(row => row.Name == "Ada");
        Assert.Equal((3, 50.00m, 4), (ada.Orders, ada.Spend, orders.Where(order => order.Customer == 1).Sum(order => order.Lines)));
        Assert.Equal(140.75m, lines.Sum(line => line.Value ?? 0));
        Assert.Equal(34.75m, Number(all, "worth"));
        Assert.Contains(lines, line => line.Order is null);
        Assert.Contains(lines, line => line.Value is null);

        // The rows are of the columns the description gives, by the same IDs, for each node.
        var described = Described(CustomerOrderLines, QueryFixtures.Lines);
        Assert.Equal(described.Columns.Select(column => column.Id), all.EnumerateObject().Select(member => member.Name));
        Assert.Equal(
            Child(described, "customers").Columns.Select(column => column.Id),
            rows.GetProperty("customers")[0].EnumerateObject().Select(member => member.Name));
    }

    // What is refused

    private static string OfCalls(string rest, string kind = "aggregate", string source = """{ "population": "calls" }""") =>
        $$"""{ "root": { "id": "calls", "kind": "{{kind}}", "source": {{source}}, {{rest}} } }""";

    [Fact]
    public void APopulationThatIsNotThereIsRefused()
    {
        Assert.Equal(
            [(QueryErrorCode.UnknownPopulation, "$.root.source", "calls")],
            Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "population": "leads" }"""), QueryFixtures.Calls));

        // A population is asked by its plural ID. The singular ID names one call, and no population.
        Assert.Equal(
            [(QueryErrorCode.UnknownPopulation, "$.root.source", "calls")],
            Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "population": "call" }"""), QueryFixtures.Calls));
        var unknown = Assert.Single(
            QueryFixtures.Parse(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "population": "call" }"""))
                .Describe(QueryFixtures.Calls).Errors);
        Assert.Equal(
            "Node 'calls' cannot ask population 'call'. A reference names population 'call', which the model does not have.",
            unknown.Message);

        // A text that names the population by its entity, as one was named before, is no query.
        Assert.Equal(
            [(QueryErrorCode.InvalidSource, "$.root.source.universalOf", "calls")],
            Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "universalOf": "call" }"""), QueryFixtures.Calls));
    }

    [Fact]
    public void ASegmentOrAnAttributeThePopulationDoesNotHaveIsRefusedWithWhatWasAskedAndOfWhom()
    {
        var query = QueryFixtures.Parse(
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "regions", "kind": "aggregate", "source": { "population": "calls" },
                    "segments": [{ "id": "label", "segment": "region" }, { "id": "calls", "segment": "total-calls" }],
                    "attributes": [{ "id": "longest", "attribute": "longest" }, { "id": "state", "attribute": "state" }] } }]
              }
            }
            """);

        var errors = query.Describe(QueryFixtures.Calls).Errors;

        Assert.Equal(
            [
                new QueryError(
                    QueryErrorCode.UnknownSegment, "$.root.children[0].node.segments[0].segment", "regions",
                    "Node 'regions' asks for segment 'region', which population 'calls' does not have."),
                new QueryError(
                    QueryErrorCode.UnknownSegment, "$.root.children[0].node.segments[1].segment", "regions",
                    "Node 'regions' asks for segment 'total-calls', which population 'calls' does not have. " +
                    "It has an attribute of that ID, which is asked for among the attributes."),
                new QueryError(
                    QueryErrorCode.UnknownAttribute, "$.root.children[0].node.attributes[0].attribute", "regions",
                    "Node 'regions' asks for attribute 'longest', which population 'calls' does not have."),
                new QueryError(
                    QueryErrorCode.UnknownAttribute, "$.root.children[0].node.attributes[1].attribute", "regions",
                    "Node 'regions' asks for attribute 'state', which population 'calls' does not have. It " +
                    "has a segment of that ID, which is asked for among the segments."),
            ],
            errors);
    }

    [Fact]
    public void AFieldOfAMemberThatCannotBeFoundOrHoldsManyIsRefused()
    {
        var faults = Faults(
            OfCalls(
                """
                "fields": [
                  { "id": "region", "path": "person.region" }, { "id": "deep", "path": "status.length" }, { "id": "none", "path": "" },
                  { "id": "gap", "path": "person..name" }, { "id": "topics", "path": "topics" }, { "id": "status", "path": "status" }
                ]
                """,
                kind: "members"),
            QueryFixtures.Calls);

        Assert.Equal(
            [
                (QueryErrorCode.InvalidPath, "$.root.fields[0].path", "calls"),
                (QueryErrorCode.InvalidPath, "$.root.fields[1].path", "calls"),
                (QueryErrorCode.InvalidPath, "$.root.fields[2].path", "calls"),
                (QueryErrorCode.InvalidPath, "$.root.fields[3].path", "calls"),
                (QueryErrorCode.MultiValuedField, "$.root.fields[4].path", "calls"),
            ],
            faults);

        var message = QueryFixtures.Parse(OfCalls(""" "fields": [{ "id": "topics", "path": "topics" }] """, kind: "members"))
            .Describe(QueryFixtures.Calls).Errors[0].Message;
        Assert.Equal(
            "Field 'topics' of node 'calls' is 'topics', which holds List of Text for each member. A row shows one value for " +
            "each field: what a member has many of is asked in a child node.",
            message);
    }

    [Fact]
    public void AnIdNamesOneNodeOfTheQueryAndOneOutputOfANode()
    {
        var faults = Faults(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "attributes": [{ "id": "label", "attribute": "total-calls" }],
                "calculations": [{ "id": "label", "measure": { "attribute": "total-calls" } }, { "id": "Share", "measure": { "attribute": "total-calls" } }],
                "children": [
                  { "scope": "parentMembers", "node": { "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "label", "path": "status" }] } },
                  { "scope": "parentMembers", "node": { "id": "By State", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "label", "path": "status" }] } }
                ]
              }
            }
            """,
            QueryFixtures.Calls);

        // The same output ID in another node is no fault: with the node's ID it names one column.
        Assert.Equal(
            [
                (QueryErrorCode.DuplicateOutputId, "$.root.attributes[0].id", "calls"),
                (QueryErrorCode.DuplicateOutputId, "$.root.calculations[0].id", "calls"),
                (QueryErrorCode.InvalidId, "$.root.calculations[1].id", "calls"),
                (QueryErrorCode.DuplicateNodeId, "$.root.children[0].node.id", "calls"),
                (QueryErrorCode.InvalidId, "$.root.children[1].node.id", "By State"),
            ],
            faults);
    }

    [Fact]
    public void AFilterIsTrueOrFalseForEachMember()
    {
        (string, string, string?)[] With(string filter) =>
            Faults(OfCalls($$""" "filter": "{{filter}}", "attributes": [{ "id": "n", "attribute": "total-calls" }] """), QueryFixtures.Calls);

        Assert.Equal([(QueryErrorCode.FilterNotBoolean, "$.root.filter", "calls")], With("duration"));
        Assert.Equal([(QueryErrorCode.FilterNotBoolean, "$.root.filter", "calls")], With("person"));

        // Nothing of all the members together stands in it: a filter is about one member, where there are no members at hand.
        Assert.Equal([(QueryErrorCode.InvalidFilter, "$.root.filter", "calls")], With("greater-than(members().count(), 10)"));
        Assert.Equal([(QueryErrorCode.InvalidFilter, "$.root.filter", "calls")], With("greater-than(count(), 10)"));
        Assert.Equal(
            "The filter of node 'calls' cannot be read. members() stands for the members a population says something of, in the " +
            "expression of an attribute or of a subset. This expression is about one entity of population 'calls'. (At character 14.)",
            QueryFixtures.Parse(OfCalls(""" "filter": "greater-than(members().count(), 10)", "attributes": [{ "id": "n", "attribute": "total-calls" }] """))
                .Describe(QueryFixtures.Calls).Errors[0].Message);
        Assert.Equal([(QueryErrorCode.InvalidFilter, "$.root.filter", "calls")], With("equals(state, 5)"));
        Assert.Equal([(QueryErrorCode.InvalidFilter, "$.root.filter", "calls")], With("longer-than(duration, 5)"));

        // A filter says which members there are, so it does not rank them. A part of a date it asks as it stands.
        Assert.Equal([(QueryErrorCode.InvalidFilter, "$.root.filter", "calls")], With("equals(decile(duration), 10)"));
        Described(OfCalls(""" "filter": "equals(year(placed-on), 2026)", "attributes": [{ "id": "n", "attribute": "total-calls" }] """), QueryFixtures.Calls);
        Assert.Equal(
            "The filter of node 'calls' ranks each member among the others, and it is what says which members there are. A rank " +
            "is asked for as a segment, which a node tells its members apart by.",
            QueryFixtures.Parse(OfCalls(""" "filter": "equals(decile(duration), 10)", "attributes": [{ "id": "n", "attribute": "total-calls" }] """))
                .Describe(QueryFixtures.Calls).Errors[0].Message);

        var message = QueryFixtures.Parse(OfCalls(""" "filter": "duration", "attributes": [{ "id": "n", "attribute": "total-calls" }] """))
            .Describe(QueryFixtures.Calls).Errors[0].Message;
        Assert.Equal(
            "The filter of node 'calls' must be true or false for each member, and its expression gives Number for each member.",
            message);
    }

    [Fact]
    public void AChildAsksThePopulationItsRowGivesItMembersOf()
    {
        (string, string, string?)[] With(string child) => Faults(
            $$"""
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [{{child}}]
              }
            }
            """,
            QueryFixtures.Calls);
        const string people = """ "node": { "id": "people", "kind": "members", "source": { "population": "people" }, "fields": [{ "id": "name", "path": "name" }] } """;

        Assert.Equal(
            [(QueryErrorCode.IncompatibleChildSource, "$.root.children[0].node.source", "people")],
            With($$"""{ "scope": "parentMembers", {{people}} }"""));
        Assert.Equal(
            "Node 'people' starts from the members of a row of node 'countries', which are of population 'calls', and asks " +
            "population 'people'. To go from one population to another, follow a field, with the scope related.",
            Assert.Single(QueryFixtures.Parse(
                $$"""
                {
                  "root": {
                    "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                    "segments": [{ "id": "label", "segment": "country" }],
                    "children": [{ "scope": "parentMembers", {{people}} }]
                  }
                }
                """).Describe(QueryFixtures.Calls).Errors).Message);

        // From many members at once no field is followed, and the members of a row are not reached through one.
        Assert.Equal(
            [(QueryErrorCode.RelatedFromAggregate, "$.root.children[0].scope", "people")],
            With($$"""{ "scope": "related", "through": "person", {{people}} }"""));
        Assert.Equal(
            [
                (QueryErrorCode.UnexpectedRelationship, "$.root.children[0].through", "people"),
                (QueryErrorCode.IncompatibleChildSource, "$.root.children[0].node.source", "people"),
            ],
            With($$"""{ "scope": "parentMembers", "through": "person", {{people}} }"""));
    }

    [Fact]
    public void AFieldThatIsFollowedIsOneFieldOfTheRowThatLeadsSomewhere()
    {
        (string, string, string?)[] With(string child) => Faults(
            $$"""
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" },
                "fields": [{ "id": "name", "path": "name" }],
                "children": [{{child}}]
              }
            }
            """,
            QueryFixtures.Shop);
        const string orders = """ "node": { "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "amount", "path": "amount" }] } """;

        Assert.Equal([(QueryErrorCode.MissingRelationship, "$.root.children[0].through", "orders")], With($$"""{ "scope": "related", {{orders}} }"""));
        Assert.Equal(
            [(QueryErrorCode.UnknownRelationship, "$.root.children[0].through", "orders")],
            With($$"""{ "scope": "related", "through": "invoices", {{orders}} }"""));
        Assert.Equal(
            [(QueryErrorCode.UnknownRelationship, "$.root.children[0].through", "orders")],
            With($$"""{ "scope": "related", "through": "name", {{orders}} }"""));

        // One field at a time: nothing is joined that the query does not state step by step.
        Assert.Equal(
            [(QueryErrorCode.UnknownRelationship, "$.root.children[0].through", "orders")],
            With($$"""{ "scope": "related", "through": "orders.customer", {{orders}} }"""));

        // What the field leads to is of another population than the child asks.
        const string customersAgain =
            """{ "scope": "related", "through": "orders", "node": { "id": "people", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }] } }""";
        Assert.Equal(
            [(QueryErrorCode.IncompatibleChildSource, "$.root.children[0].node.source", "people")],
            With(customersAgain));

        // Each is told in the words of what it is: one of a row by its singular ID, and what is asked by its plural ID.
        string Told(string child) => Assert.Single(QueryFixtures.Parse(
            $$"""
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" },
                "fields": [{ "id": "name", "path": "name" }],
                "children": [{{child}}]
              }
            }
            """).Describe(QueryFixtures.Shop).Errors).Message;
        Assert.Equal(
            "Node 'people' follows field 'orders' of entity 'customer', which leads to entity 'order', and asks population " +
            "'customers', whose entities go by 'customer'.",
            Told(customersAgain));
        Assert.Equal(
            "Node 'orders' follows field 'name' of entity 'customer', which is a value and leads nowhere. A field that is " +
            "followed leads to one entity, or to many.",
            Told($$"""{ "scope": "related", "through": "name", {{orders}} }"""));
    }

    [Fact]
    public void RowsAreOrderedByWhatTheyShow()
    {
        var faults = Faults(
            OfCalls(
                """
                "segments": [{ "id": "label", "segment": "country" }], "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "sorts": [{ "output": "calls", "direction": "descending" }, { "output": "total-calls" }, { "output": "calls" }, { "output": "label" }]
                """),
            QueryFixtures.Calls);

        Assert.Equal(
            [(QueryErrorCode.InvalidSort, "$.root.sorts[1].output", "calls"), (QueryErrorCode.InvalidSort, "$.root.sorts[2].output", "calls")], faults);

        var sorted = Described(
            OfCalls(
                """
                "segments": [{ "id": "label", "segment": "country" }], "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "sorts": [{ "output": "calls", "direction": "descending" }, { "output": "label" }]
                """),
            QueryFixtures.Calls);
        Assert.Equal(
            [new QuerySort("calls", QuerySortDirection.Descending), new QuerySort("label", QuerySortDirection.Ascending)], sorted.Sorts);
    }

    [Fact]
    public void ADivisionIsOfTwoMeasuresThatAreEachOneNumber()
    {
        var withMore = CallFixture.CallModel(
            CallFixture.PlainCalls with
            {
                PopulationAttributeFields =
                [
                    .. CallFixture.Calls.PopulationAttributeFields,
                    new() { Id = "first-call", Kind = ValueKind.Date, Expression = CallFixture.Members("minimum", CallFixture.Field("placed-on")) },
                    new() { Id = "top-durations", Kind = ValueKind.Number, Forms = [ValueForm.List] },
                ],
            });
        (string, string, string?)[] With(string divide) =>
            Faults(OfCalls($$""" "calculations": [{ "id": "share", "divide": [{{divide}}] }] """), withMore);
        const string calls = """{ "attribute": "total-calls" }""";

        Assert.Equal(
            [(QueryErrorCode.NonNumericDivision, "$.root.calculations[0].divide[1].attribute", "calls")],
            With($$"""{{calls}}, { "attribute": "first-call" }"""));
        Assert.Equal(
            [(QueryErrorCode.NonNumericDivision, "$.root.calculations[0].divide[0].attribute", "calls")],
            With($$"""{ "attribute": "top-durations" }, {{calls}}"""));
        Assert.Equal([(QueryErrorCode.InvalidDivision, "$.root.calculations[0].divide", "calls")], With(calls));
        Assert.Equal([(QueryErrorCode.InvalidDivision, "$.root.calculations[0].divide", "calls")], With($"{calls}, {calls}, {calls}"));

        // An average over a count divides: a number may have a fraction, and what comes of it always may.
        var share = Described(
            OfCalls(""" "calculations": [{ "id": "share", "divide": [{ "attribute": "average-duration" }, { "attribute": "total-calls" }] }] """), withMore);
        Assert.Equal((ValueKind.Number, true), (Column(share, "share").Kind, Column(share, "share").Nullable));
    }

    [Fact]
    public void AMeasureOverTheRowAboveNeedsARowAboveOfTheSamePopulation()
    {
        Assert.Equal(
            [(QueryErrorCode.ParentScopeAtRoot, "$.root.calculations[0].measure.scope", "calls")],
            Faults(OfCalls(""" "calculations": [{ "id": "above", "measure": { "attribute": "total-calls", "scope": "parent" } }] """), QueryFixtures.Calls));

        var acrossAField = Faults(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }],
                "children": [{ "scope": "related", "through": "orders", "node": {
                    "id": "by-status", "kind": "aggregate", "source": { "population": "orders" },
                    "segments": [{ "id": "status", "segment": "status" }],
                    "calculations": [{ "id": "share", "divide": [{ "attribute": "order-count" }, { "attribute": "order-count", "scope": "parent" }] }] } }]
              }
            }
            """,
            QueryFixtures.Shop);
        Assert.Equal(
            [(QueryErrorCode.ParentScopeAcrossRelationship, "$.root.children[0].node.calculations[0].divide[1].scope", "by-status")], acrossAField);
    }

    [Fact]
    public void TheFilterOfAMeasureIsTrueOrFalseForEachMemberOfTheNode()
    {
        (string, string, string?)[] With(string filter) => Faults(
            OfCalls($$""" "calculations": [{ "id": "some", "measure": { "attribute": "total-calls", "filter": "{{filter}}" } }] """), QueryFixtures.Calls);
        const string at = "$.root.calculations[0].measure.filter";

        Assert.Equal([(QueryErrorCode.FilterNotBoolean, at, "calls")], With("duration"));
        Assert.Equal([(QueryErrorCode.InvalidFilter, at, "calls")], With("greater-than(members().count(), 10)"));
        Assert.Equal([(QueryErrorCode.InvalidFilter, at, "calls")], With("equals(state, 5)"));
        Assert.Equal([(QueryErrorCode.InvalidFilter, at, "calls")], With("equals(decile(duration), 10)"));

        // Each measure of a division has its own, and is told where it stands.
        Assert.Equal(
            [(QueryErrorCode.FilterNotBoolean, "$.root.calculations[0].divide[1].filter", "calls")],
            Faults(
                OfCalls(
                    $$""" "calculations": [{ "id": "rate", "divide": [{ "attribute": "total-calls", "filter": "{{CallFixture.IsHotText}}" }, { "attribute": "total-calls", "filter": "status" }] }] """),
                QueryFixtures.Calls));
        Assert.Equal(
            "The filter of a measure of node 'calls' must be true or false for each member, and its expression gives Number for each member.",
            QueryFixtures.Parse(OfCalls(""" "calculations": [{ "id": "some", "measure": { "attribute": "total-calls", "filter": "duration" } }] """))
                .Describe(QueryFixtures.Calls).Errors[0].Message);

        // One that holds is described with the measure, over the scope the measure says.
        var some = Described(
            OfCalls($$""" "segments": [{ "id": "label", "segment": "country" }], "calculations": [{ "id": "some", "measure": { "attribute": "total-calls", "scope": "total", "filter": "{{CallFixture.IsHotText}}" } }] """),
            QueryFixtures.Calls);
        var measure = Column(some, "some").Measure!;
        Assert.Equal((QueryMeasureScope.Total, "equals(status, \"hot\")"), (measure.Scope, ExpressionText.Write(measure.Filter!)));
        Assert.Empty(Within(measure.Members));
    }

    [Fact]
    public void ANodeThatShowsNothingIsRefused()
    {
        Assert.Equal([(QueryErrorCode.NoOutputs, "$.root", "calls")], Faults(OfCalls(""" "sorts": [] """), QueryFixtures.Calls));
        Assert.Equal(
            [(QueryErrorCode.NoOutputs, "$.root.fields", "calls")], Faults(OfCalls(""" "fields": [] """, kind: "members"), QueryFixtures.Calls));

        // Segments alone are something to show: the values there are.
        Described(OfCalls(""" "segments": [{ "id": "label", "segment": "state" }] """), QueryFixtures.Calls);
    }

    [Fact]
    public void WhatNarrowsAQueryFromOutsideIsAboutTheEntityOfItsRootAndIsTrueOrFalse()
    {
        var context = new QueryContext
        {
            Restrictions = [new("period", "person", CallFixture.Apply("equals", CallFixture.Field("country"), CallFixture.Value(ValueKind.Text, "US")))],
            Filters =
            [
                new("period", "call", CallFixture.Field("duration")),
                new("Long Calls", "call", CallFixture.Apply("greater-than", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60"))),
                new("state", "call", CallFixture.Apply("equals", CallFixture.Field("state"), CallFixture.Value(ValueKind.Text, "MA"))),
            ],
        };

        var faults = Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """), QueryFixtures.Calls, context);

        Assert.Equal(
            [
                (QueryErrorCode.IncompatibleContext, "$context.restrictions[0].entity", null),
                (QueryErrorCode.DuplicateContextId, "$context.filters[0].id", null),
                (QueryErrorCode.FilterNotBoolean, "$context.filters[0].condition", null),
                (QueryErrorCode.InvalidId, "$context.filters[1].id", null),
                (QueryErrorCode.InvalidFilter, "$context.filters[2].condition", null),
            ],
            faults);
    }

    [Fact]
    public void EverythingThatIsWrongIsToldAtOnce()
    {
        var query = QueryFixtures.Parse(
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "filter": "status",
                "segments": [{ "id": "label", "segment": "region" }],
                "sorts": [{ "output": "calls" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "leads", "kind": "members", "source": { "population": "leads" }, "fields": [{ "id": "who", "path": "person.name" }],
                    "children": [{ "scope": "parentMembers", "node": {
                        "id": "countries", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "x", "path": "nothing" }] } }] } }]
              }
            }
            """);

        var description = query.Describe(QueryFixtures.Calls);

        // A node whose population is not there is not looked into, and the nodes under it still are.
        Assert.Null(description.Root);
        Assert.Equal(
            [
                (QueryErrorCode.FilterNotBoolean, "$.root.filter"),
                (QueryErrorCode.UnknownSegment, "$.root.segments[0].segment"),
                (QueryErrorCode.InvalidSort, "$.root.sorts[0].output"),
                (QueryErrorCode.UnknownPopulation, "$.root.children[0].node.source"),
                (QueryErrorCode.DuplicateNodeId, "$.root.children[0].node.children[0].node.id"),
                (QueryErrorCode.InvalidPath, "$.root.children[0].node.children[0].node.fields[0].path"),
            ],
            description.Errors.Select(error => (error.Code, error.Path)));
    }

    [Fact]
    public void AQueryBuiltInCodeThatHoldsANodeUnderItselfIsRefusedAndNotWalkedWithoutEnd()
    {
        var children = new List<QueryChild>();
        var calls = new MemberQueryNode { Id = "calls", Source = AllCalls, Fields = [new("status", "status")], Children = children };
        var between = new MemberQueryNode
        {
            Id = "again",
            Source = AllCalls,
            Fields = [new("status", "status")],
            Children = [new() { Scope = QueryChildScope.ParentMembers, Node = calls }],
        };
        children.Add(new() { Scope = QueryChildScope.ParentMembers, Node = between });

        var description = new SemanticQuery { Root = calls }.Describe(QueryFixtures.Calls);

        var error = Assert.Single(description.Errors);
        Assert.Equal(
            (QueryErrorCode.CyclicQuery, "$.root.children[0].node.children[0].node", "calls"), (error.Code, error.Path, error.Node));
        Assert.Equal("Node 'calls' is its own descendant. A query is a tree: a node is asked in one place.", error.Message);
    }

    [Fact]
    public void AQueryBuiltInCodeThatLeavesOutWhatItMustSayIsRefused()
    {
        var query = new SemanticQuery
        {
            Root = new AggregateQueryNode
            {
                Id = "calls",
                Source = AllCalls,
                Calculations = [new() { Id = "none" }, new() { Id = "both", Measure = new("total-calls"), Divide = [] }],
                Children = [new() { Scope = (QueryChildScope)7, Node = new MemberQueryNode { Id = "members", Source = new PopulationRef(), Fields = [new("s", "status")] } }],
            },
        };

        Assert.Equal(
            [
                (QueryErrorCode.EmptyCalculation, "$.root.calculations[0]"),
                (QueryErrorCode.AmbiguousCalculation, "$.root.calculations[1]"),
                (QueryErrorCode.InvalidSource, "$.root.children[0].node.source"),
                (QueryErrorCode.UnknownScope, "$.root.children[0].scope"),
            ],
            query.Describe(QueryFixtures.Calls).Errors.Select(error => (error.Code, error.Path)));
    }

    // The rows a compiler is to give

    [Fact]
    public void TheRowsKeptForTheCompilerToComeAreWhatTheScopesGiveOverTheirCalls()
    {
        using var kept = JsonDocument.Parse(QueryFixtures.Read("calls-by-country.rows.json"));
        var calls = kept.RootElement.GetProperty("calls").EnumerateArray()
            .Select(call => (
                Id: call.GetProperty("id").GetInt32(),
                Country: call.GetProperty("country").GetString()!,
                State: call.GetProperty("state").GetString()!,
                IsHot: call.GetProperty("status").GetString() == "hot"))
            .ToArray();
        static decimal? Over(int divided, int by) => by == 0 ? null : Math.Round((decimal)divided / by, 4);
        static decimal? Number(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.Number ? value.GetDecimal() : null;

        // A country: its calls, the hot leads among them, and the one over the other.
        var countries = calls.GroupBy(call => call.Country).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (group.Key, Calls: group.Count(), Hot: group.Count(call => call.IsHot)))
            .ToArray();
        Assert.Equal(
            countries.Select(country => (country.Key, country.Calls, country.Hot, Over(country.Hot, country.Calls))),
            kept.RootElement.GetProperty("countries").EnumerateArray().Select(row => (
                row.GetProperty("label").GetString()!, row.GetProperty("calls").GetInt32(), row.GetProperty("hot").GetInt32(), Number(row, "hot-rate"))));

        // A state under its country: the same, and its calls over the calls of the row above.
        var states = calls.GroupBy(call => (call.Country, call.State)).OrderBy(group => group.Key.Country, StringComparer.Ordinal).ThenBy(group => group.Key.State, StringComparer.Ordinal)
            .Select(group => (
                group.Key.Country, group.Key.State, Calls: group.Count(), Hot: group.Count(call => call.IsHot),
                OfCountry: calls.Count(call => call.Country == group.Key.Country)))
            .ToArray();
        Assert.Equal(
            states.Select(state => (state.Country, state.State, state.Calls, state.Hot, Over(state.Hot, state.Calls), Over(state.Calls, state.OfCountry))),
            kept.RootElement.GetProperty("states").EnumerateArray().Select(row => (
                row.GetProperty("under").GetString()!, row.GetProperty("label").GetString()!, row.GetProperty("calls").GetInt32(),
                row.GetProperty("hot").GetInt32(), Number(row, "hot-rate"), Number(row, "share-of-parent"))));

        var all = kept.RootElement.GetProperty("all");
        Assert.Equal(
            (calls.Length, calls.Count(call => call.IsHot), Over(calls.Count(call => call.IsHot), calls.Length)),
            (all.GetProperty("calls").GetInt32(), all.GetProperty("hot").GetInt32(), Number(all, "hot-rate")));

        // What is said beside the rows: a total is of what the context leaves, and a state opens into its calls.
        var ofMassachusetts = calls.Where(call => call.State == "MA").ToArray();
        Assert.Equal(0.3m, Over(ofMassachusetts.Length, calls.Length));
        Assert.Equal(0.6m, Over(ofMassachusetts.Length, calls.Count(call => call.Country == "US")));
        Assert.Equal([1, 2, 3], ofMassachusetts.Select(call => call.Id));
        Assert.Null(Over(0, 0));

        // The rows are of the columns the description gives, by the same IDs.
        var described = Described(QueryFixtures.Read("calls-by-country.query.json"), QueryFixtures.Calls);
        Assert.Equal(
            described.Columns.Select(column => column.Id),
            kept.RootElement.GetProperty("countries")[0].EnumerateObject().Select(member => member.Name));
        Assert.Equal(
            Child(described, "states").Columns.Select(column => column.Id),
            kept.RootElement.GetProperty("states")[0].EnumerateObject().Select(member => member.Name).Where(name => name != "under"));
    }
}
