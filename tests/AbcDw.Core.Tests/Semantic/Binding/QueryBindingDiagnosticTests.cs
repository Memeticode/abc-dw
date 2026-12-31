using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.Binding.BindingFixture;

namespace AbcDw.Core.Tests.Semantic.Binding;

/// <summary>
/// What keeps a rightly asked query from being read: each thing in the way is told with a
/// code, where it is asked for, what of the semantic layer it is about, and what to do.
/// </summary>
public sealed class QueryBindingDiagnosticTests
{
    private static readonly string HotLeads = QueryFixtures.Read("hot-leads.query.json");

    private static IReadOnlyList<BindingDiagnostic> Told(string json, SemanticLayer? layer = null, BindingCatalog? catalog = null)
    {
        var binding = QueryFixtures.Parse(json).Bind(layer ?? Layer(), catalog ?? Catalog());
        Assert.True(binding.Description.IsValid);
        Assert.Null(binding.Plan);
        Assert.False(binding.IsBound);
        Assert.NotEmpty(binding.Diagnostics);
        return binding.Diagnostics;
    }

    private static (string Code, string Path, string? Node, string Reference)[] Briefly(IEnumerable<BindingDiagnostic> told) =>
        told.Select(each => (each.Code, each.Path, each.Node, each.Reference)).ToArray();

    private static CatalogRelation CallsWith(params (string Name, SqlDataKind Kind, bool IsNullable)[] columns) =>
        Relation("warehouse", "fact_contact", CatalogRelationKind.Transformation, ["contact_key"], columns);

    // A field an expression works out

