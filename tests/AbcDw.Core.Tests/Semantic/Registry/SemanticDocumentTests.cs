using System.Text.Json.Nodes;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Registry;

/// <summary>A definition or a mapping of the semantic layer as text: what is written, and that reading gives it back.</summary>
public sealed class SemanticDocumentTests
{
    private static readonly Population SalesOrders = new()
    {
        SingularId = "sales-order",
        PluralId = "sales-orders",
        SingularName = "Sales Order",
        Description = "The orders customers placed.\nOne for each order number.",
        EntityAttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "amounts", Name = "Amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
            new() { Id = "tracking", Kind = ValueKind.JSON },
        ],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        EntityPopulationFields = [new() { Id = "lines", Target = "sales-order-lines", Relation = "order" }],
        KeyFields = ["order-number"],
    };

    /// <summary>The customers, each with every order of theirs and the open ones among them.</summary>
    private static readonly Population Customers = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Text }],
        EntityPopulationFields =
        [
            new() { Id = "orders", Target = "sales-orders", Relation = "customer" },
            new()
            {
                Id = "open-orders",
                Name = "Open Orders",
                Target = "sales-orders",
                Expression = new OperationExpression
                {
                    Operation = "where",
                    Receiver = new FieldExpression { Path = ["orders"] },
                    Arguments =
                    [
                        new FunctionExpression
                        {
                            Function = "equals",
                            Arguments = [new FieldExpression { Path = ["status"] }, new ValueExpression { Kind = ValueKind.Text, Text = "open" }],
                        },
                    ],
                },
            },
        ],
        KeyFields = ["customer-number"],
    };

    /// <summary>The sales orders, saying something of all of them together.</summary>
    private static readonly Population SalesOrdersWithAll = SalesOrders with
    {
        PopulationSegmentFields =
        [
            new() { Id = "status", Kind = ValueKind.Text, Values = ["open", "shipped"] },
            new() { Id = "customer", Target = "customer", Expression = new FieldExpression { Path = ["customer"] } },
        ],
        PopulationAttributeFields =
        [
            new()
            {
                Id = "total-amount",
                Kind = ValueKind.Number,
                Expression = new OperationExpression
                {
                    Operation = "sum",
                    Receiver = new MembersExpression(),
                    Arguments = [new FunctionExpression { Function = "sum", Arguments = [new FieldExpression { Path = ["amounts"] }] }],
                },
            },
        ],
    };

    [Fact]
    public void APopulationIsWrittenAsWhatItStatesAndNothingWorkedOutFromThat()
    {
        var text = SemanticDocument.Write(new Population
        {
            SingularId = "customer",
            PluralId = "customers",
            SingularName = "Customer",
            EntityAttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Integer }, new() { Id = "tags", Kind = ValueKind.Text, Forms = [ValueForm.List] }],
            KeyFields = ["customer-number"],
        });

        // Its two IDs come first, the singular before the plural, and each list of fields says which level it is of.
        Assert.Equal(
            """
            {
              "singularId": "customer",
              "pluralId": "customers",
              "singularName": "Customer",
              "keyFields": [
                "customer-number"
              ],
              "entityAttributeFields": [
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
              "entityRelationFields": [],
              "entityPopulationFields": [],
              "populationSegmentFields": [],
              "populationAttributeFields": []
            }
            """,
            text);
        Assert.DoesNotContain("Label", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isSingle", text);
        Assert.DoesNotContain("reference", text);
        Assert.DoesNotContain("\r", text);
    }

    [Fact]
    public void EverythingAPopulationCanSayIsWrittenUnderANameOfItsOwnInOneOrder()
    {
        var text = SemanticDocument.Write(new Population
        {
            SingularId = "call",
            PluralId = "calls",
            SingularName = "Call",
            PluralName = "All Calls",
            Description = "Every call that was made.",
            KeyFields = ["id"],
            RepresentationField = "id",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            EntityRelationFields = [new() { Id = "person", Target = "person" }],
            EntityPopulationFields = [new() { Id = "notes", Target = "notes", Relation = "call" }],
            EntityFieldOrder = ["person", "id"],
            PopulationSegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
            PopulationAttributeFields = [new() { Id = "total-calls", Kind = ValueKind.Integer }],
            PopulationFieldOrder = ["total-calls", "channel"],
        });

        string[] names =
        [
            "singularId", "pluralId", "singularName", "pluralName", "description", "keyFields", "representationField",
            "entityAttributeFields", "entityRelationFields", "entityPopulationFields", "entityFieldOrder",
            "populationSegmentFields", "populationAttributeFields", "populationFieldOrder",
        ];
        using var written = System.Text.Json.JsonDocument.Parse(text);
        Assert.Equal(names, written.RootElement.EnumerateObject().Select(member => member.Name));

        // A field that leads to one names the singular ID of where it leads, and a field that leads to many the plural ID.
        Assert.Equal("person", written.RootElement.GetProperty("entityRelationFields")[0].GetProperty("target").GetString());
        Assert.Equal("notes", written.RootElement.GetProperty("entityPopulationFields")[0].GetProperty("target").GetString());
        Assert.Equal(text, SemanticDocument.Write(SemanticDocument.ReadPopulation(text)));
    }

    [Fact]
    public void ReadingWhatWasWrittenGivesTheSameDefinition()
    {
        var orders = SemanticDocument.ReadPopulation(SemanticDocument.Write(SalesOrders));
        var customers = SemanticDocument.ReadPopulation(SemanticDocument.Write(Customers));
        var withAll = SemanticDocument.ReadPopulation(SemanticDocument.Write(SalesOrdersWithAll));

        Assert.Equal(SemanticDocument.Write(SalesOrders), SemanticDocument.Write(orders));
        Assert.Equal(SemanticDocument.Write(Customers), SemanticDocument.Write(customers));
        Assert.Equal(SemanticDocument.Write(SalesOrdersWithAll), SemanticDocument.Write(withAll));

        Assert.Equal(("sales-order", "sales-orders"), (orders.SingularId, orders.PluralId));
        Assert.Equal(("Sales Order", "sales-orders"), (orders.SingularLabel, orders.PluralLabel));
        Assert.Equal("The orders customers placed.\nOne for each order number.", orders.Description);
        Assert.Equal([ValueForm.List], orders.EntityAttributeFields[1].Forms);
        Assert.Equal(ValueKind.JSON, orders.EntityAttributeFields[2].Kind);
        Assert.Equal("customer", orders.EntityRelationFields[0].Target);
        Assert.Equal(
            ("lines", "sales-order-lines", "order"),
            (orders.EntityPopulationFields[0].Id, orders.EntityPopulationFields[0].Target, orders.EntityPopulationFields[0].Relation));
        Assert.Null(orders.EntityPopulationFields[0].Expression);

        Assert.Equal(
            ("open-orders", "Open Orders", "sales-orders"),
            (customers.EntityPopulationFields[1].Id, customers.EntityPopulationFields[1].Name, customers.EntityPopulationFields[1].Target));
        Assert.Null(customers.EntityPopulationFields[1].Relation);
        Assert.NotNull(customers.EntityPopulationFields[1].Expression);

        Assert.Equal(["open", "shipped"], withAll.PopulationSegmentFields[0].Values);
        Assert.Null(withAll.PopulationSegmentFields[0].Target);
        Assert.Equal("customer", withAll.PopulationSegmentFields[1].Target);
    }

    [Fact]
    public void AFieldThatLeadsToManyIsWrittenWithItsOneSource()
    {
        var text = SemanticDocument.Write(Customers);

        // The other side of a relation field says the relation field, and one an expression works out says the
        // expression: the entities it takes, and the condition it takes them by.
        Assert.Contains(
            """
              "entityPopulationFields": [
                {
                  "id": "orders",
                  "target": "sales-orders",
                  "relation": "customer"
                },
                {
                  "id": "open-orders",
                  "name": "Open Orders",
                  "target": "sales-orders",
                  "expression": {
                    "piece": "operation",
                    "operation": "where",
                    "receiver": {
                      "piece": "field",
                      "path": [
                        "orders"
                      ]
                    },
                    "arguments": [
                      {
                        "piece": "function",
                        "function": "equals",
            """,
            text);
        Assert.DoesNotContain("filter", text);
    }

    [Fact]
    public void AnExpressionIsWrittenWithTheKindOfEachOfItsPieces()
    {
        var text = SemanticDocument.Write(Customers);
        var customers = SemanticDocument.ReadPopulation(text);
        var withAll = SemanticDocument.ReadPopulation(SemanticDocument.Write(SalesOrdersWithAll));

        Assert.Contains("\"piece\": \"function\"", text);
        Assert.Contains("\"piece\": \"field\"", text);
        Assert.Contains("\"piece\": \"value\"", text);

        Assert.Contains("\"piece\": \"operation\"", text);
        var taken = Assert.IsType<OperationExpression>(customers.EntityPopulationFields[1].Expression);
        Assert.Equal("where", taken.Operation);
        Assert.Equal(["orders"], Assert.IsType<FieldExpression>(taken.Receiver).Path);
        var condition = Assert.IsType<FunctionExpression>(Assert.Single(taken.Arguments));
        Assert.Equal("equals", condition.Function);
        Assert.Equal(["status"], Assert.IsType<FieldExpression>(condition.Arguments[0]).Path);
        var open = Assert.IsType<ValueExpression>(condition.Arguments[1]);
        Assert.Equal((ValueKind.Text, "open"), (open.Kind, open.Text));
        var total = Assert.IsType<OperationExpression>(withAll.PopulationAttributeFields[0].Expression);
        Assert.IsType<MembersExpression>(total.Receiver);
        Assert.Contains("\"piece\": \"members\"", SemanticDocument.Write(SalesOrdersWithAll));
        Assert.Equal("sum", Assert.IsType<FunctionExpression>(total.Arguments[0]).Function);
        Assert.IsType<FieldExpression>(withAll.PopulationSegmentFields[1].Expression);
    }

    [Fact]
    public void TheMembersAtHandAndWhatIsDoneWithManyEntitiesAreWrittenAsPiecesOfTheirOwn()
    {
        // The open orders among the members at hand, and how many of them there are.
        var orders = SalesOrders with
        {
            PopulationSubsetFields =
            [
                new()
                {
                    Id = "open-orders",
                    Name = "Open Orders",
                    Target = "sales-orders",
                    Expression = new OperationExpression
                    {
                        Operation = "where",
                        Receiver = new MembersExpression(),
                        Arguments = [new FieldExpression { Path = ["is-open"] }],
                    },
                },
            ],
            PopulationAttributeFields =
            [
                new()
                {
                    Id = "open-count",
                    Kind = ValueKind.Integer,
                    Expression = new OperationExpression
                    {
                        Operation = "count",
                        Receiver = new FieldExpression { Receiver = new MembersExpression(), Path = ["open-orders"] },
                    },
                },
            ],
        };

        var text = SemanticDocument.Write(orders);

        // The subsets stand between the segments and the attributes, each with the population it holds entities of.
        Assert.Contains(
            """
              "populationSegmentFields": [],
              "populationSubsetFields": [
                {
                  "id": "open-orders",
                  "name": "Open Orders",
                  "target": "sales-orders",
                  "expression": {
                    "piece": "operation",
                    "operation": "where",
                    "receiver": {
                      "piece": "members"
                    },
                    "arguments": [
                      {
                        "piece": "field",
                        "path": [
                          "is-open"
                        ]
                      }
                    ]
                  }
                }
              ],
              "populationAttributeFields": [
                {
                  "id": "open-count",
                  "kind": "integer",
                  "forms": [],
                  "expression": {
                    "piece": "operation",
                    "operation": "count",
                    "receiver": {
                      "piece": "field",
                      "receiver": {
                        "piece": "members"
                      },
                      "path": [
                        "open-orders"
                      ]
                    },
                    "arguments": []
                  }
                }
              ]
            }
            """,
            text);

        // Reading gives the same definition back, from the trees and from the lines a person writes.
        var read = SemanticDocument.ReadPopulation(text);
        Assert.Equal(text, SemanticDocument.Write(read));
        var subset = Assert.Single(read.PopulationSubsetFields);
        Assert.Equal(("open-orders", "Open Orders", "sales-orders"), (subset.Id, subset.Label, subset.Target));
        Assert.IsType<MembersExpression>(Assert.IsType<OperationExpression>(subset.Expression).Receiver);

        var forReading = SemanticDocument.WriteForReading(orders);
        Assert.Contains("\"expression\": \"members().where(is-open)\"", forReading);
        Assert.Contains("\"expression\": \"members().open-orders.count()\"", forReading);
        Assert.Equal(text, SemanticDocument.Write(SemanticDocument.ReadPopulation(forReading)));
    }

    [Fact]
    public void AFieldThatLeadsToManyIsWrittenWithItsOneSourceARelationFieldOrAnExpression()
    {
        var customers = Customers with
        {
            EntityPopulationFields =
            [
                new() { Id = "orders", Target = "sales-orders", Relation = "customer" },
                new() { Id = "open-orders", Target = "sales-orders", Expression = new FieldExpression { Path = ["orders", "open-orders"] } },
            ],
        };

        var text = SemanticDocument.Write(customers);

        // One names the relation field that leads back and the other the expression that works it out, and neither says both.
        Assert.Contains(
            """
              "entityPopulationFields": [
                {
                  "id": "orders",
                  "target": "sales-orders",
                  "relation": "customer"
                },
                {
                  "id": "open-orders",
                  "target": "sales-orders",
                  "expression": {
                    "piece": "field",
                    "path": [
                      "orders",
                      "open-orders"
                    ]
                  }
                }
              ],
            """,
            text);
        var read = SemanticDocument.ReadPopulation(text);
        Assert.Equal(text, SemanticDocument.Write(read));
        Assert.Null(read.EntityPopulationFields[1].Relation);
        Assert.Equal(["orders", "open-orders"], Assert.IsType<FieldExpression>(read.EntityPopulationFields[1].Expression).Path);
        Assert.Contains("\"expression\": \"orders.open-orders\"", SemanticDocument.WriteForReading(customers));

        // A text that names neither is a population as far as reading tells, and is refused by its own check.
        var neither = SemanticDocument.ReadPopulation(
            """
            {
              "singularId": "customer", "pluralId": "customers", "keyFields": ["customer-number"],
              "entityAttributeFields": [{ "id": "customer-number", "kind": "text" }],
              "entityPopulationFields": [{ "id": "orders", "target": "sales-orders" }]
            }
            """);
        Assert.Equal(
            "Field 'orders' of entity 'customer' must say where the entities it leads to come from: either the relation field " +
            "that leads back to it or an expression, and not both.",
            Assert.Throws<ArgumentException>(neither.Check).Message);
    }

    [Fact]
    public void APopulationThatStatesNoSubsetIsWrittenAsItWasBeforeThereWereAny()
    {
        // The text of a definition is what its history and the mark of every page read from it are made of.
        Assert.DoesNotContain("populationSubsetFields", SemanticDocument.Write(SalesOrdersWithAll));
        Assert.DoesNotContain("populationSubsetFields", SemanticDocument.WriteForReading(SalesOrdersWithAll));
        Assert.Empty(SemanticDocument.ReadPopulation(SemanticDocument.Write(SalesOrdersWithAll)).PopulationSubsetFields);

        // A text that states the list with nothing in it says the same.
        var stated = SemanticDocument.ReadPopulation(
            """{ "singularId": "call", "pluralId": "calls", "keyFields": ["id"], "populationSubsetFields": [] }""");
        Assert.Empty(stated.PopulationSubsetFields);
        Assert.DoesNotContain("populationSubsetFields", SemanticDocument.Write(stated));
    }

    [Fact]
    public void WhereAPieceWasReadInALineOfTextIsNoPartOfTheDefinition()
    {
        var typed = SemanticDocument.ReadPopulation(
            """
            {
              "singularId": "call", "pluralId": "calls", "keyFields": ["id"],
              "populationAttributeFields": [{ "id": "n", "kind": "integer", "expression": "members().count()" }]
            }
            """);

        // The piece knows where it stood in the line, and what is saved does not say it.
        Assert.Equal(new ExpressionSpan(10, 7), typed.PopulationAttributeFields[0].Expression!.At);
        Assert.DoesNotContain("\"at\"", SemanticDocument.Write(typed));

        // A text that says a place is not what a definition is written as.
        var refusal = Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(
            """
            {
              "singularId": "call", "pluralId": "calls", "keyFields": ["id"],
              "populationAttributeFields": [{ "id": "n", "kind": "integer", "expression": { "piece": "members", "at": { "start": 0, "length": 9 } } }]
            }
            """));
        Assert.StartsWith("The text is not a population.", refusal.Message);
    }

    [Fact]
    public void ASubsetOrAnOperationThatLeavesOutWhatItMustSayIsRefusedAsItIsRead()
    {
        static string Refusal(string fields) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(
            $$"""{ "singularId": "call", "pluralId": "calls", "keyFields": ["id"], {{fields}} }""")).Message;

        // A subset says which entities it holds, and an operation what it is done with.
        Assert.StartsWith(
            "The text is not a population.",
            Refusal(""" "populationSubsetFields": [{ "id": "hot", "target": "calls" }] """));
        Assert.StartsWith(
            "The text is not a population.",
            Refusal(""" "populationSubsetFields": [{ "id": "hot", "expression": "members().where(is-hot)" }] """));
        Assert.StartsWith(
            "The text is not a population.",
            Refusal(""" "populationSubsetFields": [{ "id": "hot", "target": "calls", "expression": { "piece": "operation", "operation": "where" } }] """));
        Assert.StartsWith(
            "The text is not a population.",
            Refusal(""" "populationSubsetFields": [{ "id": "hot", "target": "calls", "expression": { "piece": "where" } }] """));
    }

    [Fact]
    public void TheMappingOfAPopulationIsWrittenAndReadWithItsDatasetAndColumns()
    {
        var mapping = new PopulationMapping
        {
            Population = "sales-orders",
            Core = new() { Dataset = new("warehouse", "sales_orders"), Fields = [new("order-number", new("order_id")), new("customer", new("customer_id"))] },
        };

        var text = SemanticDocument.Write(mapping);

        // It names its population by the plural ID.
        Assert.Equal(
            """
            {
              "population": "sales-orders",
              "core": {
                "dataset": {
                  "schema": "warehouse",
                  "name": "sales_orders"
                },
                "fields": [
                  {
                    "field": "order-number",
                    "column": {
                      "name": "order_id"
                    }
                  },
                  {
                    "field": "customer",
                    "column": {
                      "name": "customer_id"
                    }
                  }
                ]
              }
            }
            """,
            text);

        var read = SemanticDocument.ReadPopulationMapping(text);

        Assert.Equal("sales-orders", read.Population);
        Assert.Equal(new SqlObjectName("warehouse", "sales_orders"), read.Core.Dataset);
        Assert.Equal([new FieldColumn("order-number", new("order_id")), new FieldColumn("customer", new("customer_id"))], read.Core.Fields);
        Assert.Equal(text, SemanticDocument.Write(read));

        // A mapping that names what it maps as an entity, as one was written before, is none.
        Assert.StartsWith(
            "The text is not the mapping of a population.",
            Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulationMapping(text.Replace("\"population\"", "\"entity\"", StringComparison.Ordinal))).Message);
    }

    [Fact]
    public void ATextThatIsNotWhatADefinitionIsWrittenAsIsRefused()
    {
        string Refusal(string text) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(text)).Message;
        const string ids = """ "singularId": "customer", "pluralId": "customers" """;

        Assert.StartsWith("The text is not a population.", Refusal("not json"));
        Assert.Equal("The text is not a population: it says nothing.", Refusal("null"));

        // It says both its IDs and its key fields, and nothing a population cannot say.
        Assert.StartsWith("The text is not a population.", Refusal("{" + ids + "}"));
        Assert.StartsWith("The text is not a population.", Refusal("""{ "singularId": "customer", "keyFields": [] }"""));
        Assert.StartsWith("The text is not a population.", Refusal("""{ "pluralId": "customers", "keyFields": [] }"""));
        Assert.StartsWith("The text is not a population.", Refusal("{" + ids + """, "keyFields": [], "colour": "red" }"""));
        Assert.StartsWith("The text is not a population.", Refusal("{" + ids + """, "keyFields": [], "entityAttributeFields": [{ "id": "a", "kind": "money" }] }"""));
        Assert.StartsWith("The text is not a population.", Refusal("{" + ids + """, "keyFields": [], "entityAttributeFields": [{ "id": "a", "kind": 0 }] }"""));
        SemanticDocument.ReadPopulation("{" + ids + """, "keyFields": [] }""");

        // An expression is made of its kinds of piece, and of nothing else.
        Assert.StartsWith(
            "The text is not a population.",
            Refusal(
                "{" + ids + """
                  , "keyFields": [],
                  "entityPopulationFields": [{ "id": "open-orders", "target": "sales-orders", "expression": { "piece": "sql", "text": "1 = 1" } }]
                }
                """));
    }

    [Fact]
    public void ADefinitionAsItWasWrittenWhileItWasCalledAnEntityIsNoPopulation()
    {
        string Refusal(string text) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(text)).Message;

        // One ID and one name, the lists of fields under names that did not say their level, and what was said of all of them apart.
        Assert.StartsWith("The text is not a population.", Refusal("""{ "id": "customer", "keyFields": ["customer-number"] }"""));
        Assert.StartsWith(
            "The text is not a population.",
            Refusal("""{ "singularId": "customer", "pluralId": "customers", "name": "Customer", "keyFields": ["customer-number"] }"""));
        foreach (var was in new[] { "attributeFields", "relationFields", "populationFields", "fieldOrder", "segmentFields" })
        {
            Assert.StartsWith(
                "The text is not a population.",
                Refusal($$"""{ "singularId": "customer", "pluralId": "customers", "keyFields": ["customer-number"], "{{was}}": [] }"""));
        }

        Assert.StartsWith(
            "The text is not a population.",
            Refusal("""{ "singularId": "call", "pluralId": "calls", "keyFields": ["id"], "universalPopulation": {} }"""));
    }

    [Fact]
    public void ForAPersonAnExpressionIsWrittenAsALineOfTextAndReadFromEither()
    {
        var forReading = SemanticDocument.WriteForReading(Customers);
        var ofAllForReading = SemanticDocument.WriteForReading(SalesOrdersWithAll);

        Assert.Contains("      \"expression\": \"orders.where(equals(status, \\\"open\\\"))\"", forReading);
        Assert.Contains("      \"expression\": \"customer\"", ofAllForReading);
        Assert.Contains("      \"expression\": \"members().sum(sum(amounts))\"", ofAllForReading);
        Assert.DoesNotContain("piece", forReading);
        Assert.DoesNotContain("piece", ofAllForReading);

        // What is read from the lines is the same definition, and is saved as the trees.
        Assert.Equal(SemanticDocument.Write(Customers), SemanticDocument.Write(SemanticDocument.ReadPopulation(forReading)));
        Assert.Equal(SemanticDocument.Write(SalesOrdersWithAll), SemanticDocument.Write(SemanticDocument.ReadPopulation(ofAllForReading)));
        Assert.Contains("\"piece\": \"function\"", SemanticDocument.Write(Customers));

        // A line may stand beside a tree in the same definition.
        var mixed = SemanticDocument.ReadPopulation(
            """
            {
              "singularId": "customer", "pluralId": "customers", "keyFields": ["customer-number"],
              "entityPopulationFields": [{ "id": "open-orders", "target": "sales-orders", "expression": "orders.where(equals(status, \"open\"))" }],
              "populationAttributeFields": [{ "id": "customers", "kind": "integer", "expression": { "piece": "operation", "operation": "count", "receiver": { "piece": "members" } } }]
            }
            """);
        Assert.Equal("where", Assert.IsType<OperationExpression>(mixed.EntityPopulationFields[0].Expression).Operation);
        Assert.Equal("count", Assert.IsType<OperationExpression>(mixed.PopulationAttributeFields[0].Expression).Operation);
    }

    [Fact]
    public void ALineThatIsNoExpressionIsRefusedInItsOwnWords()
    {
        var refusal = Assert.Throws<ExpressionException>(() => SemanticDocument.ReadPopulation(
            """
            {
              "singularId": "customer", "pluralId": "customers", "keyFields": ["customer-number"],
              "entityPopulationFields": [{ "id": "open-orders", "target": "sales-orders", "expression": "orders.where(equals(status, " }]
            }
            """));

        Assert.Equal(
            "'orders.where(equals(status, ' is not an expression. A field, a value or a function is missing at the end. (At character 29.)",
            refusal.Message);
    }

    [Fact]
    public void WhatIsReadStillHasToPassItsOwnCheck()
    {
        var plural = SemanticDocument.ReadPopulation("""{ "singularId": "customer", "pluralId": "Customers", "keyFields": [] }""");
        var singular = SemanticDocument.ReadPopulation("""{ "singularId": "Customer", "pluralId": "customers", "keyFields": [] }""");

        Assert.StartsWith("'Customers' cannot be the ID of a population.", Assert.Throws<ArgumentException>(plural.Check).Message);
        Assert.StartsWith(
            "'Customer' cannot be the ID of an entity of population 'customers'.", Assert.Throws<ArgumentException>(singular.Check).Message);
    }

    // What a population says of all its entities

    [Fact]
    public void WhatAPopulationSaysOfAllItsEntitiesIsWrittenAfterWhatItSaysOfEachOne()
    {
        var text = SemanticDocument.Write(new Population
        {
            SingularId = "call",
            PluralId = "calls",
            PluralName = "All Calls",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            KeyFields = ["id"],
            PopulationSegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
            PopulationAttributeFields = [new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = new FunctionExpression { Function = "count" } }],
        });

        Assert.Equal(
            """
            {
              "singularId": "call",
              "pluralId": "calls",
              "pluralName": "All Calls",
              "keyFields": [
                "id"
              ],
              "entityAttributeFields": [
                {
                  "id": "id",
                  "kind": "integer",
                  "forms": []
                }
              ],
              "entityRelationFields": [],
              "entityPopulationFields": [],
              "populationSegmentFields": [
                {
                  "id": "channel",
                  "kind": "text",
                  "values": []
                }
              ],
              "populationAttributeFields": [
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
            """,
            text);

        var read = SemanticDocument.ReadPopulation(text);
        Assert.Equal(text, SemanticDocument.Write(read));
        Assert.Equal("All Calls", read.PluralName);
        Assert.Equal("channel", Assert.Single(read.PopulationSegmentFields).Id);
        Assert.Equal("count", Assert.IsType<FunctionExpression>(Assert.Single(read.PopulationAttributeFields).Expression).Function);
    }

    [Fact]
    public void WhatATextLeavesOutThePopulationDoesNotHave()
    {
        // A text states the whole of a population: a list it does not write is an empty one, and nothing is kept from elsewhere.
        var read = SemanticDocument.ReadPopulation("""{ "singularId": "call", "pluralId": "calls", "keyFields": ["id"] }""");

        Assert.Empty(read.EntityAttributeFields);
        Assert.Empty(read.EntityRelationFields);
        Assert.Empty(read.EntityPopulationFields);
        Assert.Empty(read.PopulationSegmentFields);
        Assert.Empty(read.PopulationAttributeFields);
        Assert.Null(read.SingularName);
        Assert.Null(read.PluralName);
        Assert.Null(read.Description);
        Assert.Null(read.RepresentationField);
        Assert.Null(read.EntityFieldOrder);
        Assert.Null(read.PopulationFieldOrder);

        // Written again, each list is there and empty, and what was not said is not written.
        Assert.Equal(
            """
            {
              "singularId": "call",
              "pluralId": "calls",
              "keyFields": [
                "id"
              ],
              "entityAttributeFields": [],
              "entityRelationFields": [],
              "entityPopulationFields": [],
              "populationSegmentFields": [],
              "populationAttributeFields": []
            }
            """,
            SemanticDocument.Write(read));
        Assert.Equal(SemanticDocument.Write(read), SemanticDocument.WriteForReading(read));
    }

    [Fact]
    public void WhatWasKeptIsWrittenForReadingAsItWasWrittenAlsoWhereAPopulationIsNoLongerWrittenThatWay()
    {
        // A population as an earlier version kept it: a field that leads to some orders by a filter beside its relation
        // field, a total that does not say whose members it is of, and a piece nothing reads.
        const string kept =
            """
            {"singularId":"customer","pluralId":"customers","keyFields":["id"],
             "entityPopulationFields":[{"id":"open-orders","target":"orders","relation":"customer","filter":{"piece":"function","function":"equals","arguments":[{"piece":"field","path":["status"]},{"piece":"value","kind":"text","text":"open"}]}}],
             "populationAttributeFields":[{"id":"n","kind":"integer","expression":{"piece":"function","function":"count","arguments":[]}},{"id":"odd","kind":"integer","expression":{"piece":"no-such-piece"}}]}
            """;

        var read = JsonNode.Parse(SemanticDocument.WriteAsKeptForReading(kept))!;

        // Every word of it stays, and each expression is the line it was.
        Assert.Equal(["singularId", "pluralId", "keyFields", "entityPopulationFields", "populationAttributeFields"], read.AsObject().Select(pair => pair.Key));
        var open = read["entityPopulationFields"]![0]!;
        Assert.Equal(("customer", "equals(status, \"open\")"), (open["relation"]!.GetValue<string>(), open["filter"]!.GetValue<string>()));
        Assert.Equal("count()", read["populationAttributeFields"]![0]!["expression"]!.GetValue<string>());

        // What reads as no expression stays as it was kept.
        Assert.Equal("no-such-piece", read["populationAttributeFields"]![1]!["expression"]!["piece"]!.GetValue<string>());

        // Nothing of it is read as a population: that is refused, with what the field is written as now.
        Assert.StartsWith(
            "Field 'open-orders' of population 'customers' has a filter, which a field that leads to many no longer takes",
            Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(kept)).Message);
        Assert.StartsWith(
            "The text is not what was kept of a population.",
            Assert.Throws<ArgumentException>(() => SemanticDocument.WriteAsKeptForReading("{")).Message);
    }

    [Fact]
    public void TheExpressionsOfWhatIsSaidOfAllAreWrittenAsLinesForAPersonAndReadFromEither()
    {
        var calls = CallFixture.Calls;

        var forReading = SemanticDocument.WriteForReading(calls);

        Assert.Contains("\"expression\": \"person.country\"", forReading);
        Assert.Contains("\"expression\": \"members().count()\"", forReading);
        Assert.Contains("\"expression\": \"members().average(duration)\"", forReading);
        Assert.DoesNotContain("piece", forReading);

        // What is read from the lines is the same population, and is saved as the trees.
        Assert.Equal(SemanticDocument.Write(calls), SemanticDocument.Write(SemanticDocument.ReadPopulation(forReading)));
        Assert.Contains("\"piece\": \"operation\"", SemanticDocument.Write(calls));
        Assert.Contains("\"piece\": \"members\"", SemanticDocument.Write(calls));

        var typed = SemanticDocument.ReadPopulation(
            """
            {
              "singularId": "call", "pluralId": "calls", "keyFields": ["id"],
              "populationSegmentFields": [{ "id": "status", "kind": "text", "expression": "status" }],
              "populationAttributeFields": [{ "id": "longest", "kind": "number", "expression": { "piece": "operation", "operation": "maximum", "receiver": { "piece": "members" }, "arguments": [{ "piece": "field", "path": ["duration"] }] } }]
            }
            """);
        Assert.Equal(["status"], Assert.IsType<FieldExpression>(typed.PopulationSegmentFields[0].Expression).Path);
        var longest = Assert.IsType<OperationExpression>(typed.PopulationAttributeFields[0].Expression);
        Assert.Equal("maximum", longest.Operation);
        Assert.IsType<MembersExpression>(longest.Receiver);
        Assert.Equal(["duration"], Assert.IsType<FieldExpression>(Assert.Single(longest.Arguments)).Path);
        Assert.Equal(
            "'members().count(' is not an expression. A field, a value or a function is missing at the end. (At character 17.)",
            Assert.Throws<ExpressionException>(() => SemanticDocument.ReadPopulation(
                """{ "singularId": "call", "pluralId": "calls", "keyFields": ["id"], "populationAttributeFields": [{ "id": "n", "kind": "integer", "expression": "members().count(" }] }""")).Message);
    }

    [Fact]
    public void AFormulaOfAFieldWhatStandsForAnEntityAndTheOrdersOfTheFieldsAreWrittenOnlyWhenTheyAreSaid()
    {
        var lines = new Population
        {
            SingularId = "line",
            PluralId = "lines",
            EntityAttributeFields =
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
            EntityFieldOrder = ["number", "amount", "quantity"],
            PopulationSegmentFields = [new() { Id = "size", Kind = ValueKind.Integer }],
            PopulationAttributeFields = [new() { Id = "line-count", Kind = ValueKind.Integer }],
            PopulationFieldOrder = ["line-count", "size"],
        };

        // Saved as its tree, and for a person as the line it is written as, which is read back the same.
        var saved = SemanticDocument.Write(lines);
        var forReading = SemanticDocument.WriteForReading(lines);
        Assert.Contains("\"function\": \"multiply\"", saved);
        Assert.Contains("\"representationField\": \"number\"", saved);
        Assert.Contains("\"entityFieldOrder\": [", saved);
        Assert.Contains("\"populationFieldOrder\": [", saved);
        Assert.Equal(["number", "amount", "quantity"], SemanticDocument.ReadPopulation(saved).EntityFieldOrder);
        Assert.Equal(["line-count", "size"], SemanticDocument.ReadPopulation(saved).PopulationFieldOrder);
        Assert.Contains("\"expression\": \"multiply(quantity, unit-price)\"", forReading);
        Assert.Equal(saved, SemanticDocument.Write(SemanticDocument.ReadPopulation(saved)));
        Assert.Equal(saved, SemanticDocument.Write(SemanticDocument.ReadPopulation(forReading)));

        // A population that says none of them is written without them.
        var plain = SemanticDocument.Write(SalesOrders);
        Assert.DoesNotContain("expression", plain);
        Assert.DoesNotContain("representationField", plain);
        Assert.DoesNotContain("FieldOrder", plain);
    }

    // References to populations

    [Fact]
    public void AReferenceToAPopulationIsWrittenByItsPluralId()
    {
        Assert.Equal("{\n  \"population\": \"calls\"\n}", SemanticDocument.Write(PopulationRef.Of("calls")));

        Assert.Equal(PopulationRef.Of("calls"), SemanticDocument.ReadPopulationRef("""{ "population": "calls" }"""));
        Assert.Equal(
            PopulationRef.Of("calls"), SemanticDocument.ReadPopulationRef(SemanticDocument.Write(PopulationRef.Of("calls"))));
    }

    [Fact]
    public void ATextThatNamesNoPopulationIsNoReference()
    {
        string Refusal(string text) => Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulationRef(text)).Message;
        const string not = "The text is not a reference to a population. ";
        const string shape = """It is written as {"population": "the plural ID of a population"}.""";

        Assert.Equal(not + "A reference to a population names nothing. " + shape, Refusal("{}"));
        Assert.Equal(
            not + "A reference to a population says population, and not 'entity'. " + shape,
            Refusal("""{ "entity": "call" }"""));

        // A population was named by its entity, as the universal population of it. It is named so no longer.
        Assert.Equal(
            not + "A reference to a population says population, and not 'universalOf'. " + shape,
            Refusal("""{ "universalOf": "call" }"""));
        Assert.Equal(
            not + "A reference to a population says population, and not 'universalOf'. " + shape,
            Refusal("""{ "population": "calls", "universalOf": "call" }"""));
        Assert.Equal(
            not + "A reference to a population says population once, with an ID as text. " + shape, Refusal("""{ "population": 7 }"""));
        Assert.Equal(
            not + "A reference to a population says population once, with an ID as text. " + shape,
            Refusal("""{ "population": "calls", "population": "people" }"""));
        Assert.Equal(not + "A reference to a population is not written that way. " + shape, Refusal("\"calls\""));
        Assert.Equal("The text is not a reference to a population: it says nothing.", Refusal("null"));
    }
}
