using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>An expression as a line of text: what is written, what is read, and what is refused.</summary>
public sealed class ExpressionTextTests
{
    private static FieldExpression Field(params string[] path) => new() { Path = path };

    private static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    private static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    private static OperationExpression Do(Expression with, string operation, params Expression[] arguments) =>
        new() { Receiver = with, Operation = operation, Arguments = arguments };

    private static FieldExpression Said(Expression of, params string[] path) => new() { Receiver = of, Path = path };

    private static readonly MembersExpression Members = new();

    /// <summary>
    /// A tree in one line that tells every piece and its kind apart, to compare what was read.
    /// What gives many entities stands before a dot, as it is written.
    /// </summary>
    private static string Shape(Expression expression) => expression switch
    {
        FieldExpression { Receiver: { } of } field => $"{Shape(of)}.field[{string.Join('/', field.Path)}]",
        FieldExpression field => $"field[{string.Join('/', field.Path)}]",
        ValueExpression value => $"{value.Kind}[{value.Text}]",
        FunctionExpression function => $"{function.Function}<{string.Join(' ', function.Arguments.Select(Shape))}>",
        MembersExpression => "members",
        OperationExpression done => $"{Shape(done.Receiver)}.{done.Operation}<{string.Join(' ', done.Arguments.Select(Shape))}>",
        _ => "?",
    };

    [Fact]
    public void AFunctionIsWrittenWithWhatItIsAppliedToInBrackets()
    {
        var expression = Apply(
            "and",
            Apply("equals", Field("status"), Value(ValueKind.Text, "open")),
            Apply("greater-than", Apply("sum", Apply("sum", Field("matrix"))), Value(ValueKind.Integer, "1000")),
            Apply("less-than", Field("customer", "signed-up"), Value(ValueKind.Date, "2026-03-01")));

        Assert.Equal(
            "and(equals(status, \"open\"), greater-than(sum(sum(matrix)), 1000), less-than(customer.signed-up, 2026-03-01))",
            ExpressionText.Write(expression));
    }

    [Theory]
    [InlineData("status", "field[status]")]
    [InlineData("customer.country", "field[customer/country]")]
    [InlineData("order-line_2.net-amount", "field[order-line_2/net-amount]")]
    [InlineData("count()", "count<>")]
    [InlineData("\"open\"", "Text[open]")]
    [InlineData("\"\"", "Text[]")]
    [InlineData("\"sum(a, b)\"", "Text[sum(a, b)]")]
    [InlineData("42", "Integer[42]")]
    [InlineData("-5", "Integer[-5]")]
    [InlineData("1234.5", "Number[1234.5]")]
    [InlineData("-0.25", "Number[-0.25]")]
    [InlineData("true", "Boolean[true]")]
    [InlineData("false", "Boolean[false]")]
    [InlineData("2026-03-01", "Date[2026-03-01]")]
    [InlineData("2026-03-01T14:30:00", "DateTime[2026-03-01T14:30:00]")]
    [InlineData("not(equals(active, true))", "not<equals<field[active] Boolean[true]>>")]
    [InlineData("  sum (\n  amount )  ", "sum<field[amount]>")]
    [InlineData("members()", "members")]
    [InlineData("members().count()", "members.count<>")]
    [InlineData("members().where(is-open)", "members.where<field[is-open]>")]
    [InlineData("members().open-orders", "members.field[open-orders]")]
    [InlineData("members().open-orders.total-amount", "members.field[open-orders/total-amount]")]
    [InlineData("members().sum(orders.total-amount)", "members.sum<field[orders/total-amount]>")]
    [InlineData("orders.count()", "field[orders].count<>")]
    [InlineData("orders.where(is-open).sum(amount)", "field[orders].where<field[is-open]>.sum<field[amount]>")]
    [InlineData("orders.open-orders.where(is-overdue).count()", "field[orders/open-orders].where<field[is-overdue]>.count<>")]
    [InlineData("orders.where(is-open).total-amount", "field[orders].where<field[is-open]>.field[total-amount]")]
    [InlineData("customer.orders.where(equals(status, \"open\")).count()", "field[customer/orders].where<equals<field[status] Text[open]>>.count<>")]
    [InlineData(
        "divide(members().where(is-open).count(), members().count())",
        "divide<members.where<field[is-open]>.count<> members.count<>>")]
    [InlineData("members ( ) .count ( )", "members.count<>")]
    public void WhatIsReadIsWrittenBackTheSame(string text, string shape)
    {
        var read = ExpressionText.Read(text);

        Assert.Equal(shape, Shape(read));
        Assert.Equal(Shape(read), Shape(ExpressionText.Read(ExpressionText.Write(read))));
    }

