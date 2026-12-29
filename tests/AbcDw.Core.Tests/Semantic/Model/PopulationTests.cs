using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>
/// The rules a population follows, as far as the population alone can tell: its two IDs, the
/// fields of each of its entities, and the fields of all of them together.
/// </summary>
public sealed class PopulationTests
{
    private static EntityAttributeField AttributeField(
        string id, ValueKind kind = ValueKind.Text, params ValueForm[] forms) =>
        new() { Id = id, Kind = kind, Forms = forms };

    private static EntityRelationField RelationField(string id, string target) => new() { Id = id, Target = target };

    private static EntityPopulationField PopulationField(string id, string target, string relation) =>
        new() { Id = id, Target = target, Relation = relation };

    /// <summary>The sales orders, which pass every rule unless something is given that does not.</summary>
    private static Population SalesOrders(
        string singularId = "sales_order",
        string pluralId = "sales_orders",
        string? singularName = null,
        string? pluralName = null,
        string? description = null,
        IReadOnlyList<EntityAttributeField>? attributeFields = null,
        IReadOnlyList<EntityRelationField>? relationFields = null,
        IReadOnlyList<EntityPopulationField>? populationFields = null,
        string[]? keyFields = null) => new()
    {
        SingularId = singularId,
        PluralId = pluralId,
        SingularName = singularName,
        PluralName = pluralName,
        Description = description,
        EntityAttributeFields = attributeFields
            ?? [AttributeField("order_number"), AttributeField("ordered_on", ValueKind.Date), AttributeField("status")],
        EntityRelationFields = relationFields ?? [RelationField("customer", "customer")],
        EntityPopulationFields = populationFields ?? [PopulationField("lines", "sales_order_lines", "sales_order")],
        KeyFields = keyFields ?? ["order_number"],
    };