    [Fact]
    public void WhatIsInTheWayOfWhatAnExpressionReadsIsInTheWayOfTheFieldItWorksOut()
    {
        var worked = CallFixture.PlainCalls with
        {
            EntityAttributeFields =
            [
                .. CallFixture.PlainCalls.EntityAttributeFields,
                new()
                {
                    Id = "minutes",
                    Kind = ValueKind.Number,
                    Expression = CallFixture.Apply("divide", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60")),
                },
                new() { Id = "is-long", Kind = ValueKind.Boolean, Expression = CallFixture.Apply("greater-than", CallFixture.Field("minutes"), CallFixture.Value(ValueKind.Integer, "1")) },
                new() { Id = "is-status", Kind = ValueKind.Boolean, Expression = CallFixture.Apply("starts-with", CallFixture.Field("status"), CallFixture.Field("status")) },
            ],
        };
        var model = new SemanticModel { Populations = [CallFixture.People, worked] };
        model.Check();
        const string asked =
            """{"root":{"id":"calls","kind":"members","source":{"population":"calls"},"fields":[{"id":"minutes","path":"minutes"},{"id":"long","path":"is-long"}]}}""";

        // With the duration read from a column, both fields are read: neither has a column, and neither needs one.
        Assert.True(QueryFixtures.Parse(asked).Bind(Layer(model), Catalog()).IsBound);

        // With the duration read from nowhere, each field that is worked out from it says so where it is asked for:
        // the minutes, and whether a call is long, which reads the minutes.
        var unmapped = Told(
            asked, Layer(model, Mapped("calls", "warehouse", "fact_contact", ("id", "contact_key"), ("status", "outcome"), ("person", "callee_ref")), PersonMapping));
        Assert.Equal(
            [
                (BindingDiagnosticCode.FieldNotMapped, "$.root.fields[0].path", "calls", "field 'duration' of entity 'call'"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.fields[1].path", "calls", "field 'duration' of entity 'call'"),
            ],
            Briefly(unmapped));

        // What a query does not work out is told as the field's, in its own words.
        var told = Assert.Single(Told(
            """{"root":{"id":"calls","kind":"members","source":{"population":"calls"},"fields":[{"id":"asked","path":"is-status"}]}}""", Layer(model)));
        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "calls", "field 'is-status' of entity 'call'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'is-status' of entity 'call' searches a text for another that is not stated. A query searches only for a text " +
            "that is written out yet.",
            told.Message);
    }

    // Mappings

    [Fact]
    public void APopulationWithNoMappingIsInTheWayWhereItIsFirstRead()
    {
        // The calls are mapped and the people are not: the name of the person cannot be read.
        var noPeople = Told(HotLeads, Layer(null, CallMapping));
        Assert.Equal([(BindingDiagnosticCode.PopulationNotMapped, "$.root.fields[1].path", "hot-leads", "population 'people'")], Briefly(noPeople));
        Assert.Equal("Population 'people' has no mapping, so its entities cannot be read. Map the population to a dataset.", noPeople[0].Message);
        Assert.Null(noPeople[0].Physical);

        // The calls themselves are not mapped: nothing of the node can be read.
        Assert.Equal(
            [(BindingDiagnosticCode.PopulationNotMapped, "$.root.source", "hot-leads", "population 'calls'")],
            Briefly(Told(HotLeads, Layer(null, PersonMapping))));
    }

    [Fact]
    public void AFieldTheMappingLeavesOutIsInTheWayOfWhateverReadsIt()
    {
        // The status is read by the filter of the node, which says which calls are hot leads, and by nothing the node shows.
        var noStatus = Told(HotLeads, Layer(null, Mapped("calls", "warehouse", "fact_contact", ("id", "contact_key"), ("person", "callee_ref")), PersonMapping));

        var told = Assert.Single(noStatus);
        Assert.Equal(
            (BindingDiagnosticCode.FieldNotMapped, "$.root.filter", "hot-leads", "field 'status' of entity 'call'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'status' of entity 'call' is not read from the dataset of population 'calls'. Add the field to the mapping of the population.",
            told.Message);
    }

    // The data as it is now

    [Fact]
    public void AColumnThatIsGoneOrHoldsAnotherKindOfDataIsInTheWay()
    {
        var gone = Told(HotLeads, catalog: Catalog(CallsWith(("contact_key", SqlDataKind.Int64, false), ("callee_ref", SqlDataKind.Int32, true)), People));
        var column = Assert.Single(gone);
        Assert.Equal(
            (BindingDiagnosticCode.ColumnMissing, "$.root.filter", "hot-leads", "field 'status' of entity 'call'"),
            (column.Code, column.Path, column.Node, column.Reference));
        Assert.Equal(
            "The column that field 'status' of entity 'call' is read from is not in the dataset of population 'calls' as it is " +
            "now. Map the field to a column the dataset has.",
            column.Message);
        Assert.Equal("warehouse.fact_contact.outcome", column.Physical);

        // The key came to hold text since the population was mapped, and the name a date. Each is told where it is asked for:
        // the key as what tells the rows apart, and again as the field that is shown.
        var retyped = Told(
            HotLeads,
            catalog: Catalog(
                CallsWith(("contact_key", SqlDataKind.String, false), ("outcome", SqlDataKind.String, true), ("callee_ref", SqlDataKind.Int32, true)),
                Relation("crm", "party", CatalogRelationKind.SourceDataset, null, ("party_key", SqlDataKind.Int32, false), ("full_name", SqlDataKind.Date, true))));
        Assert.Equal(
            [
                (BindingDiagnosticCode.IncompatibleColumnType, "$.root.source", "hot-leads", "field 'id' of entity 'call'"),
                (BindingDiagnosticCode.IncompatibleColumnType, "$.root.fields[0].path", "hot-leads", "field 'id' of entity 'call'"),
                (BindingDiagnosticCode.IncompatibleColumnType, "$.root.fields[1].path", "hot-leads", "field 'name' of entity 'person'"),
            ],
            Briefly(retyped));
        Assert.Equal(
            "Field 'id' of entity 'call' is Integer, and the column it is read from holds another kind of data. Map the field to " +
            "a column that holds Integer values, or change what the field is.",
            retyped[0].Message);
        Assert.Equal("warehouse.fact_contact.contact_key holds String", retyped[0].Physical);
    }

    [Fact]
    public void ADatasetAQueryDoesNotReadOrCannotReadIsInTheWay()
    {
        // The calls are mapped to a table that is no dataset, reference, or table of a transformation: the catalog does not have it.
        var unregistered = Told(HotLeads, catalog: Catalog(People));
        Assert.Equal([(BindingDiagnosticCode.DatasetNotEligible, "$.root.source", "hot-leads", "population 'calls'")], Briefly(unregistered));
        Assert.Equal(
            "Population 'calls' is mapped to a dataset that a query does not read. A query reads the tables of transformations, " +
            "the references, and the datasets of data sources, as AbcDw has them registered. Map the population to one of those.",
            unregistered[0].Message);
        Assert.Equal("warehouse.fact_contact", unregistered[0].Physical);

        // The people are in a dataset the role queries are read as cannot read.
        var closed = new CatalogRelation { Name = People.Name, Kind = People.Kind, Columns = People.Columns, IsReadable = false };
        var unreadable = Told(HotLeads, catalog: Catalog(Calls, closed));
        Assert.Equal([(BindingDiagnosticCode.DatasetNotReadable, "$.root.fields[1].path", "hot-leads", "population 'people'")], Briefly(unreadable));
        Assert.Equal(
            "Population 'people' is mapped to a dataset that the role queries are read as cannot read. Give that role leave to " +
            "read it, or map the population to a dataset it can read.",
            unreadable[0].Message);
        Assert.Equal("crm.party", unreadable[0].Physical);

        // Nothing about either says in its message where the data is kept.
        Assert.All(unregistered.Concat(unreadable), told =>
        {
            Assert.DoesNotContain("fact_contact", told.Message);
            Assert.DoesNotContain("party", told.Message);
        });
    }

    [Fact]
    public void ARelationThatNothingHoldsToOneRowForEachKeyAndThatCannotBeCheckedIsInTheWay()
    {
        var unchecked_ = new CatalogRelation { Name = People.Name, Kind = People.Kind, Columns = People.Columns, CanCheckKeys = false };

        var told = Assert.Single(Told(HotLeads, catalog: Catalog(Calls, unchecked_)));

        Assert.Equal(
            (BindingDiagnosticCode.UnprovenKey, "$.root.fields[1].path", "hot-leads", "population 'people'"), (told.Code, told.Path, told.Node, told.Reference));
        Assert.StartsWith("Nothing holds the dataset of population 'people' to one row for each entity, and it cannot be checked", told.Message);
        Assert.Equal("crm.party (party_key)", told.Physical);

        // With a key the database holds it to, the same relation is read.
        var keyed = new CatalogRelation { Name = People.Name, Kind = People.Kind, Columns = People.Columns, Keys = [["party_key"]], CanCheckKeys = false };
        Assert.True(QueryFixtures.Parse(HotLeads).Bind(Layer(), Catalog(Calls, keyed)).IsBound);
    }

    // What a query does not work out yet

    [Fact]
    public void AFieldWithNoExpressionIsNotWorkedOut()
    {
        var model = CallFixture.CallModel(CallFixture.PlainCalls with
        {
            PopulationSegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
            PopulationAttributeFields = [new() { Id = "target", Kind = ValueKind.Integer }, .. CallFixture.Calls.PopulationAttributeFields],
        });

        var told = Told(
            """
            {
              "root": {
                "id": "channels", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "channel" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "target", "attribute": "target" }]
              }
            }
            """,
            Layer(model));

        Assert.Equal(
            [
                (BindingDiagnosticCode.SegmentNotWorkedOut, "$.root.segments[0].segment", "channels", "segment 'channel' of population 'calls'"),
                (BindingDiagnosticCode.AttributeNotWorkedOut, "$.root.attributes[1].attribute", "channels", "attribute 'target' of population 'calls'"),
            ],
            Briefly(told));
        Assert.Equal(
            "Segment 'channel' of population 'calls' has no expression, so nothing tells which value a member " +
            "has for it. Give the segment an expression for a query to group by it.",
            told[0].Message);
        Assert.Equal(
            "Attribute 'target' of population 'calls' has no expression, so nothing says how it is worked out " +
            "from the members. Give the attribute an expression for a query to work it out.",
            told[1].Message);
    }

    [Fact]
    public void AnExpressionAQueryCannotWorkOutFromTheDataYetIsSaidToBeOne()
    {
        var people = CallFixture.People with
        {
            EntityPopulationFields =
            [
                new() { Id = "calls", Target = "calls", Relation = "person" },
                new() { Id = "hot-calls", Target = "calls", Expression = CallFixture.Where("calls", CallFixture.IsHot) },
            ],
        };
        var calls = CallFixture.PlainCalls with
        {
            PopulationAttributeFields =
            [
                .. CallFixture.Calls.PopulationAttributeFields,
                new() { Id = "topics", Kind = ValueKind.Integer, Expression = CallFixture.Members("sum", CallFixture.Apply("count", CallFixture.Field("topics"))) },

                // Outside the sum, 'topics' is the attribute above, and not the list each call has.
                new() { Id = "topics-a-call", Kind = ValueKind.Number, Expression = CallFixture.Apply("divide", CallFixture.Field("topics"), CallFixture.Members("count")) },
                new()
                {
                    Id = "is-busy", Kind = ValueKind.Boolean,
                    Expression = CallFixture.Apply("greater-than", CallFixture.Members("count"), CallFixture.Value(ValueKind.Integer, "100")),
                },
            ],
        };
        var layer = Layer(new SemanticModel { Populations = [people, calls] });
        const string unread =
            "Attribute 'topics' of population 'calls' applies 'count' to what one member has, a list or a " +
            "map. A query cannot work that out from the data yet.";

        // What each member has as a list is not made one of yet. An attribute that is worked out from one that is in
        // the way is in the way too: it is told where it is asked for, and names the one that cannot be read. A
        // condition of how many there are is worked out like anything else.
        var ofCalls = Told(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "population": "calls" },
                "attributes": [
                  { "id": "topics", "attribute": "topics" }, { "id": "busy", "attribute": "is-busy" },
                  { "id": "each", "attribute": "topics-a-call" }
                ]
              }
            }
            """,
            layer);
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.attributes[0].attribute", "calls", "attribute 'topics' of population 'calls'"),
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.attributes[2].attribute", "calls", "attribute 'topics' of population 'calls'"),
            ],
            Briefly(ofCalls));
        Assert.All(ofCalls, told => Assert.Equal(unread, told.Message));

        // What is said of all calls is worked out over the things one member has: the hot calls to a person, shown
        // and compared. What is said by something a query cannot work out is still told, where it is asked for.
        const string ofPeople =
            """
            {
              "root": {
                "id": "people", "kind": "members", "source": { "population": "people" },
                "filter": "greater-than(hot-calls.total-calls, 2)",
                "fields": [{ "id": "name", "path": "name" }, { "id": "hot", "path": "hot-calls.$attribute" }]
              }
            }
            """;
        Assert.True(QueryFixtures.Parse(ofPeople.Replace("$attribute", "total-calls")).Bind(layer, Catalog()).IsBound);
        Assert.True(QueryFixtures.Parse(ofPeople.Replace("$attribute", "is-busy")).Bind(layer, Catalog()).IsBound);
        foreach (var attribute in new[] { "topics", "topics-a-call" })
        {
            var told = Assert.Single(Told(ofPeople.Replace("$attribute", attribute), layer));
            Assert.Equal(
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[1].path", "people", "attribute 'topics' of population 'calls'", unread),
                (told.Code, told.Path, told.Node, told.Reference, told.Message));
        }
    }

    [Fact]
    public void AFieldIsFollowedOnlyToAnEntityThatOneValueTellsApart()
    {
        var line = new Population
        {
            SingularId = "order-line",
            PluralId = "order-lines",
            EntityAttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "line-number", Kind = ValueKind.Integer }],
            KeyFields = ["order-number", "line-number"],
        };
        var shipment = new Population
        {
            SingularId = "shipment",
            PluralId = "shipments",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            EntityRelationFields = [new() { Id = "line", Target = "order-line" }],
            KeyFields = ["id"],
        };
        var layer = Layer(new SemanticModel { Populations = [line, shipment] }, Mapped("shipments", "warehouse", "fact_shipment", ("id", "shipment_key")));
        var catalog = Catalog(Relation("warehouse", "fact_shipment", CatalogRelationKind.Transformation, ["shipment_key"], ("shipment_key", SqlDataKind.Int64, false)));

        var told = Assert.Single(Told(
            """{ "root": { "id": "shipments", "kind": "members", "source": { "population": "shipments" }, "fields": [{ "id": "line", "path": "line.line-number" }] } }""",
            layer, catalog));

        Assert.Equal(
            (BindingDiagnosticCode.CompositeRelationTarget, "$.root.fields[0].path", "shipments", "field 'line' of entity 'shipment'"),
            (told.Code, told.Path, told.Node, told.Reference));
    }

    // The whole of it

    [Fact]
    public void EverythingInTheWayIsToldAtOnceInEveryNode()
    {
        var told = Told(
            QueryFixtures.Read("calls-by-country.query.json"),
            Layer(null, Mapped("calls", "warehouse", "fact_contact", ("id", "contact_key"), ("person", "callee_ref")), PersonMapping),
            Catalog(Calls, Relation("crm", "party", CatalogRelationKind.SourceDataset, null, ("party_key", SqlDataKind.Int32, false), ("nation", SqlDataKind.String, true))));

        // The status is not mapped, which the filters of the measures of the hot leads need in two nodes, and the state and
        // the name of a person are gone. The state is told once, at the segment that needs it, though the calls under a
        // state need it too.
        Assert.Equal(
            [
                (BindingDiagnosticCode.FieldNotMapped, "$.root.calculations[0].measure.filter", "countries"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.calculations[1].divide[0].filter", "countries"),
                (BindingDiagnosticCode.ColumnMissing, "$.root.children[0].node.segments[0].segment", "states"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.children[0].node.calculations[0].measure.filter", "states"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.children[0].node.calculations[1].divide[0].filter", "states"),
                (BindingDiagnosticCode.ColumnMissing, "$.root.children[0].node.children[0].node.fields[1].path", "calls"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.children[0].node.children[0].node.fields[2].path", "calls"),
            ],
            told.Select(each => (each.Code, each.Path, each.Node)));
    }

    [Fact]
    public void AQueryThatIsWrongAsAQueryIsToldAsDescribingItTellsAndNothingIsLookedFor()
    {
        var query = QueryFixtures.Parse(
            """{ "root": { "id": "calls", "kind": "aggregate", "source": { "population": "calls" }, "segments": [{ "id": "label", "segment": "region" }] } }""");

        // No mapping and an empty catalog: none of it is reached.
        var binding = query.Bind(new SemanticLayer { Model = QueryFixtures.Calls }, new BindingCatalog());

        Assert.False(binding.IsBound);
        Assert.Empty(binding.Diagnostics);
        var error = Assert.Single(binding.Description.Errors);
        Assert.Equal((QueryErrorCode.UnknownSegment, "$.root.segments[0].segment", "calls"), (error.Code, error.Path, error.Node));
        Assert.Equal(query.Describe(QueryFixtures.Calls).Errors, binding.Description.Errors);
    }

    // What a population says of the members a row leads to

    private static readonly string CustomerOrders = QueryFixtures.Read("customer-orders.query.json");

    private static string OfCustomers(string rest, string kind = "members") =>
        $$"""{ "root": { "id": "customers", "kind": "{{kind}}", "source": { "population": "customers" }, {{rest}} } }""";

    private static string Field(string path) => OfCustomers($$""" "fields": [{ "id": "asked", "path": "{{path}}" }] """);

    /// <summary>What is in the way of a query of the customers and their orders, with both mapped unless another layer or catalog is given.</summary>
    private static IReadOnlyList<BindingDiagnostic> ToldOfSpending(string json, SemanticLayer? layer = null, BindingCatalog? catalog = null) =>
        Told(json, layer ?? SpendingLayer(), catalog ?? SpendingCatalog());

    private static CatalogRelation SalesWith(params (string Name, SqlDataKind Kind, bool IsNullable)[] columns) =>
        Relation("warehouse", "fact_sale", CatalogRelationKind.Transformation, ["sale_key"], columns);

    [Fact]
    public void WhatIsInTheWayOfTheMembersARowLeadsToIsInTheWayOfWhatIsAskedOfThem()
    {
        (string Code, string Path, string? Node, string Reference)[] InTheWay(BindingCatalog? catalog = null, params PopulationMapping[] mappings) =>
            Briefly(ToldOfSpending(Field("orders.total-amount"), SpendingLayer(null, mappings), catalog));
        const string asked = "$.root.fields[0].path";

        // The orders are not mapped, are mapped to something a query does not read, or to something the role cannot read.
        Assert.Equal([(BindingDiagnosticCode.PopulationNotMapped, asked, "customers", "population 'orders'")], InTheWay(null, CustomerMapping));
        Assert.Equal([(BindingDiagnosticCode.DatasetNotEligible, asked, "customers", "population 'orders'")], InTheWay(SpendingCatalog(Accounts)));
        var closed = new CatalogRelation { Name = Sales.Name, Kind = Sales.Kind, Columns = Sales.Columns, Keys = Sales.Keys, IsReadable = false };
        Assert.Equal([(BindingDiagnosticCode.DatasetNotReadable, asked, "customers", "population 'orders'")], InTheWay(SpendingCatalog(Accounts, closed)));

        // The field by which an order names its customer is not mapped, or its column holds another kind of data than
        // the key of a customer is.
        Assert.Equal(
            [(BindingDiagnosticCode.FieldNotMapped, asked, "customers", "field 'customer' of entity 'order'")],
            InTheWay(null, CustomerMapping, Mapped("orders", "warehouse", "fact_sale", ("id", "sale_key"), ("status", "state_code"), ("amount", "net"))));
        Assert.Equal(
            [(BindingDiagnosticCode.IncompatibleColumnType, asked, "customers", "field 'customer' of entity 'order'")],
            InTheWay(SpendingCatalog(Accounts, SalesWith(("sale_key", SqlDataKind.Int64, false), ("net", SqlDataKind.Decimal, true), ("account_ref", SqlDataKind.String, true)))));

        // The column of what is added up is gone.
        Assert.Equal(
            [(BindingDiagnosticCode.ColumnMissing, asked, "customers", "field 'amount' of entity 'order'")],
            InTheWay(SpendingCatalog(Accounts, SalesWith(("sale_key", SqlDataKind.Int64, false), ("account_ref", SqlDataKind.Int32, true)))));

        // Nothing holds the orders to one row for each, and it cannot be checked as the node is read: an order could be counted twice.
        var unchecked_ = new CatalogRelation { Name = Sales.Name, Kind = CatalogRelationKind.SourceDataset, Columns = Sales.Columns, CanCheckKeys = false };
        var unproven = ToldOfSpending(Field("orders.total-amount"), catalog: SpendingCatalog(Accounts, unchecked_));
        Assert.Equal([(BindingDiagnosticCode.UnprovenKey, asked, "customers", "population 'orders'")], Briefly(unproven));
        Assert.Equal("warehouse.fact_sale (sale_key)", unproven[0].Physical);

        // It is told where it is asked for, each time: in what a row shows, and in the condition that reads it. The
        // customers themselves are not read either: nothing is given as zero, or as nothing, in place of what cannot be read.
        var both = ToldOfSpending(
            OfCustomers(""" "filter": "greater-than(spend, 10)", "fields": [{ "id": "name", "path": "name" }, { "id": "orders", "path": "purchases" }] """),
            SpendingLayer(null, CustomerMapping));
        Assert.Equal(
            [
                (BindingDiagnosticCode.PopulationNotMapped, "$.root.filter", "customers", "population 'orders'"),
                (BindingDiagnosticCode.PopulationNotMapped, "$.root.fields[1].path", "customers", "population 'orders'"),
            ],
            Briefly(both));
        Assert.All(both, told => Assert.Equal("Population 'orders' has no mapping, so its entities cannot be read. Map the population to a dataset.", told.Message));
    }

    [Fact]
    public void WhatIsSaidByNoExpressionIsNotWorkedOutForARowEitherWhateverIsWorkedOutFromIt()
    {
        var model = QueryFixtures.SpendingModel(
            ofAllOrders:
            [
                new() { Id = "target", Kind = ValueKind.Number },
                new()
                {
                    Id = "is-many", Kind = ValueKind.Boolean,
                    Expression = CallFixture.Apply("greater-than", CallFixture.Members("count"), CallFixture.Value(ValueKind.Integer, "100")),
                },
                new() { Id = "short-by", Kind = ValueKind.Number, Expression = CallFixture.Apply("subtract", CallFixture.Field("target"), CallFixture.Field("total-amount")) },
            ]);
        model.Check();

        // A condition of how many there are is worked out for a row like a count. What nothing works out is not, and
        // neither is what is worked out from it: that names the one that has no expression, where it is asked for.
        var told = ToldOfSpending(
            OfCustomers(
                """
                "fields": [
                  { "id": "target", "path": "orders.target" }, { "id": "many", "path": "open-orders.is-many" },
                  { "id": "count", "path": "orders.order-count" }, { "id": "short", "path": "orders.short-by" }
                ]
                """),
            SpendingLayer(model));

        Assert.Equal(
            [
                (BindingDiagnosticCode.AttributeNotWorkedOut, "$.root.fields[0].path", "customers", "attribute 'target' of population 'orders'"),
                (BindingDiagnosticCode.AttributeNotWorkedOut, "$.root.fields[3].path", "customers", "attribute 'target' of population 'orders'"),
            ],
            Briefly(told));
        Assert.All(told, each => Assert.Equal(
            "Attribute 'target' of population 'orders' has no expression, so nothing says how it is worked out " +
            "from the members. Give the attribute an expression for a query to work it out.",
            each.Message));

        // The same where all the orders are asked, in a node of their own.
        Assert.Equal(
            [(BindingDiagnosticCode.AttributeNotWorkedOut, "$.root.attributes[1].attribute", "orders", "attribute 'target' of population 'orders'")],
            Briefly(ToldOfSpending(
                """
                {
                  "root": {
                    "id": "orders", "kind": "aggregate", "source": { "population": "orders" },
                    "attributes": [{ "id": "many", "attribute": "is-many" }, { "id": "short", "attribute": "short-by" }]
                  }
                }
                """,
                SpendingLayer(model))));
    }

    [Fact]
    public void WhatIsInTheWayOfTheMembersOfAnEntityARowLeadsToIsToldWhereTheyAreAsked()
    {
        var spending = QueryFixtures.SpendingModel(
            ofCustomer:
            [
                new() { Id = "double", Kind = ValueKind.Number, Expression = CallFixture.Apply("multiply", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "2")) },
            ],
            ofOrder: [new() { Id = "customer-spend", Kind = ValueKind.Number, Expression = CallFixture.Field("customer", "spend") }]);
        spending.Check();
        const string orders =
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "orders" },
                "fields": [
                  { "id": "count", "path": "customer.orders.order-count" }, { "id": "spend", "path": "customer-spend" },
                  { "id": "double", "path": "customer.double" }
                ]
              }
            }
            """;

        // From an order to its customer, and from there to that customer's orders, is read: by the path, by a field of
        // the order worked out as that way, and by a field of the customer that calculates with it.
        Assert.True(QueryFixtures.Parse(orders).Bind(SpendingLayer(spending), SpendingCatalog()).IsBound);

        // With the customers read from nowhere, there is no customer to have orders: each field says so where it is asked.
        Assert.Equal(
            [
                (BindingDiagnosticCode.PopulationNotMapped, "$.root.fields[0].path", "orders", "population 'customers'"),
                (BindingDiagnosticCode.PopulationNotMapped, "$.root.fields[1].path", "orders", "population 'customers'"),
                (BindingDiagnosticCode.PopulationNotMapped, "$.root.fields[2].path", "orders", "population 'customers'"),
            ],
            Briefly(ToldOfSpending(orders, SpendingLayer(spending, OrderMapping))));

        // With the amount of an order gone, what a customer spent cannot be worked out, and what its orders number can.
        var noAmount = ToldOfSpending(
            orders, SpendingLayer(spending),
            SpendingCatalog(Accounts, SalesWith(("sale_key", SqlDataKind.Int64, false), ("account_ref", SqlDataKind.Int32, true))));
        Assert.Equal(
            [
                (BindingDiagnosticCode.ColumnMissing, "$.root.fields[1].path", "orders", "field 'amount' of entity 'order'"),
                (BindingDiagnosticCode.ColumnMissing, "$.root.fields[2].path", "orders", "field 'amount' of entity 'order'"),
            ],
            Briefly(noAmount));
    }

