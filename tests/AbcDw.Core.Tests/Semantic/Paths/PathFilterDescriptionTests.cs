using System.Text.Json;
using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Paths;

/// <summary>
/// A selection that is routed along a path, as a query is described with it: which fields
/// each path filter is followed by, where in the query it applies, how much of its path is
/// still ahead there, and which members need a match. Nothing here reads data.
/// </summary>
/// <remarks>
/// The query is the one the cases are asked with: a row for each customer that opens into
/// its orders, its open orders, and its large orders, each of which opens into its lines.
/// </remarks>
public sealed class PathFilterDescriptionTests
{
    private static readonly string Sales = PathFilterFixture.Sales;

    private const string Count = PathFilterFixture.Count;

    private static QueryDescription Described(string json, QueryContext? context, SemanticModel? model = null)
    {
        var description = QueryFixtures.Parse(json).Describe(model ?? PathFilterFixture.Model, context);
        Assert.Empty(description.Errors.Select(error => $"{error.Code} {error.Path}: {error.Message}"));
        return description;
    }

    private static QueryDescription Under(string caseId) => Described(Sales, PathFilterFixture.ContextOf(caseId));

    private static QueryNodeDescription Node(QueryDescription description, string id)
    {
        static QueryNodeDescription? Find(QueryNodeDescription node, string id) =>
            node.Id == id ? node : node.Children.Select(child => Find(child.Node, id)).FirstOrDefault(found => found is not null);

        return Find(description.Root!, id) ?? throw new InvalidOperationException($"The query has no node '{id}'.");
    }

    /// <summary>The path filters that apply at a node, each as its ID, the fields still ahead, and the field it was inherited from.</summary>
    private static string[] Paths(QueryDescription description, string node) => Node(description, node).Paths
        .Select(path => $"{path.Filter}: {(path.Remaining.Count == 0 ? "here" : string.Join(" > ", path.Remaining))}{(path.InheritedFrom is { } from ? $", from {from}" : "")}")
        .ToArray();

    private static string[] Matches(QueryMembers members) => members.Matches.Select(match => $"{match.Through}: {string.Join(", ", match.Filters)}").ToArray();

    private static string[] Matches(QueryDescription description, string node) => Matches(Node(description, node).Members);

    private static string[] Met(QueryDescription description, string node) => [.. Node(description, node).Members.PathFilters];

    // The fixture

    [Fact]
    public void TheModelOfTheCasesHoldsAndIsMadeOfEveryExpressionTheFileGives()
    {
        PathFilterFixture.Model.Check();

        Assert.NotEmpty(PathFilterFixture.Expressions);
        Assert.Empty(PathFilterFixture.Expressions.Where(expression => !expression.IsDefined).Select(expression => expression.Name));
        Assert.Equal(15, PathFilterFixture.CaseIds.Count);
        Assert.Equal(10, PathFilterFixture.PathFilterIds.Count);
    }

    // Where a path leads

    [Theory]
    [InlineData("widget", "orders of customer > lines of order", true)]
    [InlineData("widget-optional", "orders of customer > lines of order", false)]
    [InlineData("widget-open", "open-orders of customer, from orders > lines of order", false)]
    [InlineData("widget-open-required", "open-orders of customer, from orders > lines of order", true)]
    [InlineData("widget-large", "large-orders of customer, from orders > lines of order", false)]
    [InlineData("widget-large-required", "large-orders of customer, from orders > lines of order", true)]
    [InlineData("gadget-open", "open-orders of customer, from orders > lines of order", false)]
    [InlineData("high-line", "orders of customer > lines of order", true)]
    [InlineData("widget-or-gadget", "orders of customer > lines of order", true)]
    public void APathFilterIsFollowedByTheFieldsItNamesEachFoundOnTheEntityTheStepBeforeLeadsTo(string id, string route, bool requiresMatch)
    {
        var found = Assert.Single(Described(Sales, new() { PathFilters = [PathFilterFixture.PathFilter(id)] }).PathFilters);

        // Each field with the entity that has it, and the fields it is worked out from: what narrows those narrows it.
        Assert.Equal(id, found.Id);
        Assert.Equal(
            route,
            string.Join(" > ", found.Through.Select(step => $"{step.Field} of {step.Of}{(step.StartsFrom.Count > 0 ? $", from {string.Join(", ", step.StartsFrom)}" : "")}")));
        Assert.Equal(["order", "line"], found.Through.Select(step => step.LeadsTo));

        // The condition is about one member of the collection the last field leads to.
        Assert.Equal("line", found.Entity);
        Assert.Equal(requiresMatch, found.RequireMatch);
    }

