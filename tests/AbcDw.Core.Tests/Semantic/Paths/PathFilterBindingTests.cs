using AbcDw.Core.Tests.Semantic.Binding;
using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.Binding.BindingFixture;

namespace AbcDw.Core.Tests.Semantic.Paths;

/// <summary>
/// A selection that is routed along a path, found in the data: which members of each
/// collection are read, which conditions they meet, and which members of the query need one
/// left. A catalog kept in memory stands for the database, which is never asked.
/// </summary>
public sealed class PathFilterBindingTests
{
    private static readonly PopulationMapping[] Mappings =
    [
        Mapped("products", "sales", "product", ("code", "code"), ("name", "title")),
        Mapped("customers", "sales", "customer", ("id", "customer_no"), ("name", "title")),
        Mapped("orders", "sales", "sale", ("id", "sale_no"), ("customer", "customer_ref"), ("placed-on", "placed"), ("status", "state"), ("header-amount", "header_net")),
        Mapped("lines", "sales", "sale_item", ("id", "item_no"), ("order", "sale_ref"), ("product", "product_ref"), ("amount", "net")),
    ];

    private static readonly CatalogRelation[] Relations =
    [
        Relation("sales", "product", CatalogRelationKind.Reference, ["code"], ("code", SqlDataKind.String, false), ("title", SqlDataKind.String, true)),
        Relation("sales", "customer", CatalogRelationKind.Reference, ["customer_no"], ("customer_no", SqlDataKind.Int32, false), ("title", SqlDataKind.String, true)),
        Relation(
            "sales", "sale", CatalogRelationKind.Transformation, ["sale_no"],
            ("sale_no", SqlDataKind.Int32, false), ("customer_ref", SqlDataKind.Int32, true), ("placed", SqlDataKind.Date, true),
            ("state", SqlDataKind.String, true), ("header_net", SqlDataKind.Decimal, true)),
        Relation(
            "sales", "sale_item", CatalogRelationKind.Transformation, ["item_no"],
            ("item_no", SqlDataKind.Int32, false), ("sale_ref", SqlDataKind.Int32, true), ("product_ref", SqlDataKind.String, true),
            ("net", SqlDataKind.Decimal, true)),
    ];

    private static QueryBinding Binding(string json, QueryContext? context, SemanticModel? model = null, PopulationMapping[]? mappings = null) =>
        QueryFixtures.Parse(json).Bind(
            new SemanticLayer { Model = model ?? PathFilterFixture.Model, PopulationMappings = mappings ?? Mappings },
            new BindingCatalog { Relations = Relations },
            context);

    private static QueryPlan Plan(string json, QueryContext? context, SemanticModel? model = null)
    {
        var binding = Binding(json, context, model);
        Assert.Empty(binding.Description.Errors.Select(error => $"{error.Code} {error.Path}: {error.Message}"));
        Assert.Empty(binding.Diagnostics.Select(told => $"{told.Code} {told.Path}: {told.Message}"));
        return binding.Plan!;
    }

    private static QueryPlan Under(string caseId, string? json = null) => Plan(json ?? PathFilterFixture.Sales, PathFilterFixture.ContextOf(caseId));

    private static PlannedNode Node(QueryPlan plan, string id)
    {
        static PlannedNode? Find(PlannedNode node, string id) =>
            node.Id == id ? node : node.Children.Select(child => Find(child.Node, id)).FirstOrDefault(found => found is not null);

        return Find(plan.Root, id) ?? throw new InvalidOperationException($"The plan has no node '{id}'.");
    }

    /// <summary>The path filters that narrow what a row leads to, by their IDs.</summary>
    private static string Narrowed(PlannedRelated related) => string.Join(", ", related.NarrowedAlong.Select(filter => filter.Id));

    /// <summary>What is read beside the rows of a source: each field with the path filters that narrow what it leads to.</summary>
    private static string[] Reads(PlannedSource source) => source.Related.Select(related => $"{related.Through}: {Narrowed(related)}").ToArray();

    private static string[] Conditions(IEnumerable<PlannedPredicate> predicates) =>
        predicates.Where(predicate => predicate.Origin is not PredicateOrigin.Taken).Select(predicate => $"{predicate.Origin} {predicate.Reference}").ToArray();

