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

    /// <summary>A tree in one line that tells every piece and its kind apart, to compare what was read.</summary>
    private static string Shape(Expression expression) => expression switch
    {
        FieldExpression field => $"field[{string.Join('/', field.Path)}]",
        ValueExpression value => $"{value.Kind}[{value.Text}]",
        FunctionExpression function => $"{function.Function}<{string.Join(' ', function.Arguments.Select(Shape))}>",
        _ => "?",
    };

    [Fact]
    public void AFunctionIsWrittenWithWhatItIsAppliedToInBrackets()
    {
        var expression = Apply(
            "and",
            Apply("equals", Field("status"), Value(ValueKind.Text, "open")),
            Apply("greater-than", Apply("sum", Apply("sum", Field("amounts"))), Value(ValueKind.Integer, "1000")),
            Apply("less-than", Field("customer", "signed-up"), Value(ValueKind.Date, "2026-03-01")));

        Assert.Equal(
            "and(equals(status, \"open\"), greater-than(sum(sum(amounts)), 1000), less-than(customer.signed-up, 2026-03-01))",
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
    public void WhatIsReadIsWrittenBackTheSame(string text, string shape)
    {
        var read = ExpressionText.Read(text);

        Assert.Equal(shape, Shape(read));
        Assert.Equal(Shape(read), Shape(ExpressionText.Read(ExpressionText.Write(read))));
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
    [InlineData("customer.total(amount)", "'customer.total' cannot be the ID of a function. (At character 1.)")]
    [InlineData("a + b", "The expression ends before that, and more follows. (At character 3.)")]
    [InlineData("amount > 5", "The expression ends before that, and more follows. (At character 8.)")]
    public void WhatIsNoExpressionIsRefusedWithWhereItStopsBeingOne(string text, string why)
    {
        var refusal = Assert.Throws<ArgumentException>(() => ExpressionText.Read(text));

        Assert.Equal($"'{text}' is not an expression. {why}", refusal.Message);
    }

    [Theory]
    [InlineData("12abc")]
    [InlineData("2026-13-01")]
    [InlineData("1.2.3")]
    public void WhatStartsAsAValueAndIsNoneIsRefusedWithHowValuesAreWritten(string text)
    {
        var refusal = Assert.Throws<ArgumentException>(() => ExpressionText.Read(text));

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
