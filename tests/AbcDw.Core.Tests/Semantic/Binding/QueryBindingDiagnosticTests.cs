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

        // It is not said to lack a column, which it never has: it is worked out.
        Assert.Equal(
            (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[0].path", "calls", "field 'minutes' of entity 'call'"),
            (told.Code, told.Path, told.Node, told.Reference));
        Assert.Equal(
            "Field 'minutes' of entity 'call' is worked out by an expression, and has no column to read. A query cannot work " +
            "the fields of an entity out from the data yet.",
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

        // What a population says of the things one member has: the hot calls to a person.
        var ofPeople = Told(
            """
            {
              "root": {
                "id": "people", "kind": "members", "source": { "universalOf": "person" },
                "filter": "greater-than(hot-calls.total-calls, 2)",
                "fields": [{ "id": "name", "path": "name" }, { "id": "hot", "path": "hot-calls.total-calls" }]
              }
            }
            """,
            layer);
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.filter", "people", "field 'hot-calls' of entity 'person'"),
                (BindingDiagnosticCode.UnsupportedExpression, "$.root.fields[1].path", "people", "field 'hot-calls' of entity 'person'"),
            ],
            Briefly(ofPeople));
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
}
