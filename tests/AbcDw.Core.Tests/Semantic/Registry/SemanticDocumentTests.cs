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
}
