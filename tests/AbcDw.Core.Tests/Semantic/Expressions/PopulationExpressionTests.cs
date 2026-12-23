using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>
/// The expressions a population carries, read by the model: its condition, what a segment is
/// drawn from, and how an attribute is worked out.
/// </summary>
public sealed class PopulationExpressionTests
{
    private static FieldExpression Field(params string[] path) => new() { Path = path };

    private static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    private static readonly Expression IsOpen = Apply("equals", Field("status"), Value(ValueKind.Text, "open"));

    private static Entity Customer(params EntityPopulationField[] more) => new()
    {
        Id = "customer",
        AttributeFields = [new() { Id = "customer-number", Kind = ValueKind.Text }, new() { Id = "country", Kind = ValueKind.Text }],
        PopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }, .. more],
        KeyFields = ["customer-number"],
    };

    private static readonly Entity SalesOrder = new()
    {
        Id = "sales-order",
        AttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "ordered-on", Kind = ValueKind.Date },
            new() { Id = "amount", Kind = ValueKind.Number },
            new() { Id = "lines", Kind = ValueKind.WholeNumber },
            new() { Id = "amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
        ],
        RelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
    };

    /// <summary>The sales orders, with a count and a total that are read from a mapping unless an expression is given.</summary>
    private static Population SalesOrders(
        string id = "sales-orders",
        Expression? condition = null,
        IReadOnlyList<PopulationSegmentField>? segmentFields = null,
        Expression? count = null,
        Expression? total = null,
        params PopulationAttributeField[] more) => new()
    {
        Id = id,
        ComprisedOf = "sales-order",
        Condition = condition,
        SegmentFields = segmentFields ?? [],
        AttributeFields =
        [
            new() { Id = "count", Kind = ValueKind.WholeNumber, Expression = count },
            new() { Id = "total-amount", Kind = ValueKind.Number, Expression = total },
            .. more,
        ],
    };

    private static SemanticModel Model(params Population[] populations) =>
        new() { Entities = [Customer(), SalesOrder], Populations = populations };

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    [Fact]
    public void AModelWhoseExpressionsGiveWhatTheyStandForPasses()
    {
        var open = SalesOrders(
            id: "open-sales-orders",
            condition: IsOpen,
            segmentFields:
            [
                new() { Id = "status", Kind = ValueKind.Text, Expression = Field("status") },
                new() { Id = "country", Kind = ValueKind.Text, Expression = Field("customer", "country") },
                new() { Id = "customer", Target = "customer", Expression = Field("customer") },
                new() { Id = "channel", Kind = ValueKind.Text },
            ],
            count: Apply("count"),
            total: Apply("sum", Apply("sum", Field("amounts"))));
        var keyCustomers = new Population
        {
            Id = "key-customers",
            ComprisedOf = "customer",
            Condition = Apply("greater-than", Field("orders", "count"), Value(ValueKind.WholeNumber, "10")),
        };

        Model(SalesOrders(), open, keyCustomers).Check();
    }

    [Fact]
    public void AnExpressionThatCannotBeReadIsRefusedWithWhatItStandsFor()
    {
        Assert.Equal(
            "The expression of the condition of population 'sales-orders' cannot be read. The path 'state' cannot be " +
            "followed: entity 'sales-order' has no field 'state'.",
            Refusal(Model(SalesOrders(condition: Apply("equals", Field("state"), Value(ValueKind.Text, "open"))))));
        Assert.Equal(
            "The expression of field 'total-amount' of population 'sales-orders' cannot be read. The function 'sum' " +
            "takes numbers, and was given Text.",
            Refusal(Model(SalesOrders(total: Apply("sum", Field("status"))))));
        Assert.Equal(
            "The expression of field 'status' of population 'sales-orders' cannot be read. There is no function 'upper'.",
            Refusal(Model(SalesOrders(segmentFields:
                [new() { Id = "status", Kind = ValueKind.Text, Expression = Apply("upper", Field("status")) }]))));
    }

    // The condition

    [Fact]
    public void AConditionIsTrueOrFalseForEachMember()
    {
        const string must = "The condition of population 'sales-orders' must be true or false for each member, and its expression gives ";

        Assert.Equal(must + "Text for each member.", Refusal(Model(SalesOrders(condition: Field("status")))));
        Assert.Equal(
            must + "Boolean for all the members together.",
            Refusal(Model(SalesOrders(condition: Apply("greater-than", Apply("count"), Value(ValueKind.WholeNumber, "10"))))));
        Assert.Equal(must + "entity 'customer' for each member.", Refusal(Model(SalesOrders(condition: Field("customer")))));
    }

    // The segments

    [Fact]
    public void ASegmentIsDrawnFromSomethingEachMemberHasOfTheKindItSays()
    {
        static SemanticModel With(PopulationSegmentField segment) => Model(SalesOrders(segmentFields: [segment]));

        Assert.Equal(
            "Field 'status' of population 'sales-orders' is Text for each member, and its expression gives Date for each member.",
            Refusal(With(new() { Id = "status", Kind = ValueKind.Text, Expression = Field("ordered-on") })));
        Assert.Equal(
            "Field 'size' of population 'sales-orders' is Number for each member, and its expression gives Number for " +
            "all the members together.",
            Refusal(With(new() { Id = "size", Kind = ValueKind.Number, Expression = Apply("sum", Field("amount")) })));
        Assert.Equal(
            "Field 'status' of population 'sales-orders' is Text for each member, and its expression gives Text, the " +
            "same whatever the member.",
            Refusal(With(new() { Id = "status", Kind = ValueKind.Text, Expression = Value(ValueKind.Text, "open") })));
        Assert.Equal(
            "Field 'amounts' of population 'sales-orders' is Number for each member, and its expression gives List of " +
            "Number for each member.",
            Refusal(With(new() { Id = "amounts", Kind = ValueKind.Number, Expression = Field("amounts") })));
        Assert.Equal(
            "Field 'customer' of population 'sales-orders' is entity 'customer' for each member, and its expression " +
            "gives Text for each member.",
            Refusal(With(new() { Id = "customer", Target = "customer", Expression = Field("status") })));

        With(new() { Id = "size", Kind = ValueKind.Number, Expression = Field("lines") }).Check();
        With(new() { Id = "size", Kind = ValueKind.Number, Expression = Apply("sum", Field("amounts")) }).Check();
    }

    // The attributes

    [Fact]
    public void AnAttributeIsWorkedOutForAllTheMembersTogetherAndGivesWhatTheFieldHolds()
    {
        Assert.Equal(
            "Field 'total-amount' of population 'sales-orders' is Number for all the members together, and its " +
            "expression gives Number for each member.",
            Refusal(Model(SalesOrders(total: Field("amount")))));
        Assert.Equal(
            "Field 'count' of population 'sales-orders' is WholeNumber for all the members together, and its " +
            "expression gives Number for all the members together.",
            Refusal(Model(SalesOrders(count: Apply("sum", Field("amount"))))));

        var largest = new PopulationAttributeField
        {
            Id = "largest-amounts",
            Kind = ValueKind.Number,
            Forms = [ValueForm.List],
            Expression = Apply("maximum", Field("amount")),
        };
        Assert.Equal(
            "Field 'largest-amounts' of population 'sales-orders' is List of Number for all the members together, and " +
            "its expression gives Number for all the members together.",
            Refusal(Model(SalesOrders(more: largest))));

        Model(SalesOrders(count: Apply("count"), total: Apply("sum", Field("lines")))).Check();
    }

    // Loops

    [Fact]
    public void WhatOnePopulationSaysCanBeWorkedOutFromWhatAnotherSays()
    {
        var perCustomer = new Population
        {
            Id = "customers",
            ComprisedOf = "customer",
            AttributeFields =
            [
                new() { Id = "ordered-in-all", Kind = ValueKind.Number, Expression = Apply("sum", Field("orders", "total-amount")) },
            ],
        };

        Model(SalesOrders(condition: IsOpen, total: Apply("sum", Field("amount"))), perCustomer).Check();
    }

    [Fact]
    public void NothingIsWorkedOutFromItself()
    {
        Assert.Equal(
            "Nothing can be worked out from itself: field 'total-amount' of population 'sales-orders', which reads " +
            "field 'total-amount' of population 'sales-orders'.",
            Refusal(Model(SalesOrders(total: Apply("sum", Field("customer", "orders", "total-amount"))))));
    }

    [Fact]
    public void APopulationIsNotMadeUpOfTheThingsItCounts()
    {
        var keyOrders = SalesOrders(
            id: "key-orders",
            condition: Apply("greater-than", Field("customer", "key-orders", "count"), Value(ValueKind.WholeNumber, "0")));
        var model = new SemanticModel
        {
            Entities =
            [
                Customer(new EntityPopulationField { Id = "key-orders", Target = "key-orders", Relation = "customer" }),
                SalesOrder,
            ],
            Populations = [SalesOrders(), keyOrders],
        };

        Assert.Equal(
            "Nothing can be worked out from itself: the condition of population 'key-orders', which reads field " +
            "'count' of population 'key-orders', which reads the condition of population 'key-orders'.",
            Refusal(model));
    }
}
