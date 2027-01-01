using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Query;

/// <summary>A query, its context, and its description as JSON: what is written, what is read, and what is refused as it is read.</summary>
public sealed class SemanticQueryDocumentTests
{
    /// <summary>What is wrong with a text that is no query: the code, the path, and the node of each.</summary>
    private static (string Code, string Path, string? Node)[] Faults(string json)
    {
        var query = SemanticQueryDocument.ReadQuery(json, out var errors);
        Assert.Null(query);
        Assert.NotEmpty(errors);
        return errors.Select(error => (error.Code, error.Path, error.Node)).ToArray();
    }

    private static string Message(string json)
    {
        SemanticQueryDocument.ReadQuery(json, out var errors);
        return Assert.Single(errors).Message;
    }

    private const string Fields = """ "fields": [{ "id": "status", "path": "status" }] """;

    private const string OfAllCalls = """ "source": { "population": "calls" } """;

    // Kinds and scopes

    [Fact]
    public void ANodeSaysWhichOfTheTwoKindsItIs()
    {
        Assert.Equal(
            [(QueryErrorCode.MissingKind, "$.root.kind", "calls")],
            Faults($$"""{ "root": { "id": "calls", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            [(QueryErrorCode.UnknownKind, "$.root.kind", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "rows", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            [(QueryErrorCode.UnknownKind, "$.root.kind", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": 1, {{OfAllCalls}}, {{Fields}} } }"""));

        Assert.Equal(
            "Node 'calls' does not say its kind: members, or aggregate.",
            Message($$"""{ "root": { "id": "calls", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            "Node 'calls' says a kind there is not, \"rows\". A node is of members, or aggregate.",
            Message($$"""{ "root": { "id": "calls", "kind": "rows", {{OfAllCalls}}, {{Fields}} } }"""));
    }

    [Fact]
    public void ANodeSaysOnlyWhatItsKindSays()
    {
        Assert.Equal(
            [(QueryErrorCode.UnknownProperty, "$.root.segments", "calls"), (QueryErrorCode.UnknownProperty, "$.root.calculations", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, {{Fields}}, "segments": [], "calculations": [] } }"""));
        Assert.Equal(
            [(QueryErrorCode.UnknownProperty, "$.root.fields", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "aggregate", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            [(QueryErrorCode.UnknownProperty, "$.root.limit", "calls"), (QueryErrorCode.UnknownProperty, "$.root.fields[0].label", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, "limit": 10, "fields": [{ "id": "s", "path": "status", "label": "Status" }] } }"""));
        Assert.Equal([(QueryErrorCode.UnknownProperty, "$.page", null)], Faults($$"""{ "page": 2, "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, {{Fields}} } }"""));

        Assert.Equal(
            "Node 'calls' is aggregate, and says 'fields', which only a node of members says. An aggregate node says segments, " +
            "attributes, calculations, and subsets.",
            Message($$"""{ "root": { "id": "calls", "kind": "aggregate", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            "Node 'calls' does not say 'limit'. It says: id, kind, source, filter, sorts, children, fields.",
            Message($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, {{Fields}}, "limit": 10 } }"""));
    }

    [Fact]
    public void AChildSaysWhereItsMembersStartFromAndAMeasureOverWhichMembersItIs()
    {
        static string With(string child) =>
            $$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, {{Fields}}, "children": [{{child}}] } }""";
        const string node = """ "node": { "id": "again", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "status", "path": "status" }] } """;

        Assert.Equal([(QueryErrorCode.MissingScope, "$.root.children[0].scope", "calls")], Faults(With($$"""{ {{node}} }""")));
        Assert.Equal([(QueryErrorCode.UnknownScope, "$.root.children[0].scope", "calls")], Faults(With($$"""{ "scope": "siblings", {{node}} }""")));
        Assert.Equal([(QueryErrorCode.MissingProperty, "$.root.children[0].node", "calls")], Faults(With("""{ "scope": "parentMembers" }""")));
        Assert.Equal(
            [(QueryErrorCode.UnknownScope, "$.root.calculations[0].measure.scope", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "aggregate", {{OfAllCalls}}, "calculations": [{ "id": "n", "measure": { "attribute": "total-calls", "scope": "grandparent" } }] } }"""));

        Assert.Equal(
            "A child of node 'calls' does not say where its members start from: parentMembers, or related.",
            Message(With($$"""{ {{node}} }""")));
    }

    // The population a node asks

    [Fact]
    public void ANodeAsksAPopulationByItsPluralId()
    {
        static string With(string source) => $$"""{ "root": { "id": "calls", "kind": "members", "source": {{source}}, {{Fields}} } }""";
        const string shape = "It is written as {\"population\": \"the plural ID of a population\"}.";

        Assert.Equal(PopulationRef.Of("calls"), QueryFixtures.Parse(With("""{ "population": "calls" }""")).Root.Source);
        Assert.Equal([(QueryErrorCode.InvalidSource, "$.root.source", "calls")], Faults(With("{}")));
        Assert.Equal([(QueryErrorCode.InvalidSource, "$.root.source", "calls")], Faults(With("\"calls\"")));
        Assert.Equal([(QueryErrorCode.InvalidSource, "$.root.source.entity", "calls")], Faults(With("""{ "entity": "call" }""")));
        Assert.Equal([(QueryErrorCode.InvalidSource, "$.root.source.population", "calls")], Faults(With("""{ "population": 7 }""")));
        Assert.Equal(
            [(QueryErrorCode.MissingProperty, "$.root.source", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{Fields}} } }"""));

        // A population was once named by its entity, as the universal population of it. A source that still says so is refused.
        Assert.Equal(
            [(QueryErrorCode.InvalidSource, "$.root.source.universalOf", "calls")],
            Faults(With("""{ "universalOf": "call" }""")));
        Assert.Equal(
            [(QueryErrorCode.InvalidSource, "$.root.source.universalOf", "calls")],
            Faults(With("""{ "population": "calls", "universalOf": "call" }""")));
        Assert.Equal(
            "Node 'calls' names the population it asks with 'universalOf', as something that is no reference to one. " + shape,
            Message(With("""{ "universalOf": "call" }""")));
        Assert.Equal("Node 'calls' names no population to ask. " + shape, Message(With("{}")));
        Assert.Equal(
            "Node 'calls' does not name the population it asks as one is named. " + shape,
            Message(With("\"calls\"")));

        // A source names one population, once: the second name is not taken in place of the first.
        Assert.Equal(
            [(QueryErrorCode.InvalidSource, "$.root.source.population", "calls")],
            Faults(With("""{ "population": "calls", "population": "people" }""")));
        Assert.Equal(
            "Node 'calls' names the population it asks more than once. " + shape,
            Message(With("""{ "population": "calls", "population": "people" }""")));
    }

    // Everything else that a text can get wrong

    [Fact]
    public void ATextThatIsNoQueryIsRefusedWithWhereAndWhy()
    {
        Assert.Equal([(QueryErrorCode.InvalidJson, "$", null)], Faults("{ \"root\": "));
        Assert.Equal([(QueryErrorCode.InvalidValue, "$", null)], Faults("[]"));
        Assert.Equal([(QueryErrorCode.MissingProperty, "$.root", null)], Faults("{}"));
        Assert.Equal([(QueryErrorCode.InvalidValue, "$.root", null)], Faults("""{ "root": "calls" }"""));
        Assert.Equal(
            [(QueryErrorCode.MissingProperty, "$.root.id", null)],
            Faults($$"""{ "root": { "kind": "members", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            [(QueryErrorCode.InvalidValue, "$.root.id", null)],
            Faults($$"""{ "root": { "id": 7, "kind": "members", {{OfAllCalls}}, {{Fields}} } }"""));
        Assert.Equal(
            [(QueryErrorCode.DuplicateProperty, "$.root.fields", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, {{Fields}}, {{Fields}} } }"""));
        Assert.Equal(
            [(QueryErrorCode.InvalidValue, "$.root.fields", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, "fields": { "id": "status", "path": "status" } } }"""));
        Assert.Equal(
            [(QueryErrorCode.MissingProperty, "$.root.fields[0].path", "calls"), (QueryErrorCode.InvalidValue, "$.root.fields[1]", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, "fields": [{ "id": "status" }, "status"] } }"""));
        Assert.Equal(
            [(QueryErrorCode.InvalidValue, "$.root.sorts[0].direction", "calls"), (QueryErrorCode.MissingProperty, "$.root.sorts[1].output", "calls")],
            Faults($$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, {{Fields}}, "sorts": [{ "output": "status", "direction": "up" }, {}] } }"""));
    }

    [Fact]
    public void ACalculationIsOneMeasureOrOneDivision()
    {
        static string With(string calculation) =>
            $$"""{ "root": { "id": "calls", "kind": "aggregate", {{OfAllCalls}}, "calculations": [{{calculation}}] } }""";
        const string measure = """{ "attribute": "total-calls" }""";

        Assert.Equal([(QueryErrorCode.EmptyCalculation, "$.root.calculations[0]", "calls")], Faults(With("""{ "id": "none" }""")));
        Assert.Equal(
            [(QueryErrorCode.AmbiguousCalculation, "$.root.calculations[0]", "calls")],
            Faults(With($$"""{ "id": "both", "measure": {{measure}}, "divide": [{{measure}}, {{measure}}] }""")));
        Assert.Equal(
            [(QueryErrorCode.MissingProperty, "$.root.calculations[0].measure.attribute", "calls")],
            Faults(With("""{ "id": "n", "measure": { "scope": "current" } }""")));
        Assert.Equal(
            [(QueryErrorCode.UnknownProperty, "$.root.calculations[0].divide[1].by", "calls")],
            Faults(With($$"""{ "id": "n", "divide": [{{measure}}, { "attribute": "total-calls", "by": "state" }] }""")));

        // Anything else worked out from measures is not said yet: no formula is read, and no SQL.
        Assert.Equal([(QueryErrorCode.UnknownProperty, "$.root.calculations[0].formula", "calls")], Faults(With("""{ "id": "n", "formula": "a / b" }"""))[..1]);
    }

    [Fact]
    public void AFilterIsReadAsAnExpressionFromItsTreeOrItsLine()
    {
        static string With(string filter) =>
            $$"""{ "root": { "id": "calls", "kind": "members", {{OfAllCalls}}, "filter": {{filter}}, {{Fields}} } }""";

        Assert.Equal([(QueryErrorCode.InvalidExpression, "$.root.filter", "calls")], Faults(With("\"equals(status, \"")));
        Assert.Equal([(QueryErrorCode.InvalidExpression, "$.root.filter", "calls")], Faults(With("""{ "piece": "sql", "text": "1 = 1" }""")));
        Assert.Equal([(QueryErrorCode.InvalidExpression, "$.root.filter", "calls")], Faults(With("7")));
        Assert.Equal(
            "'equals(status, ' is not an expression. A field, a value or a function is missing at the end. (At character 16.)",
            Message(With("\"equals(status, \"")));

        var fromLine = QueryFixtures.Parse(With("""  "equals(status, \"hot\")"  """));
        var fromTree = QueryFixtures.Parse(With(
            """{ "piece": "function", "function": "equals", "arguments": [{ "piece": "field", "path": ["status"] }, { "piece": "value", "kind": "text", "text": "hot" }] }"""));

        // What is written is the tree, as a definition is saved, or the line when a person is to read it.
        Assert.Equal(SemanticQueryDocument.Write(fromLine), SemanticQueryDocument.Write(fromTree));
        Assert.Contains("\"piece\": \"function\"", SemanticQueryDocument.Write(fromLine));
        Assert.Contains("""    "filter": "equals(status, \"hot\")",""", SemanticQueryDocument.Write(fromTree, expressionsAsText: true));
        Assert.Equal(
            SemanticQueryDocument.Write(fromLine),
            SemanticQueryDocument.Write(QueryFixtures.Parse(SemanticQueryDocument.Write(fromTree, expressionsAsText: true))));
    }

    // Writing

    [Fact]
    public void AQueryIsWrittenWithWhatItSaysAndNothingThatIsEmpty()
    {
        var query = new SemanticQuery
        {
            Root = new MemberQueryNode
            {
                Id = "customers",
                Source = PopulationRef.Of("customers"),
                Fields = [new("name", "name")],
                Sorts = [new("name", QuerySortDirection.Descending)],
                Children =
                [
                    new()
                    {
                        Scope = QueryChildScope.Related,
                        Through = "open-orders",
                        Node = new AggregateQueryNode
                        {
                            Id = "orders",
                            Source = PopulationRef.Of("orders"),
                            Attributes = [new("count", "order-count")],
                            Calculations = [new() { Id = "share", Divide = [new("total-amount"), new("total-amount", QueryMeasureScope.Total)] }],
                        },
                    },
                ],
            },
        };

        var text = SemanticQueryDocument.Write(query);

        Assert.Equal(
            """
            {
              "root": {
                "id": "customers",
                "kind": "members",
                "source": {
                  "population": "customers"
                },
                "fields": [
                  {
                    "id": "name",
                    "path": "name"
                  }
                ],
                "sorts": [
                  {
                    "output": "name",
                    "direction": "descending"
                  }
                ],
                "children": [
                  {
                    "scope": "related",
                    "through": "open-orders",
                    "node": {
                      "id": "orders",
                      "kind": "aggregate",
                      "source": {
                        "population": "orders"
                      },
                      "attributes": [
                        {
                          "id": "count",
                          "attribute": "order-count"
                        }
                      ],
                      "calculations": [
                        {
                          "id": "share",
                          "divide": [
                            {
                              "attribute": "total-amount",
                              "scope": "current"
                            },
                            {
                              "attribute": "total-amount",
                              "scope": "total"
                            }
                          ]
                        }
                      ]
                    }
                  }
                ]
              }
            }
            """,
            text);
        Assert.DoesNotContain("\r", text);

        // Reading it gives the same query, which is described without a fault.
        var read = QueryFixtures.Parse(text);
        Assert.Equal(text, SemanticQueryDocument.Write(read));
        Assert.True(read.Describe(QueryFixtures.Shop).IsValid);

        // A measure that says no scope is over the members of its row, and a sort that says no direction is ascending.
        var defaults = QueryFixtures.Parse(
            """{ "root": { "id": "n", "kind": "aggregate", "source": { "population": "orders" }, "attributes": [{ "id": "c", "attribute": "order-count" }], "calculations": [{ "id": "m", "measure": { "attribute": "order-count" } }], "sorts": [{ "output": "c" }] } }""");
        Assert.Contains("\"scope\": \"current\"", SemanticQueryDocument.Write(defaults));
        Assert.Contains("\"direction\": \"ascending\"", SemanticQueryDocument.Write(defaults));
    }

    [Fact]
    public void AMeasureIsWrittenWithTheFilterItIsWorkedOutOver()
    {
        const string typed =
            """{ "root": { "id": "n", "kind": "aggregate", "source": { "population": "orders" }, "calculations": [{ "id": "open", "divide": [{ "attribute": "order-count", "filter": "equals(status, \"open\")" }, { "attribute": "order-count" }] }] } }""";

        var query = QueryFixtures.Parse(typed);

        var measures = Assert.IsType<AggregateQueryNode>(query.Root).Calculations[0].Divide!;
        Assert.Equal("equals", Assert.IsType<FunctionExpression>(measures[0].Filter).Function);
        Assert.Null(measures[1].Filter);

        // For a person the filter is the line it was typed as, and what is kept is its tree. Either is read back the same.
        var forReading = SemanticQueryDocument.Write(query, expressionsAsText: true);
        var kept = SemanticQueryDocument.Write(query);
        Assert.Contains(
            """
                      {
                        "attribute": "order-count",
                        "scope": "current",
                        "filter": "equals(status, \"open\")"
                      },
                      {
                        "attribute": "order-count",
                        "scope": "current"
                      }
            """,
            forReading);
        Assert.Contains("\"piece\": \"function\"", kept);
        Assert.Equal(kept, SemanticQueryDocument.Write(QueryFixtures.Parse(forReading)));
        Assert.Equal(kept, SemanticQueryDocument.Write(QueryFixtures.Parse(kept)));
        Assert.True(query.Describe(QueryFixtures.Shop).IsValid);

        // A measure says its attribute, its scope and its filter, and nothing else: the population it was once given is refused.
        Assert.Equal(
            [(QueryErrorCode.UnknownProperty, "$.root.calculations[0].measure.population", "n")],
            Faults("""{ "root": { "id": "n", "kind": "aggregate", "source": { "population": "orders" }, "calculations": [{ "id": "open", "measure": { "attribute": "order-count", "population": { "population": "open-orders" } } }] } }"""));
    }

    [Fact]
    public void AContextIsReadAndWrittenBesideTheQuery()
    {
        const string text =
            """
            {
              "restrictions": [{ "id": "answered", "entity": "call", "condition": "not-equals(status, \"missed\")" }],
              "filters": [{ "id": "period", "entity": "call", "condition": "greater-than-or-equals(placed-on, 2026-01-01)" }]
            }
            """;

        var context = SemanticQueryDocument.ReadContext(text, out var errors);

        Assert.Empty(errors);
        Assert.NotNull(context);
        Assert.Equal(("answered", "call"), (context.Restrictions[0].Id, context.Restrictions[0].Entity));
        Assert.Equal("greater-than-or-equals", Assert.IsType<FunctionExpression>(context.Filters[0].Condition).Function);

        var forReading = SemanticQueryDocument.Write(context, expressionsAsText: true);
        Assert.Contains("\"condition\": \"greater-than-or-equals(placed-on, 2026-01-01)\"", forReading);
        Assert.Contains("\"piece\": \"function\"", SemanticQueryDocument.Write(context));
        Assert.Equal(forReading, SemanticQueryDocument.Write(SemanticQueryDocument.ReadContext(forReading, out _)!, expressionsAsText: true));
        Assert.Equal("{}", SemanticQueryDocument.Write(new QueryContext()));

        // With the query it narrows, it is described.
        var described = QueryFixtures.Parse(QueryFixtures.Read("calls-by-country.query.json")).Describe(QueryFixtures.Calls, context);
        Assert.Equal(["answered", "period"], described.Root!.Members.Context);

        // What is wrong with a context is told with paths of its own.
        Assert.Null(SemanticQueryDocument.ReadContext(
            """{ "filters": [{ "id": "period", "condition": "status = hot" }, { "id": "p", "entity": "call" }], "expanded": ["US"] }""", out var wrong));
        Assert.Equal(
            [
                (QueryErrorCode.UnknownProperty, "$context.expanded"),
                (QueryErrorCode.MissingProperty, "$context.filters[0].entity"),
                (QueryErrorCode.InvalidExpression, "$context.filters[0].condition"),
                (QueryErrorCode.MissingProperty, "$context.filters[1].condition"),
            ],
            wrong.Select(error => (error.Code, error.Path)));
    }

    [Fact]
    public void APathFilterOfAContextIsReadAndWrittenWithTheFieldsItIsFollowedBy()
    {
        const string text =
            """
            {
              "restrictions": [{ "id": "known", "entity": "customer", "condition": "not-equals(name, \"nobody\")" }],
              "pathFilters": [
                { "id": "widget", "through": ["orders", "lines"], "condition": "equals(product.code, \"W\")" },
                { "id": "december", "through": ["open-orders"], "condition": "greater-than-or-equals(placed-on, 2026-12-01)", "requireMatch": false }
              ]
            }
            """;

        var context = SemanticQueryDocument.ReadContext(text, out var errors);

        Assert.Empty(errors);
        Assert.NotNull(context);
        Assert.Equal(["widget", "december"], context.PathFilters.Select(filter => filter.Id));
        Assert.Equal(["orders", "lines"], context.PathFilters[0].Through);
        Assert.Equal("equals", Assert.IsType<FunctionExpression>(context.PathFilters[0].Condition).Function);

        // A path filter asks for a match where it does not say.
        Assert.Equal([true, false], context.PathFilters.Select(filter => filter.RequireMatch));

        // It is written with all it says, as a line or as a tree, and is read back the same.
        var forReading = SemanticQueryDocument.Write(context, expressionsAsText: true);
        using var written = System.Text.Json.JsonDocument.Parse(forReading);
        Assert.Equal(
            """{"id":"december","through":["open-orders"],"condition":"greater-than-or-equals(placed-on, 2026-12-01)","requireMatch":false}""",
            System.Text.Json.JsonSerializer.Serialize(written.RootElement.GetProperty("pathFilters")[1]));
        Assert.True(written.RootElement.GetProperty("pathFilters")[0].GetProperty("requireMatch").GetBoolean());
        Assert.Equal(forReading, SemanticQueryDocument.Write(SemanticQueryDocument.ReadContext(forReading, out _)!, expressionsAsText: true));
        var asTrees = SemanticQueryDocument.Write(context);
        Assert.Contains("\"piece\": \"function\"", asTrees);
        Assert.Equal(asTrees, SemanticQueryDocument.Write(SemanticQueryDocument.ReadContext(asTrees, out _)!));

        // What is wrong with one is told with its path.
        Assert.Null(SemanticQueryDocument.ReadContext(
            """
            {
              "pathFilters": [
                { "id": "a", "through": "orders", "condition": "is-open" },
                { "id": "b", "through": ["orders", 2], "condition": "is-open", "requireMatch": "yes" },
                { "id": "c", "condition": "is-open" },
                { "id": "d", "through": ["orders"], "route": "orders" },
                { "through": ["orders"], "condition": "status = open" }
              ]
            }
            """,
            out var wrong));
        Assert.Equal(
            [
                (QueryErrorCode.InvalidValue, "$context.pathFilters[0].through"),
                (QueryErrorCode.InvalidValue, "$context.pathFilters[1].through[1]"),
                (QueryErrorCode.InvalidValue, "$context.pathFilters[1].requireMatch"),
                (QueryErrorCode.MissingProperty, "$context.pathFilters[2].through"),
                (QueryErrorCode.UnknownProperty, "$context.pathFilters[3].route"),
                (QueryErrorCode.MissingProperty, "$context.pathFilters[3].condition"),
                (QueryErrorCode.MissingProperty, "$context.pathFilters[4].id"),
                (QueryErrorCode.InvalidExpression, "$context.pathFilters[4].condition"),
            ],
            wrong.Select(error => (error.Code, error.Path)));
    }

    [Fact]
    public void WhatIsWrongWithAQueryIsWrittenInThePlaceOfItsDescription()
    {
        var query = QueryFixtures.Parse(
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "regions", "kind": "aggregate", "source": { "population": "calls" }, "filter": "equals(status, \"hot\")",
                    "segments": [{ "id": "label", "segment": "region" }] } }]
              }
            }
            """);

        var text = SemanticQueryDocument.Write(query.Describe(QueryFixtures.Calls));

        Assert.Equal(
            """
            {
              "errors": [
                {
                  "code": "UnknownSegment",
                  "path": "$.root.children[0].node.segments[0].segment",
                  "node": "regions",
                  "message": "Node 'regions' asks for segment 'region', which population 'calls' does not have."
                }
              ]
            }
            """,
            text);
    }
}
