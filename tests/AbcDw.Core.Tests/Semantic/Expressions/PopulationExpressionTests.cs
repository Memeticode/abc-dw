using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>
/// The expressions an entity carries about all its things, read by the model: what a segment
/// is drawn from, how an attribute is worked out, and the filter of a field that leads to
/// some of the things of another entity.
/// </summary>
public sealed class PopulationExpressionTests
{
    private const string OfAllOrdersInWords = "of the universal population of entity 'sales-order'";

    private static FieldExpression Field(params string[] path) => new() { Path = path };

    private static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    private static readonly Expression IsOpen = Apply("equals", Field("status"), Value(ValueKind.Text, "open"));

    /// <summary>The customer, with every order of theirs, and with whatever else is given: fields of one customer, fields that lead to some of the orders, and what is said of all customers.</summary>
    private static Entity Customer(
        IReadOnlyList<EntityAttributeField>? worked = null, IReadOnlyList<EntityPopulationField>? some = null, UniversalPopulation? ofAll = null) => new()
    {
        Id = "customer",
        AttributeFields =
        [
            new() { Id = "customer-number", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
            .. worked ?? [],
        ],
        PopulationFields = [new() { Id = "orders", Target = "sales-order", Relation = "customer" }, .. some ?? []],
        KeyFields = ["customer-number"],
        UniversalPopulation = ofAll,
    };

    private static Entity SalesOrder(UniversalPopulation? ofAll) => new()
    {
        Id = "sales-order",
        AttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "ordered-on", Kind = ValueKind.Date },
            new() { Id = "amount", Kind = ValueKind.Number },
            new() { Id = "lines", Kind = ValueKind.Integer },
            new() { Id = "amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
        ],
        RelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
        UniversalPopulation = ofAll,
    };

    /// <summary>What is said of all sales orders: a count and a total, which have nothing to be worked out from unless an expression is given.</summary>
    private static UniversalPopulation OfAllOrders(
        IReadOnlyList<PopulationSegmentField>? segmentFields = null,
        Expression? count = null,
        Expression? total = null,
        params PopulationAttributeField[] more) => new()
    {
        SegmentFields = segmentFields ?? [],
        AttributeFields =
        [
            new() { Id = "count", Kind = ValueKind.Integer, Expression = count },
            new() { Id = "total-amount", Kind = ValueKind.Number, Expression = total },
            .. more,
        ],
    };

    /// <summary>The customers and the sales orders, with what is given to say of all sales orders.</summary>
    private static SemanticModel Model(UniversalPopulation? ofAllOrders = null) =>
        new() { Entities = [Customer(), SalesOrder(ofAllOrders ?? OfAllOrders())] };

    /// <summary>The model with one more field of a customer: the orders of theirs that a filter lets in.</summary>
    private static SemanticModel WithOrders(string id, Expression filter) => new()
    {
        Entities =
        [
            Customer(some: [new() { Id = id, Target = "sales-order", Relation = "customer", Filter = filter }]),
            SalesOrder(OfAllOrders()),
        ],
    };

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    [Fact]
    public void AModelWhoseExpressionsGiveWhatTheyStandForPasses()
    {
        var ofAllOrders = OfAllOrders(
            segmentFields:
            [
                new() { Id = "status", Kind = ValueKind.Text, Expression = Field("status") },
                new() { Id = "country", Kind = ValueKind.Text, Expression = Field("customer", "country") },
                new() { Id = "customer", Target = "customer", Expression = Field("customer") },
                new() { Id = "channel", Kind = ValueKind.Text },
            ],
            count: Apply("count"),
            total: Apply("sum", Apply("sum", Field("amounts"))));

        // A customer with more than ten orders is a key customer, and has the open ones among their orders.
        var customer = Customer(
            worked:
            [
                new()
                {
                    Id = "is-key",
                    Kind = ValueKind.Boolean,
                    Expression = Apply("greater-than", Field("orders", "count"), Value(ValueKind.Integer, "10")),
                },
            ],
            some: [new() { Id = "open-orders", Target = "sales-order", Relation = "customer", Filter = IsOpen }]);

        new SemanticModel { Entities = [customer, SalesOrder(ofAllOrders)] }.Check();
        Model().Check();
    }

    [Fact]
    public void AnExpressionThatCannotBeReadIsRefusedWithWhatItStandsFor()
    {
        Assert.Equal(
            "The expression of the filter of field 'open-orders' of entity 'customer' cannot be read. The path 'state' cannot be " +
            "followed: entity 'sales-order' has no field 'state'.",
            Refusal(WithOrders("open-orders", Apply("equals", Field("state"), Value(ValueKind.Text, "open")))));
        Assert.Equal(
            $"The expression of field 'total-amount' {OfAllOrdersInWords} cannot be read. The function 'sum' " +
            "takes numbers, and was given Text.",
            Refusal(Model(OfAllOrders(total: Apply("sum", Field("status"))))));
        Assert.Equal(
            $"The expression of field 'status' {OfAllOrdersInWords} cannot be read. There is no function 'upper'.",
            Refusal(Model(OfAllOrders(segmentFields:
                [new() { Id = "status", Kind = ValueKind.Text, Expression = Apply("upper", Field("status")) }]))));
    }