    [Fact]
    public void ARowThatMoreThanOneValueTellsApartLeadsToNoMembersAQueryReads()
    {
        // A route is told by where it starts and where it ends, and a trip names its route.
        var route = new Population
        {
            SingularId = "route",
            PluralId = "routes",
            EntityAttributeFields = [new() { Id = "from", Kind = ValueKind.Text }, new() { Id = "to", Kind = ValueKind.Text }],
            EntityPopulationFields = [new() { Id = "trips", Target = "trips", Relation = "route" }],
            KeyFields = ["from", "to"],
        };
        var trip = new Population
        {
            SingularId = "trip",
            PluralId = "trips",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            EntityRelationFields = [new() { Id = "route", Target = "route" }],
            KeyFields = ["id"],
            PopulationAttributeFields = [new() { Id = "trip-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") }],
        };
        var model = new SemanticModel { Populations = [route, trip] };
        model.Check();
        var layer = Layer(
            model,
            Mapped("routes", "warehouse", "dim_route", ("from", "origin"), ("to", "destination")),
            Mapped("trips", "warehouse", "fact_trip", ("id", "trip_key"), ("route", "origin")));
        var catalog = Catalog(
            Relation("warehouse", "dim_route", CatalogRelationKind.Transformation, ["origin", "destination"], ("origin", SqlDataKind.String, false), ("destination", SqlDataKind.String, false)),
            Relation("warehouse", "fact_trip", CatalogRelationKind.Transformation, ["trip_key"], ("trip_key", SqlDataKind.Int64, false), ("origin", SqlDataKind.String, true)));
        const string routes = """{ "root": { "id": "routes", "kind": "members", "source": { "population": "routes" }, "fields": [{ "id": "$id", "path": "$path" }] } }""";