    /// <summary>Every read beside a row that an expression is worked out from, by the name the plan knows it by.</summary>
    private static IEnumerable<string> ReadBy(PlannedExpression? expression) => expression switch
    {
        PlannedRelatedValue related => [related.Input],
        PlannedFunction function => function.Arguments.SelectMany(ReadBy),
        PlannedMeasure measure => ReadBy(measure.Argument),
        _ => [],
    };

    /// <summary>The read beside the rows of a node that one of its outputs is worked out from.</summary>
    private static PlannedRelated ReadFor(PlannedNode node, string output)
    {
        var alias = Assert.Single(ReadBy(node.Outputs.Single(each => each.Id == output).Value).Distinct());
        return node.Source.Related.Single(related => related.Alias == alias);
    }

    // The plans that are kept

    [Theory]
    [InlineData("paths-base-required", "base-required")]
    [InlineData("paths-local-open", "local-open")]
    public void TheCustomersWithTheirOrdersAreBoundUnderACaseAsItsPlanSays(string name, string caseId) => IsAsKept(name, Under(caseId));

    [Fact]
    public void ACountOfTheCustomersThatShowsNoOrdersIsBoundWithTheMatchItNeeds() =>
        IsAsKept("paths-count", Under("base-required", PathFilterFixture.Count));

    // One read for each set of filters that reaches a collection

    [Theory]
    [InlineData("baseline", "orders: ", "")]
    [InlineData("base-required", "orders: widget", "PathMatch orders")]
    [InlineData("base-optional", "orders: widget-optional", "")]
    [InlineData("local-open", "orders: |orders: widget-open", "")]
    [InlineData("local-open-required", "orders: widget-open-required|orders: ", "PathMatch open-orders")]
    [InlineData("local-large", "orders: |orders: widget-large", "")]
    [InlineData("local-large-required", "orders: widget-large-required|orders: ", "PathMatch large-orders")]
    [InlineData("same-order", "orders: december, widget", "PathMatch orders")]
    [InlineData("same-line", "orders: widget, high-line", "PathMatch orders")]
    [InlineData("inherited-intersection", "orders: widget|orders: widget, gadget-open", "PathMatch orders")]
    [InlineData("multiple-values", "orders: widget-or-gadget", "PathMatch orders")]
    [InlineData("mixed-requirements", "orders: december, widget-optional", "PathMatch orders")]
    [InlineData("trusted-root", "orders: |orders: widget", "Restriction under-limit|PathMatch orders")]
    [InlineData("null-amount", "orders: widget", "PathMatch orders")]
    [InlineData("zero-amount", "orders: widget", "PathMatch orders")]
    public void TheOrdersOfACustomerAreReadOnceForEachSetOfFiltersThatReachesThem(string caseId, string reads, string members)
    {
        var customers = Under(caseId).Root;

        // Every field that is worked out from the orders reads the same orders where the same filters reach it, and
        // orders of its own where others do.
        Assert.Equal(reads.Split('|'), Reads(customers.Source));

        // What a customer needs to be a row, beside what the application requires.
        Assert.Equal(members.Split('|', StringSplitOptions.RemoveEmptyEntries), Conditions(customers.Members.Predicates));
    }

    [Fact]
    public void AFilterOnTheOrdersReachesEveryFieldWorkedOutFromThemInOneRead()
    {
        var customers = Under("base-required").Root;
        var orders = Assert.Single(customers.Source.Related);

        // The orders that are left are those with a line left, and the lines that are left are those of the product.
        Assert.Equal(["PathMatch lines"], Conditions(orders.Conditions));
        var lines = Assert.Single(orders.Source.Related);
        Assert.Equal("widget", Narrowed(lines));
        Assert.Equal(["PathFilter widget"], Conditions(lines.Conditions));

        // All nine columns are worked out from them, the open and the large ones as conditions of their own totals.
        Assert.All(
            customers.Outputs.Where(output => output.Id != "id"),
            output => Assert.Same(orders, ReadFor(customers, output.Id)));
        Assert.Equal(7, orders.Measures.Count);

        // The customer needs one of them: the very count the row shows.
        var match = customers.Members.Predicates.Single(predicate => predicate.Origin is PredicateOrigin.PathMatch);
        var counted = Assert.IsType<PlannedRelatedValue>(Assert.IsType<PlannedFunction>(match.Condition).Arguments[0]);
        Assert.Same(Assert.IsType<PlannedRelatedValue>(customers.Outputs.Single(output => output.Id == "order-count").Value).Measure, counted.Measure);
    }

