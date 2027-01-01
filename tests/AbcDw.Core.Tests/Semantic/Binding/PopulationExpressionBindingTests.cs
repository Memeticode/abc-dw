using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.Binding.BindingFixture;

namespace AbcDw.Core.Tests.Semantic.Binding;

/// <summary>
/// Many entities an expression gives, found in the data: the members at hand, those of them a
/// condition or a subset takes, and the entities a field leads to, by a relation field or by
/// an expression. What is made of them is worked out over the members that are meant, each
/// thing over its own.
/// </summary>
public sealed class PopulationExpressionBindingTests
{
    private static readonly PopulationMapping CustomerMapped = Mapped("customers", "crm", "account", ("id", "account_no"), ("name", "title"), ("region", "area"));

    private static readonly PopulationMapping OrderMapped = Mapped(
        "orders", "warehouse", "fact_sale", ("id", "sale_key"), ("status", "state_code"), ("amount", "net"), ("is-overdue", "late"), ("customer", "account_ref"));

    private static readonly PopulationMapping TicketMapped = Mapped("tickets", "support", "ticket", ("id", "ticket_no"), ("is-urgent", "urgent"), ("customer", "account_ref"));

    private static readonly CatalogRelation AccountsWithAreas = Relation(
        "crm", "account", CatalogRelationKind.Reference, ["account_no"],
        ("account_no", SqlDataKind.Int32, false), ("title", SqlDataKind.String, true), ("area", SqlDataKind.String, true));

    private static readonly CatalogRelation SalesWithLate = Relation(
        "warehouse", "fact_sale", CatalogRelationKind.Transformation, ["sale_key"],
        ("sale_key", SqlDataKind.Int64, false), ("state_code", SqlDataKind.String, true), ("net", SqlDataKind.Decimal, true),
        ("late", SqlDataKind.Boolean, true), ("account_ref", SqlDataKind.Int32, true));

    private static readonly CatalogRelation SupportTickets = Relation(
        "support", "ticket", CatalogRelationKind.Reference, ["ticket_no"],
        ("ticket_no", SqlDataKind.Int64, false), ("urgent", SqlDataKind.Boolean, true), ("account_ref", SqlDataKind.Int32, true));

    private static QueryBinding Binding(string json, SemanticModel? model = null) => QueryFixtures.Parse(json).Bind(
        new SemanticLayer { Model = model ?? OpenOrderFixture.Model, PopulationMappings = [CustomerMapped, OrderMapped, TicketMapped] },
        new BindingCatalog { Relations = [AccountsWithAreas, SalesWithLate, SupportTickets] });

    private static QueryPlan Plan(string json, SemanticModel? model = null)
    {
        var binding = Binding(json, model);
        Assert.Empty(binding.Description.Errors);
        Assert.Empty(binding.Diagnostics.Select(told => told.Message));
        return binding.Plan!;
    }

    /// <summary>A query of one node that shows fields of each member of a population.</summary>
    private static string Members(string population, params string[] fields) =>
        "{\"root\":{\"id\":\"asked\",\"kind\":\"members\",\"source\":{\"population\":\"" + population + "\"},\"fields\":["
        + string.Join(",", fields.Select(field => "{\"id\":\"" + field + "\",\"path\":\"" + field + "\"}")) + "]}}";

    /// <summary>A query of one row that shows attributes of a population.</summary>
    private static string Together(string population, params string[] attributes) =>
        "{\"root\":{\"id\":\"asked\",\"kind\":\"aggregate\",\"source\":{\"population\":\"" + population + "\"},\"attributes\":["
        + string.Join(",", attributes.Select(attribute => "{\"id\":\"" + attribute + "\",\"attribute\":\"" + attribute + "\"}")) + "]}}";

    private static Expression Said(string text) => ExpressionText.Read(text);

    private static EntityAttributeField Worked(string id, ValueKind kind, string expression) => new() { Id = id, Kind = kind, Expression = Said(expression) };

