using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>What the entities of a model must be to each other.</summary>
public sealed class SemanticModelTests
{
    private static Entity Customer(IReadOnlyList<EntityPopulationField>? populationFields = null) => new()
    {
        Id = "customer",
        AttributeFields =
        [
            new() { Id = "customer-number", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
        ],
        PopulationFields = populationFields ?? [new() { Id = "orders", Target = "sales-order", Relation = "customer" }],
        KeyFields = ["customer-number"],
    };

    private static Entity SalesOrder(IReadOnlyList<EntityRelationField>? relationFields = null, UniversalPopulation? ofAll = null) => new()
    {
        Id = "sales-order",
        AttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
        ],
        RelationFields = relationFields ?? [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
        UniversalPopulation = ofAll,
    };

    private static SemanticModel Model(params Entity[] entities) => new() { Entities = entities.Length > 0 ? entities : [Customer(), SalesOrder()] };

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    [Fact]
    public void AModelWhoseDefinitionsAgreePasses()
    {
        var model = Model();

        model.Check();

        Assert.Equal("customer", model.FindEntity("customer")?.Id);
        Assert.Null(model.FindEntity("sales-orders"));
    }

    [Fact]
    public void AModelWithNothingInItPasses()
    {
        new SemanticModel().Check();
    }

    [Fact]
    public void EveryEntityIsCheckedByItsOwnRules()
    {
        var noKey = new Entity { Id = "product", KeyFields = [] };
        Assert.StartsWith("Entity 'product' needs at least one key field", Refusal(Model(Customer(), SalesOrder(), noKey)));

        var twice = new UniversalPopulation
        {
            SegmentFields = [new() { Id = "status", Kind = ValueKind.Text }, new() { Id = "status", Kind = ValueKind.Text }],
        };
        Assert.StartsWith(
            "The universal population of entity 'sales-order' has more than one field with the ID 'status'",
            Refusal(Model(Customer(), SalesOrder(ofAll: twice))));
    }

    [Fact]
    public void AnIdNamesOneEntity()
    {
        Assert.StartsWith(
            "The model has more than one entity with the ID 'customer'.", Refusal(Model(Customer(), SalesOrder(), Customer())));
    }

    // What an entity says of other entities

    [Fact]
    public void ARelationFieldLeadsToAnEntityOfTheModel()
    {
        Assert.Equal(
            "Field 'product' of entity 'sales-order' leads to entity 'product', which the model does not have.",
            Refusal(Model(
                Customer(),
                SalesOrder(relationFields: [new() { Id = "customer", Target = "customer" }, new() { Id = "product", Target = "product" }]))));
    }

    [Fact]
    public void ASegmentThatIsAThingLeadsToAnEntityOfTheModel()
    {
        Assert.Equal(
            "Field 'product' of the universal population of entity 'sales-order' leads to entity 'product', which the model does not have.",
            Refusal(Model(Customer(), SalesOrder(ofAll: new() { SegmentFields = [new() { Id = "product", Target = "product" }] }))));
    }

    [Fact]
    public void AFieldThatLeadsToManyThingsLeadsToAnEntityOfTheModel()
    {
        Assert.Equal(
            "Field 'orders' of entity 'customer' leads to entity 'order', which the model does not have.",
            Refusal(Model(Customer(populationFields: [new() { Id = "orders", Target = "order", Relation = "customer" }]), SalesOrder())));
    }

    [Fact]
    public void AFieldThatLeadsToManyThingsNamesARelationFieldOfTheEntityItLeadsTo()
    {
        Assert.Equal(
            "Field 'orders' of entity 'customer' names relation field 'buyer', which entity 'sales-order', the one it leads to, " +
            "does not have.",
            Refusal(Model(Customer(populationFields: [new() { Id = "orders", Target = "sales-order", Relation = "buyer" }]), SalesOrder())));
    }

    [Fact]
    public void TheRelationFieldItNamesLeadsBackToItsOwnEntity()
    {
        var product = new Entity
        {
            Id = "product",
            AttributeFields = [new() { Id = "sku", Kind = ValueKind.Text }],
            PopulationFields = [new() { Id = "orders", Target = "sales-order", Relation = "customer" }],
            KeyFields = ["sku"],
        };

        Assert.Equal(
            "Field 'orders' of entity 'product' names relation field 'customer' of entity 'sales-order', which leads " +
            "to entity 'customer' and not back to entity 'product'.",
            Refusal(Model(Customer(), SalesOrder(), product)));
    }

    [Fact]
    public void AnEntityCanLeadToManyOfItsOwnThings()
    {
        var employee = new Entity
        {
            Id = "employee",
            AttributeFields = [new() { Id = "employee-number", Kind = ValueKind.Text }],
            RelationFields = [new() { Id = "manager", Target = "employee" }],
            PopulationFields = [new() { Id = "reports", Target = "employee", Relation = "manager" }],
            KeyFields = ["employee-number"],
        };

        new SemanticModel { Entities = [employee] }.Check();
    }

    // Which of them a field leads to

    [Fact]
    public void AFieldThatLeadsToManyThingsCanSayWhichOfThemItLeadsTo()
    {
        static EntityPopulationField Orders(string id, Expression? filter) =>
            new() { Id = id, Target = "sales-order", Relation = "customer", Filter = filter };
        var open = CallFixture.Apply("equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "open"));

        // All the orders of a customer, and the open ones among them: two fields that lead to things of the same entity.
        Model(Customer(populationFields: [Orders("orders", null), Orders("open-orders", open)]), SalesOrder()).Check();

        // The filter is about one of the things the field leads to: it names fields of that entity, and not of the customer.
        Assert.Equal(
            "The expression of the filter of field 'open-orders' of entity 'customer' cannot be read. The path 'country' cannot " +
            "be followed: entity 'sales-order' has no field 'country'.",
            Refusal(Model(
                Customer(populationFields:
                [
                    Orders("open-orders", CallFixture.Apply("equals", CallFixture.Field("country"), CallFixture.Value(ValueKind.Text, "NL"))),
                ]),
                SalesOrder())));

        // It is true or false for each of them.
        Assert.StartsWith(
            "The filter of field 'open-orders' of entity 'customer' must be true or false for each thing the field leads to, and its expression gives ",
            Refusal(Model(Customer(populationFields: [Orders("open-orders", CallFixture.Field("status"))]), SalesOrder())));
    }
}