    [Fact]
    public void AFilterOnTheOpenOrdersIsReadBesideTheOrdersAsTheyAre()
    {
        var customers = Under("local-open").Root;

        // What is worked out from the orders, from the large orders, and from an expression that takes the open ones
        // of the orders where it stands, reads the orders as they are.
        var asTheyAre = customers.Source.Related[0];
        Assert.Empty(asTheyAre.NarrowedAlong);
        Assert.Empty(asTheyAre.Conditions);
        Assert.Empty(Assert.Single(asTheyAre.Source.Related).Conditions);
        Assert.All(
            new[] { "order-count", "revenue", "header-revenue", "large-count", "large-revenue", "inline-open-revenue" },
            output => Assert.Same(asTheyAre, ReadFor(customers, output)));

        // What is worked out from the field the filter names reads the orders it leaves: those with a line of the
        // product, of which each total then takes the open ones.
        var narrowed = customers.Source.Related[1];
        Assert.Equal(["widget-open"], narrowed.NarrowedAlong.Select(filter => filter.Id));
        Assert.Equal(["open-orders", "lines"], narrowed.NarrowedAlong[0].Through);
        Assert.Equal(["PathMatch lines"], Conditions(narrowed.Conditions));
        Assert.Equal(["PathFilter widget-open"], Conditions(Assert.Single(narrowed.Source.Related).Conditions));
        Assert.All(new[] { "open-count", "open-revenue" }, output => Assert.Same(narrowed, ReadFor(customers, output)));
        Assert.All(narrowed.Measures, measure => Assert.Single(measure.Conditions));

        // Nothing is asked of the customers themselves.
        Assert.Empty(customers.Members.Predicates);
    }

    [Fact]
    public void WhatAFieldTakesOfItsMembersIsAskedOfThoseTheFilterLeaves()
    {
        var customers = Under("local-large").Root;
        var large = ReadFor(customers, "large-count");

        // The lines of an order are narrowed first, and an order is large by the lines that are left: the count the
        // field compares is the count of those.
        var lines = Assert.Single(large.Source.Related);
        Assert.Equal(["PathFilter widget-large"], Conditions(lines.Conditions));
        var taken = Assert.Single(Assert.IsType<PlannedRelatedValue>(customers.Outputs.Single(output => output.Id == "large-count").Value).Measure.Conditions);
        Assert.Equal(PredicateOrigin.Taken, taken.Origin);
        Assert.Equal([lines.Alias], ReadBy(taken.Condition));

        // What the orders come to elsewhere is worked out from lines nothing narrows.
        var all = ReadFor(customers, "revenue");
        Assert.NotSame(large, all);
        Assert.Empty(Assert.Single(all.Source.Related).Conditions);
    }

    [Fact]
    public void TheOrderOfTheColumnsChangesNoColumn()
    {
        static string Reversed(string json)
        {
            var query = QueryFixtures.Parse(json);
            var root = (MemberQueryNode)query.Root;
            return SemanticQueryDocument.Write(new SemanticQuery
            {
                Root = new MemberQueryNode { Id = root.Id, Source = root.Source, Fields = [.. root.Fields.Reverse()], Children = root.Children },
            });
        }

        foreach (var caseId in PathFilterFixture.CaseIds)
        {
            var forward = Under(caseId).Root;
            var backward = Under(caseId, Reversed(PathFilterFixture.Sales)).Root;

            // Each column is worked out from orders that the same filters narrow, whichever column asked for them first.
            Assert.Equal(forward.Outputs.Select(output => output.Id).Reverse(), backward.Outputs.Select(output => output.Id));
            Assert.All(
                forward.Outputs.Where(output => output.Id != "id"),
                output => Assert.Equal(Narrowed(ReadFor(forward, output.Id)), Narrowed(ReadFor(backward, output.Id))));
            Assert.Equal(Reads(forward.Source).Order(), Reads(backward.Source).Order());
            Assert.Equal(Conditions(forward.Members.Predicates), Conditions(backward.Members.Predicates));
        }
    }