    /// <summary>The fixture with more fields of a customer, of an order, and more that the orders say of all of them.</summary>
    private static SemanticModel With(
        IEnumerable<EntityAttributeField>? ofCustomer = null,
        IEnumerable<EntityPopulationField>? customerLeadsTo = null,
        IEnumerable<EntityAttributeField>? ofOrder = null,
        IEnumerable<PopulationAttributeField>? ofAllOrders = null,
        IEnumerable<PopulationSubsetField>? someOrders = null) => new()
    {
        Populations =
        [
            OpenOrderFixture.Customers with
            {
                EntityAttributeFields = [.. OpenOrderFixture.Customers.EntityAttributeFields, .. ofCustomer ?? []],
                EntityPopulationFields = [.. OpenOrderFixture.Customers.EntityPopulationFields, .. customerLeadsTo ?? []],
            },
            OpenOrderFixture.Orders with
            {
                EntityAttributeFields = [.. OpenOrderFixture.Orders.EntityAttributeFields, .. ofOrder ?? []],
                PopulationAttributeFields = [.. OpenOrderFixture.Orders.PopulationAttributeFields, .. ofAllOrders ?? []],
                PopulationSubsetFields = [.. OpenOrderFixture.Orders.PopulationSubsetFields, .. someOrders ?? []],
            },
            OpenOrderFixture.Tickets,
        ],
    };

    private static string[] Taken(PlannedMembership members) =>
        members.Predicates.Where(predicate => predicate.Origin is PredicateOrigin.Taken).Select(predicate => predicate.Reference).ToArray();

    private static PlannedMeasure Measure(QueryPlan plan, string output) => Assert.IsType<PlannedMeasure>(plan.Root.Outputs.Single(each => each.Id == output).Value);

    private static PlannedRelatedMeasure Related(QueryPlan plan, string output) =>
        Assert.IsType<PlannedRelatedValue>(plan.Root.Outputs.Single(each => each.Id == output).Value).Measure;

    // The fixtures

    [Fact]
    public void TheModelTheseQueriesAreAskedOfHolds() => OpenOrderFixture.Model.Check();

    [Theory]
    [InlineData("open-rates")]
    [InlineData("orders-by-customer")]
    [InlineData("customers-open-orders")]
    [InlineData("customers-by-region")]
    public void AQueryOfWhatIsMadeOfManyEntitiesIsBoundAsItsPlanSays(string name)
    {
        var query = QueryFixtures.Read($"{name}.query.json");

        // A fixture is a query as it is written, and its plan is the one kept beside it.
        Assert.Equal(query, SemanticQueryDocument.Write(QueryFixtures.Parse(query)));
        BindingFixture.IsAsKept(name, Plan(query));
    }

    // The members at hand, and those of them an expression takes

    [Fact]
    public void WhatAnExpressionTakesOfTheMembersIsAConditionOfTheOneTotalThatIsMadeOfThem()
    {
        var plan = Plan(QueryFixtures.Read("open-rates.query.json"));

        // Every total is over the members of the row. The open ones are a condition of what is made of them, and of
        // nothing else: in a rate, what is divided counts the open ones and what it is divided by counts all.
        Assert.Empty(Taken(Measure(plan, "all").Members));
        Assert.Equal(["is-open"], Taken(Measure(plan, "open").Members));
        var rate = Assert.IsType<PlannedFunction>(plan.Root.Outputs.Single(each => each.Id == "rate").Value);
        Assert.Equal("divide", rate.Function);
        Assert.Equal(["is-open"], Taken(Assert.IsType<PlannedMeasure>(rate.Arguments[0]).Members));
        Assert.Empty(Taken(Assert.IsType<PlannedMeasure>(rate.Arguments[1]).Members));
        var atOnce = Assert.IsType<PlannedFunction>(plan.Root.Outputs.Single(each => each.Id == "at-once").Value);
        Assert.Equal(["is-open"], Taken(Assert.IsType<PlannedMeasure>(atOnce.Arguments[0]).Members));
        Assert.Empty(Taken(Assert.IsType<PlannedMeasure>(atOnce.Arguments[1]).Members));

        // What the orders say of all of them, read off the open ones, is its own expression over those: the total
        // amount is still the attribute it was, and is the sum of the amounts of the open orders.
        var openAmount = Measure(plan, "open-amount");
        Assert.Equal(("total-amount", "sum", false), (openAmount.Attribute, openAmount.Aggregate, openAmount.IsPart));
        Assert.Equal(["is-open"], Taken(openAmount.Members));

        // A subset of a subset takes what the first took and then its own, in that order.
        Assert.Equal(["is-open", "is-overdue"], Taken(Measure(plan, "overdue").Members));

        // Every condition is found in the data of the node, where a member is one row.
        var met = Measure(plan, "overdue").Members.Predicates;
        Assert.Equal(
            ["Taken is-open: equals(t0.state_code, :c)", "Taken is-overdue: t0.late"],
            met.Select(predicate => $"{predicate.Origin} {predicate.Reference}: {System.Text.RegularExpressions.Regex.Replace(Text(predicate.Condition), @":c\d+", ":c")}"));
    }

