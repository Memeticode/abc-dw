using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>The rules a population and its fields follow, as far as the population alone can tell.</summary>
public sealed class PopulationTests
{
    private static PopulationSegmentField SegmentField(string id, ValueKind kind = ValueKind.Text, params string[] values) =>
        new() { Id = id, Kind = kind, Values = values };

    private static PopulationSegmentField SegmentFieldOf(string id, string target) => new() { Id = id, Target = target };

    private static PopulationAttributeField AttributeField(
        string id, ValueKind kind = ValueKind.Number, params ValueForm[] forms) =>
        new() { Id = id, Kind = kind, Forms = forms };

    private static PopulationRelationField RelationField(string id, string target, params ValueForm[] forms) =>
        new() { Id = id, Target = target, Forms = forms };

    /// <summary>The sales orders, which pass every rule unless something is given that does not.</summary>
    private static Population SalesOrders(
        string id = "sales-orders",
        string? name = null,
        string? description = null,
        string comprisedOf = "sales-order",
        IReadOnlyList<PopulationSegmentField>? segmentFields = null,
        IReadOnlyList<PopulationAttributeField>? attributeFields = null,
        IReadOnlyList<PopulationRelationField>? relationFields = null) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        ComprisedOf = comprisedOf,
        SegmentFields = segmentFields
            ?? [SegmentField("status", ValueKind.Text, "open", "shipped", "cancelled"), SegmentFieldOf("customer", "customer")],
        AttributeFields = attributeFields ?? [AttributeField("count", ValueKind.WholeNumber), AttributeField("total-amount")],
        RelationFields = relationFields ?? [RelationField("largest", "sales-order")],
    };

    private static string Refusal(Population population) => Assert.Throws<ArgumentException>(population.Check).Message;

    [Fact]
    public void APopulationThatFollowsTheRulesPasses()
    {
        var orders = SalesOrders(name: "Sales Orders", description: "Every order a customer placed.");

        orders.Check();

        Assert.Equal("Sales Orders", orders.Label);
        Assert.Equal("sales-orders", SalesOrders().Label);
        Assert.Equal("total-amount", orders.AttributeFields[1].Label);
    }

    [Fact]
    public void APopulationWithNoFieldsPasses()
    {
        new Population { Id = "salespeople", ComprisedOf = "salesperson" }.Check();
    }

    // What it is called

    [Fact]
    public void TheIdsOfAPopulationItsEntityAndItsFieldsFollowTheRules()
    {
        Assert.Contains("'Sales Orders' cannot be the ID of a population", Refusal(SalesOrders(id: "Sales Orders")));
        Assert.Contains(
            "'Sales Order' cannot be the ID of the entity that population 'sales-orders' is comprised of",
            Refusal(SalesOrders(comprisedOf: "Sales Order")));

        const string of = "cannot be the ID of a field of population 'sales-orders'";
        Assert.Contains($"'Status' {of}", Refusal(SalesOrders(segmentFields: [SegmentField("Status")])));
        Assert.Contains($"'total amount' {of}", Refusal(SalesOrders(attributeFields: [AttributeField("total amount")])));
        Assert.Contains($"'' {of}", Refusal(SalesOrders(relationFields: [RelationField("", "sales-order")])));
    }

    [Fact]
    public void TheNamesAndDescriptionsOfAPopulationAndItsFieldsFollowTheRules()
    {
        Assert.Equal(
            "The name of population 'sales-orders' says nothing. Leave it out instead.", Refusal(SalesOrders(name: "")));

        var status = new PopulationSegmentField { Id = "status", Kind = ValueKind.Text, Description = " " };
        Assert.Equal(
            "The description of field 'status' of population 'sales-orders' says nothing. Leave it out instead.",
            Refusal(SalesOrders(segmentFields: [status])));

        var count = new PopulationAttributeField { Id = "count", Kind = ValueKind.WholeNumber, Name = new string('n', 201) };
        Assert.StartsWith(
            "The name of field 'count' of population 'sales-orders' has 201 characters.",
            Refusal(SalesOrders(attributeFields: [count])));

        var largest = new PopulationRelationField { Id = "largest", Target = "sales-order", Name = "The\nlargest" };
        Assert.StartsWith(
            "The name of field 'largest' of population 'sales-orders' holds a line break",
            Refusal(SalesOrders(relationFields: [largest])));
    }

    [Fact]
    public void NoTwoFieldsOfAPopulationHaveTheSameIdWhateverTheyAre()
    {
        const string twice = "Population 'sales-orders' has more than one field with the ID ";

        Assert.Equal(twice + "'status'.", Refusal(SalesOrders(segmentFields: [SegmentField("status"), SegmentField("status")])));
        Assert.Equal(twice + "'status'.", Refusal(SalesOrders(attributeFields: [AttributeField("status")])));
        Assert.Equal(twice + "'count'.", Refusal(SalesOrders(relationFields: [RelationField("count", "sales-order")])));
    }

    // The segment fields

    [Fact]
    public void ASegmentIsAPlainValueOrOneOfAnEntityAndNotBoth()
    {
        const string either =
            "Field 'status' of population 'sales-orders' must say what a member has for it: either a kind of value " +
            "or an entity, and not both.";

        Assert.Equal(either, Refusal(SalesOrders(segmentFields: [new PopulationSegmentField { Id = "status" }])));
        Assert.Equal(
            either,
            Refusal(SalesOrders(segmentFields:
                [new PopulationSegmentField { Id = "status", Kind = ValueKind.Text, Target = "order-status" }])));
    }

    [Fact]
    public void ASegmentOfPlainValuesHasAKindThatCanBeLookedInto()
    {
        SalesOrders(segmentFields:
            [SegmentField("ordered-on", ValueKind.Date), SegmentField("is-returned", ValueKind.Boolean)]).Check();

        Assert.Equal(
            "Field 'status' of population 'sales-orders' has a kind of value that does not exist.",
            Refusal(SalesOrders(segmentFields: [SegmentField("status", (ValueKind)99)])));
        Assert.StartsWith(
            "Field 'tracking' of population 'sales-orders' cannot hold JSON",
            Refusal(SalesOrders(segmentFields: [SegmentField("tracking", ValueKind.JSON)])));
    }

    [Fact]
    public void ASegmentCanListItsValuesEachOnce()
    {
        var status = SegmentField("status", ValueKind.Text, "open", "shipped", "cancelled");

        SalesOrders(segmentFields: [status]).Check();

        Assert.Equal(["open", "shipped", "cancelled"], status.Values);
        Assert.Empty(SegmentField("country").Values);
        Assert.Equal(
            "Field 'status' of population 'sales-orders' lists the value 'open' more than once.",
            Refusal(SalesOrders(segmentFields: [SegmentField("status", ValueKind.Text, "open", "shipped", "open")])));
        Assert.Equal(
            "Field 'status' of population 'sales-orders' lists a value that is missing.",
            Refusal(SalesOrders(segmentFields: [SegmentField("status", ValueKind.Text, "open", null!)])));
    }

    [Fact]
    public void AListedValueReadsAsAValueOfTheSegmentsKind()
    {
        SalesOrders(segmentFields:
        [
            SegmentField("year", ValueKind.WholeNumber, "2025", "2026"),
            SegmentField("is-returned", ValueKind.Boolean, "true", "false"),
            SegmentField("quarter-start", ValueKind.Date, "2026-01-01", "2026-04-01"),
        ]).Check();

        Assert.Equal(
            "Field 'year' of population 'sales-orders' lists the value 'this year', which does not read as a value " +
            "of kind WholeNumber. Write a whole number such as 42.",
            Refusal(SalesOrders(segmentFields: [SegmentField("year", ValueKind.WholeNumber, "2025", "this year")])));
    }

    [Fact]
    public void ASegmentThatLeadsToAnEntityNamesItByAnIdAndListsNoValues()
    {
        Assert.Contains(
            "'Customer' cannot be the ID of the entity that field 'customer' of population 'sales-orders' leads to",
            Refusal(SalesOrders(segmentFields: [SegmentFieldOf("customer", "Customer")])));
        Assert.Equal(
            "Field 'customer' of population 'sales-orders' leads to an entity, so it cannot list values.",
            Refusal(SalesOrders(segmentFields:
                [new PopulationSegmentField { Id = "customer", Target = "customer", Values = ["acme"] }])));
    }

    // The attribute and relation fields

    [Fact]
    public void AnAttributeFieldHoldsItsKindInAnyRowOfForms()
    {
        var largest = AttributeField("largest-amounts", ValueKind.Number, ValueForm.List);
        var byMonth = AttributeField("amounts-by-month", ValueKind.Number, ValueForm.Map, ValueForm.List);

        SalesOrders(attributeFields: [AttributeField("count", ValueKind.WholeNumber), largest, byMonth]).Check();

        Assert.True(AttributeField("count").IsSingle);
        Assert.False(largest.IsSingle);
        Assert.Equal(
            "Field 'count' of population 'sales-orders' has a kind of value that does not exist.",
            Refusal(SalesOrders(attributeFields: [AttributeField("count", (ValueKind)99)])));
        Assert.Equal(
            "Field 'count' of population 'sales-orders' is held in a form that does not exist.",
            Refusal(SalesOrders(attributeFields: [AttributeField("count", ValueKind.Number, (ValueForm)99)])));
    }

    [Fact]
    public void ARelationFieldLeadsToOneOfAnEntityOrToSeveralInAnOrder()
    {
        var top = RelationField("top-salesperson", "salesperson");
        var topFive = RelationField("top-five-salespeople", "salesperson", ValueForm.List);

        new Population { Id = "salespeople", ComprisedOf = "salesperson", RelationFields = [top, topFive] }.Check();

        Assert.True(top.IsSingle);
        Assert.False(topFive.IsSingle);
        Assert.Contains(
            "'Salesperson' cannot be the ID of the entity that field 'top' of population 'sales-orders' leads to",
            Refusal(SalesOrders(relationFields: [RelationField("top", "Salesperson")])));
        Assert.Equal(
            "Field 'top' of population 'sales-orders' is held in a form that does not exist.",
            Refusal(SalesOrders(relationFields: [RelationField("top", "salesperson", (ValueForm)99)])));
    }
}