    // A row opens into the members its totals were made of

    [Fact]
    public void ARowOpensIntoTheVeryMembersTheReadBesideItCounted()
    {
        var plan = Under("local-open");
        var beside = plan.Root.Source.Related[1];
        var opened = Node(plan, "open-orders");

        // The open orders of a customer as a page: those the field takes of its orders that have a line left, which
        // is what the read beside the customer asks of the orders and each of its totals takes of them.
        Assert.Equal(("customers", "open-orders"), (opened.Members.Start!.Node, opened.Members.Start.Through));
        Assert.Equal(
            [PredicateOrigin.Taken, PredicateOrigin.PathMatch], opened.Members.Predicates.Select(predicate => predicate.Origin));
        Assert.Equal(Conditions(beside.Conditions), Conditions(opened.Members.Predicates));

        // The lines of an open order as a page, and as the order's own columns read them: those the filter leaves.
        Assert.Equal(Conditions(Assert.Single(beside.Source.Related).Conditions), Conditions(Node(plan, "open-lines").Members.Predicates));
        Assert.Equal(["PathFilter widget-open"], Conditions(Assert.Single(opened.Source.Related).Conditions));

        // The same order reached through the orders opens into all its lines, and comes to all of them.
        Assert.Empty(Conditions(Node(plan, "orders").Members.Predicates));
        Assert.Empty(Conditions(Node(plan, "lines").Members.Predicates));
        Assert.Empty(Assert.Single(Node(plan, "orders").Source.Related).Conditions);
    }

    [Fact]
    public void PathsThatMeetAtAnOrderAreAskedOfOneOrder()
    {
        var customers = Under("same-order").Root;
        var orders = Assert.Single(customers.Source.Related);

        // One read of the orders: an order that is of the period and has a line of the product. Never two reads that
        // each find an order of their own.
        Assert.Equal(["PathFilter december", "PathMatch lines"], Conditions(orders.Conditions));
        Assert.Equal(["PathFilter widget"], Conditions(Assert.Single(orders.Source.Related).Conditions));

        // And as a page: the orders a customer opens into meet both.
        Assert.Equal(["PathFilter december", "PathMatch lines"], Conditions(Node(Under("same-order"), "orders").Members.Predicates));

        // Two conditions on the lines are asked of the same line.
        var lines = Assert.Single(Assert.Single(Under("same-line").Root.Source.Related).Source.Related);
        Assert.Equal(["PathFilter widget", "PathFilter high-line"], Conditions(lines.Conditions));
    }

    [Fact]
    public void WhatIsSaidOfAFieldAndOfTheFieldItIsWorkedOutFromIsAskedTogether()
    {
        var customers = Under("inherited-intersection").Root;

        // The open orders are read with both filters: a line of an open order meets what is said of the orders and
        // what is said of the open orders.
        var open = ReadFor(customers, "open-count");
        Assert.Equal("widget, gadget-open", Narrowed(open));
        Assert.Equal(["PathFilter widget", "PathFilter gadget-open"], Conditions(Assert.Single(open.Source.Related).Conditions));

        // The large orders are worked out from the orders too, and read the same orders as the orders themselves.
        Assert.Same(ReadFor(customers, "revenue"), ReadFor(customers, "large-count"));
        Assert.Same(ReadFor(customers, "revenue"), ReadFor(customers, "inline-open-revenue"));
        Assert.Equal("widget", Narrowed(ReadFor(customers, "revenue")));
    }

    // What the application requires

    [Fact]
    public void WhatTheApplicationRequiresReadsTheDataAsItIsWhateverIsChosen()
    {
        var customers = Under("trusted-root").Root;

        // The restriction compares what the orders of a customer come to, all of them: it reads orders nothing narrows.
        var restriction = customers.Members.Predicates.Single(predicate => predicate.Origin is PredicateOrigin.Restriction);
        var required = customers.Source.Related.Single(related => related.Alias == Assert.Single(ReadBy(restriction.Condition)));
        Assert.Empty(required.NarrowedAlong);
        Assert.Empty(required.Conditions);
        Assert.Empty(Assert.Single(required.Source.Related).Conditions);

        // The column of the same name shows what the chosen product comes to, from orders of its own.
        var shown = ReadFor(customers, "revenue");
        Assert.NotSame(required, shown);
        Assert.Equal("widget", Narrowed(shown));

        // Both are asked for the same expression, so nothing but what narrows them tells them apart.
        Assert.Equal(required.Through, shown.Through);
    }