    [Fact]
    public void WhatIsDoneWithManyEntitiesIsWrittenAfterThemWithADot()
    {
        var openOrders = Do(Field("orders", "open-orders"), "where", Field("is-overdue"));

        Assert.Equal("members()", ExpressionText.Write(Members));
        Assert.Equal("members().where(is-open).count()", ExpressionText.Write(Do(Do(Members, "where", Field("is-open")), "count")));
        Assert.Equal("orders.open-orders.where(is-overdue).sum(amount)", ExpressionText.Write(Do(openOrders, "sum", Field("amount"))));
        Assert.Equal("members().open-orders.total-amount", ExpressionText.Write(Said(Members, "open-orders", "total-amount")));
        Assert.Equal("orders.open-orders.where(is-overdue).total-amount", ExpressionText.Write(Said(openOrders, "total-amount")));
        Assert.Equal(
            "divide(members().sum(orders.total-amount), members().count())",
            ExpressionText.Write(Apply("divide", Do(Members, "sum", Field("orders", "total-amount")), Do(Members, "count"))));
    }

    [Fact]
    public void ANameWithBracketsAfterADotIsAnOperationAndOneWithoutIsAField()
    {
        // The same name is the operation with brackets, and something the population says of its members without.
        Assert.Equal("field[orders].count<>", Shape(ExpressionText.Read("orders.count()")));
        Assert.Equal("field[orders/count]", Shape(ExpressionText.Read("orders.count")));

        // A field can go by the name the members at hand are written with: the brackets tell the two apart.
        Assert.Equal("field[members].count<>", Shape(ExpressionText.Read("members.count()")));
        Assert.Equal("members.count<>", Shape(ExpressionText.Read("members().count()")));

        // Reading asks nothing of the names: whether there is such an operation, and whether what stands before it
        // gives many entities, is for the model to tell.
        Assert.Equal("field[customer].total<field[amount]>", Shape(ExpressionText.Read("customer.total(amount)")));
        Assert.Equal("count<field[tags]>.where<field[long]>", Shape(ExpressionText.Read("count(tags).where(long)")));
        Assert.Equal("Number[1.5].count<>", Shape(ExpressionText.Read("1.5.count()")));
        Assert.Equal("Text[a].count<>", Shape(ExpressionText.Read("\"a\".count()")));
        Assert.Equal("sum<field[amount]>.field[share]", Shape(ExpressionText.Read("sum(amount).share")));
    }

    [Fact]
    public void ALineMayBreakBeforeADotAndAWayOfFieldsStaysOneField()
    {
        const string text =
            """
            members()
              .open-orders
              .where(is-overdue)
              .count()
            """;

        var read = ExpressionText.Read(text);

        Assert.Equal("members.field[open-orders].where<field[is-overdue]>.count<>", Shape(read));
        Assert.Equal("members().open-orders.where(is-overdue).count()", ExpressionText.Write(read));

        // However a way is spaced, it is one field with every step, as it is written back.
        Assert.Equal("field[orders/open-orders/total-amount]", Shape(ExpressionText.Read("orders\n  .open-orders\n  .total-amount")));
        Assert.Equal("members.field[open-orders/total-amount]", Shape(ExpressionText.Read("members() .open-orders .total-amount")));
        Assert.Equal("field[customer/country]", Shape(ExpressionText.Read("customer .country")));
    }

