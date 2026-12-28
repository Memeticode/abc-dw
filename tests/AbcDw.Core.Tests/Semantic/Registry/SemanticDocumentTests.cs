using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Registry;

/// <summary>A definition or a mapping of the semantic layer as text: what is written, and that reading gives it back.</summary>
public sealed class SemanticDocumentTests
{
    private static readonly Entity SalesOrder = new()
    {
        Id = "sales-order",
        Name = "Sales Order",
        Description = "An order a customer placed.\nOne for each order number.",
        AttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "amounts", Name = "Amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
            new() { Id = "tracking", Kind = ValueKind.JSON },
        ],
        RelationFields = [new() { Id = "customer", Target = "customer" }],
        PopulationFields = [new() { Id = "lines", Target = "sales-order-lines", Relation = "order" }],
        KeyFields = ["order-number"],
    };

    private static readonly Population OpenSalesOrders = new()
    {
        Id = "open-sales-orders",
        ComprisedOf = "sales-order",
        Condition = new FunctionExpression
        {
            Function = "equals",
            Arguments = [new FieldExpression { Path = ["status"] }, new ValueExpression { Kind = ValueKind.Text, Text = "open" }],
        },
        SegmentFields =
        [
            new() { Id = "status", Kind = ValueKind.Text, Values = ["open", "shipped"] },
            new() { Id = "customer", Target = "customer", Expression = new FieldExpression { Path = ["customer"] } },
        ],
        AttributeFields =
        [
            new()
            {
                Id = "total-amount",
                Kind = ValueKind.Number,
                Expression = new FunctionExpression
                {
                    Function = "sum",
                    Arguments = [new FunctionExpression { Function = "sum", Arguments = [new FieldExpression { Path = ["amounts"] }] }],
                },
            },
        ],
        RelationFields = [new() { Id = "top-customers", Target = "customer", Forms = [ValueForm.List] }],
    };

    [Fact]
    public void AnEntityIsWrittenAsWhatItStatesAndNothingWorkedOutFromThat()
    {
        var text = SemanticDocument.Write(new Entity
        {
            Id = "customer",
            Name = "Customer",
            AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }, new() { Id = "tags", Kind = ValueKind.Text, Forms = [ValueForm.List] }],
            KeyFields = ["customer-number"],
        });

        Assert.Equal(
            """
            {
              "id": "customer",
              "name": "Customer",
              "attributeFields": [
                {
                  "id": "customer-number",
                  "kind": "integer",
                  "forms": []
                },
                {
                  "id": "tags",
                  "kind": "text",
                  "forms": [
                    "list"
                  ]
                }
              ],
              "relationFields": [],
              "populationFields": [],
              "keyFields": [
                "customer-number"
              ]
            }
            """,
            text);
        Assert.DoesNotContain("label", text);
        Assert.DoesNotContain("isSingle", text);
        Assert.DoesNotContain("\r", text);
    }

    [Fact]
    public void ReadingWhatWasWrittenGivesTheSameDefinition()
    {
        var entity = SemanticDocument.ReadEntity(SemanticDocument.Write(SalesOrder));
        var population = SemanticDocument.ReadPopulation(SemanticDocument.Write(OpenSalesOrders));

        Assert.Equal(SemanticDocument.Write(SalesOrder), SemanticDocument.Write(entity));
        Assert.Equal(SemanticDocument.Write(OpenSalesOrders), SemanticDocument.Write(population));

        Assert.Equal("Sales Order", entity.Label);
        Assert.Equal("An order a customer placed.\nOne for each order number.", entity.Description);
        Assert.Equal([ValueForm.List], entity.AttributeFields[1].Forms);
        Assert.Equal(ValueKind.JSON, entity.AttributeFields[2].Kind);
        Assert.Equal(("lines", "sales-order-lines", "order"), (entity.PopulationFields[0].Id, entity.PopulationFields[0].Target, entity.PopulationFields[0].Relation));

        Assert.Equal(["open", "shipped"], population.SegmentFields[0].Values);
        Assert.Null(population.SegmentFields[0].Target);
        Assert.Equal("customer", population.SegmentFields[1].Target);
        Assert.Equal([ValueForm.List], population.RelationFields[0].Forms);
    }

    [Fact]
    public void AnExpressionIsWrittenWithTheKindOfEachOfItsPieces()
    {
        var text = SemanticDocument.Write(OpenSalesOrders);
        var population = SemanticDocument.ReadPopulation(text);

        Assert.Contains("\"piece\": \"function\"", text);
        Assert.Contains("\"piece\": \"field\"", text);
        Assert.Contains("\"piece\": \"value\"", text);

        var condition = Assert.IsType<FunctionExpression>(population.Condition);
        Assert.Equal("equals", condition.Function);
        Assert.Equal(["status"], Assert.IsType<FieldExpression>(condition.Arguments[0]).Path);
        var open = Assert.IsType<ValueExpression>(condition.Arguments[1]);
        Assert.Equal((ValueKind.Text, "open"), (open.Kind, open.Text));
        var total = Assert.IsType<FunctionExpression>(population.AttributeFields[0].Expression);
        Assert.Equal("sum", Assert.IsType<FunctionExpression>(total.Arguments[0]).Function);
        Assert.IsType<FieldExpression>(population.SegmentFields[1].Expression);
    }

    [Fact]
    public void TheMappingsAreWrittenAndReadWithTheirDatasetsAndColumns()
    {
        var ofEntity = new EntityMapping
        {
            Entity = "sales-order",
            Core = new() { Dataset = new("warehouse", "sales_orders"), Fields = [new("order-number", new("order_id")), new("customer", new("customer_id"))] },
        };
        var ofPopulation = new PopulationAggregateDatasetMapping
        {
            Population = "open-sales-orders",
            Dataset = new("warehouse", "sales_orders_cube"),
            Segments = [new("status", new("status"), All: "ALL"), new("customer", new("customer_id"))],
            Attributes = [new("total-amount", new("total_amount"))],
        };

        var entity = SemanticDocument.ReadEntityMapping(SemanticDocument.Write(ofEntity));
        var population = SemanticDocument.ReadPopulationMapping(SemanticDocument.Write(ofPopulation));

        Assert.Equal("sales-order", entity.Entity);
        Assert.Equal(new SqlObjectName("warehouse", "sales_orders"), entity.Core.Dataset);
        Assert.Equal([new FieldColumn("order-number", new("order_id")), new FieldColumn("customer", new("customer_id"))], entity.Core.Fields);
        Assert.Equal(new SqlObjectName("warehouse", "sales_orders_cube"), population.Dataset);
        Assert.Equal([new SegmentColumn("status", new("status"), "ALL"), new SegmentColumn("customer", new("customer_id"))], population.Segments);
        Assert.Equal([new AttributeColumn("total-amount", new("total_amount"))], population.Attributes);
        Assert.Equal(SemanticDocument.Write(ofPopulation), SemanticDocument.Write(population));
    }

    [Fact]
    public void ATextThatIsNotWhatADefinitionIsWrittenAsIsRefused()
    {
        string Refusal(string text) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadEntity(text)).Message;

        Assert.StartsWith("The text is not an entity.", Refusal("not json"));
        Assert.StartsWith("The text is not an entity.", Refusal("""{ "id": "customer" }"""));
        Assert.StartsWith("The text is not an entity.", Refusal("""{ "id": "customer", "keyFields": [], "colour": "red" }"""));
        Assert.StartsWith("The text is not an entity.", Refusal("""{ "id": "customer", "keyFields": [], "attributeFields": [{ "id": "a", "kind": "money" }] }"""));
        Assert.StartsWith("The text is not an entity.", Refusal("""{ "id": "customer", "keyFields": [], "attributeFields": [{ "id": "a", "kind": 0 }] }"""));
        Assert.Equal("The text is not an entity: it says nothing.", Refusal("null"));
        Assert.StartsWith(
            "The text is not a population.",
            Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(
                """{ "id": "p", "comprisedOf": "e", "condition": { "piece": "sql", "text": "1 = 1" } }""")).Message);
    }

    [Fact]
    public void ForAPersonAnExpressionIsWrittenAsALineOfTextAndReadFromEither()
    {
        var forReading = SemanticDocument.WriteForReading(OpenSalesOrders);

        Assert.Contains("""  "condition": "equals(status, \"open\")",""", forReading);
        Assert.Contains("      \"expression\": \"customer\"", forReading);
        Assert.Contains("      \"expression\": \"sum(sum(amounts))\"", forReading);
        Assert.DoesNotContain("piece", forReading);

        // What is read from the lines is the same definition, and is saved as the trees.
        Assert.Equal(SemanticDocument.Write(OpenSalesOrders), SemanticDocument.Write(SemanticDocument.ReadPopulation(forReading)));
        Assert.Contains("\"piece\": \"function\"", SemanticDocument.Write(OpenSalesOrders));

        // A line may stand beside a tree in the same definition.
        var mixed = SemanticDocument.ReadPopulation(
            """
            {
              "id": "open-sales-orders", "comprisedOf": "sales-order",
              "condition": "equals(status, \"open\")",
              "attributeFields": [{ "id": "orders", "kind": "integer", "expression": { "piece": "function", "function": "count" } }]
            }
            """);
        Assert.Equal("equals", Assert.IsType<FunctionExpression>(mixed.Condition).Function);
        Assert.Equal("count", Assert.IsType<FunctionExpression>(mixed.AttributeFields[0].Expression).Function);
    }

    [Fact]
    public void ALineThatIsNoExpressionIsRefusedInItsOwnWords()
    {
        var refusal = Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(
            """{ "id": "p", "comprisedOf": "e", "condition": "equals(status, " }"""));

        Assert.Equal(
            "'equals(status, ' is not an expression. A field, a value or a function is missing at the end. (At character 16.)",
            refusal.Message);
    }

    [Fact]
    public void WhatIsReadStillHasToPassItsOwnCheck()
    {
        var entity = SemanticDocument.ReadEntity("""{ "id": "Customer", "keyFields": [] }""");

        Assert.StartsWith("'Customer' cannot be the ID of an entity.", Assert.Throws<ArgumentException>(entity.Check).Message);
    }

    // What an entity says of its universal population

    [Fact]
    public void WhatAnEntitySaysOfItsUniversalPopulationIsWrittenAfterEverythingElse()
    {
        var text = SemanticDocument.Write(new Entity
        {
            Id = "call",
            AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            KeyFields = ["id"],
            UniversalPopulation = new()
            {
                Name = "All Calls",
                SegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
                AttributeFields = [new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = new FunctionExpression { Function = "count" } }],
            },
        });

        Assert.Equal(
            """
            {
              "id": "call",
              "attributeFields": [
                {
                  "id": "id",
                  "kind": "integer",
                  "forms": []
                }
              ],
              "relationFields": [],
              "populationFields": [],
              "keyFields": [
                "id"
              ],
              "universalPopulation": {
                "name": "All Calls",
                "segmentFields": [
                  {
                    "id": "channel",
                    "kind": "text",
                    "values": []
                  }
                ],
                "attributeFields": [
                  {
                    "id": "total-calls",
                    "kind": "integer",
                    "forms": [],
                    "expression": {
                      "piece": "function",
                      "function": "count",
                      "arguments": []
                    }
                  }
                ]
              }
            }
            """,
            text);
        Assert.DoesNotContain("isEmpty", text);

        var read = SemanticDocument.ReadEntity(text);
        Assert.Equal(text, SemanticDocument.Write(read));
        Assert.Equal("All Calls", read.UniversalPopulation!.Name);
        Assert.Equal("channel", Assert.Single(read.UniversalPopulation.SegmentFields).Id);
        Assert.Equal("count", Assert.IsType<FunctionExpression>(Assert.Single(read.UniversalPopulation.AttributeFields).Expression).Function);
    }

    [Fact]
    public void AnEntityWrittenBeforeThereWasAUniversalPopulationIsReadAndWrittenAsItWas()
    {
        // As it was kept before an entity could say anything of all its things, character for character.
        const string kept =
            """
            {
              "id": "customer",
              "name": "Customer",
              "attributeFields": [
                {
                  "id": "customer-number",
                  "kind": "integer",
                  "forms": []
                }
              ],
              "relationFields": [],
              "populationFields": [],
              "keyFields": [
                "customer-number"
              ]
            }
            """;

        var entity = SemanticDocument.ReadEntity(kept);

        Assert.Null(entity.UniversalPopulation);
        Assert.Equal(kept, SemanticDocument.Write(entity));
        Assert.Equal(kept, SemanticDocument.WriteForReading(entity));

        // One that is said to say nothing is written the same: nothing is not kept.
        Assert.Equal(kept, SemanticDocument.Write(entity.With(new UniversalPopulation())));
    }

    [Fact]
    public void LeftOutAndSaidToBeNothingAreToldApartAndNullIsNeither()
    {
        string Refusal(string text) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadEntity(text)).Message;

        var leftOut = SemanticDocument.ReadEntity("""{ "id": "call", "keyFields": ["id"] }""");
        var nothing = SemanticDocument.ReadEntity("""{ "id": "call", "keyFields": ["id"], "universalPopulation": {} }""");

        Assert.Null(leftOut.UniversalPopulation);
        Assert.NotNull(nothing.UniversalPopulation);
        Assert.True(nothing.UniversalPopulation.IsEmpty);
        Assert.Equal(
            "The text is not an entity. It says universalPopulation is null. Leave it out, or write it as {} for a " +
            "universal population that says nothing.",
            Refusal("""{ "id": "call", "keyFields": ["id"], "universalPopulation": null }"""));

        // It has no condition, and no fields that lead to things: those are a named population's.
        Assert.StartsWith(
            "The text is not an entity.",
            Refusal("""{ "id": "call", "keyFields": ["id"], "universalPopulation": { "condition": "equals(status, \"hot\")" } }"""));
        Assert.StartsWith(
            "The text is not an entity.",
            Refusal("""{ "id": "call", "keyFields": ["id"], "universalPopulation": { "relationFields": [] } }"""));
        Assert.StartsWith(
            "The text is not an entity.",
            Refusal("""{ "id": "call", "keyFields": ["id"], "universalPopulation": { "id": "all-calls" } }"""));
    }

    [Fact]
    public void TheExpressionsOfAUniversalPopulationAreWrittenAsLinesForAPersonAndReadFromEither()
    {
        var call = CallFixture.Call(CallFixture.OfAllCalls);

        var forReading = SemanticDocument.WriteForReading(call);

        Assert.Contains("\"expression\": \"person.country\"", forReading);
        Assert.Contains("\"expression\": \"count()\"", forReading);
        Assert.Contains("\"expression\": \"average(duration)\"", forReading);
        Assert.DoesNotContain("piece", forReading);

        // What is read from the lines is the same entity, and is saved as the trees.
        Assert.Equal(SemanticDocument.Write(call), SemanticDocument.Write(SemanticDocument.ReadEntity(forReading)));
        Assert.Contains("\"piece\": \"function\"", SemanticDocument.Write(call));

        var typed = SemanticDocument.ReadEntity(
            """
            {
              "id": "call", "keyFields": ["id"],
              "universalPopulation": {
                "segmentFields": [{ "id": "status", "kind": "text", "expression": "status" }],
                "attributeFields": [{ "id": "longest", "kind": "number", "expression": { "piece": "function", "function": "maximum", "arguments": [{ "piece": "field", "path": ["duration"] }] } }]
              }
            }
            """);
        Assert.Equal(["status"], Assert.IsType<FieldExpression>(typed.UniversalPopulation!.SegmentFields[0].Expression).Path);
        Assert.Equal("maximum", Assert.IsType<FunctionExpression>(typed.UniversalPopulation.AttributeFields[0].Expression).Function);
        Assert.Equal(
            "'count(' is not an expression. A field, a value or a function is missing at the end. (At character 7.)",
            Assert.Throws<ArgumentException>(() => SemanticDocument.ReadEntity(
                """{ "id": "call", "keyFields": ["id"], "universalPopulation": { "attributeFields": [{ "id": "n", "kind": "integer", "expression": "count(" }] } }""")).Message);
    }

    // References to populations

    [Fact]
    public void AFormulaOfAFieldAndWhatStandsForAnEntityAreWrittenOnlyWhenTheyAreSaid()
    {
        var line = new Entity
        {
            Id = "line",
            AttributeFields =
            [
                new() { Id = "number", Kind = ValueKind.Integer },
                new() { Id = "quantity", Kind = ValueKind.Integer },
                new() { Id = "unit-price", Kind = ValueKind.Number },
                new()
                {
                    Id = "amount",
                    Kind = ValueKind.Number,
                    Expression = new FunctionExpression
                    {
                        Function = "multiply",
                        Arguments = [new FieldExpression { Path = ["quantity"] }, new FieldExpression { Path = ["unit-price"] }],
                    },
                },
            ],
            KeyFields = ["number"],
            RepresentationField = "number",
            FieldOrder = ["number", "amount", "quantity"],
        };

        // Saved as its tree, and for a person as the line it is written as, which is read back the same.
        var saved = SemanticDocument.Write(line);
        var forReading = SemanticDocument.WriteForReading(line);
        Assert.Contains("\"function\": \"multiply\"", saved);
        Assert.Contains("\"representationField\": \"number\"", saved);
        Assert.Contains("\"fieldOrder\": [", saved);
        Assert.Equal(["number", "amount", "quantity"], SemanticDocument.ReadEntity(saved).FieldOrder);
        Assert.Contains("\"expression\": \"multiply(quantity, unit-price)\"", forReading);
        Assert.Equal(saved, SemanticDocument.Write(SemanticDocument.ReadEntity(saved)));
        Assert.Equal(saved, SemanticDocument.Write(SemanticDocument.ReadEntity(forReading)));

        // An entity that says neither is written as it always was.
        var plain = SemanticDocument.Write(SalesOrder);
        Assert.DoesNotContain("expression", plain);
        Assert.DoesNotContain("representationField", plain);
        Assert.DoesNotContain("fieldOrder", plain);
    }

    [Fact]
    public void AReferenceToAPopulationIsWrittenAsTheOneWayItNamesIt()
    {
        Assert.Equal("{\n  \"universalOf\": \"call\"\n}", SemanticDocument.Write(PopulationRef.Universal("call")));
        Assert.Equal("{\n  \"population\": \"hot-leads\"\n}", SemanticDocument.Write(PopulationRef.Named("hot-leads")));

        Assert.Equal(PopulationRef.Universal("call"), SemanticDocument.ReadPopulationRef("""{ "universalOf": "call" }"""));
        Assert.Equal(PopulationRef.Named("hot-leads"), SemanticDocument.ReadPopulationRef("""{ "population": "hot-leads" }"""));
        Assert.Equal(
            PopulationRef.Named("hot-leads"), SemanticDocument.ReadPopulationRef(SemanticDocument.Write(PopulationRef.Named("hot-leads"))));
    }

    [Fact]
    public void ATextThatNamesNoPopulationOrTwoIsNoReference()
    {
        string Refusal(string text) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulationRef(text)).Message;
        const string not = "The text is not a reference to a population. ";
        const string shape = """It is written as {"universalOf": "the ID of an entity"} or as {"population": "the ID of a population"}.""";

        Assert.Equal(not + "A reference to a population names nothing. " + shape, Refusal("{}"));
        Assert.Equal(
            not + "A reference to a population names both the universal population of entity 'call' and population " +
            "'hot-leads', and says one of the two. " + shape,
            Refusal("""{ "universalOf": "call", "population": "hot-leads" }"""));
        Assert.Equal(
            not + "A reference to a population says universalOf or population, and not 'entity'. " + shape,
            Refusal("""{ "entity": "call" }"""));
        Assert.Equal(
            not + "A reference to a population says universalOf once, with an ID as text. " + shape, Refusal("""{ "universalOf": 7 }"""));
        Assert.Equal(
            not + "A reference to a population says population once, with an ID as text. " + shape,
            Refusal("""{ "population": "hot-leads", "population": "cold-leads" }"""));
        Assert.Equal(not + "A reference to a population is not written that way. " + shape, Refusal("\"hot-leads\""));
        Assert.Equal("The text is not a reference to a population: it says nothing.", Refusal("null"));
    }
}