    private static string Text(PlannedExpression expression) => expression switch
    {
        PlannedColumn column => $"{column.Alias}.{column.Column.Name}",
        PlannedConstant constant => $":{constant.Parameter}",
        PlannedFunction function => $"{function.Function}({string.Join(", ", function.Arguments.Select(Text))})",
        _ => "?",
    };

    [Fact]
    public void TheSameConditionTakenTwiceIsAskedOnceAndTheOrderConditionsAreTakenInTellsNoTwoTotalsApart()
    {
        var model = With(
            ofCustomer:
            [
                Worked("open-twice", ValueKind.Integer, "orders.open-orders.open-orders.count()"),
                Worked("open-then-overdue", ValueKind.Integer, "orders.where(is-open).where(is-overdue).count()"),
                Worked("overdue-then-open", ValueKind.Integer, "orders.where(is-overdue).where(is-open).count()"),
                Worked("by-subset", ValueKind.Integer, "orders.overdue-open-orders.count()"),
            ],
            ofAllOrders: [new() { Id = "open-twice", Kind = ValueKind.Integer, Expression = Said("members().open-orders.open-orders.count()") }]);
        model.Check();

        // The open ones of the open ones are the open ones.
        Assert.Equal(["is-open"], Taken(Measure(Plan(Together("orders", "open-twice"), model), "open-twice").Members));

        var plan = Plan(Members("customers", "open-count", "open-twice", "open-then-overdue", "overdue-then-open", "by-subset"), model);
        var orders = Assert.Single(plan.Root.Source.Related);

        // Two totals, however many fields ask: the open ones, and the open and overdue ones, which are the same
        // members whether a subset says so or two conditions do, in whichever order.
        Assert.Equal(["count() where is-open", "count() where is-open and is-overdue"], orders.Measures.Select(measure => measure.Said));
        Assert.Same(Related(plan, "open-count"), Related(plan, "open-twice"));
        Assert.Same(Related(plan, "open-then-overdue"), Related(plan, "overdue-then-open"));
        Assert.Same(Related(plan, "open-then-overdue"), Related(plan, "by-subset"));
        Assert.Equal(["is-open", "is-overdue"], Related(plan, "by-subset").Conditions.Select(condition => condition.Reference));
    }

    // The entities a field leads to

    [Fact]
    public void WhatARowLeadsToIsReadOnceForEachRelationFieldAndEachTotalCountsThoseItIsMadeOf()
    {
        var plan = Plan(QueryFixtures.Read("customers-open-orders.query.json"));

        // The orders of a customer are read once, whatever is taken of them, and the tickets once beside them.
        Assert.Equal(["orders", "tickets"], plan.Root.Source.Related.Select(related => related.Through));
        var orders = plan.Root.Source.Related[0];
        Assert.Equal(
            [
                "count()", "sum(amount)", "average(amount)", "count() where is-open", "sum(amount) where is-open",
                "sum(amount) where is-open and is-overdue",
            ],
            orders.Measures.Select(measure => measure.Said));
        Assert.Equal(["count()", "count() where is-urgent"], plan.Root.Source.Related[1].Measures.Select(measure => measure.Said));

        // What a field works out by an expression is the field it starts from, with what the expression takes: the
        // total of the open orders is the same thing said through the field, read off the subset, and made at once.
        Assert.Same(Related(plan, "open-spend"), Related(plan, "at-once"));
        Assert.Equal(("total-amount", "orders"), (Related(plan, "open-spend").Attribute, Related(plan, "open-spend").DeclaredBy.Population));

        // What no attribute says is made of the members as the expression says it.
        Assert.Null(Related(plan, "orders").Attribute);
        Assert.Null(Related(plan, "open").Attribute);

        // An attribute read off a subset is every piece of it over the subset: all of the open ones are open.
        var ofOpen = Assert.IsType<PlannedFunction>(plan.Root.Outputs.Single(each => each.Id == "rate-of-open").Value);
        Assert.Same(Related(plan, "open"), Assert.IsType<PlannedRelatedValue>(ofOpen.Arguments[0]).Measure);
        Assert.Same(Related(plan, "open"), Assert.IsType<PlannedRelatedValue>(ofOpen.Arguments[1]).Measure);
        var rate = Assert.IsType<PlannedFunction>(plan.Root.Outputs.Single(each => each.Id == "rate").Value);
        Assert.Same(Related(plan, "open"), Assert.IsType<PlannedRelatedValue>(rate.Arguments[0]).Measure);
        Assert.Same(Related(plan, "orders"), Assert.IsType<PlannedRelatedValue>(rate.Arguments[1]).Measure);

        // A count is a number whatever it counts, and anything else is nothing where no member has a value.
        Assert.False(Related(plan, "open").IsNullable);
        Assert.True(Related(plan, "open-spend").IsNullable);
    }