    [Fact]
    public void EveryPieceSaysWhereInTheTextItWasRead()
    {
        const string text = "divide(members().where(is-open).count(), orders.open-orders.total-amount)";
        string At(Expression piece) => text.Substring(piece.At!.Value.Start, piece.At!.Value.Length);

        var divide = Assert.IsType<FunctionExpression>(ExpressionText.Read(text));
        var count = Assert.IsType<OperationExpression>(divide.Arguments[0]);
        var where = Assert.IsType<OperationExpression>(count.Receiver);
        var total = Assert.IsType<FieldExpression>(divide.Arguments[1]);

        // An operation is where its name and its brackets are: what stands before it is a piece of its own.
        Assert.Equal(text, At(divide));
        Assert.Equal("count()", At(count));
        Assert.Equal("where(is-open)", At(where));
        Assert.Equal("members()", At(where.Receiver));
        Assert.Equal("is-open", At(where.Arguments[0]));
        Assert.Equal("orders.open-orders.total-amount", At(total));

        // So is a field that is read off many entities: it is the way after the dot.
        const string off = "members().where(is-open).total-amount";
        var said = Assert.IsType<FieldExpression>(ExpressionText.Read(off));
        Assert.Equal("total-amount", off.Substring(said.At!.Value.Start, said.At!.Value.Length));
        Assert.Equal((0, 9), (((OperationExpression)said.Receiver!).Receiver.At!.Value.Start, ((OperationExpression)said.Receiver!).Receiver.At!.Value.Length));

        // The place is no part of what is said: it is where the text was, and what is written back has none.
        Assert.Equal(ExpressionText.Write(divide), ExpressionText.Write(ExpressionText.Read(ExpressionText.Write(divide))));
    }

    [Fact]
    public void APieceOfAnExpressionThatWasNotReadFromTextIsWhereItIsWritten()
    {
        var isOpen = Field("is-open");
        var where = Do(Field("orders"), "where", isOpen);
        var amount = Said(where, "amount");
        var whole = Apply("greater-than", amount, Value(ValueKind.Integer, "100"));

        var text = ExpressionText.Write(whole);
        string At(Expression piece)
        {
            var place = ExpressionText.Locate(whole, piece)!.Value;
            return text.Substring(place.Start, place.Length);
        }

        Assert.Equal("greater-than(orders.where(is-open).amount, 100)", text);
        Assert.Equal(text, At(whole));
        Assert.Equal("amount", At(amount));
        Assert.Equal("where(is-open)", At(where));
        Assert.Equal("orders", At(where.Receiver));
        Assert.Equal("is-open", At(isOpen));

        // A piece of another expression is nowhere in this one, and one that was read says where it was read.
        Assert.Null(ExpressionText.Locate(whole, Field("is-open")));
        var read = ExpressionText.Read("  orders.count()");
        Assert.Equal(new ExpressionSpan(9, 7), ExpressionText.Locate(read, read));
    }

    [Fact]
    public void ATextKeepsItsQuotesAndBackslashes()
    {
        var value = Value(ValueKind.Text, "say \"hi\" \\ bye");

        var text = ExpressionText.Write(Apply("equals", Field("note"), value));

        Assert.Equal("equals(note, \"say \\\"hi\\\" \\\\ bye\")", text);
        Assert.Equal("equals<field[note] Text[say \"hi\" \\ bye]>", Shape(ExpressionText.Read(text)));
    }

    [Fact]
    public void ANumberWithoutAFractionIsWrittenSoThatItReadsBackAsANumber()
    {
        var text = ExpressionText.Write(Value(ValueKind.Number, "100"));

        Assert.Equal("100.0", text);
        Assert.Equal("Number[100.0]", Shape(ExpressionText.Read(text)));
    }

    [Fact]
    public void AHyphenIsPartOfAnIdAndNeverASign()
    {
        Assert.Equal("field[gross-net]", Shape(ExpressionText.Read("gross-net")));
    }