    // The filter of a field that leads to many things

    [Fact]
    public void AFilterIsTrueOrFalseForEachThingTheFieldLeadsTo()
    {
        const string must =
            "The filter of field 'open-orders' of entity 'customer' must be true or false for each thing the field leads to, " +
            "and its expression gives ";

        Assert.Equal(must + "Text for each member.", Refusal(WithOrders("open-orders", Field("status"))));
        Assert.Equal(
            must + "Boolean for all the members together.",
            Refusal(WithOrders("open-orders", Apply("greater-than", Apply("count"), Value(ValueKind.Integer, "10")))));
        Assert.Equal(must + "entity 'customer' for each member.", Refusal(WithOrders("open-orders", Field("customer"))));

        WithOrders("open-orders", IsOpen).Check();
    }

    // The segments

    [Fact]
    public void ASegmentIsDrawnFromSomethingEachMemberHasOfTheKindItSays()
    {
        static SemanticModel With(PopulationSegmentField segment) => Model(OfAllOrders(segmentFields: [segment]));

        Assert.Equal(
            $"Field 'status' {OfAllOrdersInWords} is Text for each member, and its expression gives Date for each member.",
            Refusal(With(new() { Id = "status", Kind = ValueKind.Text, Expression = Field("ordered-on") })));
        Assert.Equal(
            $"Field 'size' {OfAllOrdersInWords} is Number for each member, and its expression gives Number for " +
            "all the members together.",
            Refusal(With(new() { Id = "size", Kind = ValueKind.Number, Expression = Apply("sum", Field("amount")) })));
        Assert.Equal(
            $"Field 'status' {OfAllOrdersInWords} is Text for each member, and its expression gives Text, the " +
            "same whatever the member.",
            Refusal(With(new() { Id = "status", Kind = ValueKind.Text, Expression = Value(ValueKind.Text, "open") })));
        Assert.Equal(
            $"Field 'amounts' {OfAllOrdersInWords} is Number for each member, and its expression gives List of " +
            "Number for each member.",
            Refusal(With(new() { Id = "amounts", Kind = ValueKind.Number, Expression = Field("amounts") })));
        Assert.Equal(
            $"Field 'customer' {OfAllOrdersInWords} is entity 'customer' for each member, and its expression " +
            "gives Text for each member.",
            Refusal(With(new() { Id = "customer", Target = "customer", Expression = Field("status") })));

        With(new() { Id = "size", Kind = ValueKind.Number, Expression = Field("lines") }).Check();
        With(new() { Id = "size", Kind = ValueKind.Number, Expression = Apply("sum", Field("amounts")) }).Check();
    }

    [Fact]
    public void ASegmentCanBeAPartOfADateOrTheRankOfEachMemberAndNothingElseCanRank()
    {
        static SemanticModel With(PopulationSegmentField segment) => Model(OfAllOrders(segmentFields: [segment]));
        var tenth = Apply("decile", Field("amount"));

        // A segment is where it is settled which members there are, so there a member has a rank among them.
        With(new() { Id = "amount-decile", Kind = ValueKind.Integer, Expression = tenth }).Check();
        With(new() { Id = "amount-fifth", Kind = ValueKind.Integer, Expression = Apply("ntile", Field("amount"), Value(ValueKind.Integer, "5")) }).Check();
        With(new() { Id = "ordered-in", Kind = ValueKind.Integer, Expression = Apply("year", Field("ordered-on")) }).Check();
        With(new() { Id = "month", Kind = ValueKind.Number, Expression = Apply("month", Field("ordered-on")) }).Check();
        With(new() { Id = "is-top", Kind = ValueKind.Boolean, Expression = Apply("equals", tenth, Value(ValueKind.Integer, "10")) }).Check();
        Assert.Equal(
            $"Field 'amount-decile' {OfAllOrdersInWords} is Text for each member, and its expression gives Integer for each member.",
            Refusal(With(new() { Id = "amount-decile", Kind = ValueKind.Text, Expression = tenth })));
        Assert.Equal(
            $"The expression of field 'fifth' {OfAllOrdersInWords} cannot be read. The function 'ntile' takes the number of " +
            "groups as a whole number from 2 to 1000 that is written out, as in ntile(amount, 5).",
            Refusal(With(new() { Id = "fifth", Kind = ValueKind.Integer, Expression = Apply("ntile", Field("amount"), Field("lines")) })));

        // A filter says which things a field leads to, so it cannot rank them, and nothing is said of all of them from a rank.
        Assert.Equal(
            "The filter of field 'top-orders' of entity 'customer' ranks each thing among the others, and it is the filter that " +
            "says which things there are. A rank is what a segment tells the members apart by.",
            Refusal(WithOrders("top-orders", Apply("equals", tenth, Value(ValueKind.Integer, "10")))));
        Assert.Equal(
            $"The expression of field 'total-amount' {OfAllOrdersInWords} cannot be read. The function 'sum' was given the " +
            "rank of each member among the others, and nothing is made one of that. A rank is what a segment tells the members apart by.",
            Refusal(Model(OfAllOrders(total: Apply("sum", tenth)))));
    }