    // Whatever the query shows

    [Fact]
    public void AMatchIsNeededOfTheMembersOfATotalAndOfARowAbove()
    {
        var totals = Under("base-required", PathFilterFixture.Totals).Root;

        // Every total is over the customers that have a match, and adds up what is left of each.
        Assert.Equal(["PathMatch orders"], Conditions(totals.Members.Predicates));
        Assert.All(
            totals.Outputs.Select(output => Assert.IsType<PlannedMeasure>(output.Value)),
            measure => Assert.Equal(["PathMatch orders"], Conditions(measure.Members.Predicates)));
        Assert.Equal("widget", Narrowed(Assert.Single(totals.Source.Related)));
    }

    [Fact]
    public void AShareOfAllRowsIsOfTheCustomersThatHaveAMatchAndOfWhatIsLeftOfEach()
    {
        var customers = Under("base-required", PathFilterFixture.Shares).Root;
        var own = Assert.IsType<PlannedMeasure>(customers.Outputs.Single(output => output.Id == "revenue").Value);
        var ofAll = Assert.IsType<PlannedMeasure>(customers.Outputs.Single(output => output.Id == "of-all").Value);

        // What a row comes to is of its own customer, and what it is set against is of all rows: both of the
        // customers that have a match, the second with no row above it and every condition kept.
        Assert.Equal((QueryMeasureScope.Current, true), (own.Scope, own.IsPerRow));
        Assert.Equal((QueryMeasureScope.Total, false), (ofAll.Scope, ofAll.IsPerRow));
        Assert.Equal(["PathMatch orders"], Conditions(own.Members.Predicates));
        Assert.Equal(["PathMatch orders"], Conditions(ofAll.Members.Predicates));
        Assert.Empty(ofAll.Members.Rows);

        // Both add up what is left of each customer's orders, read once.
        var orders = Assert.Single(customers.Source.Related);
        Assert.Equal("widget", Narrowed(orders));
        Assert.Equal([orders.Alias], ReadBy(own.Argument).Distinct());
        Assert.Equal([orders.Alias], ReadBy(ofAll.Argument).Distinct());
    }