    [Theory]
    [InlineData("", "A field, a value or a function is missing at the end. (At character 1.)")]
    [InlineData("sum(amount", "A closing bracket is missing at the end. (At character 11.)")]
    [InlineData("sum(amount))", "The expression ends before that, and more follows. (At character 12.)")]
    [InlineData("status open", "The expression ends before that, and more follows. (At character 8.)")]
    [InlineData("equals(status \"open\")", "A comma or a closing bracket is expected where '\"' is. (At character 15.)")]
    [InlineData("equals(status, )", "A field, a value or a function is expected where ')' is. (At character 16.)")]
    [InlineData("equals(status, \"open)", "The text that starts there has no closing double quote. (At character 16.)")]
    [InlineData("equals(status, \"a\\n\")", "Inside a text a backslash stands before a double quote or another backslash, and nothing else. (At character 18.)")]
    [InlineData("Status", "'Status' cannot be the ID of a field. A text is written between double quotes. (At character 1.)")]
    [InlineData("customer..country", "'customer..country' is no way to a field: a step is missing beside a dot. (At character 1.)")]
    [InlineData("Sum(amount)", "'Sum' cannot be the ID of a function. (At character 1.)")]
    [InlineData("members(1)", "The members at hand are written members(), with nothing between the brackets. (At character 1.)")]
    [InlineData("members().", "A field or an operation is missing after the dot. (At character 11.)")]
    [InlineData("members(). count()", "A field or an operation is missing after the dot. (At character 11.)")]
    [InlineData(".count()", "What gives many entities is missing before the dot, such as members() or a field that leads to many. (At character 1.)")]
    [InlineData("orders.(amount)", "The name of an operation is missing between the dot and the bracket. (At character 8.)")]
    [InlineData("members()..count()", "A step is missing between two dots. (At character 11.)")]
    [InlineData("orders.Where(is-open)", "'Where' cannot be the ID of an operation. (At character 8.)")]
    [InlineData("members().Open.count()", "'Open' cannot be the ID of a field. A text is written between double quotes. (At character 11.)")]
    [InlineData("members().where(is-open", "A closing bracket is missing at the end. (At character 24.)")]
    [InlineData("members().where(is-open).count() total", "The expression ends before that, and more follows. (At character 34.)")]
    [InlineData("a + b", "The expression ends before that, and more follows. (At character 3.)")]
    [InlineData("amount > 5", "The expression ends before that, and more follows. (At character 8.)")]
    public void WhatIsNoExpressionIsRefusedWithWhereItStopsBeingOne(string text, string why)
    {
        var refusal = Assert.Throws<ExpressionException>(() => ExpressionText.Read(text));

        Assert.Equal($"'{text}' is not an expression. {why}", refusal.Message);

        // The place the message ends with is told apart from it too, counted from nothing.
        Assert.Equal(ExpressionDiagnosticCode.NotAnExpression, refusal.Diagnostic.Code);
        Assert.EndsWith($"(At character {refusal.Diagnostic.At + 1}.)", refusal.Message);
        Assert.Null(refusal.Diagnostic.Suggestion);
    }

    [Theory]
    [InlineData("12abc")]
    [InlineData("2026-13-01")]
    [InlineData("1.2.3")]
    public void WhatStartsAsAValueAndIsNoneIsRefusedWithHowValuesAreWritten(string text)
    {
        var refusal = Assert.Throws<ExpressionException>(() => ExpressionText.Read(text));

        Assert.Equal(
            $"'{text}' is not an expression. '{text}' is no value. Write an integer such as 42, a number such as 1234.5, " +
            "a date such as 2026-03-01, or a date with a time such as 2026-03-01T14:30:00, and a text between double quotes. " +
            "(At character 1.)",
            refusal.Message);
    }

    [Fact]
    public void ATreeThatCannotBeWrittenIsRefused()
    {
        Assert.Equal(
            "A field of an expression names no field.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Field())).Message);
        Assert.Equal(
            "'true' cannot be written as a field of an expression.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Field("true"))).Message);
        Assert.Equal(
            "'Order Total' cannot be written as a field of an expression.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Field("Order Total"))).Message);
        Assert.Equal(
            "'soon' cannot be written as a value of kind Date in an expression.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Value(ValueKind.Date, "soon"))).Message);
        Assert.Equal(
            "'{}' cannot be written as a value of kind JSON in an expression.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Value(ValueKind.JSON, "{}"))).Message);
        Assert.Equal(
            "'sum of' cannot be written as a function of an expression.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Apply("sum of"))).Message);
        Assert.Equal(
            "'Count' cannot be written as an operation of an expression.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Do(Members, "Count"))).Message);

        // A way that goes on from a field is one field: written as two it would read back as another tree.
        Assert.Equal(
            "A field that is read off another field cannot be written: a way of fields is one field, with every step in its path.",
            Assert.Throws<ArgumentException>(() => ExpressionText.Write(Said(Field("orders"), "total-amount"))).Message);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void AnIdIsNeverTrueOrFalseWhichAnExpressionReadsAsValues(string id)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckId("an entity", id));

        Assert.Equal($"'{id}' cannot be the ID of an entity, because an expression reads true and false as values.", refusal.Message);
    }
}
