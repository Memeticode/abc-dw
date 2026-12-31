using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.CallFixture;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>
/// What the populations of a model must be to each other: an ID names one of them, what a
/// field leads to is there, and what a population says of all its entities reads against the
/// others.
/// </summary>
public sealed class SemanticModelTests
{
    private static Population Customers(IReadOnlyList<EntityPopulationField>? populationFields = null) => new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields =
        [
            new() { Id = "customer-number", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
        ],
        EntityPopulationFields = populationFields ?? [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
        KeyFields = ["customer-number"],
    };

    private static Population SalesOrders(IReadOnlyList<EntityRelationField>? relationFields = null) => new()
    {
        SingularId = "sales-order",
        PluralId = "sales-orders",
        EntityAttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
        ],
        EntityRelationFields = relationFields ?? [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
    };

    /// <summary>A population that leads nowhere, by its two IDs.</summary>
    private static Population Plain(string singularId, string pluralId) => new()
    {
        SingularId = singularId,
        PluralId = pluralId,
        EntityAttributeFields = [new() { Id = "number", Kind = ValueKind.Text }],
        KeyFields = ["number"],
    };

    private static SemanticModel Model(params Population[] populations) =>
        new() { Populations = populations.Length > 0 ? populations : [Customers(), SalesOrders()] };

    private static string Refusal(SemanticModel model) => Assert.ThrowsAny<ArgumentException>(model.Check).Message;

    [Fact]
    public void AModelWhoseDefinitionsAgreePasses()
    {
        var model = Model();

        model.Check();
    }

    [Fact]
    public void AModelWithNothingInItPasses()
    {
        new SemanticModel().Check();
    }

    [Fact]
    public void EveryPopulationIsCheckedByItsOwnRules()
    {
        var noKey = new Population { SingularId = "product", PluralId = "products", KeyFields = [] };
        Assert.StartsWith("Entity 'product' needs at least one key field", Refusal(Model(Customers(), SalesOrders(), noKey)));

        var twice = SalesOrders() with
        {
            PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text }, new() { Id = "status", Kind = ValueKind.Text }],
        };
        Assert.StartsWith(
            "Population 'sales-orders' has more than one field with the ID 'status'",
            Refusal(Model(Customers(), twice)));
    }

    // The two IDs

    [Fact]
    public void APopulationIsFoundByItsPluralIdAndByItsSingularId()
    {
        var model = Model();

        Assert.Equal("customer", model.FindByPlural("customers")?.SingularId);
        Assert.Equal("sales-orders", model.FindBySingular("sales-order")?.PluralId);
        Assert.Same(model.FindByPlural("sales-orders"), model.FindBySingular("sales-order"));

        // Each way takes its own ID and not the other.
        Assert.Null(model.FindByPlural("customer"));
        Assert.Null(model.FindBySingular("customers"));
        Assert.Null(model.FindByPlural("products"));
        Assert.Null(model.FindBySingular("product"));
    }

    [Fact]
    public void AnIdNamesOnePopulation()
    {
        const string one = " An ID names one population, whether it names all of its entities or one of them.";

        // All of two populations cannot go by the same ID.
        Assert.Equal(
            "The model has more than one population with the ID 'customers'. An ID names one of them.",
            Refusal(Model(Customers(), SalesOrders(), Customers())));
        Assert.Equal(
            "The model has more than one population with the ID 'customers'. An ID names one of them.",
            Refusal(Model(Plain("customer", "customers"), Plain("client", "customers"))));

        // Nor can one of each.
        Assert.Equal(
            "'customer' is an ID of population 'customers' and of population 'clients'." + one,
            Refusal(Model(Plain("customer", "customers"), Plain("customer", "clients"))));

        // And what names all of one cannot name one of another, whichever comes first.
        Assert.Equal(
            "'orders' is an ID of population 'orders' and of population 'order-books'." + one,
            Refusal(Model(Plain("order", "orders"), Plain("orders", "order-books"))));
        Assert.Equal(
            "'orders' is an ID of population 'order-books' and of population 'orders'." + one,
            Refusal(Model(Plain("orders", "order-books"), Plain("order", "orders"))));
    }

    [Fact]
    public void OnePopulationCanGoByOneWordForBothItsIds()
    {
        var series = Plain("series", "series");
        var model = Model(series, Plain("episode", "episodes"));

        model.Check();

        Assert.Same(series, model.FindByPlural("series"));
        Assert.Same(series, model.FindBySingular("series"));

        // The word is still taken: no other population goes by it, for all or for one.
        Assert.Equal(
            "The model has more than one population with the ID 'series'. An ID names one of them.",
            Refusal(Model(series, Plain("show", "series"))));
        Assert.Equal(
            "'series' is an ID of population 'series' and of population 'shows'. An ID names one population, whether it " +
            "names all of its entities or one of them.",
            Refusal(Model(series, Plain("series", "shows"))));
    }

    // What a population says of other populations

    [Fact]
    public void ARelationFieldLeadsToOneEntityOfAPopulationOfTheModelByItsSingularId()
    {
        Assert.Equal(
            "Field 'product' of entity 'sales-order' leads to entity 'product', which the model does not have.",
            Refusal(Model(
                Customers(),
                SalesOrders(relationFields: [new() { Id = "customer", Target = "customer" }, new() { Id = "product", Target = "product" }]))));

        // The plural ID names all of them, and is no name for one.
        Assert.Equal(
            "Field 'customer' of entity 'sales-order' leads to entity 'customers', which the model does not have.",
            Refusal(Model(
                Customers(populationFields: []),
                SalesOrders(relationFields: [new() { Id = "customer", Target = "customers" }]))));
    }

    [Fact]
    public void ASegmentThatIsAnEntityLeadsToAPopulationOfTheModelByItsSingularId()
    {
        Assert.Equal(
            "Field 'product' of population 'sales-orders' leads to entity 'product', which the model does not have.",
            Refusal(Model(Customers(), SalesOrders() with { PopulationSegmentFields = [new() { Id = "product", Target = "product" }] })));
        Assert.Equal(
            "Field 'customer' of population 'sales-orders' leads to entity 'customers', which the model does not have.",
            Refusal(Model(Customers(), SalesOrders() with { PopulationSegmentFields = [new() { Id = "customer", Target = "customers" }] })));

        Model(
            Customers(),
            SalesOrders() with { PopulationSegmentFields = [new() { Id = "customer", Target = "customer", Expression = Field("customer") }] }).Check();
    }

    [Fact]
    public void AFieldThatLeadsToManyLeadsToAPopulationOfTheModelByItsPluralId()
    {
        Assert.Equal(
            "Field 'orders' of entity 'customer' leads to population 'orders', which the model does not have.",
            Refusal(Model(Customers(populationFields: [new() { Id = "orders", Target = "orders", Relation = "customer" }]), SalesOrders())));

        // The singular ID names one of them, and is no name for all.
        Assert.Equal(
            "Field 'orders' of entity 'customer' leads to population 'sales-order', which the model does not have.",
            Refusal(Model(Customers(populationFields: [new() { Id = "orders", Target = "sales-order", Relation = "customer" }]), SalesOrders())));
    }

    [Fact]
    public void AFieldThatLeadsToManyNamesARelationFieldOfThePopulationItLeadsTo()
    {
        Assert.Equal(
            "Field 'orders' of entity 'customer' names relation field 'buyer', which entity 'sales-order', the one it leads to, " +
            "does not have.",
            Refusal(Model(Customers(populationFields: [new() { Id = "orders", Target = "sales-orders", Relation = "buyer" }]), SalesOrders())));
    }

    [Fact]
    public void TheRelationFieldItNamesLeadsBackToItsOwnEntity()
    {
        var products = new Population
        {
            SingularId = "product",
            PluralId = "products",
            EntityAttributeFields = [new() { Id = "sku", Kind = ValueKind.Text }],
            EntityPopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
            KeyFields = ["sku"],
        };

        Assert.Equal(
            "Field 'orders' of entity 'product' names relation field 'customer' of entity 'sales-order', which leads " +
            "to entity 'customer' and not back to entity 'product'.",
            Refusal(Model(Customers(), SalesOrders(), products)));
    }

    [Fact]
    public void APopulationCanLeadToManyOfItsOwnEntities()
    {
        var employees = new Population
        {
            SingularId = "employee",
            PluralId = "employees",
            EntityAttributeFields = [new() { Id = "employee-number", Kind = ValueKind.Text }],
            EntityRelationFields = [new() { Id = "manager", Target = "employee" }],
            EntityPopulationFields = [new() { Id = "reports", Target = "employees", Relation = "manager" }],
            KeyFields = ["employee-number"],
        };

        new SemanticModel { Populations = [employees] }.Check();
    }

    // Which of them a field leads to

    [Fact]
    public void AFieldThatLeadsToManyCanSayWhichOfThemItLeadsTo()
    {
        // All the orders of a customer by the relation field that leads back, and some of them by a condition that
        // an expression takes them by.
        var all = new EntityPopulationField { Id = "orders", Target = "sales-orders", Relation = "customer" };
        static EntityPopulationField Some(string id, Expression condition) =>
            new() { Id = id, Target = "sales-orders", Expression = CallFixture.Where("orders", condition) };
        var open = Apply("equals", Field("status"), Value(ValueKind.Text, "open"));

        // All the orders of a customer, and the open ones among them: two fields that lead to entities of the same population.
        Model(Customers(populationFields: [all, Some("open-orders", open)]), SalesOrders()).Check();

        // The condition is about one of the entities the field leads to: it names fields of theirs, and not of the customer.
        Assert.Equal(
            "The expression of field 'open-orders' of entity 'customer' cannot be read. The path 'country' cannot " +
            "be followed: entity 'sales-order' has no field 'country'.",
            Refusal(Model(
                Customers(populationFields:
                [
                    all, Some("open-orders", Apply("equals", Field("country"), Value(ValueKind.Text, "NL"))),
                ]),
                SalesOrders())));

        // It is true or false for each of them.
        Assert.StartsWith(
            "The expression of field 'open-orders' of entity 'customer' cannot be read. The operation 'where' takes a condition, " +
            "which is true or false for one of the entities, and was given Text.",
            Refusal(Model(Customers(populationFields: [all, Some("open-orders", Field("status"))]), SalesOrders())));
    }

    // The population a reference names

    [Fact]
    public void AReferenceNamesAPopulationOfTheModelByItsPluralId()
    {
        var model = CallModel();

        model.Check();

        var calls = model.ResolvePopulation(PopulationRef.Of("calls"));
        Assert.Same(Calls, calls);
        Assert.Equal(PopulationRef.Of("calls"), calls.Reference);
        Assert.Equal(("call", "All Calls"), (calls.SingularId, calls.PluralLabel));
        Assert.Equal(["country", "state"], calls.PopulationSegmentFields.Select(each => each.Id));
        Assert.Equal(["total-calls", "average-duration"], calls.PopulationAttributeFields.Select(each => each.Id));

        // A population that says nothing of all its entities is one all the same, with no such fields.
        var plain = CallModel(PlainCalls).ResolvePopulation(PopulationRef.Of("calls"));
        Assert.Equal("calls", plain.PluralLabel);
        Assert.Empty(plain.PopulationSegmentFields);
        Assert.Empty(plain.PopulationAttributeFields);
    }

    [Fact]
    public void AReferenceThatNamesNothingOfTheModelIsRefused()
    {
        var model = CallModel();
        string NotResolved(PopulationRef reference) => Assert.Throws<ArgumentException>(() => model.ResolvePopulation(reference)).Message;

        Assert.Equal(
            "A reference names population 'leads', which the model does not have.",
            NotResolved(PopulationRef.Of("leads")));

        // The singular ID names one call, and no population.
        Assert.Equal(
            "A reference names population 'call', which the model does not have.",
            NotResolved(PopulationRef.Of("call")));
        Assert.StartsWith("A reference to a population names nothing.", NotResolved(new PopulationRef()));
    }

    // What a population says of all its entities is checked against the model

    [Fact]
    public void WhatAPopulationSaysOfAllItsEntitiesIsChecked()
    {
        static SemanticModel Says(PopulationSegmentField? segment = null, PopulationAttributeField? attribute = null) => CallModel(PlainCalls with
        {
            PopulationSegmentFields = segment is null ? [] : [segment],
            PopulationAttributeFields = attribute is null ? [] : [attribute],
        });

        const string field = "of population 'calls' ";

        // An expression that gives another kind of value than the field says.
        Assert.Equal(
            "Field 'total-calls' " + field + "is Text for all the members together, and its expression gives Integer for " +
            "all the members together.",
            Refusal(Says(attribute: new() { Id = "total-calls", Kind = ValueKind.Text, Expression = CallFixture.Members("count") })));
        Assert.Equal(
            "Field 'duration' " + field + "is Number for all the members together, and its expression gives Number for each member.",
            Refusal(Says(attribute: new() { Id = "duration", Kind = ValueKind.Number, Expression = Field("duration") })));
        Assert.Equal(
            "Field 'state' " + field + "is Text for each member, and its expression gives entity 'person' for each member.",
            Refusal(Says(segment: new() { Id = "state", Kind = ValueKind.Text, Expression = Field("person") })));

        // An expression that cannot be read.
        Assert.Equal(
            "The expression of field 'state' " + field + "cannot be read. The path 'person.region' cannot be followed: " +
            "entity 'person' has no field 'region'.",
            Refusal(Says(segment: new() { Id = "state", Kind = ValueKind.Text, Expression = Field("person", "region") })));

        // A segment that leads to an entity the model does not have.
        Assert.Equal(
            "Field 'agent' " + field + "leads to entity 'agent', which the model does not have.",
            Refusal(Says(segment: new() { Id = "agent", Target = "agent" })));

        // A field with no expression says what is meant, and passes.
        Says(new() { Id = "channel", Kind = ValueKind.Text }, new() { Id = "target", Kind = ValueKind.Integer }).Check();
    }

    // Expressions that read what is said of the entities a field leads to

    /// <summary>
    /// The people, each with every call to them and with the hot ones among those, and the
    /// calls with what is said of all calls.
    /// </summary>
    private static SemanticModel WithCallsOfAPerson()
    {
        var people = People with
        {
            EntityPopulationFields =
            [
                new() { Id = "calls", Target = "calls", Relation = "person" },
                new() { Id = "hot-calls", Target = "calls", Expression = CallFixture.Where("calls", IsHot) },
            ],
        };
        return new() { Populations = [people, Calls] };
    }

    [Fact]
    public void AnExpressionReadsWhatIsSaidOfAllCallsOverTheOnesAFieldLeadsTo()
    {
        var model = WithCallsOfAPerson();
        var people = model.FindByPlural("people")!;

        model.Check();

        // The number of calls to a person, and of the hot ones among them, is each one value for that person.
        foreach (var field in new[] { "calls", "hot-calls" })
        {
            var read = model.ResultOf(people, Field(field, "total-calls"));
            Assert.Equal((ExpressionLevel.Member, ValueKind.Integer), (read.Level, read.Kind));
        }

        Assert.Equal(
            "The path 'hot-calls' ends at field 'hot-calls' of entity 'person', which leads to a population. Go on to something " +
            "population 'calls' says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(people, Field("hot-calls"))).Message);
        Assert.Equal(
            "The path 'hot-calls.state' cannot be followed: field 'state' of population 'calls' is a " +
            "segment, which each member has, and not something the population says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(people, Field("hot-calls", "state"))).Message);
        Assert.Equal(
            "The path 'hot-calls.longest' cannot be followed: population 'calls' has no field 'longest'.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(people, Field("hot-calls", "longest"))).Message);
        Assert.Equal(
            "The path 'hot-calls.total-calls.id' goes on after field 'total-calls' of population 'calls'. " +
            "What a population says of all its members is where a path ends.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(people, Field("hot-calls", "total-calls", "id"))).Message);
    }
}
