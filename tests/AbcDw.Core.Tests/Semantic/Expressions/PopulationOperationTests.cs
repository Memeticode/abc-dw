using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>
/// Many entities as something an expression gives: the members at hand, what is done with
/// them, what a name stands for at each step, and what is refused with where and what to
/// write instead.
/// </summary>
public sealed class PopulationOperationTests
{
    private const string OfOrders = "population 'sales-orders'";

    private static Expression Said(string text) => ExpressionText.Read(text);

    private static EntityAttributeField Worked(string id, ValueKind kind, string expression) =>
        new() { Id = id, Kind = kind, Expression = Said(expression) };

    private static PopulationAttributeField OfAll(string id, ValueKind kind, string expression) =>
        new() { Id = id, Kind = kind, Expression = Said(expression) };

    private static PopulationSubsetField Some(string id, string expression, string target = "sales-orders") =>
        new() { Id = id, Target = target, Expression = Said(expression) };

    /// <summary>
    /// The customers, with their orders and their tickets. A customer has fields that go by
    /// the names of fields of an order and are of other kinds, which tells whose a name is.
    /// </summary>
    private static readonly Population Customers = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields =
        [
            new() { Id = "customer-number", Kind = ValueKind.Text },
            new() { Id = "region", Kind = ValueKind.Text },
            new() { Id = "amount", Kind = ValueKind.Text },
            new() { Id = "is-open", Kind = ValueKind.Integer },
            Worked("spend", ValueKind.Number, "orders.total-amount"),
            Worked("open-spend", ValueKind.Number, "orders.open-orders.total-amount"),
            Worked("open-count", ValueKind.Integer, "orders.open-orders.count()"),
            Worked("overdue-open", ValueKind.Integer, "orders.open-orders.where(is-overdue).count()"),
            Worked("rate-of-open", ValueKind.Number, "orders.open-orders.open-rate"),
            Worked("has-open", ValueKind.Boolean, "greater-than(orders.where(is-open).count(), 0)"),
        ],
        EntityPopulationFields =
        [
            new() { Id = "orders", Target = "sales-orders", Relation = "customer" },
            new() { Id = "tickets", Target = "tickets", Relation = "customer" },
        ],
        KeyFields = ["customer-number"],
        PopulationAttributeFields =
        [
            OfAll("customer-count", ValueKind.Integer, "members().count()"),
            OfAll("total-spend", ValueKind.Number, "members().sum(orders.total-amount)"),
            OfAll("open-total", ValueKind.Integer, "members().sum(open-count)"),
            OfAll("with-open", ValueKind.Integer, "members().where(greater-than(orders.open-orders.count(), 0)).count()"),
            OfAll("tickets-a-customer", ValueKind.Number, "divide(members().sum(tickets.ticket-count), customer-count)"),
        ],
    };

    /// <summary>The sales orders, with the open ones among them said once, and what is said of all of them.</summary>
    private static readonly Population SalesOrders = new()
    {
        SingularId = "sales-order",
        PluralId = "sales-orders",
        EntityAttributeFields =
        [
            new() { Id = "order-number", Kind = ValueKind.Text },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "amount", Kind = ValueKind.Number },
            new() { Id = "is-overdue", Kind = ValueKind.Boolean },
            new() { Id = "amounts", Kind = ValueKind.Number, Forms = [ValueForm.List] },
            Worked("is-open", ValueKind.Boolean, "equals(status, \"open\")"),
            Worked("listed", ValueKind.Number, "sum(amounts)"),
            Worked("orders-of-the-same-customer", ValueKind.Integer, "customer.orders.where(is-open).count()"),
        ],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["order-number"],
        PopulationSegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = Said("status") }],
        PopulationSubsetFields =
        [
            Some("open-orders", "members().where(is-open)"),
            Some("overdue-open-orders", "members().open-orders.where(is-overdue)"),
        ],
        PopulationAttributeFields =
        [
            OfAll("order-count", ValueKind.Integer, "members().count()"),
            OfAll("total-amount", ValueKind.Number, "members().sum(amount)"),
            OfAll("open-count", ValueKind.Integer, "members().open-orders.count()"),
            OfAll("open-amount", ValueKind.Number, "members().open-orders.total-amount"),
            OfAll("open-rate", ValueKind.Number, "divide(open-count, order-count)"),
            OfAll("rate-said-at-once", ValueKind.Number, "divide(members().where(is-open).count(), members().count())"),
            OfAll("average-amount", ValueKind.Number, "members().average(amount)"),
            OfAll("largest", ValueKind.Number, "members().maximum(amount)"),
            OfAll("all-listed", ValueKind.Number, "members().sum(sum(amounts))"),
        ],
    };

    private static readonly Population Tickets = new()
    {
        SingularId = "ticket",
        PluralId = "tickets",
        EntityAttributeFields = [new() { Id = "ticket-number", Kind = ValueKind.Text }],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["ticket-number"],
        PopulationAttributeFields = [OfAll("ticket-count", ValueKind.Integer, "members().count()")],
    };

    /// <summary>The model, with the sales orders or the customers as they are given.</summary>
    private static SemanticModel Model(Population? orders = null, Population? customers = null) =>
        new() { Populations = [customers ?? Customers, orders ?? SalesOrders, Tickets] };

    private static Population OrdersSaying(params PopulationAttributeField[] more) =>
        SalesOrders with { PopulationAttributeFields = [.. SalesOrders.PopulationAttributeFields, .. more] };

    private static Population OrdersWith(params PopulationSubsetField[] more) =>
        SalesOrders with { PopulationSubsetFields = [.. SalesOrders.PopulationSubsetFields, .. more] };

    private static Population CustomersWith(params EntityAttributeField[] more) =>
        Customers with { EntityAttributeFields = [.. Customers.EntityAttributeFields, .. more] };

    /// <summary>A field that leads to many entities by an expression, in place of a relation field that leads back.</summary>
    private static EntityPopulationField Led(string id, string expression, string target = "sales-orders") =>
        new() { Id = id, Target = target, Expression = Said(expression) };

    /// <summary>The customers with more fields that lead to many, and with fields that are worked out from those.</summary>
    private static Population CustomersLeading(IEnumerable<EntityPopulationField> to, params EntityAttributeField[] worked) => Customers with
    {
        EntityPopulationFields = [.. Customers.EntityPopulationFields, .. to],
        EntityAttributeFields = [.. Customers.EntityAttributeFields, .. worked],
    };

    /// <summary>What is refused of one more thing the sales orders say of all their members.</summary>
    private static ExpressionDiagnostic RefusedOfAll(string expression, ValueKind kind = ValueKind.Number) =>
        Assert.Throws<ExpressionException>(Model(OrdersSaying(OfAll("asked", kind, expression))).Check).Diagnostic;

    /// <summary>What is refused of one more field of a customer.</summary>
    private static ExpressionDiagnostic RefusedOfOne(string expression, ValueKind kind = ValueKind.Number) =>
        Assert.Throws<ExpressionException>(Model(customers: CustomersWith(Worked("asked", kind, expression))).Check).Diagnostic;

    private const string OfAsked = "The expression of field 'asked' of population 'sales-orders' cannot be read. ";

    private const string OfAskedOfOne = "The expression of field 'asked' of entity 'customer' cannot be read. ";

    // What holds

    [Fact]
    public void TheModelTheseTestsReadAgainstHolds() => Model().Check();

    [Fact]
    public void TheMembersAtHandAreManyEntitiesOfThePopulationThatSaysSomethingOfThem()
    {
        var model = Model();

        // members(): the sales orders at hand. One of them is a sales order.
        var members = model.ResultOfAll(SalesOrders, Said("members()"));
        Assert.Equal(("sales-orders", ExpressionLevel.Set), (members.Population, members.Level));
        Assert.Null(members.Kind);
        Assert.Null(members.Entity);
        Assert.Empty(members.Forms);
        Assert.False(members.IsOneValue);
        Assert.Equal("entities of population 'sales-orders'", members.InWords);

        // .where(is-open): those of them it holds for. They are sales orders still, and still the members at hand.
        var open = model.ResultOfAll(SalesOrders, Said("members().where(is-open)"));
        Assert.Equal(("sales-orders", ExpressionLevel.Set), (open.Population, open.Level));

        // .open-orders: the subset, taken of them. .where(is-overdue): fewer of the same.
        var subset = model.ResultOfAll(SalesOrders, Said("members().open-orders"));
        Assert.Equal(("sales-orders", ExpressionLevel.Set), (subset.Population, subset.Level));
        var fewer = model.ResultOfAll(SalesOrders, Said("members().open-orders.where(is-overdue)"));
        Assert.Equal(("sales-orders", ExpressionLevel.Set), (fewer.Population, fewer.Level));
    }

    [Fact]
    public void WhatAFieldLeadsToIsManyEntitiesForEachMemberAndWhatIsSaidOfThemIsOneValueForTheMember()
    {
        var model = Model();

        // orders.where(is-open): this customer's open orders. One of them is a sales order, and there are some for each customer.
        var open = model.ResultOf(Customers, Said("orders.where(is-open)"));
        Assert.Equal(("sales-orders", ExpressionLevel.Member), (open.Population, open.Level));

        // orders.open-orders.total-amount: orders are this customer's, open-orders the subset taken of those, and
        // total-amount what the sales orders say of all their members, worked out over that subset: a number for the customer.
        var total = model.ResultOf(Customers, Said("orders.open-orders.total-amount"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (total.Kind, total.Level));
        Assert.Null(total.Population);
        Assert.True(total.IsOneValue);

        // What is done with them gives one value for the customer too.
        var count = model.ResultOf(Customers, Said("orders.open-orders.where(is-overdue).count()"));
        Assert.Equal((ValueKind.Integer, ExpressionLevel.Member), (count.Kind, count.Level));

        // A field that leads to one entity leads on to the many that entity leads to.
        var same = model.ResultOf(SalesOrders, Said("customer.orders.where(is-open).sum(amount)"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (same.Kind, same.Level));
    }

    [Fact]
    public void WhatIsMadeOneOfForTheMembersAtHandIsOneValueForAllOfThem()
    {
        var model = Model();

        // members().sum(orders.total-amount): the customers at hand, then, for one customer, what its orders come to,
        // which is a number for each customer, and the sum of those is one number for all the customers.
        var spend = model.ResultOfAll(Customers, Said("members().sum(orders.total-amount)"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Set), (spend.Kind, spend.Level));

        var each = model.ResultOf(Customers, Said("orders.total-amount"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (each.Kind, each.Level));

        // What an operation gives is of the kind its function gives: a whole number stays whole, and an average may not be.
        Assert.Equal(ValueKind.Integer, model.ResultOfAll(SalesOrders, Said("members().count()")).Kind);
        Assert.Equal(ValueKind.Integer, model.ResultOfAll(Customers, Said("members().sum(open-count)")).Kind);
        Assert.Equal(ValueKind.Number, model.ResultOfAll(Customers, Said("members().average(open-count)")).Kind);
        Assert.Equal(ValueKind.Number, model.ResultOfAll(SalesOrders, Said("members().minimum(amount)")).Kind);
        Assert.Equal(ValueKind.Text, model.ResultOfAll(SalesOrders, Said("members().maximum(status)")).Kind);
    }

    [Fact]
    public void EachPieceOfAFormulaTakesTheMembersAsTheyStandAndWhatOneTakesAwayIsNothingToTheNext()
    {
        var model = Model();

        // The open ones are taken for what is divided, and all of them for what it is divided by.
        var rate = model.ResultOfAll(SalesOrders, Said("divide(members().where(is-open).count(), members().count())"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Set), (rate.Kind, rate.Level));

        // The same said by names: another attribute of the population stands as it is, with nothing before it.
        var named = model.ResultOfAll(SalesOrders, Said("divide(open-count, order-count)"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Set), (named.Kind, named.Level));

        // Read off a subset, an attribute is worked out over the subset, every piece of it.
        var ofOpen = model.ResultOfAll(SalesOrders, Said("members().open-orders.open-rate"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Set), (ofOpen.Kind, ofOpen.Level));
        var forEach = model.ResultOf(Customers, Said("orders.open-orders.open-rate"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (forEach.Kind, forEach.Level));
    }

    // Whose a name is

    [Fact]
    public void ANameBetweenTheBracketsOfAnOperationIsAFieldOfOneOfTheEntitiesItIsDoneWith()
    {
        var model = Model();

        // A customer has an amount that is a text and an is-open that is a number. Between the brackets both are the order's.
        var open = model.ResultOf(Customers, Said("orders.where(is-open).sum(amount)"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (open.Kind, open.Level));

        // Outside the brackets they are the customer's.
        Assert.Equal(ValueKind.Text, model.ResultOf(Customers, Said("amount")).Kind);

        // Nothing of the customer is seen between them: a customer's region is no field of an order.
        Assert.Equal(
            "The path 'region' cannot be followed: entity 'sales-order' has no field 'region'.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(Customers, Said("orders.where(equals(region, \"East\")).count()"))).Message);

        // What that one entity leads to is still there to use, and is its own.
        var many = model.ResultOfAll(Customers, Said("members().where(greater-than(orders.count(), 3)).count()"));
        Assert.Equal((ValueKind.Integer, ExpressionLevel.Set), (many.Kind, many.Level));
    }

    [Fact]
    public void AfterManyEntitiesANameIsSomethingTheirPopulationSaysOfAllItsMembers()
    {
        var model = Model();

        // A subset, any number of times, and then one attribute, which is where the way ends.
        Assert.Equal(ValueKind.Number, model.ResultOfAll(SalesOrders, Said("members().open-orders.overdue-open-orders.total-amount")).Kind);
        Assert.Equal(
            "The path 'members().open-orders.total-amount.digits' goes on after field 'total-amount' of population 'sales-orders'. " +
            "What a population says of all its members is where a path ends.",
            Assert.Throws<ArgumentException>(() => model.ResultOfAll(SalesOrders, Said("members().open-orders.total-amount.digits"))).Message);

        // A segment is of each member, and what the population does not say is not there.
        Assert.Equal(
            "The path 'orders.open-orders.status' cannot be followed: field 'status' of population 'sales-orders' is a segment, " +
            "which each member has, and not something the population says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(Customers, Said("orders.open-orders.status"))).Message);
        Assert.Equal(
            "The path 'orders.where(is-open).margin' cannot be followed: population 'sales-orders' has no field 'margin'.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(Customers, Said("orders.where(is-open).margin"))).Message);

        // Where one value is asked, a way that ends at some of the members is told how to go on.
        Assert.Equal(
            "The path 'orders.open-orders' ends at field 'open-orders' of population 'sales-orders', which is some of its members. " +
            "Go on to something population 'sales-orders' says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(Customers, Said("orders.open-orders"))).Message);
    }

    // Where the members at hand may stand

    [Fact]
    public void TheMembersAtHandStandOnlyInWhatAPopulationSaysOfAllItsMembers()
    {
        // In a field of one entity there are no members at hand: it starts from a field that leads to many.
        var ofOne = RefusedOfOne("members().count()", ValueKind.Integer);
        Assert.Equal(ExpressionDiagnosticCode.MembersOutOfPlace, ofOne.Code);
        Assert.Equal(
            OfAskedOfOne + "members() stands for the members a population says something of, in the expression of an attribute or of a " +
            "subset. This expression is about one entity of population 'customers'. What that entity leads to is written by the " +
            "field that leads there, as in orders.count(). (At character 1.)",
            ofOne.Message);
        Assert.Equal((0, 9, "field 'asked' of entity 'customer'"), (ofOne.At, ofOne.Length, ofOne.Reference));
        Assert.Null(ofOne.Suggestion);

        // Between the brackets of an operation a piece is about one entity, and the members at hand are not seen.
        var between = RefusedOfAll("members().where(greater-than(amount, members().average(amount))).count()", ValueKind.Integer);
        Assert.Equal(ExpressionDiagnosticCode.MembersOutOfPlace, between.Code);
        Assert.Equal(
            OfAsked + "members() cannot stand between the brackets of 'where': what stands there is about one entity of " +
            "population 'sales-orders', and not about the members at hand. (At character 38.)",
            between.Message);
        Assert.Equal((37, 9), (between.At, between.Length));

        // A segment is about one member, and so is the condition of a query.
        var segment = SalesOrders with
        {
            PopulationSegmentFields = [new() { Id = "share", Kind = ValueKind.Integer, Expression = Said("members().count()") }],
        };
        Assert.Equal(
            ExpressionDiagnosticCode.MembersOutOfPlace, Assert.Throws<ExpressionException>(Model(segment).Check).Diagnostic.Code);
        Assert.Equal(
            ExpressionDiagnosticCode.MembersOutOfPlace,
            Assert.Throws<ExpressionException>(() => Model().ResultOf(SalesOrders, Said("greater-than(members().count(), 5)"))).Diagnostic.Code);
    }

    [Fact]
    public void WhatIsSaidOfTheMembersAtHandHasOneSpelling()
    {
        // A subset is taken of members that are written out: its name alone does not say of which.
        var bare = RefusedOfAll("open-orders.count()", ValueKind.Integer);
        Assert.Equal(ExpressionDiagnosticCode.SubsetWithoutMembers, bare.Code);
        Assert.Equal(
            OfAsked + "'open-orders' is a subset of population 'sales-orders': some of its members. Say which members it is taken " +
            "of, as in members().open-orders. (At character 1.)",
            bare.Message);
        Assert.Equal((0, 11, "members().open-orders"), (bare.At, bare.Length, bare.Suggestion));

        var further = RefusedOfAll("divide(open-orders.total-amount, order-count)");
        Assert.Equal((7, 24, "members().open-orders.total-amount"), (further.At, further.Length, further.Suggestion));

        // An attribute of the members at hand is said by its name alone: with members() before it, it would be said twice.
        var twice = RefusedOfAll("divide(members().total-amount, order-count)");
        Assert.Equal(ExpressionDiagnosticCode.AttributeOfMembers, twice.Code);
        Assert.Equal(
            OfAsked + "'total-amount' is said of the members at hand as it stands: members().total-amount is total-amount, and is " +
            "written that way. (At character 8.)",
            twice.Message);
        Assert.Equal((7, 22, "total-amount"), (twice.At, twice.Length, twice.Suggestion));

        // After a subset, or after some are taken, the dot is the only way to say it.
        Model(OrdersSaying(OfAll("asked", ValueKind.Number, "members().open-orders.total-amount"))).Check();
        Model(OrdersSaying(OfAll("asked", ValueKind.Number, "members().where(is-overdue).total-amount"))).Check();
    }

    // What an operation takes, and what it is done with

    [Fact]
    public void AnOperationIsDoneWithManyEntitiesAndNotWithOneValue()
    {
        // A count is one value, and nothing more is taken of it.
        var counted = RefusedOfAll("members().count().where(is-open)");
        Assert.Equal(ExpressionDiagnosticCode.NotManyEntities, counted.Code);
        Assert.Equal(
            OfAsked + "'where' is done with many entities, and members().count() gives Integer for all the members together. " +
            "(At character 19.)",
            counted.Message);
        Assert.Equal((18, 14), (counted.At, counted.Length));
        Assert.Null(counted.Suggestion);

        var model = Model();
        ExpressionDiagnostic Refused(Population about, string expression) =>
            Assert.Throws<ExpressionException>(() => model.ResultOf(about, Said(expression))).Diagnostic;

        Assert.Equal(
            "'count' is done with many entities, and status gives Text for each member. (At character 8.)",
            Refused(SalesOrders, "status.count()").Message);
        Assert.Equal(
            "'count' is done with many entities, and customer gives entity 'customer' for each member. (At character 10.)",
            Refused(SalesOrders, "customer.count()").Message);
        Assert.Equal(
            "'where' is done with many entities, and 1.5 gives Number, the same whatever the member. (At character 5.)",
            Refused(SalesOrders, "1.5.where(true)").Message);

        // Nor is something a population says of its members read off one value.
        var off = Refused(SalesOrders, "sum(amounts).share");
        Assert.Equal(ExpressionDiagnosticCode.NotManyEntities, off.Code);
        Assert.Equal(
            "'share' is read off many entities, as something their population says of all its members, and sum(amounts) gives " +
            "Number for each member. (At character 14.)",
            off.Message);
    }

    [Fact]
    public void AFieldOfEachEntityHasNoOneValueForManyOfThem()
    {
        // The amounts of a customer's open orders are many: something the orders say of all of them is one, and so is their sum.
        var amounts = RefusedOfOne("orders.where(is-open).amount");
        Assert.Equal(ExpressionDiagnosticCode.ManyValues, amounts.Code);
        Assert.Equal(
            OfAskedOfOne + "'amount' is a field of each entity of population 'sales-orders', and what stands before it gives many of " +
            "them, so it has no one value there. Go on to something population 'sales-orders' says of all its members, or make " +
            "one value of what each has, as in orders.where(is-open).sum(amount). (At character 23.)",
            amounts.Message);
        Assert.Equal((22, 6, "sum(amount)"), (amounts.At, amounts.Length, amounts.Suggestion));

        // The same after a subset, where the place is the step of the way.
        var afterSubset = RefusedOfOne("orders.open-orders.amount");
        Assert.EndsWith("as in orders.open-orders.sum(amount). (At character 20.)", afterSubset.Message);
        Assert.Equal((19, 6, "sum(amount)"), (afterSubset.At, afterSubset.Length, afterSubset.Suggestion));

        // What is no number is made one of some other way, which is not guessed.
        var number = RefusedOfOne("orders.where(is-open).order-number", ValueKind.Text);
        Assert.EndsWith("or make one value of what each has with an operation. (At character 23.)", number.Message);
        Assert.Null(number.Suggestion);

        // Going on from many entities to what each of them leads to is nothing an expression does.
        var customer = RefusedOfOne("orders.customer.region", ValueKind.Text);
        Assert.Equal(ExpressionDiagnosticCode.ManyValues, customer.Code);
        Assert.Equal(
            OfAskedOfOne + "'customer' is a field of each entity of population 'sales-orders', and what stands before it gives many " +
            "of them, so it has no one value there. Go on to something population 'sales-orders' says of all its members. Going " +
            "on from many entities to what each of them leads to is not something an expression does yet. (At character 8.)",
            customer.Message);
        Assert.Equal((7, 8), (customer.At, customer.Length));
        Assert.Null(customer.Suggestion);

        // So the orders of the customers at hand are not asked as members().orders: each customer has orders of its
        // own, which are made one of for each customer and then for all of them.
        var flattened = Assert.Throws<ExpressionException>(() => Model().ResultOfAll(Customers, Said("members().orders.count()"))).Diagnostic;
        Assert.Equal(ExpressionDiagnosticCode.ManyValues, flattened.Code);
        Assert.Equal(
            "'orders' is a field of each entity of population 'customers', and what stands before it gives many of them, so it has " +
            "no one value there. Go on to something population 'customers' says of all its members. Going on from many entities " +
            "to what each of them leads to is not something an expression does yet. (At character 11.)",
            flattened.Message);
        Assert.Equal(ValueKind.Integer, Model().ResultOfAll(Customers, Said("members().sum(orders.count())")).Kind);
    }

    [Theory]
    [InlineData("members().where(amount).count()", "The operation 'where' takes a condition, which is true or false for one of the entities, and was given Number.", 17)]
    [InlineData("members().where(is-open, is-overdue).count()", "The operation 'where' takes one condition, which says which of the entities are taken, and was given 2.", 11)]
    [InlineData("members().where().count()", "The operation 'where' takes one condition, which says which of the entities are taken, and was given 0.", 11)]
    [InlineData("members().where(equals(decile(amount), 10)).count()", "The operation 'where' was given the rank of each member among the others, and it is the condition that says which entities there are. A rank is what a segment tells the members apart by.", 17)]
    [InlineData("members().count(amount)", "The operation 'count' takes nothing between its brackets, and was given 1. It counts the entities it is done with: to count some of them, take those first with 'where'.", 17)]
    [InlineData("members().sum(status)", "The operation 'sum' takes numbers, and was given Text.", 15)]
    [InlineData("members().sum()", "The operation 'sum' takes one thing each of the entities has, and was given 0.", 11)]
    [InlineData("members().sum(amounts)", "The operation 'sum' takes one value each of the entities has, and was given List of Number. Make one value of each list or map first, with a function, as in sum(...).", 15)]
    [InlineData("members().sum(5)", "The operation 'sum' takes something each of the entities has, and was given a stated value.", 15)]
    [InlineData("members().sum(decile(amount))", "The operation 'sum' was given the rank of each member among the others, and nothing is made one of that. A rank is what a segment tells the members apart by.", 15)]
    [InlineData("members().average(customer)", "The operation 'average' takes numbers, and was given entity 'customer'.", 19)]
    [InlineData("members().minimum(is-overdue)", "The operation 'minimum' takes values that can be put in an order, and was given Boolean.", 19)]
    public void WhatAnOperationDoesNotTakeIsRefusedWhereItStands(string expression, string why, int character)
    {
        var refused = RefusedOfAll(expression, ValueKind.Integer);

        Assert.Equal(ExpressionDiagnosticCode.InvalidOperation, refused.Code);
        Assert.Equal($"{OfAsked}{why} (At character {character}.)", refused.Message);
        Assert.Equal(character - 1, refused.At);
    }

    [Fact]
    public void AnOperationThereIsNotIsToldWithTheOnesThereAre()
    {
        var total = RefusedOfOne("orders.total(amount)");
        Assert.Equal(ExpressionDiagnosticCode.UnknownOperation, total.Code);
        Assert.Equal(
            OfAskedOfOne + "There is no operation 'total'. What is done with many entities is where, count, sum, average, minimum, " +
            "maximum. (At character 8.)",
            total.Message);
        Assert.Equal((7, 13), (total.At, total.Length));

        // A function is written before its brackets.
        Assert.Equal(
            OfAskedOfOne + "There is no operation 'divide'. What is done with many entities is where, count, sum, average, minimum, " +
            "maximum. 'divide' is a function, which is written before its brackets, with everything it takes between them. " +
            "(At character 8.)",
            RefusedOfOne("orders.divide(2)").Message);

        // What a population says of its members is written without brackets.
        var said = RefusedOfOne("orders.total-amount()");
        Assert.Equal(
            OfAskedOfOne + "'total-amount' is something population 'sales-orders' says of all its members, and no operation: it is " +
            "written without brackets. (At character 8.)",
            said.Message);
        Assert.Equal((7, 14, "total-amount"), (said.At, said.Length, said.Suggestion));
    }

    [Fact]
    public void ManyEntitiesAreNotHandedToAFunction()
    {
        // What a customer's orders number is asked of the orders, and not of a function that counts a list.
        var counted = RefusedOfOne("count(orders)", ValueKind.Integer);
        Assert.Equal(ExpressionDiagnosticCode.ManyEntitiesInAFunction, counted.Code);
        Assert.Equal(
            OfAskedOfOne + "The function 'count' is applied to a list or a map, and was given entities of population " +
            "'sales-orders'. What is done with many entities is written after them: orders.count(). (At character 1.)",
            counted.Message);
        Assert.Equal((0, 13, "orders.count()"), (counted.At, counted.Length, counted.Suggestion));

        var some = RefusedOfOne("greater-than(count(orders.where(is-open)), 0)", ValueKind.Boolean);
        Assert.Equal((13, 28, "orders.where(is-open).count()"), (some.At, some.Length, some.Suggestion));

        // What each of them has is not said, so nothing is guessed.
        var summed = RefusedOfOne("sum(orders.where(is-open))");
        Assert.Equal(
            OfAskedOfOne + "The function 'sum' is applied to a list or a map, and was given entities of population 'sales-orders'. " +
            "What is done with many entities is written after them, with what each of them has between its brackets: " +
            "orders.where(is-open).sum(...). (At character 1.)",
            summed.Message);
        Assert.Null(summed.Suggestion);

        // Whether there are none is told by their number.
        Assert.Equal(
            OfAskedOfOne + "The function 'is-empty' takes one value or one thing, and was given entities of population 'sales-orders'.",
            Assert.Throws<ArgumentException>(
                Model(customers: CustomersWith(Worked("asked", ValueKind.Boolean, "is-empty(orders.where(is-open))"))).Check).Message);
    }

    [Fact]
    public void AWayOfFieldsIsOneFieldAlsoWhereATreeSaysItAsTwo()
    {
        var two = new FieldExpression { Receiver = new FieldExpression { Path = ["orders"] }, Path = ["total-amount"] };

        var refused = Assert.Throws<ExpressionException>(() => Model().ResultOf(Customers, two)).Diagnostic;

        // Such a tree cannot be written as a line, so it has no place to tell.
        Assert.Equal(ExpressionDiagnosticCode.FieldOfAField, refused.Code);
        Assert.Equal(
            "A field that is read off another field is one way of fields: it is said as one field, with every step in its path.",
            refused.Message);
        Assert.Null(refused.At);
    }

    // The spelling that stays

    [Theory]
    [InlineData("count()", "members().count()", 1, 7)]
    [InlineData("sum(amount)", "members().sum(amount)", 1, 11)]
    [InlineData("average(multiply(amount, 2))", "members().average(multiply(amount, 2))", 1, 28)]
    [InlineData("maximum(amount)", "members().maximum(amount)", 1, 15)]
    [InlineData("divide(sum(amount), order-count)", "members().sum(amount)", 8, 11)]
    [InlineData("divide(total-amount, count())", "members().count()", 22, 7)]
    public void AnAggregateThatDoesNotSayWhichMembersItIsOfIsRefusedWithWhatToWrite(string expression, string instead, int character, int length)
    {
        var refused = RefusedOfAll(expression);
        var written = expression.Substring(character - 1, length);

        Assert.Equal(ExpressionDiagnosticCode.ImplicitMembers, refused.Code);
        Assert.Equal(
            $"{OfAsked}{written} does not say which members it is of. The members at hand are written out, as in {instead}. " +
            $"(At character {character}.)",
            refused.Message);
        Assert.Equal((character - 1, length, instead), (refused.At, refused.Length, refused.Suggestion));

        // With what is written in its place, the expression holds.
        var corrected = expression[..(character - 1)] + instead + expression[(character - 1 + length)..];
        var kind = Model().ResultOfAll(SalesOrders, Said(corrected)).Kind!.Value;
        Model(OrdersSaying(OfAll("asked", kind, corrected))).Check();
    }

    [Fact]
    public void WhereIsNoFunctionAndTakesTheMembersBeforeIt()
    {
        // It was never a function: it is what is done with entities, written after them.
        var refused = Assert.Throws<ExpressionException>(Model(OrdersWith(Some("asked", "where(is-open)"))).Check).Diagnostic;

        Assert.Equal(ExpressionDiagnosticCode.ImplicitMembers, refused.Code);
        Assert.Equal(
            OfAsked + "where(is-open) does not say which members it is of. The members at hand are written out, as in " +
            "members().where(is-open). (At character 1.)",
            refused.Message);
        Assert.Equal((0, 14, "members().where(is-open)"), (refused.At, refused.Length, refused.Suggestion));
    }

    [Fact]
    public void InWhatIsSaidOfOneEntityAnAggregateStartsFromAFieldThatLeadsToMany()
    {
        var counted = RefusedOfOne("count()", ValueKind.Integer);
        Assert.Equal(ExpressionDiagnosticCode.ImplicitMembers, counted.Code);
        Assert.Equal(
            OfAskedOfOne + "count() does not say which entities it is of. What stands here is about one entity of population " +
            "'customers', so they are the entities a field of it leads to, as in orders.count(). (At character 1.)",
            counted.Message);
        Assert.Null(counted.Suggestion);

        // Between the brackets of an operation too: what is added up there is of one entity.
        var between = RefusedOfAll("members().where(greater-than(sum(amount), 5)).count()", ValueKind.Integer);
        Assert.Equal(
            OfAsked + "sum(amount) does not say which entities it is of. What stands here is about one entity of population " +
            "'sales-orders', so they are the entities a field of it leads to. (At character 30.)",
            between.Message);
    }

    [Fact]
    public void AFunctionThatMakesOneOfManyStaysForAListOrAMap()
    {
        var model = Model();

        // The amounts of one order are a list, and their sum is a number for the order, as it always was.
        var listed = model.ResultOf(SalesOrders, Said("sum(amounts)"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (listed.Kind, listed.Level));
        Assert.Equal(ValueKind.Integer, model.ResultOf(SalesOrders, Said("count(amounts)")).Kind);

        // What the lists of all the members come to is each member's list made one of, and then the members.
        var all = model.ResultOfAll(SalesOrders, Said("members().sum(sum(amounts))"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Set), (all.Kind, all.Level));
    }

    [Fact]
    public void TheSpellingFromBeforeIsNotReadAlsoWhereItStandsBesideTheOneThatStays()
    {
        // One total says whose members it is of and the other does not: the one that does not is told, and nothing
        // is read as it was before a total said so.
        var mixed = Assert.Throws<ExpressionException>(
            Model(OrdersSaying(OfAll("mixed", ValueKind.Number, "divide(members().where(is-open).sum(amount), count())"))).Check).Diagnostic;
        Assert.Equal((ExpressionDiagnosticCode.ImplicitMembers, 45, "members().count()"), (mixed.Code, mixed.At, mixed.Suggestion));
        Assert.Throws<ExpressionException>(() => Model().ResultOfAll(SalesOrders, Said("count()")));
    }

    // A field that leads to many by an expression

    [Fact]
    public void AFieldLeadsToManyByAnExpressionThatTakesAllOrSomeOfWhatAnotherSuchFieldLeadsTo()
    {
        // The open orders of a customer, said by the subset the sales orders say of themselves and by a condition, the
        // overdue ones among the open ones, said from the field before, and every order again under another name.
        var customers = CustomersLeading(
            [
                Led("open-orders", "orders.open-orders"),
                Led("overdue-orders", "orders.where(is-overdue)"),
                Led("overdue-open-orders", "open-orders.where(is-overdue)"),
                Led("every-order", "orders"),
            ],
            Worked("open-spend-by-name", ValueKind.Number, "open-orders.total-amount"),
            Worked("overdue-open-count", ValueKind.Integer, "overdue-open-orders.count()"),
            Worked("open-rate-by-name", ValueKind.Number, "open-orders.open-rate"),
            Worked("has-overdue", ValueKind.Boolean, "greater-than(overdue-orders.open-orders.count(), 0)"));
        var model = Model(customers: customers);
        model.Check();

        // The way through the field is the way through what works it out: the same thing for each customer.
        var named = model.ResultOf(customers, Said("open-orders.total-amount"));
        var direct = model.ResultOf(customers, Said("orders.open-orders.total-amount"));
        Assert.Equal((ValueKind.Number, ExpressionLevel.Member), (named.Kind, named.Level));
        Assert.Equal((direct.Kind, direct.Level), (named.Kind, named.Level));

        // It gives many entities for each one, of which more is taken, and which are made one of for all the customers.
        var fewer = model.ResultOf(customers, Said("open-orders.where(is-overdue)"));
        Assert.Equal(("sales-orders", ExpressionLevel.Member), (fewer.Population, fewer.Level));
        var total = model.ResultOfAll(customers, Said("members().sum(open-orders.count())"));
        Assert.Equal((ValueKind.Integer, ExpressionLevel.Set), (total.Kind, total.Level));
    }

    [Fact]
    public void AFieldThatLeadsToManyHasOneSourceARelationFieldThatLeadsBackOrAnExpression()
    {
        static string Refusal(EntityPopulationField field) =>
            Assert.Throws<ArgumentException>(Model(customers: CustomersLeading([field])).Check).Message;
        const string oneSource =
            " of entity 'customer' must say where the entities it leads to come from: either the relation field that leads " +
            "back to it or an expression, and not both.";

        Assert.Equal(
            "Field 'both'" + oneSource,
            Refusal(new() { Id = "both", Target = "sales-orders", Relation = "customer", Expression = Said("orders.open-orders") }));
        Assert.Equal("Field 'neither'" + oneSource, Refusal(new() { Id = "neither", Target = "sales-orders" }));

        // A field as it is written has no filter. One that a definition still states, as a field that led to some of
        // the entities was written before, is told as it is read, with what to write in its place: the field that
        // leads to all of them, and the condition taken of it.
        const string filtered =
            """
            {"singularId":"customer","pluralId":"customers","keyFields":["customer-number"],
             "entityAttributeFields":[{"id":"customer-number","kind":"text"}],
             "entityPopulationFields":[
              {"id":"orders","target":"sales-orders","relation":"customer"},
              {"id":"open-orders","target":"sales-orders","relation":"customer","filter":"equals(status, \"open\")"}]}
            """;
        Assert.Equal(
            "Field 'open-orders' of population 'customers' has a filter, which a field that leads to many no longer takes: it says " +
            "which entities it leads to by an expression that takes some of what another field leads to. In place of its " +
            "relation and its filter, give it the expression orders.where(equals(status, \"open\")): field 'orders' leads to all " +
            "the entities that lead back by 'customer'.",
            Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(filtered)).Message);

        // Where no field leads to all of them, one is to be added, and the filter as a tree is told as it is written.
        const string alone =
            """
            {"singularId":"customer","pluralId":"customers","keyFields":["customer-number"],
             "entityAttributeFields":[{"id":"customer-number","kind":"text"}],
             "entityPopulationFields":[
              {"id":"open-orders","target":"sales-orders","relation":"customer",
               "filter":{"piece":"field","path":["is-open"]}}]}
            """;
        Assert.Equal(
            "Field 'open-orders' of population 'customers' has a filter, which a field that leads to many no longer takes: it says " +
            "which entities it leads to by an expression that takes some of what another field leads to. Give the population a " +
            "field that leads to all the entities of 'sales-orders' that lead back by 'customer', with no filter, and give this " +
            "one, in place of its relation and its filter, an expression that takes some of those: the ID of that field, and " +
            "then .where(is-open).",
            Assert.Throws<ArgumentException>(() => SemanticDocument.ReadPopulation(alone)).Message);

        // Written that way, both hold: the condition is what a formula takes of the customer's orders.
        Model(customers: CustomersLeading([Led("open-orders", "orders.where(is-open)")])).Check();
    }

    [Fact]
    public void WhatTheExpressionOfAFieldThatLeadsToManyGivesIsManyEntitiesOfThePopulationTheFieldNames()
    {
        static string Refusal(EntityPopulationField field) =>
            Assert.Throws<ArgumentException>(Model(customers: CustomersLeading([field])).Check).Message;

        // The orders of a customer are no tickets, and a number is no orders.
        Assert.Equal(
            "Field 'theirs' of entity 'customer' leads to many entities of population 'tickets' for each one, and its expression " +
            "gives entities of population 'sales-orders' for each member.",
            Refusal(Led("theirs", "orders.open-orders", target: "tickets")));
        Assert.Equal(
            "Field 'counted' of entity 'customer' leads to many entities of population 'sales-orders' for each one, and its " +
            "expression gives Integer for each member.",
            Refusal(Led("counted", "orders.count()")));
        Assert.Equal(
            "Field 'spent' of entity 'customer' leads to many entities of population 'sales-orders' for each one, and its " +
            "expression gives Number for each member.",
            Refusal(Led("spent", "orders.total-amount")));
        Assert.Equal(
            "Field 'nowhere' of entity 'customer' leads to population 'invoices', which the model does not have.",
            Refusal(Led("nowhere", "orders", target: "invoices")));

        // What is refused inside it says where, as in any expression, and whose expression it is.
        var condition = Assert.Throws<ExpressionException>(Model(customers: CustomersLeading([Led("some", "orders.where(amount)")])).Check).Diagnostic;
        Assert.Equal(
            (ExpressionDiagnosticCode.InvalidOperation, 13, "field 'some' of entity 'customer'"),
            (condition.Code, condition.At, condition.Reference));
        var members = Assert.Throws<ExpressionException>(Model(customers: CustomersLeading([Led("all", "members()", target: "customers")])).Check).Diagnostic;
        Assert.Equal(ExpressionDiagnosticCode.MembersOutOfPlace, members.Code);
    }

    [Fact]
    public void AFieldThatLeadsToManyStartsFromAFieldOfItsOwnEntityThatLeadsToMany()
    {
        // The open orders of the customer of an order are reached by way of one entity first. As a value for each
        // order they are read, as they were. As a field that leads to many they are not taken yet.
        var siblings = SalesOrders with
        {
            EntityPopulationFields = [Led("siblings", "customer.orders.where(is-open)")],
        };

        var refused = Assert.Throws<ExpressionException>(Model(siblings).Check).Diagnostic;

        Assert.Equal(ExpressionDiagnosticCode.UnsupportedShape, refused.Code);
        Assert.Equal(
            "Field 'siblings' of entity 'sales-order' reaches the entities it leads to by way of field 'customer', which leads " +
            "to one entity first. A field that leads to many starts from a field of its own entity that leads to many, for " +
            "now. (At character 1.)",
            refused.Message);
        Assert.Equal((0, 8, "field 'siblings' of entity 'sales-order'"), (refused.At, refused.Length, refused.Reference));
        Assert.Null(refused.Suggestion);
        Assert.Equal(ValueKind.Integer, Model().ResultOf(SalesOrders, Said("customer.orders.where(is-open).count()")).Kind);
    }

    [Fact]
    public void NothingIsWorkedOutFromItselfByWayOfAFieldThatLeadsToMany()
    {
        static string Refusal(Population customers) => Assert.Throws<ArgumentException>(Model(customers: customers).Check).Message;

        // A field taken of itself, and two taken of each other.
        Assert.Equal(
            "Nothing can be worked out from itself: field 'own' of entity 'customer', which reads field 'own' of entity 'customer'.",
            Refusal(CustomersLeading([Led("own", "own.where(is-overdue)")])));
        Assert.Equal(
            "Nothing can be worked out from itself: field 'one' of entity 'customer', which reads field 'other' of entity " +
            "'customer', which reads field 'one' of entity 'customer'.",
            Refusal(CustomersLeading([Led("one", "other"), Led("other", "one.where(is-overdue)")])));

        // The key orders of a customer are those of customers who have a key order: their number decides which they are.
        Assert.Equal(
            "Nothing can be worked out from itself: field 'key-count' of entity 'customer', which reads field 'key-orders' of " +
            "entity 'customer', which reads field 'key-count' of entity 'customer'.",
            Refusal(CustomersLeading(
                [Led("key-orders", "orders.where(greater-than(customer.key-count, 0))")],
                Worked("key-count", ValueKind.Integer, "key-orders.count()"))));

        // Counting every order of the customer in the condition is no circle: that field is worked out from nothing.
        Model(customers: CustomersLeading(
            [Led("key-orders", "orders.where(greater-than(customer.order-count, 0))")],
            Worked("order-count", ValueKind.Integer, "orders.count()"),
            Worked("key-count", ValueKind.Integer, "key-orders.count()"))).Check();
    }

    // Subsets

    [Fact]
    public void ASubsetIsSomeOfTheMembersOfItsOwnPopulation()
    {
        static string Refusal(Population orders) => Assert.Throws<ArgumentException>(Model(orders).Check).Message;

        // What it gives is many entities of the population, taken of the members at hand.
        Assert.Equal(
            "Field 'counted' of population 'sales-orders' is some of its members, and its expression gives Integer for all the " +
            "members together. A subset starts from the members at hand, as members().where(...) does.",
            Refusal(OrdersWith(Some("counted", "members().count()"))));
        Assert.Equal(
            "Field 'named' of population 'sales-orders' is some of its members, and its expression gives Integer for all the " +
            "members together. A subset starts from the members at hand, as members().where(...) does.",
            Refusal(OrdersWith(Some("named", "order-count"))));

        // It holds entities of its own population, for now.
        Assert.Equal(
            "Field 'theirs' of population 'sales-orders' holds entities of population 'customers'. A subset is some of the " +
            "members of its own population, for now.",
            Refusal(OrdersWith(Some("theirs", "members()", target: "customers"))));
        Assert.Equal(
            "'Sales Orders' cannot be the ID of the population that field 'spaced' of population 'sales-orders' holds entities of. " +
            "An ID is 1 to 100 characters, starts with a lower-case letter or underscore, and contains only lower-case ASCII " +
            "letters, digits, underscores, and hyphens.",
            Refusal(OrdersWith(Some("spaced", "members()", target: "Sales Orders"))));

        // All of the members are some of them too, and a subset of a subset is fewer of the same.
        Model(OrdersWith(Some("every-order", "members()"), Some("open-again", "members().open-orders.open-orders"))).Check();
    }

    [Fact]
    public void ASubsetSharesItsIdsWithWhatElseThePopulationSaysOfAllItsMembersAndNotWithTheFieldsOfOne()
    {
        static string Refusal(Population orders) => Assert.Throws<ArgumentException>(Model(orders).Check).Message;

        Assert.Equal(
            "Population 'sales-orders' has more than one field with the ID 'open-count'.",
            Refusal(OrdersWith(Some("open-count", "members().where(is-open)"))));
        Assert.Equal(
            "Population 'sales-orders' has more than one field with the ID 'status'.",
            Refusal(OrdersWith(Some("status", "members().where(is-open)"))));
        Assert.Equal(
            "Population 'sales-orders' has more than one field with the ID 'open-orders'.",
            Refusal(OrdersWith(Some("open-orders", "members().where(is-overdue)"))));

        // A field of one order can go by the ID of a subset: after many entities the name is the subset, and
        // between brackets it is the field.
        var shared = OrdersWith(Some("is-overdue", "members().where(is-overdue)")) with
        {
            PopulationFieldOrder = ["is-overdue", "open-orders", "status", "order-count"],
        };
        Model(shared).Check();
        Assert.Equal("sales-orders", Model(shared).ResultOfAll(shared, Said("members().is-overdue")).Population);

        // The order the fields are shown in runs across segments, subsets, and attributes, and lists only what there is.
        Assert.Equal(
            "The field order of population 'sales-orders' lists 'closed-orders', which is no field of it.",
            Refusal(SalesOrders with { PopulationFieldOrder = ["open-orders", "closed-orders"] }));
    }

    [Fact]
    public void NothingIsWorkedOutFromItselfByWayOfASubset()
    {
        static string Refusal(Population orders, Population? customers = null) =>
            Assert.Throws<ArgumentException>(Model(orders, customers).Check).Message;

        // A subset that is taken of itself, and two that are taken of each other.
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'own' of {OfOrders}, which reads field 'own' of {OfOrders}.",
            Refusal(OrdersWith(Some("own", "members().own.where(is-open)"))));
        Assert.Equal(
            $"Nothing can be worked out from itself: field 'one' of {OfOrders}, which reads field 'other' of {OfOrders}, which " +
            $"reads field 'one' of {OfOrders}.",
            Refusal(OrdersWith(Some("one", "members().other"), Some("other", "members().one.where(is-open)"))));

        // A subset whose condition reads a field that is worked out from the subset: the large orders are those above
        // the average of the large orders of their customer.
        var large = OrdersWith(Some("large-orders", "members().where(is-large)")) with
        {
            EntityAttributeFields =
            [
                .. SalesOrders.EntityAttributeFields,
                Worked("is-large", ValueKind.Boolean, "greater-than(amount, customer.orders.large-orders.average-amount)"),
            ],
        };
        Assert.Equal(
            "Nothing can be worked out from itself: field 'is-large' of entity 'sales-order', which reads field 'large-orders' of " +
            $"{OfOrders}, which reads field 'is-large' of entity 'sales-order'.",
            Refusal(large));

        // An attribute that reads a subset that reads the attribute, by way of what a customer has of its orders.
        var busy = OrdersWith(Some("of-busy-customers", "members().where(greater-than(customer.busy-count, 3))"));
        var counting = CustomersWith(Worked("busy-count", ValueKind.Integer, "orders.of-busy-customers.count()"));
        Assert.Equal(
            "Nothing can be worked out from itself: field 'busy-count' of entity 'customer', which reads field 'of-busy-customers' " +
            $"of {OfOrders}, which reads field 'busy-count' of entity 'customer'.",
            Refusal(busy, counting));

        // Reading the same subset twice, or a subset and what it is taken of, is no circle.
        Model(OrdersSaying(OfAll("share-open", ValueKind.Number, "divide(members().open-orders.count(), members().open-orders.overdue-open-orders.count())"))).Check();
    }

    // A condition that is given another ID

    [Fact]
    public void AConditionThatIsGivenAnotherIdIsNotFoundByTheOldOneAndNothingElseIsTakenForIt()
    {
        // A field of one entity as it is, under an ID and with an expression that may be others.
        static EntityAttributeField As(EntityAttributeField field, string? id = null, Expression? said = null) =>
            new() { Id = id ?? field.Id, Kind = field.Kind, Forms = field.Forms, Expression = said ?? field.Expression };

        // The field by which an order is open goes by another ID.
        static Population Renamed(Population orders) => orders with
        {
            EntityAttributeFields = [.. orders.EntityAttributeFields.Select(field => field.Id == "is-open" ? As(field, id: "is-unsettled") : field)],
        };

        // What still says the old ID, said with the new one: the fields of an order, what the orders say of all of
        // them, and their subsets, or all but the subsets.
        static Expression Follows(Expression said) => Said(ExpressionText.Write(said).Replace("is-open", "is-unsettled"));
        static Population Following(Population orders, bool subsets = true) => orders with
        {
            EntityAttributeFields = [.. orders.EntityAttributeFields.Select(field => field.Expression is { } said ? As(field, said: Follows(said)) : field)],
            PopulationSubsetFields = subsets
                ? [.. orders.PopulationSubsetFields.Select(field => Some(field.Id, ExpressionText.Write(Follows(field.Expression))))]
                : orders.PopulationSubsetFields,
            PopulationAttributeFields = [.. orders.PopulationAttributeFields.Select(field => OfAll(field.Id, field.Kind, ExpressionText.Write(Follows(field.Expression!))))],
        };
        var followed = Customers with
        {
            EntityAttributeFields = [.. Customers.EntityAttributeFields.Select(field => field.Id == "has-open" ? As(field, said: Follows(field.Expression!)) : field)],
        };
        static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

        // A field of a customer still says the old ID between the brackets of what it does with its orders. A customer
        // has a field 'is-open' of its own, a number, which is never taken for the one an order had: a name between
        // the brackets is a field of an order.
        Assert.Equal(
            "The expression of field 'has-open' of entity 'customer' cannot be read. The path 'is-open' cannot be followed: " +
            "entity 'sales-order' has no field 'is-open'.",
            Refusal(Model(Following(Renamed(SalesOrders)))));

        // The subset that takes the open ones still says it, and is told: it is not read as taking anything else, and
        // nothing that is made of the open orders is worked out from other orders in the meantime.
        Assert.Equal(
            "The expression of field 'open-orders' of population 'sales-orders' cannot be read. The path 'is-open' cannot be " +
            "followed: entity 'sales-order' has no field 'is-open'.",
            Refusal(Model(Following(Renamed(SalesOrders), subsets: false), followed)));

        // Said by the new ID everywhere, everything holds, and gives what it gave.
        var orders = Following(Renamed(SalesOrders));
        var model = Model(orders, followed);
        model.Check();
        var count = model.ResultOf(followed, Said("orders.open-orders.count()"));
        Assert.Equal((ValueKind.Integer, ExpressionLevel.Member), (count.Kind, count.Level));
        Assert.Equal("sales-orders", model.ResultOfAll(orders, Said("members().where(is-unsettled)")).Population);
    }
}