    // The attributes

    [Fact]
    public void AnAttributeIsWorkedOutForAllTheMembersTogetherAndGivesWhatTheFieldHolds()
    {
        Assert.Equal(
            $"Field 'total-amount' {OfAllOrdersInWords} is Number for all the members together, and its " +
            "expression gives Number for each member.",
            Refusal(Model(OfAllOrders(total: Field("amount")))));
        Assert.Equal(
            $"Field 'count' {OfAllOrdersInWords} is Integer for all the members together, and its " +
            "expression gives Number for all the members together.",
            Refusal(Model(OfAllOrders(count: Apply("sum", Field("amount"))))));

        var largest = new PopulationAttributeField
        {
            Id = "largest-amounts",
            Kind = ValueKind.Number,
            Forms = [ValueForm.List],
            Expression = Apply("maximum", Field("amount")),
        };
        Assert.Equal(
            $"Field 'largest-amounts' {OfAllOrdersInWords} is List of Number for all the members together, and " +
            "its expression gives Number for all the members together.",
            Refusal(Model(OfAllOrders(more: largest))));

        Model(OfAllOrders(count: Apply("count"), total: Apply("sum", Field("lines")))).Check();
    }

    // Loops

    [Fact]
    public void WhatIsSaidOfAllTheThingsOfOneEntityCanBeWorkedOutFromWhatIsSaidOfAnother()
    {
        // What all customers ordered is what each of them ordered, added up: over every order of theirs, and over the open ones.
        var ofAllCustomers = new UniversalPopulation
        {
            AttributeFields =
            [
                new() { Id = "ordered-in-all", Kind = ValueKind.Number, Expression = Apply("sum", Field("orders", "total-amount")) },
                new() { Id = "still-open", Kind = ValueKind.Number, Expression = Apply("sum", Field("open-orders", "total-amount")) },
            ],
        };
        var customer = Customer(
            some: [new() { Id = "open-orders", Target = "sales-order", Relation = "customer", Filter = IsOpen }], ofAll: ofAllCustomers);

        new SemanticModel { Entities = [customer, SalesOrder(OfAllOrders(total: Apply("sum", Field("amount"))))] }.Check();
    }

    [Fact]
    public void NothingIsWorkedOutFromItself()
    {
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'total-amount' {OfAllOrdersInWords}, which reads " +
            $"field 'total-amount' {OfAllOrdersInWords}.",
            Refusal(Model(OfAllOrders(total: Apply("sum", Field("customer", "orders", "total-amount"))))));
    }

    [Fact]
    public void AFieldDoesNotLeadToTheThingsItCounts()
    {
        // The key orders of a customer are the orders of customers who have a key order: their number decides which they are.
        Assert.Equal(
            "Nothing can be worked out from itself: the filter of field 'key-orders' of entity 'customer', which reads " +
            "the filter of field 'key-orders' of entity 'customer'.",
            Refusal(WithOrders("key-orders", Apply("greater-than", Field("customer", "key-orders", "count"), Value(ValueKind.Integer, "0")))));

        // Counting every order of the customer is no circle: that field has no filter to come back to.
        WithOrders("key-orders", Apply("greater-than", Field("customer", "orders", "count"), Value(ValueKind.Integer, "0"))).Check();
    }

    [Fact]
    public void AFieldOfOneThingIsNotWorkedOutFromTheThingsItDecides()
    {
        // The number of open orders of a customer, where an order is open when its customer has any.
        var customer = Customer(
            worked: [new() { Id = "open-count", Kind = ValueKind.Integer, Expression = Field("open-orders", "count") }],
            some:
            [
                new()
                {
                    Id = "open-orders",
                    Target = "sales-order",
                    Relation = "customer",
                    Filter = Apply("greater-than", Field("customer", "open-count"), Value(ValueKind.Integer, "0")),
                },
            ]);

        Assert.Equal(
            "Nothing can be worked out from itself: field 'open-count' of entity 'customer', which reads the filter of field " +
            "'open-orders' of entity 'customer', which reads field 'open-count' of entity 'customer'.",
            Refusal(new SemanticModel { Entities = [customer, SalesOrder(OfAllOrders())] }));
    }
}