    private static string Refusal(Population population) => Assert.Throws<ArgumentException>(population.Check).Message;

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
            Refusal(SalesOrders(attributeFields: [worked, AttributeField("status")])));
        // A field that is no key can be worked out, as far as the population alone can tell.
        SalesOrders(attributeFields: [AttributeField("order_number"), new() { Id = "status", Kind = ValueKind.Text, Expression = worked.Expression }])
            .Check();
    }

    [Fact]
    public void WhatStandsForOneOfTheEntityIsOnePlainValueOfItsOwn()
    {
        Population Shown(string field) => new()
        {
            SingularId = "customer",
            PluralId = "customers",
            EntityAttributeFields =
            [
                AttributeField("customer_number", ValueKind.Integer),
                AttributeField("name"),
                AttributeField("tags", ValueKind.Text, ValueForm.List),
                AttributeField("profile", ValueKind.JSON),
            ],
            EntityRelationFields = [RelationField("account_manager", "employee")],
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
    public void TheOrderOfItsEntityFieldsRunsAcrossTheirKindsAndListsOnlyThoseFieldsEachOnce()
    {
        Population InOrder(params string[] order) => new()
        {
            SingularId = "customer",
            PluralId = "customers",
            EntityAttributeFields = [AttributeField("customer_number", ValueKind.Integer), AttributeField("name")],
            EntityRelationFields = [RelationField("account_manager", "employee")],
            EntityPopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
            PopulationAttributeFields = [new() { Id = "customer-count", Kind = ValueKind.Integer }],
            KeyFields = ["customer_number"],
            EntityFieldOrder = order,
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

        // What is said of all of them has an order of its own, and is no field of one.
        Assert.Equal(
            "The field order of entity 'customer' lists 'customer-count', which is no field of it.",
            Refusal(InOrder("name", "customer-count")));
    }

    [Fact]
    public void APopulationThatFollowsTheRulesPasses()
    {
        var orders = SalesOrders(singularName: "Sales Order", pluralName: "Sales Orders", description: "The orders customers placed.");

        orders.Check();

        Assert.Equal("ordered_on", orders.EntityAttributeFields[1].Label);
        Assert.Equal("Ordered on", new EntityAttributeField { Id = "ordered_on", Name = "Ordered on", Kind = ValueKind.Date }.Label);
    }

    // What it is called

    [Fact]
    public void OneOfThemAndAllOfThemAreShownByTheirNamesOrByTheirIds()
    {
        var named = SalesOrders(singularName: "Sales Order", pluralName: "Sales Orders");
        var unnamed = SalesOrders();

        Assert.Equal(("Sales Order", "Sales Orders"), (named.SingularLabel, named.PluralLabel));
        Assert.Equal(("sales_order", "sales_orders"), (unnamed.SingularLabel, unnamed.PluralLabel));

        // Each name stands for its own ID: all of them are not called by what one of them is called.
        Assert.Equal("sales_orders", SalesOrders(singularName: "Sales Order").PluralLabel);
        Assert.Equal("sales_order", SalesOrders(pluralName: "Sales Orders").SingularLabel);
    }

    [Fact]
    public void APopulationIsNamedByItsPluralId()
    {
        var orders = SalesOrders();

        Assert.Equal(PopulationRef.Of("sales_orders"), orders.Reference);
        Assert.Equal("population 'sales_orders'", orders.Reference.InWords);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sales Orders")]
    [InlineData("sales.orders")]
    [InlineData("true")]
    public void APluralIdThatBreaksTheRulesIsRefused(string id)
    {
        Assert.Contains($"'{id}' cannot be the ID of a population", Refusal(SalesOrders(pluralId: id)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sales Order")]
    [InlineData("sales.order")]
    [InlineData("false")]
    public void ASingularIdThatBreaksTheRulesIsRefused(string id)
    {
        Assert.Contains($"'{id}' cannot be the ID of an entity of population 'sales_orders'", Refusal(SalesOrders(singularId: id)));
    }

    [Fact]
    public void OneWordCanNameOneOfThemAndAllOfThem()
    {
        // A series is one of the series.
        new Population
        {
            SingularId = "series",
            PluralId = "series",
            EntityAttributeFields = [AttributeField("title")],
            KeyFields = ["title"],
        }.Check();
    }

    [Fact]
    public void AFieldIdThatBreaksTheRulesIsRefusedWhateverTheFieldIs()
    {
        const string of = "cannot be the ID of a field of entity 'sales_order'";

        Assert.Contains($"'Order Number' {of}", Refusal(SalesOrders(attributeFields: [AttributeField("Order Number")])));
        Assert.Contains($"'Customer' {of}", Refusal(SalesOrders(relationFields: [RelationField("Customer", "customer")])));
        Assert.Contains(
            $"'order.lines' {of}",
            Refusal(SalesOrders(populationFields: [PopulationField("order.lines", "sales_order_lines", "sales_order")])));
    }

    [Fact]
    public void TheNamesAndTheDescriptionOfAPopulationAndOfItsFieldsFollowTheRules()
    {
        // The name of one of them is said of the entity, and the name of all of them and the description of the population.
        Assert.Equal(
            "The name of entity 'sales_order' says nothing. Leave it out instead.", Refusal(SalesOrders(singularName: " ")));
        Assert.Equal(
            "The name of population 'sales_orders' says nothing. Leave it out instead.", Refusal(SalesOrders(pluralName: "")));
        Assert.Equal(
            "The name of population 'sales_orders' holds a line break or another character that cannot be " +
            "shown. A name is on one line.",
            Refusal(SalesOrders(pluralName: "Sales\nOrders")));
        Assert.Equal(
            "The description of population 'sales_orders' says nothing. Leave it out instead.",
            Refusal(SalesOrders(description: "")));
        Assert.StartsWith(
            "The description of population 'sales_orders' has 2001 characters.",
            Refusal(SalesOrders(description: new string('x', 2001))));

        var status = new EntityAttributeField { Id = "status", Kind = ValueKind.Text, Name = "Status\nof the order" };
        Assert.StartsWith(
            "The name of field 'status' of entity 'sales_order' holds a line break",
            Refusal(SalesOrders(attributeFields: [AttributeField("order_number"), status])));

        var customer = new EntityRelationField { Id = "customer", Target = "customer", Description = new string('d', 2001) };
        Assert.StartsWith(
            "The description of field 'customer' of entity 'sales_order' has 2001 characters.",
            Refusal(SalesOrders(relationFields: [customer])));

        var lines = new EntityPopulationField { Id = "lines", Target = "sales_order_lines", Relation = "sales_order", Name = "" };
        Assert.StartsWith(
            "The name of field 'lines' of entity 'sales_order' says nothing.",
            Refusal(SalesOrders(populationFields: [lines])));
    }

    // The fields of each entity

    [Fact]
    public void NoTwoEntityFieldsHaveTheSameIdWhateverTheyAre()
    {
        const string twice = "Entity 'sales_order' has more than one field with the ID ";

        Assert.Equal(
            twice + "'status'.",
            Refusal(SalesOrders(attributeFields: [AttributeField("order_number"), AttributeField("status"), AttributeField("status")])));
        Assert.Equal(
            twice + "'status'.",
            Refusal(SalesOrders(relationFields: [RelationField("status", "order_status")])));
        Assert.Equal(
            twice + "'customer'.",
            Refusal(SalesOrders(populationFields: [PopulationField("customer", "customers", "last_order")])));
    }

    [Fact]
    public void AnAttributeFieldHoldsItsKindInAnyRowOfForms()
    {
        var tags = AttributeField("tags", ValueKind.Text, ValueForm.List);
        var matrix = AttributeField("matrix", ValueKind.Number, ValueForm.List, ValueForm.List);
        var readings = AttributeField("readings", ValueKind.Number, ValueForm.Map, ValueForm.List);
        var tracking = AttributeField("tracking", ValueKind.JSON);
        var anything = AttributeField("anything", ValueKind.JSON, ValueForm.List);

        SalesOrders(attributeFields: [AttributeField("order_number"), tags, matrix, readings, tracking, anything]).Check();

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
            Refusal(SalesOrders(attributeFields: [AttributeField("order_number"), AttributeField("status", (ValueKind)99)])));
        Assert.Equal(
            "Field 'tags' of entity 'sales_order' is held in a form that does not exist.",
            Refusal(SalesOrders(attributeFields:
                [AttributeField("order_number"), AttributeField("tags", ValueKind.Text, ValueForm.List, (ValueForm)99)])));
    }

    [Fact]
    public void WhatAFieldLeadsToIsNamedByAnId()
    {
        // One entity is named by the singular ID of its population, and many by the plural ID of theirs.
        Assert.Contains(
            "'Customer' cannot be the ID of the entity that field 'customer' of entity 'sales_order' leads to",
            Refusal(SalesOrders(relationFields: [RelationField("customer", "Customer")])));
        Assert.Contains(
            "'' cannot be the ID of the population that field 'lines' of entity 'sales_order' leads to",
            Refusal(SalesOrders(populationFields: [PopulationField("lines", "", "sales_order")])));
        Assert.Contains(
            "'Sales Order' cannot be the ID of the relation field that leads back to field 'lines' of entity 'sales_order'",
            Refusal(SalesOrders(populationFields: [PopulationField("lines", "sales_order_lines", "Sales Order")])));
    }

    [Fact]
    public void ARelationFieldCanLeadToAnEntityOfItsOwnPopulation()
    {
        new Population
        {
            SingularId = "employee",
            PluralId = "employees",
            EntityAttributeFields = [AttributeField("employee_number")],
            EntityRelationFields = [RelationField("manager", "employee")],
            KeyFields = ["employee_number"],
        }.Check();
    }

    // The key fields

    [Fact]
    public void AnEntityNeedsAKeyFieldToTellOneFromAnother()
    {
        Assert.Equal(
            "Entity 'sales_order' needs at least one key field, to tell one of them from another.",
            Refusal(SalesOrders(keyFields: [])));
    }

    [Fact]
    public void AKeyFieldIsAFieldOfTheEntityAndIsListedOnce()
    {
        Assert.Equal(
            "Entity 'sales_order' has no field with the ID 'order_id' to use as a key field.",
            Refusal(SalesOrders(keyFields: ["order_id"])));
        Assert.Equal(
            "Entity 'sales_order' lists key field 'order_number' more than once.",
            Refusal(SalesOrders(keyFields: ["order_number", "order_number"])));
    }

    [Fact]
    public void AKeyFieldThatIsAValueIsOneValueThatCanBeLookedInto()
    {
        const string because = "Field 'order_number' of entity 'sales_order' cannot be a key field because it holds ";

        Assert.Equal(
            because + "a list or a map.",
            Refusal(SalesOrders(attributeFields: [AttributeField("order_number", ValueKind.Text, ValueForm.List)])));
        Assert.Equal(
            because + "a list or a map.",
            Refusal(SalesOrders(attributeFields: [AttributeField("order_number", ValueKind.Integer, ValueForm.Map)])));
        Assert.Equal(
            because + "JSON, which is never looked into.",
            Refusal(SalesOrders(attributeFields: [AttributeField("order_number", ValueKind.JSON)])));
    }

    [Fact]
    public void ARelationFieldCanBeAKeyField()
    {
        var positions = new Population
        {
            SingularId = "stock_position",
            PluralId = "stock_positions",
            EntityAttributeFields = [AttributeField("on_hand", ValueKind.Integer)],
            EntityRelationFields = [RelationField("warehouse", "warehouse"), RelationField("product", "product")],
            KeyFields = ["warehouse", "product"],
        };

        positions.Check();

        SalesOrders(keyFields: ["customer", "order_number"]).Check();
    }

    [Fact]
    public void AFieldThatLeadsToManyCannotBeAKeyField()
    {
        Assert.Equal(
            "Field 'lines' of entity 'sales_order' cannot be a key field because it leads to many.",
            Refusal(SalesOrders(keyFields: ["lines"])));
    }

    // The fields of all of them together

    [Fact]
    public void APopulationCanSayNothingOfAllItsEntitiesOrSegmentsAndAttributesOfThem()
    {
        var plain = SalesOrders();
        var said = plain with
        {
            PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text }],
            PopulationAttributeFields = [new() { Id = "order-count", Kind = ValueKind.Integer }],
        };

        plain.Check();
        said.Check();

        Assert.Empty(plain.PopulationSegmentFields);
        Assert.Empty(plain.PopulationAttributeFields);
        Assert.Null(plain.FindSegment("status"));
        Assert.Null(plain.FindAttribute("order-count"));

        Assert.Same(said.PopulationSegmentFields[0], said.FindSegment("status"));
        Assert.Same(said.PopulationAttributeFields[0], said.FindAttribute("order-count"));

        // A segment is no attribute, and an attribute no segment.
        Assert.Null(said.FindAttribute("status"));
        Assert.Null(said.FindSegment("order-count"));

        // What is said of all of them changes nothing else of the population.
        Assert.Equal(("sales_order", "sales_orders"), (said.SingularId, said.PluralId));
        Assert.Same(plain.EntityAttributeFields, said.EntityAttributeFields);
        Assert.Same(plain.KeyFields, said.KeyFields);
    }

    [Fact]
    public void ItsPopulationFieldsFollowTheRulesOfTheirOwn()
    {
        const string of = " of population 'sales_orders'";
        static Population Says(PopulationSegmentField? segment = null, PopulationAttributeField? attribute = null) => SalesOrders() with
        {
            PopulationSegmentFields = segment is null ? [] : [segment],
            PopulationAttributeFields = attribute is null ? [] : [attribute],
        };

        Assert.StartsWith(
            "'Order Count' cannot be the ID of a field" + of + ".",
            Refusal(Says(attribute: new() { Id = "Order Count", Kind = ValueKind.Integer })));
        Assert.Equal(
            "Field 'state'" + of + " must say what a member has for it: either a kind of value or an entity, and not both.",
            Refusal(Says(segment: new() { Id = "state" })));
        Assert.Equal(
            "Field 'notes'" + of + " cannot hold JSON, which is never looked into, so nothing can be told apart by it.",
            Refusal(Says(segment: new() { Id = "notes", Kind = ValueKind.JSON })));
        Assert.Equal(
            "Field 'status'" + of + " lists the value 'open' more than once.",
            Refusal(Says(segment: new() { Id = "status", Kind = ValueKind.Text, Values = ["open", "shipped", "open"] })));
        Assert.Equal(
            "Field 'order-count'" + of + " has a kind of value that does not exist.",
            Refusal(Says(attribute: new() { Id = "order-count", Kind = (ValueKind)99 })));
        Assert.Equal(
            "The name of field 'order-count'" + of + " says nothing. Leave it out instead.",
            Refusal(Says(attribute: new() { Id = "order-count", Name = " ", Kind = ValueKind.Integer })));

        // A segment that is one entity names the singular ID of its population.
        Assert.Contains(
            "'Customer' cannot be the ID of the entity that field 'customer'" + of + " leads to",
            Refusal(Says(segment: new() { Id = "customer", Target = "Customer" })));
        Assert.Equal(
            "Field 'customer'" + of + " leads to an entity, so it cannot list values.",
            Refusal(Says(segment: new() { Id = "customer", Target = "customer", Values = ["acme"] })));
    }

    [Fact]
    public void ItsPopulationFieldsShareTheirIdsWithEachOtherAndNotWithTheEntityFields()
    {
        Assert.Equal(
            "Population 'sales_orders' has more than one field with the ID 'state'.",
            Refusal(SalesOrders() with
            {
                PopulationSegmentFields = [new() { Id = "state", Kind = ValueKind.Text }],
                PopulationAttributeFields = [new() { Id = "state", Kind = ValueKind.Integer }],
            }));
        Assert.Equal(
            "Population 'sales_orders' has more than one field with the ID 'order-count'.",
            Refusal(SalesOrders() with
            {
                PopulationAttributeFields = [new() { Id = "order-count", Kind = ValueKind.Integer }, new() { Id = "order-count", Kind = ValueKind.Integer }],
            }));

        // A sales order has a status, and all sales orders can be told apart by it under the same ID.
        (SalesOrders() with
        {
            PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text }],
            PopulationAttributeFields = [new() { Id = "customer", Kind = ValueKind.Integer }],
        }).Check();
    }

    [Fact]
    public void TheOrderOfItsPopulationFieldsRunsAcrossSegmentsAndAttributes()
    {
        static Population InOrder(params string[] order) => SalesOrders() with
        {
            PopulationSegmentFields = [new() { Id = "state", Kind = ValueKind.Text }],
            PopulationAttributeFields = [new() { Id = "order-count", Kind = ValueKind.Integer }],
            PopulationFieldOrder = order,
        };

        InOrder("order-count", "state").Check();
        InOrder("order-count").Check();
        InOrder().Check();
        Assert.Equal(
            "The field order of population 'sales_orders' lists 'amount', which is no field of it.",
            Refusal(InOrder("state", "amount")));
        Assert.Equal(
            "The field order of population 'sales_orders' lists field 'state' more than once.",
            Refusal(InOrder("state", "state")));

        // A field of one entity is no field of all of them.
        Assert.Equal(
            "The field order of population 'sales_orders' lists 'status', which is no field of it.",
            Refusal(InOrder("state", "status")));
    }
}
