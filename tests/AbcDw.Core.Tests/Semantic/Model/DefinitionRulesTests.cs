using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>What every definition of the semantic layer must be called: its ID, its name, and its description.</summary>
public sealed class DefinitionRulesTests
{
    private const string Of = "population 'sales_orders'";

    // The ID

    [Theory]
    [InlineData("sales_order")]
    [InlineData("a")]
    [InlineData("_internal")]
    [InlineData("line_2")]
    [InlineData("sales-order")]
    [InlineData("sales-order_line-2")]
    public void AnIdOfLowerCaseLettersDigitsUnderscoresAndHyphensIsTaken(string id)
    {
        DefinitionRules.CheckId("a population", id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sales_Order")]
    [InlineData("SALES")]
    [InlineData("-sales")]
    [InlineData("1st_order")]
    [InlineData("sales order")]
    [InlineData("sales.order")]
    [InlineData("sales\n")]
    public void AnIdThatBreaksTheRulesIsRefused(string id)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckId("a population", id));

        Assert.Contains($"'{id}' cannot be the ID of a population", refusal.Message);
        Assert.Contains("lower-case", refusal.Message);
    }

    [Fact]
    public void TheLongestIdHasAHundredCharacters()
    {
        DefinitionRules.CheckId("a population", new string('a', 100));

        Assert.Equal(100, DefinitionRules.MaxIdLength);
        Assert.Throws<ArgumentException>(() => DefinitionRules.CheckId("a population", new string('a', 101)));
    }

    // The name

    [Fact]
    public void ANameAndADescriptionCanBeLeftOut()
    {
        DefinitionRules.CheckName(Of, null);
        DefinitionRules.CheckDescription(Of, null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ANameThatSaysNothingIsRefused(string name)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckName(Of, name));

        Assert.Equal("The name of population 'sales_orders' says nothing. Leave it out instead.", refusal.Message);
    }

    [Fact]
    public void ANameHasAtMostTwoHundredCharacters()
    {
        DefinitionRules.CheckName(Of, new string('n', 200));

        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckName(Of, new string('n', 201)));

        Assert.Equal("The name of population 'sales_orders' has 201 characters. The most allowed is 200.", refusal.Message);
    }

    [Theory]
    [InlineData("Sales\nOrder")]
    [InlineData("Sales\r\nOrder")]
    [InlineData("Sales\tOrder")]
    [InlineData("Sales Order\0")]
    public void ANameIsOnOneLine(string name)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckName(Of, name));

        Assert.Contains("A name is on one line.", refusal.Message);
    }

    // The description

    [Theory]
    [InlineData("")]
    [InlineData(" \n ")]
    public void ADescriptionThatSaysNothingIsRefused(string description)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckDescription(Of, description));

        Assert.Equal("The description of population 'sales_orders' says nothing. Leave it out instead.", refusal.Message);
    }

    [Fact]
    public void ADescriptionHasAtMostTwoThousandCharactersAndKeepsItsLineBreaks()
    {
        DefinitionRules.CheckDescription(Of, "An order a customer placed.\nOne for each order number.");
        DefinitionRules.CheckDescription(Of, new string('d', 2000));

        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckDescription(Of, new string('d', 2001)));

        Assert.Equal(
            "The description of population 'sales_orders' has 2001 characters. The most allowed is 2000.", refusal.Message);
    }

    [Fact]
    public void ADescriptionCannotHoldANullCharacter()
    {
        var refusal = Assert.Throws<ArgumentException>(() => DefinitionRules.CheckDescription(Of, "An order.\0"));

        Assert.Contains("holds a null character", refusal.Message);
    }
}
