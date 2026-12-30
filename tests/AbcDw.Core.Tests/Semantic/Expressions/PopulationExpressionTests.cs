using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>
/// The expressions a population carries about all its entities, read by the model: what a
/// segment is drawn from, how an attribute is worked out, and the filter of a field that
/// leads to some of the entities of a population.
/// </summary>
public sealed class PopulationExpressionTests
{
    private const string OfAllOrdersInWords = "of population 'sales-orders'";

    private static FieldExpression Field(params string[] path) => new() { Path = path };

    private static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    private static readonly Expression IsOpen = Apply("equals", Field("status"), Value(ValueKind.Text, "open"));

    /// <summary>The customers, each with every order of theirs, and with whatever else is given: fields of one customer, and fields that lead to some of the orders.</summary>
    private static Population Customers(
        IReadOnlyList<EntityAttributeField>? worked = null, IReadOnlyList<EntityPopulationField>? some = null) => new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields =
        [
            new() { Id = "customer-number", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
            .. worked ?? [],
        ],
        EntityPopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }, .. some ?? []],
        KeyFields = ["customer-number"],
    };

    /// <summary>
    /// The sales orders, with what is said of all of them: segments, when some are given, and
    /// a count and a total, which have nothing to be worked out from unless an expression is given.
    /// </summary>
    private static Population SalesOrders(
        IReadOnlyList<PopulationSegmentField>? segmentFields = null,
        Expression? count = null,
        Expression? total = null,
        params PopulationAttributeField[] more) => new()
    {
        SingularId = "sales-order",
        PluralId = "sales-orders",
        EntityAttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "ordered-on", Kind = ValueKind.Date },
            new() { Id = "amount", Kind = ValueKind.Number },
            new() { Id = "lines", Kind = ValueKind.Integer },
            new() { Id = "amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
        ],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
        PopulationSegmentFields = segmentFields ?? [],
        PopulationAttributeFields =
        [
            new() { Id = "count", Kind = ValueKind.Integer, Expression = count },
            new() { Id = "total-amount", Kind = ValueKind.Number, Expression = total },
            .. more,
        ],
    };

    /// <summary>The customers and the sales orders, as the sales orders are given.</summary>
    private static SemanticModel Model(Population? salesOrders = null) =>
        new() { Populations = [Customers(), salesOrders ?? SalesOrders()] };

    /// <summary>The model with one more field of a customer: the orders of theirs that a filter lets in.</summary>
    private static SemanticModel WithOrders(string id, Expression filter) => new()
    {
        Populations =
        [
            Customers(some: [new() { Id = id, Target = "sales-orders", Relation = "customer", Filter = filter }]),
            SalesOrders(),
        ],
    };

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    [Fact]
    public void AModelWhoseExpressionsGiveWhatTheyStandForPasses()
    {
        var salesOrders = SalesOrders(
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
        var customers = Customers(
            worked:
            [
                new()
                {
                    Id = "is-key",
                    Kind = ValueKind.Boolean,
                    Expression = Apply("greater-than", Field("orders", "count"), Value(ValueKind.Integer, "10")),
                },
            ],
            some: [new() { Id = "open-orders", Target = "sales-orders", Relation = "customer", Filter = IsOpen }]);

        new SemanticModel { Populations = [customers, salesOrders] }.Check();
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
            Refusal(Model(SalesOrders(total: Apply("sum", Field("status"))))));
        Assert.Equal(
            $"The expression of field 'status' {OfAllOrdersInWords} cannot be read. There is no function 'upper'.",
            Refusal(Model(SalesOrders(segmentFields:
                [new() { Id = "status", Kind = ValueKind.Text, Expression = Apply("upper", Field("status")) }]))));
    }

    // The filter of a field that leads to many entities

    [Fact]
    public void AFilterIsTrueOrFalseForEachEntityTheFieldLeadsTo()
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
        static SemanticModel With(PopulationSegmentField segment) => Model(SalesOrders(segmentFields: [segment]));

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
        static SemanticModel With(PopulationSegmentField segment) => Model(SalesOrders(segmentFields: [segment]));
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

        // A filter says which entities a field leads to, so it cannot rank them, and nothing is said of all of them from a rank.
        Assert.Equal(
            "The filter of field 'top-orders' of entity 'customer' ranks each thing among the others, and it is the filter that " +
            "says which things there are. A rank is what a segment tells the members apart by.",
            Refusal(WithOrders("top-orders", Apply("equals", tenth, Value(ValueKind.Integer, "10")))));
        Assert.Equal(
            $"The expression of field 'total-amount' {OfAllOrdersInWords} cannot be read. The function 'sum' was given the " +
            "rank of each member among the others, and nothing is made one of that. A rank is what a segment tells the members apart by.",
            Refusal(Model(SalesOrders(total: Apply("sum", tenth)))));
    }

    // The attributes

    [Fact]
    public void AnAttributeIsWorkedOutForAllTheMembersTogetherAndGivesWhatTheFieldHolds()
    {
        Assert.Equal(
            $"Field 'total-amount' {OfAllOrdersInWords} is Number for all the members together, and its " +
            "expression gives Number for each member.",
            Refusal(Model(SalesOrders(total: Field("amount")))));
        Assert.Equal(
            $"Field 'count' {OfAllOrdersInWords} is Integer for all the members together, and its " +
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
            $"Field 'largest-amounts' {OfAllOrdersInWords} is List of Number for all the members together, and " +
            "its expression gives Number for all the members together.",
            Refusal(Model(SalesOrders(more: largest))));

        Model(SalesOrders(count: Apply("count"), total: Apply("sum", Field("lines")))).Check();
    }

    [Fact]
    public void AnAttributeIsWorkedOutFromWhatElseThePopulationSaysOfAllItsMembers()
    {
        static PopulationAttributeField Said(string id, ValueKind kind, Expression expression) => new() { Id = id, Kind = kind, Expression = expression };
        static SemanticModel With(params PopulationAttributeField[] more) =>
            Model(SalesOrders(count: Apply("count"), total: Apply("sum", Field("amount")), more: more));

        // Outside every function that makes one of many, a name is another thing the population says of all its
        // members: what an order comes to on average is the total over the count. So are several such functions set
        // beside each other, with a stated value among them, and a condition of what they come to. One such attribute
        // reads another, whichever is declared first.
        With(
            Said("twice-average", ValueKind.Number, Apply("multiply", Field("average-amount"), Value(ValueKind.Integer, "2"))),
            Said("average-amount", ValueKind.Number, Apply("divide", Field("total-amount"), Field("count"))),
            Said("amount-less-lines", ValueKind.Number, Apply("subtract", Apply("sum", Field("amount")), Apply("sum", Field("lines")))),
            Said("with-tax", ValueKind.Number, Apply("multiply", Field("total-amount"), Value(ValueKind.Number, "1.2"))),
            Said("is-busy", ValueKind.Boolean, Apply("greater-than", Field("count"), Value(ValueKind.Integer, "100")))).Check();

        // Inside such a function a name is a field of the entity, as everywhere: an attribute that goes by the ID of a
        // field is the attribute outside, and the field inside.
        With(
            Said("lines", ValueKind.Integer, Apply("sum", Field("lines"))),
            Said("lines-and-orders", ValueKind.Integer, Apply("add", Field("lines"), Field("count")))).Check();

        // An attribute's own ID is the field of the entity that goes by it, where there is one: an attribute is
        // worked out from others. What is told is that a member's lines are not what all the members have.
        Assert.Equal(
            $"Field 'lines' {OfAllOrdersInWords} is Integer for all the members together, and its expression gives Integer for each member.",
            Refusal(With(Said("lines", ValueKind.Integer, Field("lines")))));
        Assert.Equal(
            $"The expression of field 'lines' {OfAllOrdersInWords} cannot be read. The function 'add' cannot set something each " +
            "member has beside something of all the members together.",
            Refusal(With(Said("lines", ValueKind.Integer, Apply("add", Field("lines"), Field("count"))))));

        // What each member has is never set beside what all of them have, in either direction, and nothing is made
        // one of what is one already.
        Assert.Equal(
            $"The expression of field 'share' {OfAllOrdersInWords} cannot be read. The function 'divide' cannot set something each " +
            "member has beside something of all the members together.",
            Refusal(With(Said("share", ValueKind.Number, Apply("divide", Field("amount"), Field("total-amount"))))));
        Assert.Equal(
            $"The expression of field 'twice' {OfAllOrdersInWords} cannot be read. The path 'total-amount' cannot be followed: " +
            "entity 'sales-order' has no field 'total-amount'.",
            Refusal(With(Said("twice", ValueKind.Number, Apply("sum", Field("total-amount"))))));
        Assert.Equal(
            $"The expression of field 'more' {OfAllOrdersInWords} cannot be read. The path 'no-such' cannot be followed: entity " +
            "'sales-order' has no field 'no-such'.",
            Refusal(With(Said("more", ValueKind.Number, Apply("add", Field("count"), Field("no-such"))))));

        // It is of the kind the other attribute declares, which is held to what a function takes.
        Assert.Equal(
            $"The expression of field 'wrong' {OfAllOrdersInWords} cannot be read. The function 'add' takes numbers, and was given Boolean.",
            Refusal(With(
                Said("is-busy", ValueKind.Boolean, Apply("greater-than", Field("count"), Value(ValueKind.Integer, "100"))),
                Said("wrong", ValueKind.Number, Apply("add", Field("count"), Field("is-busy"))))));

        // Nothing is worked out from itself that way either: an attribute that names itself, and two that name each other.
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'more' {OfAllOrdersInWords}, which reads field 'more' {OfAllOrdersInWords}.",
            Refusal(With(Said("more", ValueKind.Integer, Apply("add", Field("more"), Value(ValueKind.Integer, "1"))))));
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'one' {OfAllOrdersInWords}, which reads field 'other' {OfAllOrdersInWords}, " +
            $"which reads field 'one' {OfAllOrdersInWords}.",
            Refusal(With(
                Said("one", ValueKind.Integer, Apply("add", Field("other"), Field("count"))),
                Said("other", ValueKind.Integer, Apply("multiply", Field("one"), Value(ValueKind.Integer, "2"))))));
    }

    // Loops

    [Fact]
    public void WhatIsSaidOfAllTheEntitiesOfOnePopulationCanBeWorkedOutFromWhatIsSaidOfAnother()
    {
        // What all customers ordered is what each of them ordered, added up: over every order of theirs, and over the open ones.
        var customers = Customers(some: [new() { Id = "open-orders", Target = "sales-orders", Relation = "customer", Filter = IsOpen }]) with
        {
            PopulationAttributeFields =
            [
                new() { Id = "ordered-in-all", Kind = ValueKind.Number, Expression = Apply("sum", Field("orders", "total-amount")) },
                new() { Id = "still-open", Kind = ValueKind.Number, Expression = Apply("sum", Field("open-orders", "total-amount")) },
            ],
        };

        new SemanticModel { Populations = [customers, SalesOrders(total: Apply("sum", Field("amount")))] }.Check();
    }

    [Fact]
    public void NothingIsWorkedOutFromItself()
    {
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'total-amount' {OfAllOrdersInWords}, which reads " +
            $"field 'total-amount' {OfAllOrdersInWords}.",
            Refusal(Model(SalesOrders(total: Apply("sum", Field("customer", "orders", "total-amount"))))));
    }

    [Fact]
    public void AFieldDoesNotLeadToTheEntitiesItCounts()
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
    public void AFieldOfOneEntityIsNotWorkedOutFromTheEntitiesItDecides()
    {
        // The number of open orders of a customer, where an order is open when its customer has any.
        var customers = Customers(
            worked: [new() { Id = "open-count", Kind = ValueKind.Integer, Expression = Field("open-orders", "count") }],
            some:
            [
                new()
                {
                    Id = "open-orders",
                    Target = "sales-orders",
                    Relation = "customer",
                    Filter = Apply("greater-than", Field("customer", "open-count"), Value(ValueKind.Integer, "0")),
                },
            ]);

        Assert.Equal(
            "Nothing can be worked out from itself: field 'open-count' of entity 'customer', which reads the filter of field " +
            "'open-orders' of entity 'customer', which reads field 'open-count' of entity 'customer'.",
            Refusal(new SemanticModel { Populations = [customers, SalesOrders()] }));
    }
}