    [Fact]
    public void ARowOpensIntoTheEntitiesAFieldLeadsToByAnExpressionWhichAreThoseItStartsFromThatMeetWhatItTakes()
    {
        var plan = Plan(QueryFixtures.Read("customers-open-orders.query.json"));
        var open = plan.Root.Children[0].Node.Members;
        var overdue = plan.Root.Children[1].Node.Members;

        // The open orders of a customer start from the row as its orders do, by the relation field that leads back,
        // and are those of them the expression takes.
        Assert.Equal(("customers", "open-orders", true), (open.Start!.Node, open.Start.Through, open.Start.IsToMany));
        Assert.Equal("t0.account_ref", Text(open.Start.Column));
        Assert.Equal(["customers.id"], open.Start.Parameters);
        Assert.Equal(["is-open"], Taken(open));

        // A field worked out from such a field takes what that one took, and then its own.
        Assert.Equal("overdue-open-orders", overdue.Start!.Through);
        Assert.Equal(["is-open", "is-overdue"], Taken(overdue));
    }

    [Fact]
    public void AConditionAnExpressionTakesMembersByNamesTheDefinitionThatStatesIt()
    {
        static string?[] Declared(PlannedMembership members) =>
            members.Predicates.Where(predicate => predicate.Origin is PredicateOrigin.Taken).Select(predicate => predicate.DeclaredBy).ToArray();

        // A subset of the population, and a field that leads to many by an expression, are named where what they
        // take is asked: a plan says whose condition it is, and holds no value for it.
        var plan = Plan(QueryFixtures.Read("customers-open-orders.query.json"));
        Assert.Equal(["field 'open-orders' of population 'orders'"], Declared(plan.Root.Children[0].Node.Members));
        Assert.Equal(
            ["field 'open-orders' of population 'orders'", "field 'overdue-open-orders' of entity 'customer'"],
            Declared(plan.Root.Children[1].Node.Members));
        Assert.Contains("        is taken by field 'overdue-open-orders' of entity 'customer': t0.late\n", plan.ToText());

        // A condition the expression that is worked out states itself has no other definition to name.
        var rates = Plan(QueryFixtures.Read("open-rates.query.json"));
        Assert.Equal(["field 'open-orders' of population 'orders'"], Declared(Measure(rates, "open").Members));
        var atOnce = Assert.IsType<PlannedFunction>(rates.Root.Outputs.Single(each => each.Id == "at-once").Value);
        Assert.Equal([null], Declared(Assert.IsType<PlannedMeasure>(atOnce.Arguments[0]).Members));
        Assert.Contains("        is taken by an expression: equals(t0.state_code, :c", rates.ToText());
    }

    [Fact]
    public void TheEntitiesOfAnEntityARowLeadsToAreSetAgainstThatEntityAndAFieldTakenOfAnotherTakesWhatBothTake()
    {
        var model = With(
            ofOrder: [Worked("open-of-its-customer", ValueKind.Integer, "customer.orders.open-orders.count()")],
            customerLeadsTo:
            [
                new() { Id = "paid-orders", Target = "orders", Expression = Said("orders.where(equals(status, \"paid\"))") },
                new() { Id = "paid-and-overdue", Target = "orders", Expression = Said("paid-orders.where(is-overdue)") },
            ],
            ofCustomer: [Worked("paid-overdue-amount", ValueKind.Number, "paid-and-overdue.sum(amount)")]);
        model.Check();

        // The open orders of the customer of an order are those of that customer, which is joined for them.
        var ofOrders = Plan(Members("orders", "id", "open-of-its-customer"), model);
        var theirs = Assert.Single(ofOrders.Root.Source.Related);
        Assert.Equal("customer.orders", theirs.Through);
        Assert.True(Assert.IsType<PlannedRelatedValue>(ofOrders.Root.Outputs[1].Value).IsOfAnEntityLedTo);
        Assert.Equal(["count() where is-open"], theirs.Measures.Select(measure => measure.Said));

        // A field taken of a field that is itself taken of the customer's orders is those orders, read once, with
        // what both take as the condition of the one total.
        var ofCustomers = Plan(Members("customers", "name", "paid-overdue-amount"), model);
        var paid = Assert.Single(ofCustomers.Root.Source.Related);
        Assert.Equal("orders", paid.Through);
        Assert.Equal(["sum(amount) where equals(status, \"paid\") and is-overdue"], paid.Measures.Select(measure => measure.Said));
    }

