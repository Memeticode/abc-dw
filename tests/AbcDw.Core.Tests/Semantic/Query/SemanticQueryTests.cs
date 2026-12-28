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
    private static readonly PopulationRef AllCalls = PopulationRef.Universal("call");

    private static readonly PopulationRef HotLeads = PopulationRef.Named("hot-leads");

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
            """{ "root": { "id": "calls", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "status", "path": "status" }] } }""",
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
            Assert.Equal([AllCalls], node.Members.Populations);
            Assert.Null(node.Members.Start);
            Assert.Empty(node.Members.Context);
            Assert.Empty(node.Members.Filters);
        });
    }

    [Fact]
    public void AMeasureCountsAmongTheMembersOfItsScopeAndOfThePopulationItNames()
    {
        var states = Child(Described(QueryFixtures.Read("calls-by-country.query.json"), QueryFixtures.Calls), "states");

        // The hot leads of a state are counted by what all calls say of themselves, among the hot leads of that state.
        var hot = Column(states, "hot").Measure!;
        Assert.Equal(("total-calls", QueryMeasureScope.Current, "hot-leads"), (hot.Attribute, hot.Scope, hot.Population));
        Assert.Equal((AllCalls, true), (hot.DeclaredBy, hot.IsWorkedOut));
        Assert.Equal([AllCalls, HotLeads], hot.Members.Populations);
        Assert.Equal(["countries: country", "states: state"], Within(hot.Members));

        // A rate is two counts, each counted where it is said to be.
        var rate = Column(states, "hot-rate").Divide!;
        Assert.Equal([AllCalls, HotLeads], rate[0].Members.Populations);
        Assert.Equal([AllCalls], rate[1].Members.Populations);
        Assert.All(rate, part => Assert.Equal(["countries: country", "states: state"], Within(part.Members)));

        // The share of the row above: the state's calls over the calls of its country.
        var share = Column(states, "share-of-parent").Divide!;
        Assert.Equal([QueryMeasureScope.Current, QueryMeasureScope.Parent], share.Select(part => part.Scope));
        Assert.Equal(["countries: country", "states: state"], Within(share[0].Members));
        Assert.Equal(["countries: country"], Within(share[1].Members));
    }

    private const string StatesWithSharesOfTheRowAboveAndOfAll =
        """
        {
          "root": {
            "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
            "segments": [{ "id": "label", "segment": "country" }],
            "children": [{
              "scope": "parentMembers",
              "node": {
                "id": "states", "kind": "aggregate", "source": { "universalOf": "call" },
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
        Assert.All(ofCountry.Concat(ofAll), part =>
        {
            Assert.Equal(["answered", "period"], part.Members.Context);
            Assert.Equal([AllCalls], part.Members.Populations);
        });
        Assert.Equal(["answered", "period"], states.Members.Context);
    }

    [Fact]
    public void WhatOneChildFiltersIsNothingToItsSibling()
    {
        static QueryNodeDescription With(string filterOfTheFirst) => Described(
            $$"""
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [
                  { "scope": "parentMembers", "node": {
                      "id": "long-calls", "kind": "members", "source": { "universalOf": "call" }, "filter": "{{filterOfTheFirst}}",
                      "fields": [{ "id": "duration", "path": "duration" }] } },
                  { "scope": "parentMembers", "node": {
                      "id": "hot-by-state", "kind": "aggregate", "source": { "population": "hot-leads" },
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
        Assert.Equal(["hot-by-state"], Child(one, "hot-by-state").Members.Filters);
        Assert.Equal([AllCalls, HotLeads], Child(one, "hot-by-state").Members.Populations);
        Assert.Equal([AllCalls], Child(one, "long-calls").Members.Populations);

        // Another filter on the first child leaves everything about the second as it was.
        Assert.Equal(
            SemanticQueryDocument.Write(new QueryDescription { Root = Child(one, "hot-by-state") }),
            SemanticQueryDocument.Write(new QueryDescription { Root = Child(other, "hot-by-state") }));
    }

    [Fact]
    public void AnInheritedAttributeIsDeclaredByAllCallsAndWorkedOutOverThePopulationAsked()
    {
        var hot = Described(
            """
            {
              "root": {
                "id": "hot", "kind": "aggregate", "source": { "population": "hot-leads" },
                "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "average", "attribute": "average-duration" }]
              }
            }
            """,
            QueryFixtures.Calls);

        // No segments: one row, for all the hot leads, with nothing to tell it from another.
        Assert.Equal(QueryRows.One, hot.Rows);
        Assert.Empty(hot.Identity);
        Assert.Equal(HotLeads, hot.Source);

        // Where the attribute is declared and whose members it is worked out over are two things.
        var calls = Column(hot, "calls").Measure!;
        Assert.Equal(AllCalls, calls.DeclaredBy);
        Assert.Equal([HotLeads], calls.Members.Populations);
        Assert.Empty(Within(calls.Members));
        Assert.Equal((ValueKind.Integer, false), (Column(hot, "calls").Kind, Column(hot, "calls").Nullable));

        // An average of no members is nothing, where a count of none is zero.
        Assert.Equal((ValueKind.Number, true), (Column(hot, "average").Kind, Column(hot, "average").Nullable));
    }

    [Fact]
    public void AnAttributeWithNoExpressionIsDescribedAndSaidToBeReadFromAMapping()
    {
        var withTarget = CallFixture.CallModel(
            new UniversalPopulation
            {
                SegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
                AttributeFields = [new() { Id = "target", Kind = ValueKind.Integer }],
            },
            CallFixture.HotLeads(attributeFields: [new() { Id = "top-topics", Kind = ValueKind.Text, Forms = [ValueForm.List] }]));

        var hot = Described(
            """
            {
              "root": {
                "id": "hot", "kind": "aggregate", "source": { "population": "hot-leads" },
                "segments": [{ "id": "channel", "segment": "channel" }],
                "attributes": [{ "id": "target", "attribute": "target" }, { "id": "topics", "attribute": "top-topics" }]
              }
            }
            """,
            withTarget);

        Assert.False(Column(hot, "channel").Segment!.IsWorkedOut);
        Assert.Equal((AllCalls, false), (Column(hot, "target").Measure!.DeclaredBy, Column(hot, "target").Measure!.IsWorkedOut));
        Assert.True(Column(hot, "target").Nullable);

        // What a population declares itself is declared by it, and a list is described as a list.
        Assert.Equal(HotLeads, Column(hot, "topics").Measure!.DeclaredBy);
        Assert.Equal(ValueKind.Text, Column(hot, "topics").Kind);
        Assert.Equal([ValueForm.List], Column(hot, "topics").Forms);
    }

    // From one entity to another

    private const string CustomersWithTheirOrders =
        """
        {
          "root": {
            "id": "customers", "kind": "members", "source": { "universalOf": "customer" },
            "fields": [{ "id": "name", "path": "name" }],
            "children": [
              { "scope": "related", "through": "orders", "node": {
                  "id": "orders", "kind": "members", "source": { "universalOf": "order" },
                  "fields": [{ "id": "amount", "path": "amount" }, { "id": "buyer", "path": "customer" }] } },
              { "scope": "related", "through": "orders", "node": {
                  "id": "open-by-status", "kind": "aggregate", "source": { "population": "open-orders" },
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

        // The orders of a customer: the members of the population the field leads to, and of the one asked.
        Assert.Equal("order", orders.Entity);
        Assert.Equal(new QueryStart("customers", "orders"), orders.Members.Start);
        Assert.Equal([PopulationRef.Named("orders"), PopulationRef.Universal("order")], orders.Members.Populations);
        Assert.Empty(Within(orders.Members));
        Assert.Equal(["customers", "orders"], orders.RowPath);
        Assert.Equal(new QueryIdentity(null, null, "id", ValueKind.Integer, null), Assert.Single(orders.Identity));

        // A field that leads to one thing is shown as that thing, told by its entity's key.
        Assert.Null(Column(orders, "buyer").Kind);
        Assert.Equal(("customer", true), (Column(orders, "buyer").Entity, Column(orders, "buyer").Nullable));

        // A named population narrows them further. All of it holds together.
        Assert.Equal([PopulationRef.Named("orders"), PopulationRef.Named("open-orders")], open.Members.Populations);
        Assert.Equal(new QueryStart("customers", "orders"), open.Members.Start);
    }

    [Fact]
    public void ATotalStopsWhereAFieldWasFollowed()
    {
        var open = Child(Described(CustomersWithTheirOrders, QueryFixtures.Shop), "open-by-status");
        var share = Column(open, "share").Divide!;

        Assert.Equal(["open-by-status: status"], Within(share[0].Members));

        // All the open orders of the customer, before they are told apart by status: not all orders there are.
        Assert.Empty(Within(share[1].Members));
        Assert.Equal(new QueryStart("customers", "orders"), share[1].Members.Start);
        Assert.Equal([PopulationRef.Named("orders"), PopulationRef.Named("open-orders")], share[1].Members.Populations);
    }

    [Fact]
    public void AFieldThatLeadsToOneThingIsFollowedToo()
    {
        var orders = Described(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "open-orders" },
                "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "related", "through": "customer", "node": {
                    "id": "buyer", "kind": "members", "source": { "universalOf": "customer" }, "fields": [{ "id": "name", "path": "name" }] } }]
              }
            }
            """,
            QueryFixtures.Shop);

        var buyer = Child(orders, "buyer");
        Assert.Equal(new QueryStart("orders", "customer"), buyer.Members.Start);
        Assert.Equal([PopulationRef.Universal("customer")], buyer.Members.Populations);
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

    // What is refused

    private static string OfCalls(string rest, string kind = "aggregate", string source = """{ "universalOf": "call" }""") =>
        $$"""{ "root": { "id": "calls", "kind": "{{kind}}", "source": {{source}}, {{rest}} } }""";

    [Fact]
    public void APopulationThatIsNotThereIsRefused()
    {
        Assert.Equal(
            [(QueryErrorCode.UnknownPopulation, "$.root.source", "calls")],
            Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "population": "cold-leads" }"""), QueryFixtures.Calls));
        Assert.Equal(
            [(QueryErrorCode.UnknownPopulation, "$.root.source", "calls")],
            Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "universalOf": "lead" }"""), QueryFixtures.Calls));

        // The ID of a population names no universal population.
        Assert.Equal(
            [(QueryErrorCode.UnknownPopulation, "$.root.source", "calls")],
            Faults(OfCalls(""" "attributes": [{ "id": "n", "attribute": "total-calls" }] """, source: """{ "universalOf": "hot-leads" }"""), QueryFixtures.Calls));
    }

    [Fact]
    public void ASegmentOrAnAttributeThePopulationDoesNotHaveIsRefusedWithWhatWasAskedAndOfWhom()
    {
        var query = QueryFixtures.Parse(
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "regions", "kind": "aggregate", "source": { "population": "hot-leads" },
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
                    "Node 'regions' asks for segment 'region', which population 'hot-leads' does not have."),
                new QueryError(
                    QueryErrorCode.UnknownSegment, "$.root.children[0].node.segments[1].segment", "regions",
                    "Node 'regions' asks for segment 'total-calls', which population 'hot-leads' does not have. It has an " +
                    "attribute of that ID, which is asked for among the attributes."),
                new QueryError(
                    QueryErrorCode.UnknownAttribute, "$.root.children[0].node.attributes[0].attribute", "regions",
                    "Node 'regions' asks for attribute 'longest', which population 'hot-leads' does not have."),
                new QueryError(
                    QueryErrorCode.UnknownAttribute, "$.root.children[0].node.attributes[1].attribute", "regions",
                    "Node 'regions' asks for attribute 'state', which population 'hot-leads' does not have. It has a segment of " +
                    "that ID, which is asked for among the segments."),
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
                "id": "calls", "kind": "aggregate", "source": { "universalOf": "call" },
                "segments": [{ "id": "label", "segment": "country" }],
                "attributes": [{ "id": "label", "attribute": "total-calls" }],
                "calculations": [{ "id": "label", "measure": { "attribute": "total-calls" } }, { "id": "Share", "measure": { "attribute": "total-calls" } }],
                "children": [
                  { "scope": "parentMembers", "node": { "id": "calls", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "label", "path": "status" }] } },
                  { "scope": "parentMembers", "node": { "id": "By State", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "label", "path": "status" }] } }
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
        Assert.Equal([(QueryErrorCode.FilterNotBoolean, "$.root.filter", "calls")], With("greater-than(count(), 10)"));
        Assert.Equal([(QueryErrorCode.FilterNotBoolean, "$.root.filter", "calls")], With("person"));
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
    public void AChildAsksAPopulationOfTheEntityItsRowGivesItMembersOf()
    {
        (string, string, string?)[] With(string child) => Faults(
            $$"""
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [{{child}}]
              }
            }
            """,
            QueryFixtures.Calls);
        const string people = """ "node": { "id": "people", "kind": "members", "source": { "universalOf": "person" }, "fields": [{ "id": "name", "path": "name" }] } """;

        Assert.Equal(
            [(QueryErrorCode.IncompatibleChildSource, "$.root.children[0].node.source", "people")],
            With($$"""{ "scope": "parentMembers", {{people}} }"""));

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
                "id": "customers", "kind": "members", "source": { "universalOf": "customer" },
                "fields": [{ "id": "name", "path": "name" }],
                "children": [{{child}}]
              }
            }
            """,
            QueryFixtures.Shop);
        const string orders = """ "node": { "id": "orders", "kind": "members", "source": { "universalOf": "order" }, "fields": [{ "id": "amount", "path": "amount" }] } """;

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

        // What the field leads to is of another entity than the child asks.
        Assert.Equal(
            [(QueryErrorCode.IncompatibleChildSource, "$.root.children[0].node.source", "people")],
            With("""{ "scope": "related", "through": "orders", "node": { "id": "people", "kind": "members", "source": { "universalOf": "customer" }, "fields": [{ "id": "name", "path": "name" }] } }"""));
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
            new UniversalPopulation
            {
                AttributeFields =
                [
                    .. CallFixture.OfAllCalls.AttributeFields,
                    new() { Id = "first-call", Kind = ValueKind.Date, Expression = CallFixture.Apply("minimum", CallFixture.Field("placed-on")) },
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
    public void AMeasureOverTheRowAboveNeedsARowAboveOfTheSameEntity()
    {
        Assert.Equal(
            [(QueryErrorCode.ParentScopeAtRoot, "$.root.calculations[0].measure.scope", "calls")],
            Faults(OfCalls(""" "calculations": [{ "id": "above", "measure": { "attribute": "total-calls", "scope": "parent" } }] """), QueryFixtures.Calls));

        var acrossAField = Faults(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "universalOf": "customer" }, "fields": [{ "id": "name", "path": "name" }],
                "children": [{ "scope": "related", "through": "orders", "node": {
                    "id": "by-status", "kind": "aggregate", "source": { "universalOf": "order" },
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
    public void AMeasureNamesANamedPopulationOfTheEntityTheNodeAsksAbout()
    {
        (string, string, string?)[] With(string population) => Faults(
            OfCalls($$""" "calculations": [{ "id": "some", "measure": { "attribute": "total-calls", "population": "{{population}}" } }] """),
            new SemanticModel
            {
                Entities = QueryFixtures.Calls.Entities,
                Populations = [.. QueryFixtures.Calls.Populations, new() { Id = "people", ComprisedOf = "person" }],
            });

        Assert.Equal([(QueryErrorCode.UnknownPopulation, "$.root.calculations[0].measure.population", "calls")], With("cold-leads"));
        Assert.Equal([(QueryErrorCode.UnknownPopulation, "$.root.calculations[0].measure.population", "calls")], With("call"));
        Assert.Equal([(QueryErrorCode.IncompatibleMeasurePopulation, "$.root.calculations[0].measure.population", "calls")], With("people"));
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
                "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
                "filter": "status",
                "segments": [{ "id": "label", "segment": "region" }],
                "sorts": [{ "output": "calls" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "leads", "kind": "members", "source": { "population": "cold-leads" }, "fields": [{ "id": "who", "path": "person.name" }],
                    "children": [{ "scope": "parentMembers", "node": {
                        "id": "countries", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "x", "path": "nothing" }] } }] } }]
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
                Source = new PopulationRef { UniversalOf = "call", Population = "hot-leads" },
                Calculations = [new() { Id = "none" }, new() { Id = "both", Measure = new("total-calls"), Divide = [] }],
                Children = [new() { Scope = (QueryChildScope)7, Node = new MemberQueryNode { Id = "members", Source = new PopulationRef(), Fields = [new("s", "status")] } }],
            },
        };

        Assert.Equal(
            [
                (QueryErrorCode.AmbiguousSource, "$.root.source"),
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