    [Fact]
    public void APathOfOneFieldEndsAtTheMembersThatFieldLeadsTo()
    {
        var december = Assert.Single(Described(Sales, new() { PathFilters = [PathFilterFixture.PathFilter("december")] }).PathFilters);

        var orders = Assert.Single(december.Through);
        Assert.Equal(("orders", "customer", "order"), (orders.Field, orders.Of, orders.LeadsTo));
        Assert.Empty(orders.StartsFrom);
        Assert.Equal(("order", true), (december.Entity, december.RequireMatch));
    }

    [Fact]
    public void AFieldWorkedOutFromAFieldThatIsItselfWorkedOutStartsFromBoth()
    {
        // The late open orders of a customer are worked out from its open orders, which are worked out from its orders.
        var customers = PathFilterFixture.Customers with
        {
            EntityPopulationFields =
            [
                .. PathFilterFixture.Customers.EntityPopulationFields,
                new() { Id = "december-open-orders", Target = "orders", Expression = ExpressionText.Read("open-orders.where(greater-than-or-equals(placed-on, 2026-12-01))") },
            ],
        };
        var model = new SemanticModel { Populations = [PathFilterFixture.Products, customers, PathFilterFixture.Orders, PathFilterFixture.Lines] };
        model.Check();
        var context = new QueryContext
        {
            PathFilters =
            [
                PathFilterFixture.PathFilter("widget"),
                PathFilterFixture.PathFilter("gadget-open"),
                new("late", ["december-open-orders", "lines"], ExpressionText.Read("greater-than(amount, 100)"), RequireMatch: false),
            ],
        };
        var description = Described(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "id", "path": "id" }],
                "children": [
                  { "scope": "related", "through": "december-open-orders", "node": { "id": "late", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "id", "path": "id" }] } },
                  { "scope": "related", "through": "open-orders", "node": { "id": "open", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "id", "path": "id" }] } },
                  { "scope": "related", "through": "orders", "node": { "id": "every", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "id", "path": "id" }] } }
                ]
              }
            }
            """,
            context,
            model);

        Assert.Equal(["open-orders", "orders"], description.PathFilters[2].Through[0].StartsFrom);

        // What is said of a field holds for every field worked out from it, however far, and for no field it is
        // worked out from: the orders are narrowed by the one, the open orders by two, the late open ones by all three.
        Assert.Equal(["widget: lines"], Paths(description, "every"));
        Assert.Equal(["widget: lines, from orders", "gadget-open: lines"], Paths(description, "open"));
        Assert.Equal(["widget: lines, from orders", "gadget-open: lines, from open-orders", "late: lines"], Paths(description, "late"));
        Assert.Equal(["lines: widget, gadget-open, late"], Matches(description, "late"));
    }

    // Which members need a match

    [Theory]
    [InlineData("baseline")]
    [InlineData("base-required", "orders: widget")]
    [InlineData("base-optional")]
    [InlineData("local-open")]
    [InlineData("local-open-required", "open-orders: widget-open-required")]
    [InlineData("local-large")]
    [InlineData("local-large-required", "large-orders: widget-large-required")]
    [InlineData("same-order", "orders: december, widget")]
    [InlineData("same-line", "orders: widget, high-line")]
    [InlineData("inherited-intersection", "orders: widget")]
    [InlineData("multiple-values", "orders: widget-or-gadget")]
    [InlineData("mixed-requirements", "orders: december, widget-optional")]
    [InlineData("trusted-root", "orders: widget")]
    [InlineData("null-amount", "orders: widget")]
    [InlineData("zero-amount", "orders: widget")]
    public void ACustomerNeedsAMemberLeftOfEachCollectionAPathThatAsksForAMatchStartsWith(string caseId, params string[] matches)
    {
        var customers = Under(caseId).Root!.Members;

        // One collection for each first field, with every filter that narrows it, and needed where any of them asks.
        Assert.Equal(matches, Matches(customers));

        // No path ends at the customers themselves, and what the application requires of them is kept beside it.
        Assert.Empty(customers.PathFilters);
        string[] required = caseId == "trusted-root" ? ["under-limit"] : [];
        Assert.Equal(required, customers.Context);
    }

    [Fact]
    public void WhatIsNeededOfTheCustomersHoldsWhateverTheQueryShows()
    {
        // A count of the customers shows nothing of their orders, and is of the customers that have a line left all the same.
        var required = Described(Count, PathFilterFixture.ContextOf("base-required")).Root!;
        Assert.Equal(["orders: widget"], Matches(required.Members));
        Assert.Equal(["orders: widget"], Matches(Assert.IsType<QueryMeasureDescription>(required.Columns[0].Measure).Members));

        // Where no match is asked for, nothing is needed of the customers, and the path is found and kept all the same.
        var optional = Described(Count, PathFilterFixture.ContextOf("base-optional"));
        Assert.Empty(optional.Root!.Members.Matches);
        Assert.Equal(["widget-optional: orders > lines"], Paths(optional, "all"));
        Assert.Equal("widget-optional", Assert.Single(optional.PathFilters).Id);
    }

    [Fact]
    public void ATotalOverAllRowsAndTheMembersOfARowAboveKeepWhatIsNeededOfTheCustomers()
    {
        var description = Described(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "customers" },
                "attributes": [{ "id": "customers", "attribute": "customer-count" }],
                "children": [{
                  "scope": "parentMembers",
                  "node": {
                    "id": "each", "kind": "aggregate", "source": { "population": "customers" },
                    "attributes": [{ "id": "revenue", "attribute": "total-revenue" }],
                    "calculations": [{ "id": "share", "divide": [{ "attribute": "total-revenue" }, { "attribute": "total-revenue", "scope": "total" }] }]
                  }
                }]
              }
            }
            """,
            PathFilterFixture.ContextOf("base-required"));

        // The members of the row above are handed down as they are, with what narrows what they lead to.
        Assert.Equal(["orders: widget"], Matches(description, "each"));
        Assert.Equal(["widget: orders > lines"], Paths(description, "each"));

        // A total over all rows leaves the rows out and nothing else: it is of the customers that have a match.
        var share = Node(description, "each").Columns.Single(column => column.Id == "share").Divide!;
        Assert.Equal(QueryMeasureScope.Total, share[1].Scope);
        Assert.Equal(["orders: widget"], Matches(share[1].Members));
        Assert.Empty(share[1].Members.Within);
    }

    // Where a path applies

    [Fact]
    public void AFilterOnTheOrdersNarrowsEveryFieldWorkedOutFromThem()
    {
        var description = Under("base-required");

        // At the customers the whole path is ahead.
        Assert.Equal(["widget: orders > lines"], Paths(description, "customers"));

        // Through the orders it is a step further, and an order is one that has a line left.
        Assert.Equal(["widget: lines"], Paths(description, "orders"));
        Assert.Equal(["lines: widget"], Matches(description, "orders"));
        Assert.Empty(Met(description, "orders"));

        // The open and the large orders are worked out from the orders, so what is said of the orders holds for them.
        Assert.Equal(["widget: lines, from orders"], Paths(description, "open-orders"));
        Assert.Equal(["lines: widget"], Matches(description, "open-orders"));
        Assert.Equal(["widget: lines, from orders"], Paths(description, "large-orders"));
        Assert.Equal(["lines: widget"], Matches(description, "large-orders"));

        // At the lines the path ends: each line meets the condition, by whichever orders it was reached.
        foreach (var lines in new[] { "lines", "open-lines", "large-lines" })
        {
            Assert.Equal(["widget: here"], Paths(description, lines));
            Assert.Equal(["widget"], Met(description, lines));
            Assert.Empty(Matches(description, lines));
        }
    }

    [Fact]
    public void AFilterOnTheOpenOrdersStaysOnThatBranch()
    {
        var description = Under("local-open");

        Assert.Equal(["widget-open: open-orders > lines"], Paths(description, "customers"));
        Assert.Empty(Matches(description, "customers"));

        // The orders and the large orders are not worked out from the open orders: nothing narrows them or their lines.
        foreach (var untouched in new[] { "orders", "lines", "large-orders", "large-lines" })
        {
            Assert.Empty(Paths(description, untouched));
            Assert.Empty(Matches(description, untouched));
            Assert.Empty(Met(description, untouched));
        }

        // An open order is one that has a line left, and its lines are those that meet the condition. So the same
        // order opens into other lines through the open orders than through the orders.
        Assert.Equal(["widget-open: lines"], Paths(description, "open-orders"));
        Assert.Equal(["lines: widget-open"], Matches(description, "open-orders"));
        Assert.Equal(["widget-open: here"], Paths(description, "open-lines"));
        Assert.Equal(["widget-open"], Met(description, "open-lines"));
    }

    [Fact]
    public void WhatIsSaidOfAFieldAndOfTheFieldItIsWorkedOutFromHoldsTogether()
    {
        var description = Under("inherited-intersection");

        // The open orders are narrowed by what is said of the orders and by what is said of them: a line of an open
        // order meets both. The orders and the large orders are narrowed by the first alone.
        Assert.Equal(["widget: lines, from orders", "gadget-open: lines"], Paths(description, "open-orders"));
        Assert.Equal(["lines: widget, gadget-open"], Matches(description, "open-orders"));
        Assert.Equal(["widget", "gadget-open"], Met(description, "open-lines"));
        Assert.Equal(["widget: lines"], Paths(description, "orders"));
        Assert.Equal(["widget"], Met(description, "lines"));
        Assert.Equal(["widget: lines, from orders"], Paths(description, "large-orders"));
        Assert.Equal(["widget"], Met(description, "large-lines"));

        // Only the first asks for a match.
        Assert.Equal(["orders: widget"], Matches(description, "customers"));
    }

    [Fact]
    public void PathsThatShareTheirFirstFieldsMeetAtTheSameMember()
    {
        // December is about an order and the widget about a line of an order: one order meets the first and has a line
        // that meets the second.
        var sameOrder = Under("same-order");
        Assert.Equal(["december: orders", "widget: orders > lines"], Paths(sameOrder, "customers"));
        Assert.Equal(["december: here", "widget: lines"], Paths(sameOrder, "orders"));
        Assert.Equal(["december"], Met(sameOrder, "orders"));
        Assert.Equal(["lines: widget"], Matches(sameOrder, "orders"));
        Assert.Equal(["widget"], Met(sameOrder, "lines"));

        // Two conditions on the lines are met by the same line.
        var sameLine = Under("same-line");
        Assert.Equal(["lines: widget, high-line"], Matches(sameLine, "orders"));
        Assert.Equal(["widget", "high-line"], Met(sameLine, "lines"));
    }

    [Fact]
    public void AFieldOfAMemberThatReadsACollectionReadsWhatThePathsLeaveOfIt()
    {
        var description = Described(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" },
                "fields": [
                  { "id": "all", "path": "orders.total-revenue" }, { "id": "open", "path": "open-orders.total-revenue" },
                  { "id": "revenue", "path": "revenue" }
                ]
              }
            }
            """,
            PathFilterFixture.ContextOf("local-open"));
        QueryMembers Read(string column) => description.Root!.Columns.Single(each => each.Id == column).Related!.Members;

        // What the open orders come to is of the open orders that have a line left. What the orders come to is not narrowed.
        Assert.Equal(["lines: widget-open"], Matches(Read("open")));
        Assert.Empty(Matches(Read("all")));
        Assert.Empty(Matches(Read("revenue")));
        Assert.Equal(("orders", "customers"), (Read("revenue").Start!.Through, Read("revenue").Start!.Node));
    }

    [Fact]
    public void ACollectionThatIsOnNoPathIsLeftAsItIs()
    {
        // Returns are of a customer and of a product as lines are, by fields no path names.
        var returns = new Population
        {
            SingularId = "return",
            PluralId = "returns",
            PluralName = "Returns",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "amount", Kind = ValueKind.Number }],
            EntityRelationFields = [new() { Id = "customer", Target = "customer" }, new() { Id = "product", Target = "product" }],
            KeyFields = ["id"],
        };
        var customers = PathFilterFixture.Customers with
        {
            EntityPopulationFields = [.. PathFilterFixture.Customers.EntityPopulationFields, new() { Id = "returns", Target = "returns", Relation = "customer" }],
        };
        var model = new SemanticModel { Populations = [PathFilterFixture.Products, customers, PathFilterFixture.Orders, PathFilterFixture.Lines, returns] };
        model.Check();

        var description = Described(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "id", "path": "id" }],
                "children": [
                  { "scope": "related", "through": "returns", "node": { "id": "returns", "kind": "members", "source": { "population": "returns" }, "fields": [{ "id": "id", "path": "id" }] } },
                  { "scope": "related", "through": "orders", "node": {
                      "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "id", "path": "id" }],
                      "children": [{ "scope": "related", "through": "customer", "node": {
                          "id": "buyer", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "id", "path": "id" }],
                          "children": [{ "scope": "related", "through": "orders", "node": { "id": "again", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "id", "path": "id" }] } }]
                      } }]
                  } }
                ]
              }
            }
            """,
            PathFilterFixture.ContextOf("base-required"),
            model);

        // The returns of a customer reach products too, and are on no path.
        Assert.Empty(Paths(description, "returns"));
        Assert.Empty(Matches(description, "returns"));

        // A field that leads to one entity is no step of a path: the customer an order leads to is another row, and
        // what that row leads to is not what the path set out from.
        Assert.Equal(["widget: lines"], Paths(description, "orders"));
        Assert.Empty(Paths(description, "buyer"));
        Assert.Empty(Matches(description, "buyer"));
        Assert.Empty(Paths(description, "again"));
        Assert.Empty(Matches(description, "again"));
    }

    [Fact]
    public void AQueryAskedWithNoPathFilterIsDescribedAsItAlwaysWas()
    {
        var plain = Described(Sales, null);
        var empty = Described(Sales, new());

        Assert.Empty(plain.PathFilters);
        Assert.Empty(Paths(plain, "customers"));
        Assert.Empty(Matches(plain, "open-orders"));
        Assert.Equal(SemanticQueryDocument.Write(plain), SemanticQueryDocument.Write(empty));
        Assert.DoesNotContain("pathFilters", SemanticQueryDocument.Write(plain));
        Assert.DoesNotContain("\"paths\"", SemanticQueryDocument.Write(plain));
        Assert.DoesNotContain("\"matches\"", SemanticQueryDocument.Write(plain));
    }

    [Fact]
    public void ADescriptionIsWrittenWithThePathsAndWithNothingThatWasChosen()
    {
        using var written = JsonDocument.Parse(SemanticQueryDocument.Write(Under("local-open")));
        var root = written.RootElement.GetProperty("root");

        // The filter as the model has it: its fields, each with where it is declared and where it leads.
        var filter = Assert.Single(written.RootElement.GetProperty("pathFilters").EnumerateArray());
        Assert.Equal(
            """{"id":"widget-open","through":[{"field":"open-orders","of":"customer","leadsTo":"order","startsFrom":["orders"]},{"field":"lines","of":"order","leadsTo":"line"}],"entity":"line","requireMatch":false}""",
            JsonSerializer.Serialize(filter));

        // Where it applies, and what it asks of the members there.
        Assert.Equal("""[{"filter":"widget-open","remaining":["open-orders","lines"]}]""", JsonSerializer.Serialize(root.GetProperty("paths")));
        var open = root.GetProperty("children").EnumerateArray().Single(child => child.GetProperty("through").GetString() == "open-orders").GetProperty("node");
        Assert.Equal("""[{"through":"lines","filters":["widget-open"]}]""", JsonSerializer.Serialize(open.GetProperty("members").GetProperty("matches")));
        var lines = open.GetProperty("children")[0].GetProperty("node");
        Assert.Equal("""["widget-open"]""", JsonSerializer.Serialize(lines.GetProperty("members").GetProperty("pathFilters")));
        Assert.Equal("""[{"filter":"widget-open","remaining":[]}]""", JsonSerializer.Serialize(lines.GetProperty("paths")));

        // What was chosen is no part of it: the condition is not written, and the product is named nowhere.
        var text = SemanticQueryDocument.Write(Described(Sales, PathFilterFixture.ContextOf("same-order")));
        Assert.DoesNotContain("\"W\"", text);
        Assert.DoesNotContain("2026-12", text);
        Assert.DoesNotContain("condition", text);
    }

    [Fact]
    public void WhatIsInheritedIsWrittenWithTheFieldItComesFrom()
    {
        using var written = JsonDocument.Parse(SemanticQueryDocument.Write(Under("base-required")));
        var open = written.RootElement.GetProperty("root").GetProperty("children").EnumerateArray()
            .Single(child => child.GetProperty("through").GetString() == "open-orders").GetProperty("node");

        Assert.Equal("""[{"filter":"widget","remaining":["lines"],"inheritedFrom":"orders"}]""", JsonSerializer.Serialize(open.GetProperty("paths")));
        Assert.Equal(
            """[{"through":"orders","filters":["widget"]}]""",
            JsonSerializer.Serialize(written.RootElement.GetProperty("root").GetProperty("members").GetProperty("matches")));
    }

    // What is refused

    private static (string Code, string Path, string Message)[] Refused(params QueryPathFilter[] filters) => Refused(new QueryContext { PathFilters = filters });

    private static (string Code, string Path, string Message)[] Refused(QueryContext context, string? query = null) =>
        QueryFixtures.Parse(query ?? Sales).Describe(PathFilterFixture.Model, context).Errors.Select(error => (error.Code, error.Path, error.Message)).ToArray();

    private static QueryPathFilter Filter(string condition, params string[] through) => new("chosen", through, ExpressionText.Read(condition));

    private const string GoesOnFromAnOrder = "The fields of entity 'order' that lead to many entities are: lines.";

    [Fact]
    public void APathThatNamesNoFieldIsRefused()
    {
        Assert.Equal(
            [
                (
                    QueryErrorCode.EmptyPath, "$context.pathFilters[0].through",
                    "Path filter 'chosen' of the context names no field to follow. A path filter is about what an entity of the root leads to: " +
                    "it names the fields that lead there from entity 'customer', in order. What is about that entity itself is a filter of the context."),
            ],
            Refused(Filter("equals(name, \"Alice\")")));
    }

    [Fact]
    public void AStepThatLeadsToNoCollectionIsRefusedWithTheFilterTheStepAndTheEntityItWasFollowedFrom()
    {
        // A value of an order.
        Assert.Equal(
            [
                (
                    QueryErrorCode.PathStepNotCollection, "$context.pathFilters[0].through[1]",
                    "Path filter 'chosen' of the context follows field 'status' of entity 'order', which is a value and leads nowhere. A step of " +
                    $"a path is a field that leads to many entities, and what one of them has is asked in the condition. {GoesOnFromAnOrder}"),
            ],
            Refused(Filter("is-open", "orders", "status")));

        // A field that leads to one entity: it is followed in the condition.
        Assert.Equal(
            [
                (
                    QueryErrorCode.PathStepNotCollection, "$context.pathFilters[0].through[1]",
                    "Path filter 'chosen' of the context follows field 'customer' of entity 'order', which leads to one entity. A step of a path " +
                    $"is a field that leads to many entities. A field that leads to one entity is followed in the condition, as in customer.id. {GoesOnFromAnOrder}"),
            ],
            Refused(Filter("is-open", "orders", "customer")));
        Assert.Equal(
            [
                (
                    QueryErrorCode.PathStepNotCollection, "$context.pathFilters[0].through[2]",
                    "Path filter 'chosen' of the context follows field 'product' of entity 'line', which leads to one entity. A step of a path " +
                    "is a field that leads to many entities. A field that leads to one entity is followed in the condition, as in product.code. " +
                    "No field of entity 'line' leads to many entities, so a path ends before it."),
            ],
            Refused(Filter("equals(code, \"W\")", "orders", "lines", "product")));
    }

    [Fact]
    public void AStepTheEntityDoesNotHaveIsRefusedAndAWayIsNeverGuessedAt()
    {
        Assert.Equal(
            [
                (
                    QueryErrorCode.UnknownPathStep, "$context.pathFilters[0].through[1]",
                    $"Path filter 'chosen' of the context follows field 'shipments' of entity 'order', which the entity does not have. {GoesOnFromAnOrder}"),
            ],
            Refused(Filter("is-open", "orders", "shipments")));

        // The lines of a customer are reached through its orders, and are no field of the customer: nothing looks for a way.
        var skipped = Assert.Single(Refused(Filter("equals(product.code, \"W\")", "lines")));
        Assert.Equal((QueryErrorCode.UnknownPathStep, "$context.pathFilters[0].through[0]"), (skipped.Code, skipped.Path));
        Assert.EndsWith("The fields of entity 'customer' that lead to many entities are: orders, open-orders, large-orders.", skipped.Message);

        // A way through several fields is written as its steps.
        Assert.Equal(
            [
                (
                    QueryErrorCode.UnknownPathStep, "$context.pathFilters[0].through[0]",
                    "Path filter 'chosen' of the context names 'orders.lines' as one step of its path, which is a way through several fields. " +
                    "A step names one field: 'orders', then 'lines'."),
            ],
            Refused(Filter("equals(product.code, \"W\")", "orders.lines")));

        var blank = Assert.Single(Refused(Filter("is-open", "orders", "")));
        Assert.Equal((QueryErrorCode.UnknownPathStep, "$context.pathFilters[0].through[1]"), (blank.Code, blank.Path));
        Assert.StartsWith("Path filter 'chosen' of the context names no field at step 2 of its path.", blank.Message);
    }

    [Fact]
    public void AConditionThatIsNotTrueOrFalseForOneMemberIsRefused()
    {
        // A value that is no condition.
        var value = Assert.Single(Refused(Filter("status", "orders")));
        Assert.Equal((QueryErrorCode.FilterNotBoolean, "$context.pathFilters[0].condition"), (value.Code, value.Path));
        Assert.StartsWith("The condition of path filter 'chosen' of the context must be true or false for each member", value.Message);

        // Values that cannot be set beside each other.
        var mistyped = Assert.Single(Refused(Filter("equals(status, 5)", "orders")));
        Assert.Equal((QueryErrorCode.InvalidFilter, "$context.pathFilters[0].condition"), (mistyped.Code, mistyped.Path));

        // A field of another entity than the one the path ends at.
        var elsewhere = Assert.Single(Refused(Filter("equals(status, \"open\")", "orders", "lines")));
        Assert.Equal((QueryErrorCode.InvalidFilter, "$context.pathFilters[0].condition"), (elsewhere.Code, elsewhere.Path));

        // A rank is among members, and says nothing of one.
        var ranked = Assert.Single(Refused(Filter("equals(quartile(header-amount), 1)", "orders")));
        Assert.Equal((QueryErrorCode.InvalidFilter, "$context.pathFilters[0].condition"), (ranked.Code, ranked.Path));
        Assert.Contains("ranks each member among the others", ranked.Message);
    }

    [Fact]
    public void AConditionThatReadsAnotherCollectionIsRefusedByWhateverWayItReadsIt()
    {
        const string asked =
            "It is about one entity 'order' of the collection its path ends at, and reads what that entity has and what the entity leads to " +
            "one of. A condition that reads another collection is not asked along a path yet.";

        // Named in the condition.
        Assert.Equal(
            [
                (
                    QueryErrorCode.PathConditionAcrossCollection, "$context.pathFilters[0].condition",
                    $"The condition of path filter 'chosen' of the context reads field 'lines' of entity 'order', which leads to many entities. {asked}"),
            ],
            Refused(Filter("greater-than(lines.count(), 1)", "orders")));

        // In the expression of a field the condition reads.
        Assert.Equal(
            [
                (
                    QueryErrorCode.PathConditionAcrossCollection, "$context.pathFilters[0].condition",
                    "The condition of path filter 'chosen' of the context reads field 'lines' of entity 'order', which leads to many entities, " +
                    $"by way of field 'revenue' of entity 'order'. {asked}"),
            ],
            Refused(Filter("greater-than(revenue, 100)", "orders")));

        // Behind a field that leads to one entity, named or in the expression of a field of that entity.
        var behind = Assert.Single(Refused(Filter("greater-than(order.lines.count(), 1)", "orders", "lines")));
        Assert.Equal(QueryErrorCode.PathConditionAcrossCollection, behind.Code);
        Assert.StartsWith("The condition of path filter 'chosen' of the context reads field 'lines' of entity 'order', which leads to many entities. It is about one entity 'line'", behind.Message);
        var behindAField = Assert.Single(Refused(Filter("greater-than(order.customer.revenue, 100)", "orders", "lines")));
        Assert.Equal(QueryErrorCode.PathConditionAcrossCollection, behindAField.Code);
        Assert.Contains("reads field 'orders' of entity 'customer', which leads to many entities, by way of field 'revenue' of entity 'customer'", behindAField.Message);

        // What a member has, what works that out from the member alone, and what the member leads to one of are read.
        Assert.Empty(Refused(Filter("and(is-open, greater-than(header-amount, 100))", "orders")));
        Assert.Empty(Refused(Filter("equals(product.name, \"Widget\")", "orders", "lines")));
        Assert.Empty(Refused(Filter("equals(order.customer.name, \"Alice\")", "orders", "lines")));
    }

    [Fact]
    public void AnIdIsOfOneThingInTheContextAndIsWrittenAsIdsAre()
    {
        var context = new QueryContext
        {
            Restrictions = [new("chosen", "customer", ExpressionText.Read("not-equals(name, \"Dana\")"))],
            PathFilters = [Filter("is-open", "orders"), Filter("is-open", "open-orders"), new("Not An Id", ["orders"], ExpressionText.Read("is-open"))],
        };

        Assert.Equal(
            [
                (QueryErrorCode.DuplicateContextId, "$context.pathFilters[0].id", "More than one restriction, filter, or path filter of the context has the ID 'chosen'."),
                (QueryErrorCode.DuplicateContextId, "$context.pathFilters[1].id", "More than one restriction, filter, or path filter of the context has the ID 'chosen'."),
            ],
            Refused(context).Take(2));
        Assert.Equal((QueryErrorCode.InvalidId, "$context.pathFilters[2].id"), (Refused(context)[2].Code, Refused(context)[2].Path));
        Assert.Equal(3, Refused(context).Length);
    }

    [Fact]
    public void EveryPathFilterIsCheckedWhateverTheQueryReadsAndAllThatIsWrongIsToldAtOnce()
    {
        // The count of the customers reads nothing of orders. A filter that asks for no match would change nothing
        // of it, and is in the way all the same: nothing is asked with something of the context left out.
        var context = new QueryContext
        {
            PathFilters =
            [
                new("first", ["orders", "status"], ExpressionText.Read("is-open"), RequireMatch: false),
                PathFilterFixture.PathFilter("widget-optional"),
                new("third", ["orders"], ExpressionText.Read("greater-than(revenue, 100)"), RequireMatch: false),
            ],
        };

        Assert.Equal(
            [
                (QueryErrorCode.PathStepNotCollection, "$context.pathFilters[0].through[1]"),
                (QueryErrorCode.PathConditionAcrossCollection, "$context.pathFilters[2].condition"),
            ],
            Refused(context, Count).Select(error => (error.Code, error.Path)));
    }

    [Fact]
    public void WhatIsAboutAnotherEntityThanTheRootSaysTheWayToItAsAPathFilter()
    {
        // A filter of the context that is about an order names no way to the orders of a customer, and is refused as before.
        var filter = Assert.Single(Refused(new QueryContext { Filters = [new("december", "order", PathFilterFixture.PathFilter("december").Condition)] }));
        Assert.Equal((QueryErrorCode.IncompatibleContext, "$context.filters[0].entity"), (filter.Code, filter.Path));

        // The same condition with its way is a path filter.
        Assert.Empty(Refused(PathFilterFixture.PathFilter("december")));
    }

    [Fact]
    public void AMissingPathFilterOrConditionIsTold()
    {
        var context = new QueryContext { PathFilters = [null!, new("chosen", ["orders"], null!), new("other", null!, ExpressionText.Read("is-open"))] };

        Assert.Equal(
            [
                (QueryErrorCode.MissingProperty, "$context.pathFilters[0]"),
                (QueryErrorCode.MissingProperty, "$context.pathFilters[1].condition"),
                (QueryErrorCode.EmptyPath, "$context.pathFilters[2].through"),
            ],
            Refused(context).Select(error => (error.Code, error.Path)));
    }

    // Before anything is looked for in the data

    [Fact]
    public void APathThatCannotBeFollowedIsWhatIsWrongWithTheQueryAndNothingIsLookedForInTheData()
    {
        var layer = new SemanticLayer { Model = PathFilterFixture.Model, PopulationMappings = [] };

        // Nothing is mapped, and that is not what is told: the path is wrong before any mapping is asked for.
        var wrong = QueryFixtures.Parse(Sales).Bind(layer, new BindingCatalog { Relations = [] }, new() { PathFilters = [Filter("is-open", "orders", "status")] });

        Assert.Equal(QueryErrorCode.PathStepNotCollection, Assert.Single(wrong.Description.Errors).Code);
        Assert.Empty(wrong.Diagnostics);
        Assert.Null(wrong.Plan);
    }
}
