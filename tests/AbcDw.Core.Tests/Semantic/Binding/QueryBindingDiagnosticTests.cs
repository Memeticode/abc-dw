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

    // What a query cannot work out yet

    [Fact]
    public void AFieldOfAnEntityThatIsWorkedOutIsSaidToBeSomethingAQueryCannotWorkOutYet()
    {
        var call = CallFixture.Call();
        var withMinutes = new Entity
        {
            Id = call.Id,
            Name = call.Name,
            AttributeFields =
            [
                .. call.AttributeFields,
                new()
                {
                    Id = "minutes",
                    Kind = ValueKind.Number,
                    Expression = CallFixture.Apply("divide", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60")),
                },
            ],
            RelationFields = call.RelationFields,
            KeyFields = call.KeyFields,
        };
        var layer = Layer(new SemanticModel { Entities = [CallFixture.Person, withMinutes] });
        layer.Check();

        var told = Assert.Single(Told(
            """{"root":{"id":"calls","kind":"members","source":{"universalOf":"call"},"fields":[{"id":"minutes","path":"minutes"}]}}""",
            layer));

        // It is not said to lack a column, which it never has: it is worked out, by more than the way to another field.
        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "calls", "field 'minutes' of entity 'call'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'minutes' of entity 'call' is worked out by an expression, and has no column to read. A query reads such a " +
            "field where its expression is the way to another field, and cannot work a calculation or a comparison out from " +
            "the data yet.",
            told.Message);
    }

    // Mappings

    [Fact]
    public void AnEntityWithNoMappingIsInTheWayWhereItIsFirstRead()
    {
        // The calls are mapped and the people are not: the name of the person cannot be read.
        var noPeople = Told(HotLeads, Layer(null, CallMapping));
        Assert.Equal([(BindingDiagnosticCode.EntityNotMapped, "$.root.fields[1].path", "hot-leads", "entity 'person'")], Briefly(noPeople));
        Assert.Equal("Entity 'person' has no mapping, so its things cannot be read. Map the entity to a dataset.", noPeople[0].Message);
        Assert.Null(noPeople[0].Physical);

        // The calls themselves are not mapped: nothing of the node can be read.
        Assert.Equal(
            [(BindingDiagnosticCode.EntityNotMapped, "$.root.source", "hot-leads", "entity 'call'")],
            Briefly(Told(HotLeads, Layer(null, PersonMapping))));
    }

    [Fact]
    public void AFieldTheMappingLeavesOutIsInTheWayOfWhateverReadsIt()
    {
        // The status is read by the condition of the hot leads, which the query never states itself.
        var noStatus = Told(HotLeads, Layer(null, Mapped("call", "warehouse", "fact_contact", ("id", "contact_key"), ("person", "callee_ref")), PersonMapping));

        var told = Assert.Single(noStatus);
        Assert.Equal(
            (BindingDiagnosticCode.FieldNotMapped, "$.root", "hot-leads", "field 'status' of entity 'call'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'status' of entity 'call' is not read from the entity's dataset. Add the field to the mapping of the entity.", told.Message);
    }

    // The data as it is now

    [Fact]
    public void AColumnThatIsGoneOrHoldsAnotherKindOfDataIsInTheWay()
    {
        var gone = Told(HotLeads, catalog: Catalog(CallsWith(("contact_key", SqlDataKind.Int64, false), ("callee_ref", SqlDataKind.Int32, true)), People));
        var column = Assert.Single(gone);
        Assert.Equal(
            (BindingDiagnosticCode.ColumnMissing, "$.root", "hot-leads", "field 'status' of entity 'call'"),
            (column.Code, column.Path, column.Node, column.Reference));
        Assert.Equal("warehouse.fact_contact.outcome", column.Physical);

        // The key came to hold text since the entity was mapped, and the name a date. Each is told where it is asked for:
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
        Assert.Equal([(BindingDiagnosticCode.DatasetNotEligible, "$.root.source", "hot-leads", "entity 'call'")], Briefly(unregistered));
        Assert.Equal("warehouse.fact_contact", unregistered[0].Physical);

        // The people are in a dataset the role queries are read as cannot read.
        var closed = new CatalogRelation { Name = People.Name, Kind = People.Kind, Columns = People.Columns, IsReadable = false };
        var unreadable = Told(HotLeads, catalog: Catalog(Calls, closed));
        Assert.Equal([(BindingDiagnosticCode.DatasetNotReadable, "$.root.fields[1].path", "hot-leads", "entity 'person'")], Briefly(unreadable));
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
            (BindingDiagnosticCode.UnprovenKey, "$.root.fields[1].path", "hot-leads", "entity 'person'"), (told.Code, told.Path, told.Node, told.Reference));
        Assert.StartsWith("Nothing holds the dataset of entity 'person' to one row for each thing, and it cannot be checked", told.Message);
        Assert.Equal("crm.party (party_key)", told.Physical);

        // With a key the database holds it to, the same relation is read.
        var keyed = new CatalogRelation { Name = People.Name, Kind = People.Kind, Columns = People.Columns, Keys = [["party_key"]], CanCheckKeys = false };
        Assert.True(QueryFixtures.Parse(HotLeads).Bind(Layer(), Catalog(Calls, keyed)).IsBound);
    }

    // What a query does not work out yet

    [Fact]
    public void AFieldWithNoExpressionIsHeldByADatasetAndNotWorkedOut()
    {
        var model = CallFixture.CallModel(new UniversalPopulation
        {
            SegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
            AttributeFields = [new() { Id = "target", Kind = ValueKind.Integer }, .. CallFixture.OfAllCalls.AttributeFields],
        });

        var told = Told(
            """
            {
              "root": {
                "id": "channels", "kind": "aggregate", "source": { "universalOf": "call" },
                "segments": [{ "id": "label", "segment": "channel" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }, { "id": "target", "attribute": "target" }]
              }
            }
            """,
            Layer(model));

        Assert.Equal(
            [
                (BindingDiagnosticCode.SegmentNotWorkedOut, "$.root.segments[0].segment", "channels", "segment 'channel' of the universal population of entity 'call'"),
                (BindingDiagnosticCode.AttributeNotWorkedOut, "$.root.attributes[1].attribute", "channels", "attribute 'target' of the universal population of entity 'call'"),
            ],
            Briefly(told));
        Assert.Equal(
            "Attribute 'target' of the universal population of entity 'call' has no expression: a mapped dataset holds it for the " +
            "combinations of segment values it was worked out for, and a query does not add such rows up. Give the attribute an " +
            "expression for a query to work it out, or ask the dataset through its mapping.",
            told[1].Message);
    }

    [Fact]
    public void AnExpressionAQueryCannotWorkOutFromTheDataYetIsSaidToBeOne()
    {
        var person = new Entity
        {
            Id = "person",
            AttributeFields = CallFixture.Person.AttributeFields,
            PopulationFields = [new() { Id = "hot-calls", Target = "hot-leads", Relation = "person" }],
            KeyFields = ["id"],
        };
        var ofAll = new UniversalPopulation
        {
            AttributeFields =
            [
                .. CallFixture.OfAllCalls.AttributeFields,
                new() { Id = "topics", Kind = ValueKind.Integer, Expression = CallFixture.Apply("sum", CallFixture.Apply("count", CallFixture.Field("topics"))) },
                new()
                {
                    Id = "is-busy", Kind = ValueKind.Boolean,
                    Expression = CallFixture.Apply("greater-than", CallFixture.Apply("count"), CallFixture.Value(ValueKind.Integer, "100")),
                },
            ],
        };
        var layer = Layer(new SemanticModel { Entities = [person, CallFixture.Call(ofAll)], Populations = [CallFixture.HotLeads()] });

        // What each member has as a list, and something made of more than one aggregate.
        var ofCalls = Told(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "universalOf": "call" },
                "attributes": [{ "id": "topics", "attribute": "topics" }, { "id": "busy", "attribute": "is-busy" }]
              }
            }
            """,
            layer);
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.attributes[0].attribute", "calls", "attribute 'topics' of the universal population of entity 'call'"),
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.attributes[1].attribute", "calls", "attribute 'is-busy' of the universal population of entity 'call'"),
            ],
            Briefly(ofCalls));
        Assert.Equal(
            "Attribute 'topics' of the universal population of entity 'call' applies 'count' to what one member has, a list or a " +
            "map. A query cannot work that out from the data yet.",
            ofCalls[0].Message);

        // What a population says of the things one member has is worked out: the hot calls to a person, shown and
        // compared. What it says by something a query cannot work out is still told, where it is asked for.
        const string ofPeople =
            """
            {
              "root": {
                "id": "people", "kind": "members", "source": { "universalOf": "person" },
                "filter": "greater-than(hot-calls.total-calls, 2)",
                "fields": [{ "id": "name", "path": "name" }, { "id": "hot", "path": "hot-calls.$attribute" }]
              }
            }
            """;
        Assert.True(QueryFixtures.Parse(ofPeople.Replace("$attribute", "total-calls")).Bind(layer, Catalog()).IsBound);
        Assert.Equal(
            [(BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[1].path", "people", "attribute 'is-busy' of the universal population of entity 'call'")],
            Briefly(Told(ofPeople.Replace("$attribute", "is-busy"), layer)));
    }

    [Fact]
    public void AFieldIsFollowedOnlyToAnEntityThatOneValueTellsApart()
    {
        var line = new Entity
        {
            Id = "order-line",
            AttributeFields = [new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "line-number", Kind = ValueKind.Integer }],
            KeyFields = ["order-number", "line-number"],
        };
        var shipment = new Entity
        {
            Id = "shipment",
            AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            RelationFields = [new() { Id = "line", Target = "order-line" }],
            KeyFields = ["id"],
        };
        var layer = Layer(new SemanticModel { Entities = [line, shipment] }, Mapped("shipment", "warehouse", "fact_shipment", ("id", "shipment_key")));
        var catalog = Catalog(Relation("warehouse", "fact_shipment", CatalogRelationKind.Transformation, ["shipment_key"], ("shipment_key", SqlDataKind.Int64, false)));

        var told = Assert.Single(Told(
            """{ "root": { "id": "shipments", "kind": "members", "source": { "universalOf": "shipment" }, "fields": [{ "id": "line", "path": "line.line-number" }] } }""",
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
            Layer(null, Mapped("call", "warehouse", "fact_contact", ("id", "contact_key"), ("person", "callee_ref")), PersonMapping),
            Catalog(Calls, Relation("crm", "party", CatalogRelationKind.SourceDataset, null, ("party_key", SqlDataKind.Int32, false), ("nation", SqlDataKind.String, true))));

        // The status is not mapped, which the hot leads need in two nodes, and the state and the name of a person are gone.
        // The state is told once, at the segment that needs it, though the calls under a state need it too.
        Assert.Equal(
            [
                (BindingDiagnosticCode.FieldNotMapped, "$.root.calculations[0].measure.attribute", "countries"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.calculations[1].divide[0].attribute", "countries"),
                (BindingDiagnosticCode.ColumnMissing, "$.root.children[0].node.segments[0].segment", "states"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.children[0].node.calculations[0].measure.attribute", "states"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.children[0].node.calculations[1].divide[0].attribute", "states"),
                (BindingDiagnosticCode.ColumnMissing, "$.root.children[0].node.children[0].node.fields[1].path", "calls"),
                (BindingDiagnosticCode.FieldNotMapped, "$.root.children[0].node.children[0].node.fields[2].path", "calls"),
            ],
            told.Select(each => (each.Code, each.Path, each.Node)));
    }

    [Fact]
    public void AQueryThatIsWrongAsAQueryIsToldAsDescribingItTellsAndNothingIsLookedFor()
    {
        var query = QueryFixtures.Parse(
            """{ "root": { "id": "calls", "kind": "aggregate", "source": { "universalOf": "call" }, "segments": [{ "id": "label", "segment": "region" }] } }""");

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
        $$"""{ "root": { "id": "customers", "kind": "{{kind}}", "source": { "universalOf": "customer" }, {{rest}} } }""";

    private static string Field(string path) => OfCustomers($$""" "fields": [{ "id": "asked", "path": "{{path}}" }] """);

    /// <summary>What is in the way of a query of the customers and their orders, with both mapped unless another layer or catalog is given.</summary>
    private static IReadOnlyList<BindingDiagnostic> ToldOfSpending(string json, SemanticLayer? layer = null, BindingCatalog? catalog = null) =>
        Told(json, layer ?? SpendingLayer(), catalog ?? SpendingCatalog());

    private static CatalogRelation SalesWith(params (string Name, SqlDataKind Kind, bool IsNullable)[] columns) =>
        Relation("warehouse", "fact_sale", CatalogRelationKind.Transformation, ["sale_key"], columns);

    [Fact]
    public void WhatIsInTheWayOfTheMembersARowLeadsToIsInTheWayOfWhatIsAskedOfThem()
    {
        (string Code, string Path, string? Node, string Reference)[] InTheWay(BindingCatalog? catalog = null, params EntityMapping[] mappings) =>
            Briefly(ToldOfSpending(Field("orders.total-amount"), SpendingLayer(null, mappings), catalog));
        const string asked = "$.root.fields[0].path";

        // The orders are not mapped, are mapped to something a query does not read, or to something the role cannot read.
        Assert.Equal([(BindingDiagnosticCode.EntityNotMapped, asked, "customers", "entity 'order'")], InTheWay(null, CustomerMapping));
        Assert.Equal([(BindingDiagnosticCode.DatasetNotEligible, asked, "customers", "entity 'order'")], InTheWay(SpendingCatalog(Accounts)));
        var closed = new CatalogRelation { Name = Sales.Name, Kind = Sales.Kind, Columns = Sales.Columns, Keys = Sales.Keys, IsReadable = false };
        Assert.Equal([(BindingDiagnosticCode.DatasetNotReadable, asked, "customers", "entity 'order'")], InTheWay(SpendingCatalog(Accounts, closed)));

        // The field by which an order names its customer is not mapped, or its column holds another kind of data than
        // the key of a customer is.
        Assert.Equal(
            [(BindingDiagnosticCode.FieldNotMapped, asked, "customers", "field 'customer' of entity 'order'")],
            InTheWay(null, CustomerMapping, Mapped("order", "warehouse", "fact_sale", ("id", "sale_key"), ("status", "state_code"), ("amount", "net"))));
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
        Assert.Equal([(BindingDiagnosticCode.UnprovenKey, asked, "customers", "entity 'order'")], Briefly(unproven));
        Assert.Equal("warehouse.fact_sale (sale_key)", unproven[0].Physical);

        // It is told where it is asked for, each time: in what a row shows, and in the condition that reads it. The
        // customers themselves are not read either: nothing is given as zero, or as nothing, in place of what cannot be read.
        var both = ToldOfSpending(
            OfCustomers(""" "filter": "greater-than(spend, 10)", "fields": [{ "id": "name", "path": "name" }, { "id": "orders", "path": "purchases" }] """),
            SpendingLayer(null, CustomerMapping));
        Assert.Equal(
            [
                (BindingDiagnosticCode.EntityNotMapped, "$.root.filter", "customers", "entity 'order'"),
                (BindingDiagnosticCode.EntityNotMapped, "$.root.fields[1].path", "customers", "entity 'order'"),
            ],
            Briefly(both));
        Assert.All(both, told => Assert.Equal("Entity 'order' has no mapping, so its things cannot be read. Map the entity to a dataset.", told.Message));
    }

    [Fact]
    public void WhatAPopulationSaysByMoreThanOneAggregateOrOfThingsIsNotWorkedOutForARowEither()
    {
        var model = new SemanticModel
        {
            Entities = QueryFixtures.Spending.Entities,
            Populations =
            [
                .. QueryFixtures.Spending.Populations.Where(population => population.Id != "orders"),
                new()
                {
                    Id = "orders",
                    ComprisedOf = "order",
                    AttributeFields =
                    [
                        new() { Id = "target", Kind = ValueKind.Number },
                        new()
                        {
                            Id = "is-many", Kind = ValueKind.Boolean,
                            Expression = CallFixture.Apply("greater-than", CallFixture.Apply("count"), CallFixture.Value(ValueKind.Integer, "100")),
                        },
                    ],
                    RelationFields = [new() { Id = "largest", Target = "order" }],
                },
            ],
        };
        model.Check();

        var told = ToldOfSpending(
            OfCustomers(
                """
                "fields": [
                  { "id": "target", "path": "orders.target" }, { "id": "many", "path": "orders.is-many" }, { "id": "largest", "path": "orders.largest" },
                  { "id": "count", "path": "orders.order-count" }
                ]
                """),
            SpendingLayer(model));

        Assert.Equal(
            [
                (BindingDiagnosticCode.AttributeNotWorkedOut, "$.root.fields[0].path", "customers", "attribute 'target' of population 'orders'"),
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[1].path", "customers", "attribute 'is-many' of population 'orders'"),
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[2].path", "customers", "field 'largest' of population 'orders'"),
            ],
            Briefly(told));
        Assert.Equal(
            "Attribute 'is-many' of population 'orders' is worked out by something other than one count, sum, average, minimum, or " +
            "maximum of one thing each member has. A query works out only those from the data yet.",
            told[1].Message);
        Assert.Equal(
            "The path 'orders.largest' ends at field 'largest' of population 'orders', which leads to things. A query reads a value " +
            "that a population says of the members a row leads to, and no thing, yet.",
            told[2].Message);
    }

    [Fact]
    public void AFieldThatLeadsToAPopulationIsFollowedFromTheRowItselfAndNotFromAThingTheRowLeadsTo()
    {
        var spending = QueryFixtures.SpendingModel(
            ofCustomer:
            [
                new() { Id = "double", Kind = ValueKind.Number, Expression = CallFixture.Apply("multiply", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "2")) },
            ],
            ofOrder: [new() { Id = "customer-spend", Kind = ValueKind.Number, Expression = CallFixture.Field("customer", "spend") }],
            ofAllOrders:
            [
                new() { Id = "spend-of-buyers", Kind = ValueKind.Number, Expression = CallFixture.Apply("sum", CallFixture.Field("customer-spend")) },
            ]);
        var customer = spending.Entities[0];
        var model = new SemanticModel
        {
            Entities =
            [
                customer.With(new UniversalPopulation
                {
                    AttributeFields =
                    [
                        .. customer.UniversalPopulation!.AttributeFields,
                        new() { Id = "total-spend", Kind = ValueKind.Number, Expression = CallFixture.Apply("sum", CallFixture.Field("spend")) },
                    ],
                    SegmentFields = customer.UniversalPopulation.SegmentFields,
                }),
                spending.Entities[1],
            ],
            Populations = spending.Populations,
        };
        model.Check();
        var layer = SpendingLayer(model);

        // From an order to its customer, and from there to that customer's orders: by the path, and by a field of the
        // order that is worked out as that way.
        var further = ToldOfSpending(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "universalOf": "order" },
                "fields": [{ "id": "count", "path": "customer.orders.order-count" }, { "id": "spend", "path": "customer-spend" }]
              }
            }
            """,
            layer);
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "orders", "field 'orders' of entity 'customer'"),
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[1].path", "orders", "field 'orders' of entity 'customer'"),
            ],
            Briefly(further));
        Assert.Equal(
            "The path 'customer.orders.order-count' goes through field 'orders' of entity 'customer', which leads to a population, " +
            "after going on from the member to another thing. A query reads what a population says of the members a row itself " +
            "leads to, and not of those that a thing the row leads to has, yet.",
            further[0].Message);
        Assert.StartsWith(
            "The path 'customer-spend', which comes to 'customer.orders.total-amount', goes through field 'orders' of entity 'customer', " +
            "which leads to a population, after going on from the member to another thing.",
            further[1].Message);

        // The same holds among the orders a customer leads to: what all orders say adds up what each order's customer
        // has of its own orders, which goes on from the order to its customer first.
        var second = Assert.Single(ToldOfSpending(Field("orders.spend-of-buyers"), layer));
        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "customers", "field 'orders' of entity 'customer'"),
            (second.Code, second.Path, second.Node, second.Reference));
        Assert.Equal(
            "The path 'customer-spend', which comes to 'customer.orders.total-amount', goes through field 'orders' of entity 'customer', " +
            "which leads to a population, after going on from the member to another thing. A query reads what a population says of " +
            "the members a row itself leads to, and not of those that a thing the row leads to has, yet.",
            second.Message);

        // What all customers say adds up what each customer has of its own orders, which is from the row itself: it is read.
        Assert.True(QueryFixtures.Parse(OfCustomers(""" "attributes": [{ "id": "total", "attribute": "total-spend" }] """, kind: "aggregate"))
            .Bind(layer, SpendingCatalog()).IsBound);

        // A field of the customer that calculates with it is a calculation, which is not worked out yet.
        var calculated = Assert.Single(ToldOfSpending(Field("double"), layer));
        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "customers", "field 'double' of entity 'customer'"),
            (calculated.Code, calculated.Path, calculated.Node, calculated.Reference));

        // What is asked beside any of it and can be read is not in the way: the plan is whole or there is none.
        Assert.True(QueryFixtures.Parse(Field("spend")).Bind(layer, SpendingCatalog()).IsBound);
    }

    [Fact]
    public void ARowThatMoreThanOneValueTellsApartLeadsToNoMembersAQueryReads()
    {
        // A route is told by where it starts and where it ends, and a trip names its route.
        var route = new Entity
        {
            Id = "route",
            AttributeFields = [new() { Id = "from", Kind = ValueKind.Text }, new() { Id = "to", Kind = ValueKind.Text }],
            PopulationFields = [new() { Id = "trips", Target = "trips", Relation = "route" }],
            KeyFields = ["from", "to"],
        };
        var trip = new Entity
        {
            Id = "trip",
            AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            RelationFields = [new() { Id = "route", Target = "route" }],
            KeyFields = ["id"],
            UniversalPopulation = new() { AttributeFields = [new() { Id = "trip-count", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }] },
        };
        var model = new SemanticModel { Entities = [route, trip], Populations = [new() { Id = "trips", ComprisedOf = "trip" }] };
        model.Check();
        var layer = Layer(
            model,
            Mapped("route", "warehouse", "dim_route", ("from", "origin"), ("to", "destination")),
            Mapped("trip", "warehouse", "fact_trip", ("id", "trip_key"), ("route", "origin")));
        var catalog = Catalog(
            Relation("warehouse", "dim_route", CatalogRelationKind.Transformation, ["origin", "destination"], ("origin", SqlDataKind.String, false), ("destination", SqlDataKind.String, false)),
            Relation("warehouse", "fact_trip", CatalogRelationKind.Transformation, ["trip_key"], ("trip_key", SqlDataKind.Int64, false), ("origin", SqlDataKind.String, true)));
        const string routes = """{ "root": { "id": "routes", "kind": "members", "source": { "universalOf": "route" }, "fields": [{ "id": "$id", "path": "$path" }] } }""";

        // The routes themselves are read, by both parts of their key.
        Assert.True(QueryFixtures.Parse(routes.Replace("$id", "from").Replace("$path", "from")).Bind(layer, catalog).IsBound);

        // Their trips are not: no one column of a trip tells its route, and the first part of the key is never taken for the whole.
        var told = Assert.Single(Told(routes.Replace("$id", "trips").Replace("$path", "trips.trip-count"), layer, catalog));
        Assert.Equal(
            (BindingDiagnosticCode.CompositeRelationTarget, "$.root.fields[0].path", "routes", "field 'route' of entity 'trip'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'route' of entity 'trip' leads to entity 'route', which more than one field tells apart, or a thing does. A query " +
            "follows a field only to an entity that one value tells apart, for now.",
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
            ofAllOrders: [new() { Id = "total-worth", Kind = ValueKind.Number, Expression = CallFixture.Apply("sum", CallFixture.Field("worth")) }]);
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
        // customer's. It ends where a field that leads to a population would be followed from a thing an order leads to.
        var byOrders = Assert.Single(ToldOfSpending(Field("worth"), layer));
        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "customers", "field 'orders' of entity 'customer'"),
            (byOrders.Code, byOrders.Path, byOrders.Node, byOrders.Reference));
        Assert.StartsWith("The path 'worth', which comes to 'customer.orders.total-worth', goes through field 'orders' of entity 'customer'", byOrders.Message);
    }

    [Fact]
    public void AFieldWorkedOutAsAWayThatCannotBeFollowedIsToldWithWhy()
    {
        // A model that was never checked: the population the customers' orders are of is not there. The field is
        // described as what it is declared to be, and what it comes to is found out as it is looked for.
        var model = new SemanticModel
        {
            Entities = QueryFixtures.Spending.Entities,
            Populations = [.. QueryFixtures.Spending.Populations.Where(population => population.Id != "orders")],
        };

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
                "id": "all", "kind": "aggregate", "source": { "universalOf": "customer" },
                "attributes": [{ "id": "spend", "attribute": "total-spend" }, { "id": "worth", "attribute": "total-worth" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "customers", "kind": "members", "source": { "universalOf": "customer" },
                  "fields": [
                    { "id": "name", "path": "name" }, { "id": "spend", "path": "spend" }, { "id": "worth", "path": "worth" },
                    { "id": "large", "path": "large-orders.order-count" }
                  ] } }]
              }
            }
            """;
        IReadOnlyList<BindingDiagnostic> InTheWay(BindingCatalog? catalog = null, params EntityMapping[] mappings) =>
            Told(asked, LinesLayer(null, mappings), catalog ?? LinesCatalog());
        (string Code, string Path, string? Node, string Reference)[] Each(string code) =>
        [
            (code, "$.root.attributes[1].attribute", "all", "entity 'line'"),
            (code, "$.root.children[0].node.fields[2].path", "customers", "entity 'line'"),
            (code, "$.root.children[0].node.fields[3].path", "customers", "entity 'line'"),
        ];

        // The lines are not mapped: everything that is worked out from them is in the way, each where it is asked
        // for, and what is worked out from the orders alone is not. Nothing of it is read as none.
        var unmapped = InTheWay(null, CustomerMapping, LinedOrderMapping);
        Assert.Equal(Each(BindingDiagnosticCode.EntityNotMapped), Briefly(unmapped));
        Assert.All(unmapped, told => Assert.Equal("Entity 'line' has no mapping, so its things cannot be read. Map the entity to a dataset.", told.Message));

        // The role queries are read as cannot read them, or they are in something a query does not read at all.
        var closed = new CatalogRelation { Name = SaleItems.Name, Kind = SaleItems.Kind, Columns = SaleItems.Columns, IsReadable = false };
        Assert.Equal(Each(BindingDiagnosticCode.DatasetNotReadable), Briefly(InTheWay(LinesCatalog(Accounts, Sales, closed))));
        Assert.Equal(Each(BindingDiagnosticCode.DatasetNotEligible), Briefly(InTheWay(LinesCatalog(Accounts, Sales))));

        // Nothing holds them to one row for each line, and that cannot be checked as the query is asked: a line
        // could be counted twice, two levels below the customer it would be counted for.
        var unproven = new CatalogRelation { Name = SaleItems.Name, Kind = SaleItems.Kind, Columns = SaleItems.Columns, CanCheckKeys = false };
        Assert.Equal(Each(BindingDiagnosticCode.UnprovenKey), Briefly(InTheWay(LinesCatalog(Accounts, Sales, unproven))));

        // The column by which a line names its order is not mapped: the lines cannot be set against their orders.
        var loose = Mapped("line", "staging", "sale_item", ("id", "item_key"), ("quantity", "units"), ("value", "item_net"));
        Assert.Equal(
            Each(BindingDiagnosticCode.FieldNotMapped).Select(each => each with { Reference = "field 'order' of entity 'line'" }),
            Briefly(InTheWay(null, CustomerMapping, LinedOrderMapping, loose)));

        // With everything in its place the query is found in the data.
        Assert.True(QueryFixtures.Parse(asked).Bind(LinesLayer(), LinesCatalog()).IsBound);
    }

    /// <summary>
    /// The people of a firm: each names the one they report to, and leads to those who report
    /// to them. Nothing that is saved is defined like the fields a test adds here.
    /// </summary>
    private static (SemanticLayer Layer, BindingCatalog Catalog) Firm(
        IReadOnlyList<EntityAttributeField> ofEmployee, IReadOnlyList<PopulationAttributeField> ofAllEmployees, Expression? leaders = null)
    {
        var model = new SemanticModel
        {
            Entities =
            [
                new()
                {
                    Id = "employee",
                    AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, .. ofEmployee],
                    RelationFields = [new() { Id = "manager", Target = "employee" }],
                    PopulationFields =
                    [
                        new() { Id = "reports", Target = "staff", Relation = "manager" },
                        new() { Id = "leading", Target = "leaders", Relation = "manager" },
                    ],
                    KeyFields = ["id"],
                    UniversalPopulation = new()
                    {
                        AttributeFields = [new() { Id = "head-count", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }, .. ofAllEmployees],
                    },
                },
            ],
            Populations = [new() { Id = "staff", ComprisedOf = "employee" }, new() { Id = "leaders", ComprisedOf = "employee", Condition = leaders }],
        };
        return (
            Layer(model, Mapped("employee", "hr", "staff", ("id", "staff_no"), ("manager", "boss_no"))),
            Catalog(Relation("hr", "staff", CatalogRelationKind.Reference, ["staff_no"], ("staff_no", SqlDataKind.Int32, false), ("boss_no", SqlDataKind.Int32, true))));
    }

    private static string OfEmployees(string rest, string kind = "members", string source = """{ "universalOf": "employee" }""") =>
        $$"""{ "root": { "id": "people", "kind": "{{kind}}", "source": {{source}}, {{rest}} } }""";

    [Fact]
    public void WhatIsWorkedOutFromItselfByWayOfTheMembersARowLeadsToIsToldAndNotFollowedWithoutEnd()
    {
        // The size of a team is what the teams of those who report to its head come to, which is asked of each of
        // them again, without end. A model that is checked refuses it, and one that never was is not followed.
        var (round, catalog) = Firm(
            [new() { Id = "team", Kind = ValueKind.Integer, Expression = CallFixture.Field("reports", "team-total") }],
            [new() { Id = "team-total", Kind = ValueKind.Integer, Expression = CallFixture.Apply("sum", CallFixture.Field("team")) }]);
        Assert.StartsWith("Nothing can be worked out from itself: ", Assert.Throws<ArgumentException>(round.Model.Check).Message);
        const string itself =
            "Attribute 'team-total' of the universal population of entity 'employee' cannot be read. Nothing can be worked out from " +
            "itself: attribute 'team-total' of the universal population of entity 'employee', which reads attribute 'team-total' of " +
            "the universal population of entity 'employee'. Change the expression of one of them.";

        // Asked of each one, by the field that is worked out as the way to it.
        var ofEach = Assert.Single(Told(OfEmployees(""" "fields": [{ "id": "team", "path": "team" }] """), round, catalog));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root.fields[0].path", "people", "attribute 'team-total' of the universal population of entity 'employee'"),
            (ofEach.Code, ofEach.Path, ofEach.Node, ofEach.Reference));
        Assert.Equal(itself, ofEach.Message);

        // Asked of all of them together, as a measure.
        var ofAll = Assert.Single(Told(OfEmployees(""" "attributes": [{ "id": "total", "attribute": "team-total" }] """, kind: "aggregate"), round, catalog));
        Assert.Equal((BindingDiagnosticCode.CircularDefinition, "$.root.attributes[0].attribute", itself), (ofAll.Code, ofAll.Path, ofAll.Message));

        // The leaders are those who lead a leader: a condition that asks itself of the members each member leads to.
        var (leading, _) = Firm(
            [], [], CallFixture.Apply("greater-than", CallFixture.Field("leading", "head-count"), CallFixture.Value(ValueKind.Integer, "0")));
        Assert.StartsWith("Nothing can be worked out from itself: ", Assert.Throws<ArgumentException>(leading.Model.Check).Message);
        var ofLeaders = Assert.Single(Told(OfEmployees(""" "fields": [{ "id": "id", "path": "id" }] """, source: """{ "population": "leaders" }"""), leading, catalog));
        Assert.Equal(
            (BindingDiagnosticCode.CircularDefinition, "$.root", "people", "the condition of population 'leaders'"),
            (ofLeaders.Code, ofLeaders.Path, ofLeaders.Node, ofLeaders.Reference));
        Assert.Equal(
            "The condition of population 'leaders' cannot be read. Nothing can be worked out from itself: the condition of population " +
            "'leaders', which reads the condition of population 'leaders'. Change the expression of one of them.",
            ofLeaders.Message);

        // What ends is followed, also where every level is of the same entity: how many report to those who report to
        // someone is a count of people for each of the people who report, added up.
        var (ending, _) = Firm(
            [new() { Id = "direct", Kind = ValueKind.Integer, Expression = CallFixture.Field("reports", "head-count") }],
            [new() { Id = "below", Kind = ValueKind.Integer, Expression = CallFixture.Apply("sum", CallFixture.Field("direct")) }]);
        ending.Model.Check();
        var binding = QueryFixtures.Parse(OfEmployees(""" "fields": [{ "id": "direct", "path": "direct" }, { "id": "below", "path": "reports.below" }] """))
            .Bind(ending, catalog);
        Assert.Empty(binding.Diagnostics);
        var reports = Assert.Single(binding.Plan!.Root.Source.Related);
        Assert.Equal(("r1", "r1r1", "hr.staff"), (reports.Alias, Assert.Single(reports.Source.Related).Alias, $"{reports.Source.Relation.Schema}.{reports.Source.Relation.Name}"));
    }
}
