using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>
/// The expressions a population carries about all its entities, read by the model: what a
/// segment is drawn from, how an attribute is worked out, and the condition by which a field
/// takes some of the entities another field leads to.
/// </summary>
public sealed class PopulationExpressionTests
{
    private const string OfAllOrdersInWords = "of population 'sales-orders'";

    private static FieldExpression Field(params string[] path) => new() { Path = path };

    private static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    /// <summary>What an operation makes of the members at hand: <c>members().sum(amount)</c>.</summary>
    private static OperationExpression Members(string operation, params Expression[] arguments) =>
        new() { Operation = operation, Receiver = new MembersExpression(), Arguments = arguments };

    /// <summary>Those of a customer's orders that a condition holds for: <c>orders.where(condition)</c>.</summary>
    private static OperationExpression OrdersWhere(Expression condition) =>
        new() { Operation = "where", Receiver = Field("orders"), Arguments = [condition] };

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

    /// <summary>The model with one more field of a customer: the orders of theirs that a condition holds for.</summary>
    private static SemanticModel WithOrders(string id, Expression condition) => new()
    {
        Populations =
        [
            Customers(some: [new() { Id = id, Target = "sales-orders", Expression = OrdersWhere(condition) }]),
            SalesOrders(),
        ],
    };

    private static string Refusal(SemanticModel model) => Assert.ThrowsAny<ArgumentException>(model.Check).Message;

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
            count: Members("count"),
            total: Members("sum", Apply("sum", Field("amounts"))));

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
            some: [new() { Id = "open-orders", Target = "sales-orders", Expression = OrdersWhere(IsOpen) }]);

        new SemanticModel { Populations = [customers, salesOrders] }.Check();
        Model().Check();
    }

    [Fact]
    public void AnExpressionThatCannotBeReadIsRefusedWithWhatItStandsFor()
    {
        Assert.Equal(
            "The expression of field 'open-orders' of entity 'customer' cannot be read. The path 'state' cannot be " +
            "followed: entity 'sales-order' has no field 'state'.",
            Refusal(WithOrders("open-orders", Apply("equals", Field("state"), Value(ValueKind.Text, "open")))));
        Assert.Equal(
            $"The expression of field 'total-amount' {OfAllOrdersInWords} cannot be read. The operation 'sum' " +
            "takes numbers, and was given Text. (At character 15.)",
            Refusal(Model(SalesOrders(total: Members("sum", Field("status"))))));
        Assert.Equal(
            $"The expression of field 'status' {OfAllOrdersInWords} cannot be read. There is no function 'upper'.",
            Refusal(Model(SalesOrders(segmentFields:
                [new() { Id = "status", Kind = ValueKind.Text, Expression = Apply("upper", Field("status")) }]))));
    }

    // The condition by which a field takes some of the entities another leads to

    [Fact]
    public void WhatAFieldTakesSomeEntitiesByIsTrueOrFalseForEachOfThem()
    {
        const string of = "The expression of field 'open-orders' of entity 'customer' cannot be read. ";

        Assert.Equal(
            of + "The operation 'where' takes a condition, which is true or false for one of the entities, and was given Text. (At character 14.)",
            Refusal(WithOrders("open-orders", Field("status"))));
        Assert.Equal(
            of + "The operation 'where' takes a condition, which is true or false for one of the entities, and was given entity 'customer'. (At character 14.)",
            Refusal(WithOrders("open-orders", Field("customer"))));

        // Nothing of all the orders stands in it: between the brackets a name is a field of one order, and a count
        // says whose entities it counts.
        Assert.Equal(
            of + "count() does not say which entities it is of. What stands here is about one entity of population 'sales-orders', " +
            "so they are the entities a field of it leads to. (At character 27.)",
            Refusal(WithOrders("open-orders", Apply("greater-than", Apply("count"), Value(ValueKind.Integer, "10")))));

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
        // Nothing of all the members together is written in it: the members at hand stand in what is said of all of them.
        Assert.Equal(
            $"The expression of field 'size' {OfAllOrdersInWords} cannot be read. members() stands for the members a " +
            "population says something of, in the expression of an attribute or of a subset. This expression is about one " +
            "entity of population 'sales-orders'. (At character 1.)",
            Refusal(With(new() { Id = "size", Kind = ValueKind.Number, Expression = Members("sum", Field("amount")) })));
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

        // A condition says which entities a field leads to, so it cannot rank them, and nothing is said of all of them from a rank.
        Assert.Equal(
            "The expression of field 'top-orders' of entity 'customer' cannot be read. The operation 'where' was given the rank of " +
            "each member among the others, and it is the condition that says which entities there are. A rank is what a segment " +
            "tells the members apart by. (At character 14.)",
            Refusal(WithOrders("top-orders", Apply("equals", tenth, Value(ValueKind.Integer, "10")))));
        Assert.Equal(
            $"The expression of field 'total-amount' {OfAllOrdersInWords} cannot be read. The operation 'sum' was given the " +
            "rank of each member among the others, and nothing is made one of that. A rank is what a segment tells the members " +
            "apart by. (At character 15.)",
            Refusal(Model(SalesOrders(total: Members("sum", tenth)))));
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
            Refusal(Model(SalesOrders(count: Members("sum", Field("amount"))))));

        var largest = new PopulationAttributeField
        {
            Id = "largest-amounts",
            Kind = ValueKind.Number,
            Forms = [ValueForm.List],
            Expression = Members("maximum", Field("amount")),
        };
        Assert.Equal(
            $"Field 'largest-amounts' {OfAllOrdersInWords} is List of Number for all the members together, and " +
            "its expression gives Number for all the members together.",
            Refusal(Model(SalesOrders(more: largest))));

        Model(SalesOrders(count: Members("count"), total: Members("sum", Field("lines")))).Check();
    }

    [Fact]
    public void AnAttributeIsWorkedOutFromWhatElseThePopulationSaysOfAllItsMembers()
    {
        static PopulationAttributeField Said(string id, ValueKind kind, Expression expression) => new() { Id = id, Kind = kind, Expression = expression };
        static SemanticModel With(params PopulationAttributeField[] more) =>
            Model(SalesOrders(count: Members("count"), total: Members("sum", Field("amount")), more: more));

        // Outside the brackets of what is made of the members, a name is another thing the population says of all its
        // members: what an order comes to on average is the total over the count. So are several such totals set
        // beside each other, with a stated value among them, and a condition of what they come to. One such attribute
        // reads another, whichever is declared first.
        With(
            Said("twice-average", ValueKind.Number, Apply("multiply", Field("average-amount"), Value(ValueKind.Integer, "2"))),
            Said("average-amount", ValueKind.Number, Apply("divide", Field("total-amount"), Field("count"))),
            Said("amount-less-lines", ValueKind.Number, Apply("subtract", Members("sum", Field("amount")), Members("sum", Field("lines")))),
            Said("with-tax", ValueKind.Number, Apply("multiply", Field("total-amount"), Value(ValueKind.Number, "1.2"))),
            Said("is-busy", ValueKind.Boolean, Apply("greater-than", Field("count"), Value(ValueKind.Integer, "100")))).Check();

        // Between those brackets a name is a field of the entity, as everywhere: an attribute that goes by the ID of a
        // field is the attribute outside, and the field inside.
        With(
            Said("lines", ValueKind.Integer, Members("sum", Field("lines"))),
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
            Refusal(With(Said("twice", ValueKind.Number, Members("sum", Field("total-amount"))))));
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
        var customers = Customers(some: [new() { Id = "open-orders", Target = "sales-orders", Expression = OrdersWhere(IsOpen) }]) with
        {
            PopulationAttributeFields =
            [
                new() { Id = "ordered-in-all", Kind = ValueKind.Number, Expression = Members("sum", Field("orders", "total-amount")) },
                new() { Id = "still-open", Kind = ValueKind.Number, Expression = Members("sum", Field("open-orders", "total-amount")) },
            ],
        };

        new SemanticModel { Populations = [customers, SalesOrders(total: Members("sum", Field("amount")))] }.Check();
    }

    [Fact]
    public void NothingIsWorkedOutFromItself()
    {
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'total-amount' {OfAllOrdersInWords}, which reads " +
            $"field 'total-amount' {OfAllOrdersInWords}.",
            Refusal(Model(SalesOrders(total: Members("sum", Field("customer", "orders", "total-amount"))))));
    }

    [Fact]
    public void AFieldDoesNotLeadToTheEntitiesItCounts()
    {
        // The key orders of a customer are the orders of customers who have a key order: their number decides which they are.
        Assert.Equal(
            "Nothing can be worked out from itself: field 'key-orders' of entity 'customer', which reads " +
            "field 'key-orders' of entity 'customer'.",
            Refusal(WithOrders("key-orders", Apply("greater-than", Field("customer", "key-orders", "count"), Value(ValueKind.Integer, "0")))));

        // Counting every order of the customer is no circle: that field is worked out from nothing.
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
                    Expression = OrdersWhere(Apply("greater-than", Field("customer", "open-count"), Value(ValueKind.Integer, "0"))),
                },
            ]);

        Assert.Equal(
            "Nothing can be worked out from itself: field 'open-count' of entity 'customer', which reads field " +
            "'open-orders' of entity 'customer', which reads field 'open-count' of entity 'customer'.",
            Refusal(new SemanticModel { Populations = [customers, SalesOrders()] }));
    }
}