        // The routes themselves are read, by both parts of their key.
        Assert.True(QueryFixtures.Parse(routes.Replace("$id", "from").Replace("$path", "from")).Bind(layer, catalog).IsBound);

        // Their trips are not: no one column of a trip tells its route, and the first part of the key is never taken for the whole.
        var told = Assert.Single(Told(routes.Replace("$id", "trips").Replace("$path", "trips.trip-count"), layer, catalog));
        Assert.Equal(
            (BindingDiagnosticCode.CompositeRelationTarget, "$.root.fields[0].path", "routes", "field 'route' of entity 'trip'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'route' of entity 'trip' leads to entity 'route', which more than one field tells apart, or a field that leads to " +
            "another entity does. A query follows a field only to an entity that one value tells apart, for now.",
            told.Message);
    }

    [Fact]
    public void AFieldWorkedOutFromItselfIsToldAndNotFollowedWithoutEnd()
    {
        // A model that was never checked: nothing that is saved holds such fields.
        var round = QueryFixtures.SpendingModel(
            ofCustomer:
            [
                new() { Id = "one", Kind = ValueKind.Text, Expression = CallFixture.Field("other") },
                new() { Id = "other", Kind = ValueKind.Text, Expression = CallFixture.Field("one") },
                new() { Id = "worth", Kind = ValueKind.Number, Expression = CallFixture.Field("orders", "total-worth") },
            ],
            ofOrder: [new() { Id = "worth", Kind = ValueKind.Number, Expression = CallFixture.Field("customer", "worth") }],
            ofAllOrders: [new() { Id = "total-worth", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("worth")) }]);
        Assert.StartsWith("Nothing can be worked out from itself: ", Assert.Throws<ArgumentException>(round.Check).Message);
        var layer = SpendingLayer(round);