    [Fact]
    public void ACollectionOnNoPathIsReadAsItIs()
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
            EntityAttributeFields =
            [
                .. PathFilterFixture.Customers.EntityAttributeFields,
                new() { Id = "returned", Kind = ValueKind.Number, Expression = ExpressionText.Read("returns.sum(amount)") },
            ],
            EntityPopulationFields = [.. PathFilterFixture.Customers.EntityPopulationFields, new() { Id = "returns", Target = "returns", Relation = "customer" }],
        };
        var model = new SemanticModel { Populations = [PathFilterFixture.Products, customers, PathFilterFixture.Orders, PathFilterFixture.Lines, returns] };
        model.Check();
        var binding = QueryFixtures.Parse(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" },
                "fields": [{ "id": "id", "path": "id" }, { "id": "revenue", "path": "revenue" }, { "id": "returned", "path": "returned" }]
              }
            }
            """).Bind(
            new SemanticLayer
            {
                Model = model,
                PopulationMappings = [.. Mappings, Mapped("returns", "sales", "return", ("id", "return_no"), ("customer", "customer_ref"), ("product", "product_ref"), ("amount", "net"))],
            },
            new BindingCatalog
            {
                Relations =
                [
                    .. Relations,
                    Relation(
                        "sales", "return", CatalogRelationKind.Transformation, ["return_no"],
                        ("return_no", SqlDataKind.Int32, false), ("customer_ref", SqlDataKind.Int32, true), ("product_ref", SqlDataKind.String, true),
                        ("net", SqlDataKind.Decimal, true)),
                ],
            },
            PathFilterFixture.ContextOf("base-required"));
        Assert.Empty(binding.Diagnostics.Select(told => told.Message));
        var root = binding.Plan!.Root;

        // The orders are narrowed to those with a line of the product. The returns reach products too, and are read
        // as they are: each collection is narrowed by what names it, and by nothing that happens to lead the same way.
        Assert.Equal(["orders: widget", "returns: "], Reads(root.Source));
        var returned = ReadFor(root, "returned");
        Assert.Empty(returned.Conditions);
        Assert.Empty(returned.Source.Joins);
    }

    [Fact]
    public void AFilterThatAsksForNoMatchAndNarrowsNothingTheQueryReadsIsFoundInTheDataAllTheSame()
    {
        var plan = Under("base-optional", PathFilterFixture.Count);

        // Nothing is asked of the customers, and nothing of their orders is read into a row.
        Assert.Empty(plan.Root.Members.Predicates);
        var orders = Assert.Single(plan.Root.Source.Related);
        Assert.Empty(orders.Measures);
        Assert.Equal("widget-optional", Narrowed(orders));
        Assert.Contains("gives nothing that is read: it is found for the path filters that go through it", plan.ToText());

        // What the filter reads is among what the plan was made from, so a change to it is a change to the plan.
        Assert.Equal(
            ["mapping customers", "mapping lines", "mapping orders", "mapping products", "population customers", "population lines", "population orders", "population products"],
            plan.Dependencies.Where(dependency => dependency.Kind is not "relation").Select(dependency => $"{dependency.Kind} {dependency.Id}"));
        Assert.Contains(plan.Dependencies, dependency => dependency is { Kind: "relation", Id: "sales.product" });

        // One that cannot be found is in the way, whatever the query reads.
        var unmapped = Binding(PathFilterFixture.Count, PathFilterFixture.ContextOf("base-optional"), mappings: [.. Mappings.Where(mapping => mapping.Population != "products")]);
        Assert.Null(unmapped.Plan);
        var told = Assert.Single(unmapped.Diagnostics);
        Assert.Equal(
            (BindingDiagnosticCode.PopulationNotMapped, "$context.pathFilters[0].condition", "population 'products'"), (told.Code, told.Path, told.Reference));
    }

    [Fact]
    public void AFieldBehindAnEntityTheRowLeadsToIsOnNoPath()
    {
        // The lines of an order are narrowed. What the customer of the order has of its orders is another matter: a
        // path is followed from the row, and not back through the entity the row leads to.
        var orders = Plan(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "orders" },
                "fields": [{ "id": "id", "path": "id" }, { "id": "own", "path": "revenue" }, { "id": "of-customer", "path": "customer.revenue" }]
              }
            }
            """,
            new() { PathFilters = [new("widget", ["lines"], PathFilterFixture.PathFilter("widget").Condition)] }).Root;

        Assert.Equal("widget", Narrowed(ReadFor(orders, "own")));
        var ofCustomer = ReadFor(orders, "of-customer");
        Assert.Equal("customer.orders", ofCustomer.Through);
        Assert.Empty(ofCustomer.NarrowedAlong);
        Assert.Empty(Assert.Single(ofCustomer.Source.Related).Conditions);
    }

    [Fact]
    public void NoTextOfAPlanHoldsWhatWasChosen()
    {
        var plan = Under("same-order");

        // The product and the two days are values the plan sends.
        Assert.Contains(plan.Constants, constant => constant is { Kind: ValueKind.Text, Text: "W" });
        Assert.Contains(plan.Constants, constant => constant is { Kind: ValueKind.Date, Text: "2026-12-01" });
        Assert.Contains(plan.Constants, constant => constant is { Kind: ValueKind.Date, Text: "2026-12-31" });

        // Its text names the filters by their IDs and the fields they are followed by, and holds none of the values.
        var text = plan.ToText();
        Assert.Contains("narrowed along path filter december, which is followed through orders\n", text);
        Assert.Contains("narrowed along path filter widget, which is followed through orders > lines\n", text);
        Assert.Matches(@"meets path filter widget: equals\(r1r1j1\.code, :c\d+\)\n", text);
        Assert.DoesNotContain("2026-12", text);
        Assert.DoesNotContain("\"W\"", text);
        Assert.DoesNotMatch(@"[(, ]W[),]", text);
    }
}
