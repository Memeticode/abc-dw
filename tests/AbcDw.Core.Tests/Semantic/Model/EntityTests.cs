using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>The rules an entity and its fields follow, as far as the entity alone can tell.</summary>
public sealed class EntityTests
{
    private static EntityAttributeField AttributeField(
        string id, ValueKind kind = ValueKind.Text, params ValueForm[] forms) =>
        new() { Id = id, Kind = kind, Forms = forms };

    private static EntityRelationField RelationField(string id, string target) => new() { Id = id, Target = target };

    private static EntityPopulationField PopulationField(string id, string target, string relation) =>
        new() { Id = id, Target = target, Relation = relation };

    /// <summary>A sales order, which passes every rule unless something is given that does not.</summary>
    private static Entity SalesOrder(
        string id = "sales_order",
        string? name = null,
        string? description = null,
        IReadOnlyList<EntityAttributeField>? attributeFields = null,
        IReadOnlyList<EntityRelationField>? relationFields = null,
        IReadOnlyList<EntityPopulationField>? populationFields = null,
        string[]? keyFields = null) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        AttributeFields = attributeFields
            ?? [AttributeField("order_number"), AttributeField("ordered_on", ValueKind.Date), AttributeField("status")],
        RelationFields = relationFields ?? [RelationField("customer", "customer")],
        PopulationFields = populationFields ?? [PopulationField("lines", "sales_order_lines", "sales_order")],
        KeyFields = keyFields ?? ["order_number"],
    };

    private static string Refusal(Entity entity) => Assert.Throws<ArgumentException>(entity.Check).Message;

    [Fact]
    public void AKeyFieldIsReadAndNeverWorkedOut()
    {
        var worked = new EntityAttributeField
        {
            Id = "order_number", Kind = ValueKind.Text, Expression = new FieldExpression { Path = ["status"] },
        };

        Assert.Equal(
            "Field 'order_number' of entity 'sales_order' cannot be a key field because an expression works it out. A key " +
            "field is read from the dataset, which is what tells one row from another.",
            Refusal(SalesOrder(attributeFields: [worked, AttributeField("status")])));
        // A field that is no key can be worked out, as far as the entity alone can tell.
        SalesOrder(attributeFields: [AttributeField("order_number"), new() { Id = "status", Kind = ValueKind.Text, Expression = worked.Expression }])
            .Check();
    }

    [Fact]
    public void WhatStandsForOneOfTheEntityIsOnePlainValueOfItsOwn()
    {
        Entity Shown(string field) => new()
        {
            Id = "customer",
            AttributeFields =
            [
                AttributeField("customer_number", ValueKind.Integer),
                AttributeField("name"),
                AttributeField("tags", ValueKind.Text, ValueForm.List),
                AttributeField("profile", ValueKind.JSON),
            ],
            RelationFields = [RelationField("account_manager", "employee")],
            KeyFields = ["customer_number"],
            RepresentationField = field,
        };

        Shown("name").Check();
        Shown("customer_number").Check();
        Assert.Equal("Entity 'customer' has no field with the ID 'title' to use as its representation field.", Refusal(Shown("title")));
        Assert.Equal(
            "Field 'account_manager' of entity 'customer' cannot be its representation field because it leads to something " +
            "else. What stands for one of the entity is a value of its own.",
            Refusal(Shown("account_manager")));
        Assert.Equal(
            "Field 'tags' of entity 'customer' cannot be its representation field because it holds a list or a map. What " +
            "stands for one of the entity is one plain value.",
            Refusal(Shown("tags")));
        Assert.Equal(
            "Field 'profile' of entity 'customer' cannot be its representation field because it holds JSON, which is never " +
            "looked into. What stands for one of the entity is one plain value.",
            Refusal(Shown("profile")));
    }

    [Fact]
    public void TheOrderOfItsFieldsRunsAcrossTheirKindsAndListsOnlyItsFieldsEachOnce()
    {
        Entity InOrder(params string[] order) => new()
        {
            Id = "customer",
            AttributeFields = [AttributeField("customer_number", ValueKind.Integer), AttributeField("name")],
            RelationFields = [RelationField("account_manager", "employee")],
            PopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
            KeyFields = ["customer_number"],
            FieldOrder = order,
        };

        // A field that leads somewhere can stand between two values, and a field can be left out.
        InOrder("customer_number", "account_manager", "orders", "name").Check();
        InOrder("name").Check();
        InOrder().Check();
        Assert.Equal(
            "The field order of entity 'customer' lists 'title', which is no field of it.",
            Refusal(InOrder("name", "title")));
        Assert.Equal(
            "The field order of entity 'customer' lists field 'name' more than once.",
            Refusal(InOrder("name", "orders", "name")));
    }

    [Fact]
    public void AnEntityThatFollowsTheRulesPasses()
    {
        var order = SalesOrder(name: "Sales Order", description: "An order a customer placed.");

        order.Check();

        Assert.Equal("Sales Order", order.Label);
        Assert.Equal("sales_order", SalesOrder().Label);
        Assert.Equal("ordered_on", order.AttributeFields[1].Label);
        Assert.Equal("Ordered on", new EntityAttributeField { Id = "ordered_on", Name = "Ordered on", Kind = ValueKind.Date }.Label);
    }

    // What it is called

    [Theory]
    [InlineData("")]
    [InlineData("Sales Order")]
    [InlineData("sales.order")]
    public void AnEntityIdThatBreaksTheRulesIsRefused(string id)
    {
        Assert.Contains($"'{id}' cannot be the ID of an entity", Refusal(SalesOrder(id: id)));
    }

    [Fact]
    public void AFieldIdThatBreaksTheRulesIsRefusedWhateverTheFieldIs()
    {
        const string of = "cannot be the ID of a field of entity 'sales_order'";

        Assert.Contains($"'Order Number' {of}", Refusal(SalesOrder(attributeFields: [AttributeField("Order Number")])));
        Assert.Contains($"'Customer' {of}", Refusal(SalesOrder(relationFields: [RelationField("Customer", "customer")])));
        Assert.Contains(
            $"'order.lines' {of}",
            Refusal(SalesOrder(populationFields: [PopulationField("order.lines", "sales_order_lines", "sales_order")])));
    }

    [Fact]
    public void TheNamesAndDescriptionsOfAnEntityAndItsFieldsFollowTheRules()
    {
        Assert.Equal(
            "The name of entity 'sales_order' says nothing. Leave it out instead.", Refusal(SalesOrder(name: " ")));
        Assert.Equal(
            "The description of entity 'sales_order' says nothing. Leave it out instead.",
            Refusal(SalesOrder(description: "")));

        var status = new EntityAttributeField { Id = "status", Kind = ValueKind.Text, Name = "Status\nof the order" };
        Assert.StartsWith(
            "The name of field 'status' of entity 'sales_order' holds a line break",
            Refusal(SalesOrder(attributeFields: [AttributeField("order_number"), status])));

        var customer = new EntityRelationField { Id = "customer", Target = "customer", Description = new string('d', 2001) };
        Assert.StartsWith(
            "The description of field 'customer' of entity 'sales_order' has 2001 characters.",
            Refusal(SalesOrder(relationFields: [customer])));

        var lines = new EntityPopulationField { Id = "lines", Target = "sales_order_lines", Relation = "sales_order", Name = "" };
        Assert.StartsWith(
            "The name of field 'lines' of entity 'sales_order' says nothing.",
            Refusal(SalesOrder(populationFields: [lines])));
    }

    // The fields

    [Fact]
    public void NoTwoFieldsOfAnEntityHaveTheSameIdWhateverTheyAre()
    {
        const string twice = "Entity 'sales_order' has more than one field with the ID ";

        Assert.Equal(
            twice + "'status'.",
            Refusal(SalesOrder(attributeFields: [AttributeField("order_number"), AttributeField("status"), AttributeField("status")])));
        Assert.Equal(
            twice + "'status'.",
            Refusal(SalesOrder(relationFields: [RelationField("status", "order_status")])));
        Assert.Equal(
            twice + "'customer'.",
            Refusal(SalesOrder(populationFields: [PopulationField("customer", "customers", "last_order")])));
    }

    [Fact]
    public void AnAttributeFieldHoldsItsKindInAnyRowOfForms()
    {
        var tags = AttributeField("tags", ValueKind.Text, ValueForm.List);
        var matrix = AttributeField("matrix", ValueKind.Number, ValueForm.List, ValueForm.List);
        var readings = AttributeField("readings", ValueKind.Number, ValueForm.Map, ValueForm.List);
        var tracking = AttributeField("tracking", ValueKind.JSON);
        var anything = AttributeField("anything", ValueKind.JSON, ValueForm.List);

        SalesOrder(attributeFields: [AttributeField("order_number"), tags, matrix, readings, tracking, anything]).Check();

        Assert.True(AttributeField("order_number").IsSingle);
        Assert.True(tracking.IsSingle);
        Assert.False(tags.IsSingle);
        Assert.Equal([ValueForm.Map, ValueForm.List], readings.Forms);
    }

    [Fact]
    public void AKindOrAFormThatDoesNotExistIsRefused()
    {
        Assert.Equal(
            "Field 'status' of entity 'sales_order' has a kind of value that does not exist.",
            Refusal(SalesOrder(attributeFields: [AttributeField("order_number"), AttributeField("status", (ValueKind)99)])));
        Assert.Equal(
            "Field 'tags' of entity 'sales_order' is held in a form that does not exist.",
            Refusal(SalesOrder(attributeFields:
                [AttributeField("order_number"), AttributeField("tags", ValueKind.Text, ValueForm.List, (ValueForm)99)])));
    }

    [Fact]
    public void WhatAFieldLeadsToIsNamedByAnId()
    {
        Assert.Contains(
            "'Customer' cannot be the ID of the entity that field 'customer' of entity 'sales_order' leads to",
            Refusal(SalesOrder(relationFields: [RelationField("customer", "Customer")])));
        Assert.Contains(
            "'' cannot be the ID of the population that field 'lines' of entity 'sales_order' leads to",
            Refusal(SalesOrder(populationFields: [PopulationField("lines", "", "sales_order")])));
        Assert.Contains(
            "'Sales Order' cannot be the ID of the relation field that leads back to field 'lines' of entity 'sales_order'",
            Refusal(SalesOrder(populationFields: [PopulationField("lines", "sales_order_lines", "Sales Order")])));
    }

    [Fact]
    public void ARelationFieldCanLeadToItsOwnEntity()
    {
        new Entity
        {
            Id = "employee",
            AttributeFields = [AttributeField("employee_number")],
            RelationFields = [RelationField("manager", "employee")],
            KeyFields = ["employee_number"],
        }.Check();
    }

    // The key fields

    [Fact]
    public void AnEntityNeedsAKeyFieldToTellOneFromAnother()
    {
        Assert.Equal(
            "Entity 'sales_order' needs at least one key field, to tell one of them from another.",
            Refusal(SalesOrder(keyFields: [])));
    }

    [Fact]
    public void AKeyFieldIsAFieldOfTheEntityAndIsListedOnce()
    {
        Assert.Equal(
            "Entity 'sales_order' has no field with the ID 'order_id' to use as a key field.",
            Refusal(SalesOrder(keyFields: ["order_id"])));
        Assert.Equal(
            "Entity 'sales_order' lists key field 'order_number' more than once.",
            Refusal(SalesOrder(keyFields: ["order_number", "order_number"])));
    }

    [Fact]
    public void AKeyFieldThatIsAValueIsOneValueThatCanBeLookedInto()
    {
        const string because = "Field 'order_number' of entity 'sales_order' cannot be a key field because it holds ";

        Assert.Equal(
            because + "a list or a map.",
            Refusal(SalesOrder(attributeFields: [AttributeField("order_number", ValueKind.Text, ValueForm.List)])));
        Assert.Equal(
            because + "a list or a map.",
            Refusal(SalesOrder(attributeFields: [AttributeField("order_number", ValueKind.Integer, ValueForm.Map)])));
        Assert.Equal(
            because + "JSON, which is never looked into.",
            Refusal(SalesOrder(attributeFields: [AttributeField("order_number", ValueKind.JSON)])));
    }

    [Fact]
    public void ARelationFieldCanBeAKeyField()
    {
        var position = new Entity
        {
            Id = "stock_position",
            AttributeFields = [AttributeField("on_hand", ValueKind.Integer)],
            RelationFields = [RelationField("warehouse", "warehouse"), RelationField("product", "product")],
            KeyFields = ["warehouse", "product"],
        };

        position.Check();

        SalesOrder(keyFields: ["customer", "order_number"]).Check();
    }

    [Fact]
    public void AFieldThatLeadsToAPopulationCannotBeAKeyField()
    {
        Assert.Equal(
            "Field 'lines' of entity 'sales_order' cannot be a key field because it leads to a population.",
            Refusal(SalesOrder(keyFields: ["lines"])));
    }
}