        // Two fields that are each the way to the other.
        var told = Assert.Single(ToldOfSpending(OfCustomers(""" "filter": "equals(name, \"Ada\")", "fields": [{ "id": "one", "path": "one" }] """), layer));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root.fields[0].path", "customers", "the path 'one' of entity 'customer'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "The path 'one' cannot be read. Nothing can be worked out from itself: field 'one' of entity 'customer', which reads " +
            "field 'other' of entity 'customer', which reads field 'one' of entity 'customer'. Change the expression of one of them.",
            told.Message);

        // Round by way of the orders: a customer's worth is what its orders come to, and the worth of an order is its
        // customer's. It is followed from the customer to its orders, from each order back to its customer, and ends
        // where what all orders come to is asked a second time.
        var byOrders = Assert.Single(ToldOfSpending(Field("worth"), layer));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root.fields[0].path", "customers", "attribute 'total-worth' of population 'orders'"),
            (byOrders.Code, byOrders.Path, byOrders.Node, byOrders.Reference));
        Assert.Equal(
            "Attribute 'total-worth' of population 'orders' cannot be read. Nothing can be worked out from itself: attribute " +
            "'total-worth' of population 'orders', which reads attribute 'total-worth' of population 'orders'. Change the expression " +
            "of one of them.",
            byOrders.Message);
    }

    [Fact]
    public void AFieldACalculationWorksOutFromItselfIsToldAndNotFollowedWithoutEnd()
    {
        // A model that was never checked: nothing that is saved holds such fields.
        var round = QueryFixtures.SpendingModel(
            ofCustomer:
            [
                new() { Id = "more", Kind = ValueKind.Number, Expression = CallFixture.Apply("add", CallFixture.Field("most"), CallFixture.Value(ValueKind.Integer, "1")) },
                new() { Id = "most", Kind = ValueKind.Number, Expression = CallFixture.Apply("multiply", CallFixture.Field("more"), CallFixture.Value(ValueKind.Integer, "2")) },
                new() { Id = "itself", Kind = ValueKind.Boolean, Expression = CallFixture.Apply("not", CallFixture.Field("itself")) },
                new() { Id = "rank", Kind = ValueKind.Number, Expression = CallFixture.Apply("add", CallFixture.Field("orders", "total-rank"), CallFixture.Value(ValueKind.Integer, "1")) },
            ],
            ofOrder: [new() { Id = "rank", Kind = ValueKind.Number, Expression = CallFixture.Apply("multiply", CallFixture.Field("customer", "rank"), CallFixture.Value(ValueKind.Integer, "2")) }],
            ofAllOrders: [new() { Id = "total-rank", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("rank")) }]);
        Assert.StartsWith("Nothing can be worked out from itself: ", Assert.Throws<ArgumentException>(round.Check).Message);
        var layer = SpendingLayer(round);

        // Two fields that each calculate with the other.
        var told = Assert.Single(ToldOfSpending(Field("more"), layer));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root.fields[0].path", "customers", "field 'more' of entity 'customer'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'more' of entity 'customer' cannot be read. Nothing can be worked out from itself: field 'more' of entity 'customer', " +
            "which reads field 'most' of entity 'customer', which reads field 'more' of entity 'customer'. Change the expression of " +
            "one of them.",
            told.Message);

        // A field that names itself.
        var itself = Assert.Single(ToldOfSpending(Field("itself"), layer));
        Assert.Equal((BindingDiagnosticCode.CircularDefinition, "field 'itself' of entity 'customer'"), (itself.Code, itself.Reference));

        // Round by way of the orders and back through the customer of each: what a customer has is worked out from what
        // its orders come to, and what an order has from its customer's.
        var byOrders = Assert.Single(ToldOfSpending(Field("rank"), layer));
        Assert.Equal(BindingDiagnosticCode.CircularDefinition, byOrders.Code);
        Assert.Contains("Nothing can be worked out from itself: field 'rank' of entity 'customer', which reads attribute 'total-rank' of population 'orders'", byOrders.Message);

        // A thing that leads to another of its own kind is no circle: an order beside the orders of its customer is read.
        var plain = QueryFixtures.SpendingModel(
            ofOrder: [new() { Id = "share", Kind = ValueKind.Number, Expression = CallFixture.Apply("divide", CallFixture.Field("amount"), CallFixture.Field("customer", "spend")) }]);
        plain.Check();
        Assert.True(QueryFixtures.Parse(
                """{ "root": { "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "share", "path": "share" }] } }""")
            .Bind(SpendingLayer(plain), SpendingCatalog()).IsBound);
    }

    [Fact]
    public void AFieldWorkedOutAsAWayThatCannotBeFollowedIsToldWithWhy()
    {
        // A model that was never checked: the population the customers' orders are of is not there. The field is
        // described as what it is declared to be, and what it comes to is found out as it is looked for.
        var model = new SemanticModel { Populations = [QueryFixtures.Spending.Populations[0]] };

        var told = Assert.Single(ToldOfSpending(Field("spend"), SpendingLayer(model)));

        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "customers", "the path 'spend' of entity 'customer'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "The path 'spend' comes to 'orders.total-amount' once the expressions that work its fields out are followed, and that " +
            "cannot be read. The path 'orders.total-amount' cannot be followed: field 'orders' of entity 'customer' leads to " +
            "population 'orders', which the model does not have.",
            told.Message);
    }

    // What a population says, made one of again a level up

    [Fact]
    public void WhatIsInTheWayALevelFurtherDownIsInTheWayOfEverythingWorkedOutFromIt()
    {
        // All customers and each customer: what they spent is worked out from the orders alone, and what they are
        // worth and how many large orders a customer has from the lines of the orders.
        const string asked =
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "customers" },
                "attributes": [{ "id": "spend", "attribute": "total-spend" }, { "id": "worth", "attribute": "total-worth" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "customers", "kind": "members", "source": { "population": "customers" },
                  "fields": [
                    { "id": "name", "path": "name" }, { "id": "spend", "path": "spend" }, { "id": "worth", "path": "worth" },
                    { "id": "large", "path": "large-orders.order-count" }
                  ] } }]
              }
            }
            """;
        IReadOnlyList<BindingDiagnostic> InTheWay(BindingCatalog? catalog = null, params PopulationMapping[] mappings) =>
            Told(asked, LinesLayer(null, mappings), catalog ?? LinesCatalog());
        (string Code, string Path, string? Node, string Reference)[] Each(string code) =>
        [
            (code, "$.root.attributes[1].attribute", "all", "population 'lines'"),
            (code, "$.root.children[0].node.fields[2].path", "customers", "population 'lines'"),
            (code, "$.root.children[0].node.fields[3].path", "customers", "population 'lines'"),
        ];

        // The lines are not mapped: everything that is worked out from them is in the way, each where it is asked
        // for, and what is worked out from the orders alone is not. Nothing of it is read as none.
        var unmapped = InTheWay(null, CustomerMapping, LinedOrderMapping);
        Assert.Equal(Each(BindingDiagnosticCode.PopulationNotMapped), Briefly(unmapped));
        Assert.All(unmapped, told => Assert.Equal("Population 'lines' has no mapping, so its entities cannot be read. Map the population to a dataset.", told.Message));

        // The role queries are read as cannot read them, or they are in something a query does not read at all.
        var closed = new CatalogRelation { Name = SaleItems.Name, Kind = SaleItems.Kind, Columns = SaleItems.Columns, IsReadable = false };
        Assert.Equal(Each(BindingDiagnosticCode.DatasetNotReadable), Briefly(InTheWay(LinesCatalog(Accounts, Sales, closed))));
        Assert.Equal(Each(BindingDiagnosticCode.DatasetNotEligible), Briefly(InTheWay(LinesCatalog(Accounts, Sales))));

        // Nothing holds them to one row for each line, and that cannot be checked as the query is asked: a line
        // could be counted twice, two levels below the customer it would be counted for.
        var unproven = new CatalogRelation { Name = SaleItems.Name, Kind = SaleItems.Kind, Columns = SaleItems.Columns, CanCheckKeys = false };
        Assert.Equal(Each(BindingDiagnosticCode.UnprovenKey), Briefly(InTheWay(LinesCatalog(Accounts, Sales, unproven))));

        // The column by which a line names its order is not mapped: the lines cannot be set against their orders.
        var loose = Mapped("lines", "staging", "sale_item", ("id", "item_key"), ("quantity", "units"), ("value", "item_net"));
        Assert.Equal(
            Each(BindingDiagnosticCode.FieldNotMapped).Select(each => each with { Reference = "field 'order' of entity 'line'" }),
            Briefly(InTheWay(null, CustomerMapping, LinedOrderMapping, loose)));

        // With everything in its place the query is found in the data.
        Assert.True(QueryFixtures.Parse(asked).Bind(LinesLayer(), LinesCatalog()).IsBound);
    }

    /// <summary>
    /// The people of a firm: each names the one they report to, and leads to those who report
    /// to them, and to the leaders among those, by the condition that is given. Nothing that is
    /// saved is defined like the fields a test adds here.
    /// </summary>
    private static (SemanticLayer Layer, BindingCatalog Catalog) Firm(
        IReadOnlyList<EntityAttributeField> ofEmployee, IReadOnlyList<PopulationAttributeField> ofAllEmployees, Expression? leaders = null)
    {
        var model = new SemanticModel
        {
            Populations =
            [
                new()
                {
                    SingularId = "employee",
                    PluralId = "employees",
                    EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, .. ofEmployee],
                    EntityRelationFields = [new() { Id = "manager", Target = "employee" }],
                    EntityPopulationFields =
                    [
                        new() { Id = "reports", Target = "employees", Relation = "manager" },
                        leaders is null
                            ? new() { Id = "leading", Target = "employees", Relation = "manager" }
                            : new() { Id = "leading", Target = "employees", Expression = CallFixture.Where("reports", leaders) },
                    ],
                    KeyFields = ["id"],
                    PopulationAttributeFields = [new() { Id = "head-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") }, .. ofAllEmployees],
                },
            ],
        };
        return (
            Layer(model, Mapped("employees", "hr", "staff", ("id", "staff_no"), ("manager", "boss_no"))),
            Catalog(Relation("hr", "staff", CatalogRelationKind.Reference, ["staff_no"], ("staff_no", SqlDataKind.Int32, false), ("boss_no", SqlDataKind.Int32, true))));
    }

    private static string OfEmployees(string rest, string kind = "members", string source = """{ "population": "employees" }""") =>
        $$"""{ "root": { "id": "people", "kind": "{{kind}}", "source": {{source}}, {{rest}} } }""";

    [Fact]
    public void WhatIsWorkedOutFromItselfByWayOfTheMembersARowLeadsToIsToldAndNotFollowedWithoutEnd()
    {
        // The size of a team is what the teams of those who report to its head come to, which is asked of each of
        // them again, without end. A model that is checked refuses it, and one that never was is not followed.
        var (round, catalog) = Firm(
            [new() { Id = "team", Kind = ValueKind.Integer, Expression = CallFixture.Field("reports", "team-total") }],
            [new() { Id = "team-total", Kind = ValueKind.Integer, Expression = CallFixture.Members("sum", CallFixture.Field("team")) }]);
        Assert.StartsWith("Nothing can be worked out from itself: ", Assert.Throws<ArgumentException>(round.Model.Check).Message);
        const string itself =
            "Attribute 'team-total' of population 'employees' cannot be read. Nothing can be worked out from " +
            "itself: attribute 'team-total' of population 'employees', which reads attribute 'team-total' of " +
            "population 'employees'. Change the expression of one of them.";

        // Asked of each one, by the field that is worked out as the way to it.
        var ofEach = Assert.Single(Told(OfEmployees(""" "fields": [{ "id": "team", "path": "team" }] """), round, catalog));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root.fields[0].path", "people", "attribute 'team-total' of population 'employees'"),
            (ofEach.Code, ofEach.Path, ofEach.Node, ofEach.Reference));
        Assert.Equal(itself, ofEach.Message);

        // Asked of all of them together, as a measure.
        var ofAll = Assert.Single(Told(OfEmployees(""" "attributes": [{ "id": "total", "attribute": "team-total" }] """, kind: "aggregate"), round, catalog));
        Assert.Equal((BindingDiagnosticCode.CircularDefinition, "$.root.attributes[0].attribute", itself), (ofAll.Code, ofAll.Path, ofAll.Message));

        // The leaders someone leads are those who lead a leader: a condition that asks itself of the members each member leads to.
        var (leading, _) = Firm(
            [], [], CallFixture.Apply("greater-than", CallFixture.Field("leading", "head-count"), CallFixture.Value(ValueKind.Integer, "0")));
        Assert.StartsWith("Nothing can be worked out from itself: ", Assert.Throws<ArgumentException>(leading.Model.Check).Message);
        var ofLeaders = Assert.Single(Told(OfEmployees(""" "fields": [{ "id": "leading", "path": "leading.head-count" }] """), leading, catalog));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root.fields[0].path", "people", "field 'leading' of entity 'employee'"),
            (ofLeaders.Code, ofLeaders.Path, ofLeaders.Node, ofLeaders.Reference));
        Assert.Equal(
            "Field 'leading' of entity 'employee' cannot be read. Nothing can be worked out from itself: field 'leading' of entity " +
            "'employee', which reads field 'leading' of entity 'employee'. Change the expression of one of them.",
            ofLeaders.Message);

        // What ends is followed, also where every level is of the same entity: how many report to those who report to
        // someone is a count of people for each of the people who report, added up.
        var (ending, _) = Firm(
            [new() { Id = "direct", Kind = ValueKind.Integer, Expression = CallFixture.Field("reports", "head-count") }],
            [new() { Id = "below", Kind = ValueKind.Integer, Expression = CallFixture.Members("sum", CallFixture.Field("direct")) }]);
        ending.Model.Check();
        var binding = QueryFixtures.Parse(OfEmployees(""" "fields": [{ "id": "direct", "path": "direct" }, { "id": "below", "path": "reports.below" }] """))
            .Bind(ending, catalog);
        Assert.Empty(binding.Diagnostics);
        var reports = Assert.Single(binding.Plan!.Root.Source.Related);
        Assert.Equal(("r1", "r1r1", "hr.staff"), (reports.Alias, Assert.Single(reports.Source.Related).Alias, $"{reports.Source.Relation.Schema}.{reports.Source.Relation.Name}"));
    }
}