    [Fact]
    public void ATotalThatAModelThatWasNeverCheckedStillWritesAsBeforeIsToldWithWhatToWrite()
    {
        // The orders say what they come to with nothing before it, as it was written before a total said whose
        // members it is made of. Such a model does not hold, and a query that meets it reads nothing as it was.
        var model = With(
            ofAllOrders:
            [
                new() { Id = "old-total", Kind = ValueKind.Number, Expression = Said("sum(amount)") },
                new() { Id = "old-count", Kind = ValueKind.Integer, Expression = Said("count()") },
            ]);
        Assert.Equal(ExpressionDiagnosticCode.ImplicitMembers, Assert.Throws<ExpressionException>(model.Check).Diagnostic.Code);

        var binding = Binding(Together("orders", "old-total", "old-count"), model);
        Assert.Empty(binding.Description.Errors);
        Assert.Null(binding.Plan);
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "attribute 'old-total' of population 'orders'",
                    "Attribute 'old-total' of population 'orders' cannot be read. sum(amount) does not say which members it is of. " +
                    "The members at hand are written out, as in members().sum(amount). (At character 1.)"),
                (BindingDiagnosticCode.UnsupportedExpression, "attribute 'old-count' of population 'orders'",
                    "Attribute 'old-count' of population 'orders' cannot be read. count() does not say which members it is of. " +
                    "The members at hand are written out, as in members().count(). (At character 1.)"),
            ],
            binding.Diagnostics.Select(told => (told.Code, told.Reference, told.Message)));
    }

    // A subset asked for how many it holds

    [Fact]
    public void ASubsetIsAskedForHowManyOfTheMembersOfARowItHolds()
    {
        const string asked =
            """
            {
              "root": {
                "id": "by-customer",
                "kind": "aggregate",
                "source": {
                  "population": "orders"
                },
                "segments": [
                  {
                    "id": "customer",
                    "segment": "customer"
                  }
                ],
                "attributes": [
                  {
                    "id": "all",
                    "attribute": "order-count"
                  }
                ],
                "subsets": [
                  {
                    "id": "open",
                    "subset": "open-orders"
                  },
                  {
                    "id": "overdue",
                    "subset": "overdue-open-orders"
                  }
                ]
              }
            }
            """;

        // A query is written with its subsets after everything else a node asks for, and read back as it was written.
        Assert.Equal(asked.ReplaceLineEndings("\n"), SemanticQueryDocument.Write(QueryFixtures.Parse(asked)));

        // Each is a whole number that is never nothing, said to be of the subset, counted among the members of the row.
        var binding = Binding(asked);
        Assert.Empty(binding.Description.Errors);
        var columns = binding.Description.Root!.Columns;
        Assert.Equal(["customer", "all", "open", "overdue"], columns.Select(column => column.Id));
        Assert.All(columns.Skip(2), column => Assert.Equal((ValueKind.Integer, false), (column.Kind, column.Nullable)));
        Assert.Equal(("open-orders", "orders"), (columns[2].Subset!.Subset, columns[2].Subset!.DeclaredBy.Population));
        Assert.Same(columns[1].Measure!.Members, columns[2].Subset!.Members);

        // In the data it is a count over the members of the row that meet what the subset takes them by: the subset
        // as the population says it, and a subset of a subset with what both take.
        var plan = Plan(asked);
        var open = Measure(plan, "open");
        Assert.Equal(("open-orders", null, "count", true), (open.Subset, open.Attribute, open.Aggregate, open.IsPerRow));
        Assert.Equal(["is-open"], Taken(open.Members));
        Assert.Equal(["is-open", "is-overdue"], Taken(Measure(plan, "overdue").Members));
        Assert.Contains("count() Integer, which counts subset 'open-orders' of population 'orders', over the row itself", plan.ToText());

        // A node can ask for nothing but subsets, which is one row with their counts where it names no segment.
        var alone = Plan("""{"root":{"id":"all","kind":"aggregate","source":{"population":"orders"},"subsets":[{"id":"open","subset":"open-orders"}]}}""");
        Assert.False(Measure(alone, "open").IsPerRow);

        // What is no subset of the population is told, with where it is asked for when it is something else there.
        (string Code, string Path, string Message)[] Refused(string subsets) => Binding(
                "{\"root\":{\"id\":\"all\",\"kind\":\"aggregate\",\"source\":{\"population\":\"orders\"},\"attributes\":[{\"id\":\"all\",\"attribute\":\"order-count\"}]," +
                $"\"subsets\":[{subsets}]}}}}")
            .Description.Errors.Select(error => (error.Code, error.Path, error.Message)).ToArray();
        Assert.Equal(
            [(QueryErrorCode.UnknownSubset, "$.root.subsets[0].subset", "Node 'all' asks for subset 'paid-orders', which population 'orders' does not have.")],
            Refused("""{"id":"paid","subset":"paid-orders"}"""));
        Assert.Equal(
            [
                (QueryErrorCode.UnknownSubset, "$.root.subsets[0].subset",
                    "Node 'all' asks for subset 'open-count', which population 'orders' does not have. It has an attribute of that ID, " +
                    "which is asked for among the attributes."),
                (QueryErrorCode.UnknownSubset, "$.root.subsets[1].subset",
                    "Node 'all' asks for subset 'status', which population 'orders' does not have. It has a segment of that ID, which " +
                    "is asked for among the segments."),
            ],
            Refused("""{"id":"count","subset":"open-count"},{"id":"status","subset":"status"}"""));
        Assert.Equal(QueryErrorCode.DuplicateOutputId, Assert.Single(Refused("""{"id":"all","subset":"open-orders"}""")).Code);
    }

    // What is still in the way

    [Fact]
    public void WhatAModelThatWasNeverCheckedSaysWithManyEntitiesWhereItCannotIsToldAndNotRead()
    {
        (string Code, string Reference, string Message)[] Told(string json, SemanticModel model)
        {
            var binding = Binding(json, model);
            Assert.Empty(binding.Description.Errors);
            Assert.Null(binding.Plan);
            return binding.Diagnostics.Select(told => (told.Code, told.Reference, told.Message)).ToArray();
        }

        // The members at hand in what is said of one entity, and many entities where one value is read.
        var misplaced = With(
            ofCustomer: [Worked("everyone", ValueKind.Integer, "members().count()"), Worked("some", ValueKind.Integer, "orders.where(is-open)")],
            ofAllOrders: [new() { Id = "open-ones", Kind = ValueKind.Integer, Expression = Said("members().where(is-open)") }]);
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "field 'everyone' of entity 'customer'",
                    "Field 'everyone' of entity 'customer' takes many entities from 'members()', which is no field that leads to many, and " +
                    "nothing taken of one. A query cannot read that from the data."),
                (BindingDiagnosticCode.UnsupportedExpression, "field 'some' of entity 'customer'",
                    "Field 'some' of entity 'customer' says 'orders.where(is-open)' where one value of one entity is read, and that gives " +
                    "none. A query cannot read it from the data."),
            ],
            Told(Members("customers", "everyone", "some"), misplaced));
        Assert.Equal(
            [
                (BindingDiagnosticCode.UnsupportedExpression, "attribute 'open-ones' of population 'orders'",
                    "Attribute 'open-ones' of population 'orders' says 'members().where(is-open)' where one value of all its members is " +
                    "read, and that gives none. A query cannot read it from the data."),
            ],
            Told(Together("orders", "open-ones"), misplaced));

        // A field that leads to many by way of one entity first, and one that is taken of itself.
        var reached = With(
            customerLeadsTo:
            [
                new() { Id = "own", Target = "orders", Expression = Said("own.where(is-open)") },
            ],
            ofCustomer: [Worked("own-count", ValueKind.Integer, "own.count()")]);
        var circle = Assert.Single(Told(Members("customers", "own-count"), reached));
        Assert.Equal((BindingDiagnosticCode.CircularDefinition, "field 'own' of entity 'customer'"), (circle.Code, circle.Reference));
        Assert.Equal(
            "Field 'own' of entity 'customer' cannot be read. Nothing can be worked out from itself: field 'own' of entity 'customer', " +
            "which reads field 'own' of entity 'customer'. Change the expression of one of them.",
            circle.Message);
    }
}
