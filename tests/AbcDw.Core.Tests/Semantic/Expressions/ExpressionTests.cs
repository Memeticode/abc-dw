using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>What an expression gives when it is read against a model, and what is refused.</summary>
public sealed class ExpressionTests
{
    private static readonly SemanticModel Model = new()
    {
        Populations =
        [
            new()
            {
                SingularId = "customer",
                PluralId = "customers",
                EntityAttributeFields =
                [
                    new() { Id = "customer-number", Kind = ValueKind.Text },
                    new() { Id = "country", Kind = ValueKind.Text },
                    new() { Id = "tags", Kind = ValueKind.Text, Forms = [ValueForm.List] },
                ],
                EntityPopulationFields = [new() { Id = "orders", Target = "sales-orders", Relation = "customer" }],
                KeyFields = ["customer-number"],
            },
            new()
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
                    new() { Id = "is-returned", Kind = ValueKind.Boolean },
                    new() { Id = "tracking", Kind = ValueKind.JSON },
                    new() { Id = "amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
                    new() { Id = "matrix", Kind = ValueKind.Number, Forms = [ValueForm.List, ValueForm.List] },
                    new() { Id = "prices", Kind = ValueKind.Number, Forms = [ValueForm.Map] },
                    new() { Id = "labels", Kind = ValueKind.Text, Forms = [ValueForm.List] },
                ],
                EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["order-number"],
                PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text }],
                PopulationAttributeFields =
                [
                    new() { Id = "count", Kind = ValueKind.Integer },
                    new() { Id = "total-amount", Kind = ValueKind.Number },
                    new() { Id = "largest-amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
                ],
            },
        ],
    };

    private static readonly Population SalesOrder = Model.FindBySingular("sales-order")!;
    private static readonly Population Customer = Model.FindBySingular("customer")!;

    private static FieldExpression Field(params string[] path) => new() { Path = path };

    private static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    /// <summary>What is done with the members at hand: <c>members().sum(amount)</c>.</summary>
    private static OperationExpression Members(string operation, params Expression[] arguments) =>
        new() { Operation = operation, Receiver = new MembersExpression(), Arguments = arguments };

    /// <summary>The refusal of an expression that is about one entity.</summary>
    private static string Refusal(Population about, Expression expression) =>
        Assert.ThrowsAny<ArgumentException>(() => Model.ResultOf(about, expression)).Message;

    /// <summary>The refusal of an expression that says something of all the members at hand.</summary>
    private static string RefusalOfAll(Population about, Expression expression) =>
        Assert.ThrowsAny<ArgumentException>(() => Model.ResultOfAll(about, expression)).Message;

    [Fact]
    public void TheModelTheseTestsReadAgainstFollowsTheRules()
    {
        Model.Check();
    }

    // Fields

    [Fact]
    public void AFieldGivesWhatItHoldsForOneMember()
    {
        var status = Model.ResultOf(SalesOrder, Field("status"));

        Assert.Equal(ExpressionLevel.Member, status.Level);
        Assert.Equal(ValueKind.Text, status.Kind);
        Assert.True(status.IsOneValue);
        Assert.Equal("Text", status.InWords);

        var tags = Model.ResultOf(Customer, Field("tags"));
        Assert.Equal([ValueForm.List], tags.Forms);
        Assert.False(tags.IsOneValue);
        Assert.Equal("List of Text", tags.InWords);
        Assert.False(Model.ResultOf(SalesOrder, Field("tracking")).IsOneValue);
    }

    [Fact]
    public void ARelationFieldIsFollowedToTheFieldsOfWhatItLeadsTo()
    {
        var country = Model.ResultOf(SalesOrder, Field("customer", "country"));

        Assert.Equal(ExpressionLevel.Member, country.Level);
        Assert.Equal(ValueKind.Text, country.Kind);

        var customer = Model.ResultOf(SalesOrder, Field("customer"));
        Assert.Null(customer.Kind);
        Assert.Equal("customer", customer.Entity);
        Assert.Equal("entity 'customer'", customer.InWords);
        Assert.False(customer.IsOneValue);
    }

    [Fact]
    public void AFieldThatLeadsToAPopulationIsFollowedToWhatThePopulationSaysOfAllItsMembers()
    {
        var total = Model.ResultOf(Customer, Field("orders", "total-amount"));

        Assert.Equal(ExpressionLevel.Member, total.Level);
        Assert.Equal(ValueKind.Number, total.Kind);
        Assert.True(total.IsOneValue);

        Assert.Equal([ValueForm.List], Model.ResultOf(Customer, Field("orders", "largest-amounts")).Forms);
        Assert.Equal(ValueKind.Integer, Model.ResultOf(SalesOrder, Field("customer", "orders", "count")).Kind);
    }

    [Fact]
    public void APathThatCannotBeFollowedIsRefusedWithWhereItStops()
    {
        Assert.Equal("A path names at least one field.", Refusal(SalesOrder, Field()));
        Assert.Equal(
            "The path 'state' cannot be followed: entity 'sales-order' has no field 'state'.",
            Refusal(SalesOrder, Field("state")));
        Assert.Equal(
            "The path 'customer.county' cannot be followed: entity 'customer' has no field 'county'.",
            Refusal(SalesOrder, Field("customer", "county")));
        Assert.Equal(
            "The path 'status.length' goes on after field 'status' of entity 'sales-order', which is a value and leads nowhere.",
            Refusal(SalesOrder, Field("status", "length")));
    }

    [Fact]
    public void APathThroughAPopulationEndsAtWhatThePopulationSaysOfAllItsMembers()
    {
        Assert.Equal(
            "The path 'orders' ends at field 'orders' of entity 'customer', which leads to a population. Go on to " +
            "something population 'sales-orders' says of all its members.",
            Refusal(Customer, Field("orders")));
        Assert.Equal(
            "'amount' is a field of each entity of population 'sales-orders', and what stands before it gives many of them, so it " +
            "has no one value there. Go on to something population 'sales-orders' says of all its members, or make one value of " +
            "what each has, as in orders.sum(amount). (At character 8.)",
            Assert.Throws<ExpressionException>(() => Model.ResultOf(Customer, Field("orders", "amount"))).Message);
        Assert.Equal(
            "The path 'orders.margin' cannot be followed: population 'sales-orders' has no field 'margin'.",
            Refusal(Customer, Field("orders", "margin")));
        Assert.Equal(
            "The path 'orders.status' cannot be followed: field 'status' of population 'sales-orders' is " +
            "a segment, which each member has, and not something the population says of all its members.",
            Refusal(Customer, Field("orders", "status")));
        Assert.Equal(
            "The path 'orders.count.amount' goes on after field 'count' of population 'sales-orders'. " +
            "What a population says of all its members is where a path ends.",
            Refusal(Customer, Field("orders", "count", "amount")));
    }

    // Stated values

    [Fact]
    public void AStatedValueIsOfNoLevelAndReadsAsItsKind()
    {
        var open = Model.ResultOf(SalesOrder, Value(ValueKind.Text, "open"));

        Assert.Null(open.Level);
        Assert.Equal(ValueKind.Text, open.Kind);
        Assert.Equal(
            "'ten' does not read as a value of kind Integer. Write an integer such as 42.",
            Refusal(SalesOrder, Value(ValueKind.Integer, "ten")));
        Assert.StartsWith("'{}' does not read as a value of kind JSON.", Refusal(SalesOrder, Value(ValueKind.JSON, "{}")));
    }

    // Functions of one member

    [Fact]
    public void AComparisonOfWhatAMemberHasWithAStatedValueIsAConditionOnTheMember()
    {
        var isOpen = Model.ResultOf(SalesOrder, Apply("equals", Field("status"), Value(ValueKind.Text, "open")));

        Assert.Equal(ExpressionLevel.Member, isOpen.Level);
        Assert.Equal(ValueKind.Boolean, isOpen.Kind);

        var large = Model.ResultOf(SalesOrder, Apply("greater-than", Field("amount"), Value(ValueKind.Integer, "100")));
        Assert.Equal(ValueKind.Boolean, large.Kind);
        Assert.Equal(
            ValueKind.Boolean,
            Model.ResultOf(SalesOrder, Apply("less-than", Field("ordered-on"), Value(ValueKind.Date, "2026-01-01"))).Kind);
        Assert.Null(
            Model.ResultOf(SalesOrder, Apply("equals", Value(ValueKind.Text, "a"), Value(ValueKind.Text, "b"))).Level);
    }

    [Fact]
    public void AComparisonTakesTwoPlainValuesThatGoTogether()
    {
        Assert.Equal(
            "The function 'equals' takes two values, and was given 1.", Refusal(SalesOrder, Apply("equals", Field("status"))));
        Assert.Equal(
            "The function 'equals' cannot set Text beside Number.",
            Refusal(SalesOrder, Apply("equals", Field("status"), Field("amount"))));
        Assert.Equal(
            "The function 'equals' takes plain values, and was given List of Text.",
            Refusal(Customer, Apply("equals", Field("tags"), Value(ValueKind.Text, "vip"))));
        Assert.Equal(
            "The function 'equals' takes plain values, and was given entity 'customer'.",
            Refusal(SalesOrder, Apply("equals", Field("customer"), Value(ValueKind.Text, "acme"))));
        Assert.Equal(
            "The function 'not-equals' takes plain values, and was given JSON.",
            Refusal(SalesOrder, Apply("not-equals", Field("tracking"), Value(ValueKind.Text, "x"))));
        Assert.Equal(
            "The function 'less-than' cannot put values that are true or false in an order.",
            Refusal(SalesOrder, Apply("less-than", Field("is-returned"), Value(ValueKind.Boolean, "true"))));
    }

    [Fact]
    public void ConditionsAreCombinedWithAndOrAndNot()
    {
        var isOpen = Apply("equals", Field("status"), Value(ValueKind.Text, "open"));
        var isLarge = Apply("greater-than-or-equals", Field("amount"), Value(ValueKind.Number, "1000.5"));

        var both = Model.ResultOf(SalesOrder, Apply("and", isOpen, isLarge, Apply("not", Field("is-returned"))));

        Assert.Equal(ExpressionLevel.Member, both.Level);
        Assert.Equal(ValueKind.Boolean, both.Kind);
        Assert.Equal(ValueKind.Boolean, Model.ResultOf(SalesOrder, Apply("or", isOpen, isLarge)).Kind);
        Assert.Equal(
            "The function 'and' takes two or more conditions, and was given 1.", Refusal(SalesOrder, Apply("and", isOpen)));
        Assert.Equal(
            "The function 'not' takes one condition, and was given 2.", Refusal(SalesOrder, Apply("not", isOpen, isLarge)));
        Assert.Equal(
            "The function 'or' takes conditions, which are true or false, and was given Text.",
            Refusal(SalesOrder, Apply("or", isOpen, Field("status"))));
    }

    // Functions of the set

    [Fact]
    public void ATextIsSearchedAndWhatAMemberHasIsAskedWhetherItIsThere()
    {
        var search = Model.ResultOf(SalesOrder, Apply("contains", Field("status"), Value(ValueKind.Text, "ope")));
        var start = Model.ResultOf(SalesOrder, Apply("starts-with", Field("customer", "country"), Field("status")));
        var noValue = Model.ResultOf(SalesOrder, Apply("is-empty", Field("ordered-on")));
        var noThing = Model.ResultOf(SalesOrder, Apply("is-empty", Field("customer")));

        Assert.All([search, start, noValue, noThing], result =>
            Assert.Equal((ExpressionLevel.Member, ValueKind.Boolean), (result.Level, result.Kind)));

        Assert.Equal(
            "The function 'contains' takes a text and the text to look for in it, and was given 1.",
            Refusal(SalesOrder, Apply("contains", Field("status"))));
        Assert.Equal(
            "The function 'contains' takes texts, and was given Number.",
            Refusal(SalesOrder, Apply("contains", Field("amount"), Value(ValueKind.Text, "1"))));
        Assert.Equal(
            "The function 'starts-with' takes texts, and was given List of Text.",
            Refusal(SalesOrder, Apply("starts-with", Field("labels"), Value(ValueKind.Text, "a"))));
        Assert.Equal(
            "The function 'is-empty' takes one value or one thing, and was given List of Number.",
            Refusal(SalesOrder, Apply("is-empty", Field("amounts"))));
        Assert.Equal(
            "The function 'is-empty' was given a stated value, which is never nothing.",
            Refusal(SalesOrder, Apply("is-empty", Value(ValueKind.Text, "x"))));
        Assert.Equal(
            "The function 'is-empty' takes one value or one thing, and was given 2.",
            Refusal(SalesOrder, Apply("is-empty", Field("status"), Field("amount"))));
    }

    [Fact]
    public void NumbersAreWorkedOutWithAddSubtractMultiplyAndDivide()
    {
        (ExpressionLevel? Level, ValueKind? Kind) Of(Expression expression) =>
            (Model.ResultOf(SalesOrder, expression).Level, Model.ResultOf(SalesOrder, expression).Kind);

        // Integers give an integer, a number with a fraction among them a number, and a division always a number.
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer), Of(Apply("multiply", Field("lines"), Value(ValueKind.Integer, "2"))));
        Assert.Equal(
            (ExpressionLevel.Member, ValueKind.Number),
            Of(Apply("add", Field("amount"), Field("lines"), Value(ValueKind.Number, "1.5"))));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer), Of(Apply("subtract", Field("lines"), Field("lines"))));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Number), Of(Apply("divide", Field("lines"), Field("lines"))));

        // Of all the members together, and of stated values alone, which are of no level.
        var ofAll = Model.ResultOfAll(SalesOrder, Apply("divide", Members("sum", Field("amount")), Members("count")));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Number), (ofAll.Level, ofAll.Kind));
        Assert.Equal((null, ValueKind.Integer), Of(Apply("subtract", Value(ValueKind.Integer, "5"), Value(ValueKind.Integer, "2"))));
    }

    [Fact]
    public void ACalculationTakesPlainNumbersOfOneLevel()
    {
        Assert.Equal("The function 'subtract' takes two numbers, and was given 1.", Refusal(SalesOrder, Apply("subtract", Field("amount"))));
        Assert.Equal("The function 'add' takes two or more numbers, and was given 1.", Refusal(SalesOrder, Apply("add", Field("amount"))));
        Assert.Equal(
            "The function 'divide' takes two numbers, and was given 3.",
            Refusal(SalesOrder, Apply("divide", Field("amount"), Field("lines"), Field("lines"))));
        Assert.Equal(
            "The function 'multiply' takes numbers, and was given Text.",
            Refusal(SalesOrder, Apply("multiply", Field("amount"), Field("status"))));
        Assert.Equal(
            "The function 'add' takes numbers, and was given List of Number.",
            Refusal(SalesOrder, Apply("add", Field("amounts"), Field("amount"))));
        Assert.Equal(
            "The function 'add' cannot set something each member has beside something of all the members together.",
            RefusalOfAll(SalesOrder, Apply("add", Field("amount"), Members("count"))));
    }

    // A part of a date

    [Fact]
    public void APartOfADateIsAWholeNumberOfTheLevelTheDateIsAt()
    {
        (ExpressionLevel? Level, ValueKind? Kind, bool Ranks) Of(Expression expression)
        {
            var result = Model.ResultOf(SalesOrder, expression);
            return (result.Level, result.Kind, result.RanksMembers);
        }

        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer, false), Of(Apply("year", Field("ordered-on"))));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer, false), Of(Apply("month", Field("ordered-on"))));
        var latest = Model.ResultOfAll(SalesOrder, Apply("year", Members("maximum", Field("ordered-on"))));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Integer, false), (latest.Level, latest.Kind, latest.RanksMembers));
        Assert.Equal((null, ValueKind.Integer, false), Of(Apply("month", Value(ValueKind.Date, "2026-03-01"))));
        Assert.Equal((null, ValueKind.Integer, false), Of(Apply("year", Value(ValueKind.DateTime, "2026-03-01T14:30:00"))));

        // It is compared as any whole number is.
        Assert.Equal(
            (ExpressionLevel.Member, ValueKind.Boolean, false),
            Of(Apply("equals", Apply("year", Field("ordered-on")), Value(ValueKind.Integer, "2026"))));

        Assert.Equal("The function 'year' takes one date, and was given 2.", Refusal(SalesOrder, Apply("year", Field("ordered-on"), Field("ordered-on"))));
        Assert.Equal("The function 'month' takes one date, and was given 0.", Refusal(SalesOrder, Apply("month")));
        Assert.Equal(
            "The function 'year' takes a date, with or without a time of day, and was given Number.",
            Refusal(SalesOrder, Apply("year", Field("amount"))));
        Assert.Equal(
            "The function 'month' takes a date, with or without a time of day, and was given Text.",
            Refusal(SalesOrder, Apply("month", Value(ValueKind.Text, "2026-03-01"))));
    }

    // A rank among the members

    [Fact]
    public void ARankIsAWholeNumberForEachMemberThatTakesTheOthersToTell()
    {
        (ExpressionLevel? Level, ValueKind? Kind, bool Ranks) Of(Expression expression)
        {
            var result = Model.ResultOf(SalesOrder, expression);
            return (result.Level, result.Kind, result.RanksMembers);
        }

        var tenth = Apply("decile", Field("amount"));

        // By a number or a date each member has, in tenths, in quarters, or in a number of groups that is written out.
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer, true), Of(tenth));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer, true), Of(Apply("quartile", Field("ordered-on"))));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer, true), Of(Apply("ntile", Field("lines"), Value(ValueKind.Integer, "5"))));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer, true), Of(Apply("ntile", Apply("year", Field("ordered-on")), Value(ValueKind.Integer, "2"))));
        Assert.Equal(
            [10, 4, 5],
            new[] { tenth, Apply("quartile", Field("amount")), Apply("ntile", Field("amount"), Value(ValueKind.Integer, "5")) }
                .Select(ExpressionFunction.GroupsOf));
        Assert.Null(ExpressionFunction.GroupsOf(Apply("sum", Field("amounts"))));
        Assert.Null(ExpressionFunction.GroupsOf(Apply("ntile", Field("amount"), Field("lines"))));

        // Whatever is worked out from a rank takes the others to tell too, and a field by itself does not.
        Assert.Equal((ExpressionLevel.Member, ValueKind.Boolean, true), Of(Apply("equals", tenth, Value(ValueKind.Integer, "10"))));
        Assert.Equal(
            (ExpressionLevel.Member, ValueKind.Boolean, true),
            Of(Apply("and", Apply("equals", Field("status"), Value(ValueKind.Text, "open")), Apply("greater-than", tenth, Value(ValueKind.Integer, "5")))));
        Assert.False(Model.ResultOf(SalesOrder, Field("amount")).RanksMembers);
        Assert.Equal("5", Model.ResultOf(SalesOrder, Value(ValueKind.Integer, "5")).Stated);
        Assert.Null(Model.ResultOf(SalesOrder, Field("lines")).Stated);
    }

    [Fact]
    public void ARankTakesOneValueEachMemberHasByItselfAndNothingIsMadeOneOfIt()
    {
        var tenth = Apply("decile", Field("amount"));

        Assert.Equal("The function 'decile' takes one value each member has, and was given 2.", Refusal(SalesOrder, Apply("decile", Field("amount"), Field("lines"))));
        Assert.Equal(
            "The function 'ntile' takes a value each member has and the number of groups, and was given 1.",
            Refusal(SalesOrder, Apply("ntile", Field("amount"))));
        Assert.Equal(
            "The function 'quartile' puts the members in the order of a number or a date, and was given Text.",
            Refusal(SalesOrder, Apply("quartile", Field("status"))));
        Assert.Equal(
            "The function 'decile' puts the members in the order of a number or a date, and was given List of Number.",
            Refusal(SalesOrder, Apply("decile", Field("amounts"))));
        Assert.Equal(
            "The function 'decile' puts the members in the order of a number or a date, and was given Boolean.",
            Refusal(SalesOrder, Apply("decile", Field("is-returned"))));
        Assert.Equal(
            "The function 'decile' was given one value that is of all the members together, and takes a value each member has.",
            RefusalOfAll(SalesOrder, Apply("decile", Members("sum", Field("amount")))));
        Assert.Equal(
            "The function 'decile' was given a stated value, which is the same for every member and puts none before another.",
            Refusal(SalesOrder, Apply("decile", Value(ValueKind.Integer, "5"))));
        Assert.Equal(
            "The function 'quartile' was given the rank of each member among the others, and takes a value each member has by itself.",
            Refusal(SalesOrder, Apply("quartile", tenth)));

        // The number of groups is written out: it is the same for every member.
        const string groups = "The function 'ntile' takes the number of groups as a whole number from 2 to 1000 that is written out, as in ntile(amount, 5).";
        Assert.Equal(groups, Refusal(SalesOrder, Apply("ntile", Field("amount"), Value(ValueKind.Integer, "1"))));
        Assert.Equal(groups, Refusal(SalesOrder, Apply("ntile", Field("amount"), Value(ValueKind.Integer, "1001"))));
        Assert.Equal(groups, Refusal(SalesOrder, Apply("ntile", Field("amount"), Value(ValueKind.Integer, "-4"))));
        Assert.Equal(groups, Refusal(SalesOrder, Apply("ntile", Field("amount"), Value(ValueKind.Number, "2.5"))));
        Assert.Equal(groups, Refusal(SalesOrder, Apply("ntile", Field("amount"), Field("lines"))));
        Assert.Equal(groups, RefusalOfAll(SalesOrder, Apply("ntile", Field("amount"), Members("count"))));
        Model.ResultOf(SalesOrder, Apply("ntile", Field("amount"), Value(ValueKind.Integer, "2")));
        Model.ResultOf(SalesOrder, Apply("ntile", Field("amount"), Value(ValueKind.Integer, "1000")));

        // Nothing is made one of a rank: it is what the members are told apart by.
        const string noneOfIt = " was given the rank of each member among the others, and nothing is made one of that. A rank is what a segment tells the members apart by.";
        Assert.Equal("The operation 'sum'" + noneOfIt + " (At character 15.)", RefusalOfAll(SalesOrder, Members("sum", tenth)));
        Assert.Equal(
            "The operation 'maximum'" + noneOfIt + " (At character 19.)",
            RefusalOfAll(SalesOrder, Members("maximum", Apply("quartile", Field("amount")))));
        Assert.Equal(
            "The operation 'average'" + noneOfIt + " (At character 19.)",
            RefusalOfAll(SalesOrder, Members("average", Apply("ntile", Field("amount"), Value(ValueKind.Integer, "3")))));
        Assert.Equal("The function 'sum'" + noneOfIt, Refusal(SalesOrder, Apply("sum", tenth)));
    }

    [Fact]
    public void WhatEachMemberHasIsMadeOneOfForAllOfThemByWhatIsDoneWithTheMembers()
    {
        (ExpressionLevel? Level, ValueKind? Kind) OfAll(Expression expression) =>
            (Model.ResultOfAll(SalesOrder, expression).Level, Model.ResultOfAll(SalesOrder, expression).Kind);

        Assert.Equal((ExpressionLevel.Set, ValueKind.Number), OfAll(Members("sum", Field("amount"))));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Integer), OfAll(Members("sum", Field("lines"))));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Number), OfAll(Members("average", Field("lines"))));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Date), OfAll(Members("maximum", Field("ordered-on"))));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Text), OfAll(Members("minimum", Field("customer", "country"))));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Integer), OfAll(Members("count")));

        // A function of the same name is of the values of a list or a map. Given nothing, or one value each member has,
        // it does not say which entities it is of, whether it stands where all the members are at hand or one of them.
        Assert.Equal(
            "sum(amount) does not say which members it is of. The members at hand are written out, as in members().sum(amount). " +
            "(At character 1.)",
            RefusalOfAll(SalesOrder, Apply("sum", Field("amount"))));
        Assert.Equal(
            "count() does not say which members it is of. The members at hand are written out, as in members().count(). " +
            "(At character 1.)",
            RefusalOfAll(SalesOrder, Apply("count")));
        Assert.Equal(
            "sum(amount) does not say which entities it is of. What stands here is about one entity of population " +
            "'sales-orders', so they are the entities a field of it leads to. (At character 1.)",
            Refusal(SalesOrder, Apply("sum", Field("amount"))));
        Assert.Equal(
            "count() does not say which entities it is of. What stands here is about one entity of population 'customers', " +
            "so they are the entities a field of it leads to, as in orders.count(). (At character 1.)",
            Refusal(Customer, Apply("count")));
    }

    [Fact]
    public void AFunctionOfManyTakesOneListOrMapOfAKindItCanWorkWith()
    {
        Assert.Equal("The function 'sum' takes numbers, and was given Text.", Refusal(SalesOrder, Apply("sum", Field("status"))));
        Assert.Equal(
            "The function 'average' takes numbers, and was given Date.", Refusal(SalesOrder, Apply("average", Field("ordered-on"))));
        Assert.Equal(
            "The function 'maximum' takes values that can be put in an order, and was given Boolean.",
            Refusal(SalesOrder, Apply("maximum", Field("is-returned"))));
        Assert.Equal(
            "The function 'minimum' takes values that can be put in an order, and was given entity 'customer'.",
            Refusal(SalesOrder, Apply("minimum", Field("customer"))));
        Assert.Equal(
            "The function 'sum' takes one list or map, and was given 2.",
            Refusal(SalesOrder, Apply("sum", Field("amounts"), Field("lines"))));
        Assert.Equal(
            "The function 'count' takes one list or map, and was given 2.",
            Refusal(SalesOrder, Apply("count", Field("amounts"), Field("labels"))));
        Assert.Equal(
            "The function 'count' counts the values of a list or a map, and was given Text.",
            Refusal(SalesOrder, Apply("count", Field("status"))));
        Assert.Equal(
            "The function 'sum' takes a list or a map, and was given a stated value.",
            Refusal(SalesOrder, Apply("sum", Value(ValueKind.Number, "5"))));
    }

    [Fact]
    public void WhatIsOfAllTheMembersIsNeverTurnedBackOrAddedUpAgain()
    {
        Assert.Equal(
            "members() cannot stand between the brackets of 'sum': what stands there is about one entity of population " +
            "'sales-orders', and not about the members at hand. (At character 15.)",
            RefusalOfAll(SalesOrder, Members("sum", Members("sum", Field("amount")))));
        Assert.Equal(
            "The function 'sum' was given one value that is already of all the members together, and there is nothing " +
            "more to make one of.",
            RefusalOfAll(SalesOrder, Apply("sum", Field("total-amount"))));
        Assert.Equal(
            "The function 'greater-than' cannot set something each member has beside something of all the members together.",
            RefusalOfAll(SalesOrder, Apply("greater-than", Field("amount"), Members("average", Field("amount")))));

        var manyOrders = Model.ResultOfAll(SalesOrder, Apply("greater-than", Members("count"), Value(ValueKind.Integer, "10")));
        Assert.Equal(ExpressionLevel.Set, manyOrders.Level);
        Assert.Equal(ValueKind.Boolean, manyOrders.Kind);
    }

    [Fact]
    public void WhatAPopulationSaysOfAnEntitysOwnMembersIsAValueOfThatEntity()
    {
        var bigCustomers = Model.ResultOf(
            Customer, Apply("greater-than", Field("orders", "count"), Value(ValueKind.Integer, "10")));

        Assert.Equal(ExpressionLevel.Member, bigCustomers.Level);
        Assert.Equal(ValueKind.Boolean, bigCustomers.Kind);

        // It is one value each customer has, which is made one of for all the customers as any other is.
        var ofAll = Model.ResultOfAll(Customer, Members("sum", Field("orders", "total-amount")));
        Assert.Equal((ExpressionLevel.Set, ValueKind.Number), (ofAll.Level, ofAll.Kind));
    }

    // Lists and maps

    [Fact]
    public void AFunctionOfManyGivenAListMakesOneOfItForEachMember()
    {
        var ofOneOrder = Model.ResultOf(SalesOrder, Apply("sum", Field("amounts")));

        Assert.Equal(ExpressionLevel.Member, ofOneOrder.Level);
        Assert.Equal(ValueKind.Number, ofOneOrder.Kind);
        Assert.True(ofOneOrder.IsOneValue);

        Assert.Equal(ValueKind.Number, Model.ResultOf(SalesOrder, Apply("average", Field("amounts"))).Kind);
        Assert.Equal(ValueKind.Text, Model.ResultOf(SalesOrder, Apply("maximum", Field("labels"))).Kind);
        Assert.Equal(ExpressionLevel.Member, Model.ResultOf(SalesOrder, Apply("sum", Field("prices"))).Level);

        var howMany = Model.ResultOf(Customer, Apply("count", Field("tags")));
        Assert.Equal(ExpressionLevel.Member, howMany.Level);
        Assert.Equal(ValueKind.Integer, howMany.Kind);
        Assert.True(howMany.IsOneValue);
    }

    [Fact]
    public void TheSumOfTheSumOfAListAddsUpEachMembersListAndThenTheMembers()
    {
        var total = Model.ResultOfAll(SalesOrder, Members("sum", Apply("sum", Field("amounts"))));

        Assert.Equal(ExpressionLevel.Set, total.Level);
        Assert.Equal(ValueKind.Number, total.Kind);
        Assert.True(total.IsOneValue);

        var largestOfAll = Model.ResultOfAll(SalesOrder, Members("maximum", Apply("maximum", Field("amounts"))));
        Assert.Equal(ExpressionLevel.Set, largestOfAll.Level);

        // The list is made one of by the function, and the members by what is done with them: neither does the other's.
        Assert.Equal(
            "The operation 'sum' takes one value each of the entities has, and was given List of Number. Make one value of " +
            "each list or map first, with a function, as in sum(...). (At character 15.)",
            RefusalOfAll(SalesOrder, Members("sum", Field("amounts"))));
        Assert.Equal(
            "sum(sum(amounts)) does not say which members it is of. The members at hand are written out, as in " +
            "members().sum(sum(amounts)). (At character 1.)",
            RefusalOfAll(SalesOrder, Apply("sum", Apply("sum", Field("amounts")))));
    }

    [Fact]
    public void AListOfListsIsMadeOneStepAtATimeFromTheInnermost()
    {
        var rows = Model.ResultOf(SalesOrder, Apply("sum", Field("matrix")));

        Assert.Equal(ExpressionLevel.Member, rows.Level);
        Assert.Equal([ValueForm.List], rows.Forms);
        Assert.Equal("List of Number", rows.InWords);

        var ofOneOrder = Model.ResultOf(SalesOrder, Apply("sum", Apply("sum", Field("matrix"))));
        Assert.Equal(ExpressionLevel.Member, ofOneOrder.Level);
        Assert.True(ofOneOrder.IsOneValue);

        var ofAll = Model.ResultOfAll(SalesOrder, Members("sum", Apply("sum", Apply("sum", Field("matrix")))));
        Assert.Equal(ExpressionLevel.Set, ofAll.Level);

        var lengths = Model.ResultOf(SalesOrder, Apply("count", Field("matrix")));
        Assert.Equal([ValueForm.List], lengths.Forms);
        Assert.Equal(ValueKind.Integer, lengths.Kind);
    }

    [Fact]
    public void AListIsStillNoPlainValueUntilItIsMadeOne()
    {
        Assert.Equal(
            "The function 'greater-than' takes plain values, and was given List of Number.",
            Refusal(SalesOrder, Apply("greater-than", Field("amounts"), Value(ValueKind.Number, "100"))));
        Assert.Equal(
            ValueKind.Boolean,
            Model.ResultOf(SalesOrder, Apply("greater-than", Apply("sum", Field("amounts")), Value(ValueKind.Number, "100"))).Kind);
        Assert.Equal("The function 'sum' takes numbers, and was given List of Text.", Refusal(SalesOrder, Apply("sum", Field("labels"))));
        Assert.Equal(
            ValueKind.Number,
            Model.ResultOf(Customer, Apply("maximum", Field("orders", "largest-amounts"))).Kind);
    }

    // The functions

    [Fact]
    public void AFunctionIsNamedByItsIdAndSaysWhatItDoes()
    {
        Assert.Equal("There is no function 'total'.", Refusal(SalesOrder, Apply("total", Field("amount"))));
        Assert.Null(ExpressionFunction.Find("total"));
        Assert.Equal(
            [
                "equals", "not-equals", "less-than", "less-than-or-equals", "greater-than", "greater-than-or-equals",
                "contains", "starts-with", "is-empty",
                "and", "or", "not", "add", "subtract", "multiply", "divide", "year", "month",
                "count", "sum", "average", "minimum", "maximum", "ntile", "decile", "quartile",
            ],
            ExpressionFunction.All.Select(function => function.Id));
        Assert.Equal(
            ["count", "sum", "average", "minimum", "maximum"],
            ExpressionFunction.All.Where(function => function.IsOfMany).Select(function => function.Id));

        foreach (var function in ExpressionFunction.All)
        {
            DefinitionRules.CheckId("a function", function.Id);
            Assert.False(string.IsNullOrWhiteSpace(function.Does));
            Assert.Same(function, ExpressionFunction.Find(function.Id));
        }
    }
}
