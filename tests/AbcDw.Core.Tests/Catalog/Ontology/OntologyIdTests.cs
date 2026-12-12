using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Catalog.Ontology;

/// <summary>How the IDs of the ontology are written: a plain one, and one of a relation.</summary>
public sealed class OntologyIdTests
{
    [Theory]
    [InlineData("customer")]
    [InlineData("sales-order")]
    [InlineData("b2b-customer")]
    [InlineData("order-2026")]
    [InlineData("sales-order-requires-customer")]
    [InlineData("a")]
    public void APlainIdIsLowerCaseWordsJoinedBySingleHyphens(string id)
    {
        Assert.True(OntologyId.IsPlain(id));
        Assert.True(OntologyId.IsValid(id));
        Assert.False(OntologyId.IsOfRelation(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Customer")]
    [InlineData("sales_order")]
    [InlineData("sales order")]
    [InlineData("sales--order")]
    [InlineData("-sales")]
    [InlineData("sales-")]
    [InlineData("2nd-order")]
    [InlineData("café")]
    [InlineData("sales.order")]
    [InlineData("sales-order\n")]
    public void AnythingElseIsNoPlainId(string id)
    {
        Assert.False(OntologyId.IsPlain(id));
    }

    [Fact]
    public void NoIdIsNoPlainIdAndNoIdOfARelation()
    {
        Assert.False(OntologyId.IsPlain(null));
        Assert.False(OntologyId.IsOfRelation(null));
        Assert.False(OntologyId.IsValid(null));
    }

    [Fact]
    public void APlainIdHasAtMostSeventyTwoCharacters()
    {
        Assert.Equal(72, OntologyId.MaxPlainLength);
        Assert.True(OntologyId.IsPlain(new string('a', 72)));
        Assert.False(OntologyId.IsPlain(new string('a', 73)));
    }

    [Theory]
    [InlineData("customer--places--sales-order", "customer", "places", "sales-order")]
    [InlineData("employee--manages--employee", "employee", "manages", "employee")]
    [InlineData("sales-order--billed-by--invoice", "sales-order", "billed-by", "invoice")]
    public void TheIdOfARelationIsItsSourceWhatItSaysAndItsTargetJoinedByTwoHyphens(
        string id, string source, string predicate, string target)
    {
        Assert.True(OntologyId.IsOfRelation(id));
        Assert.True(OntologyId.IsValid(id));
        Assert.False(OntologyId.IsPlain(id));
        Assert.Equal((source, predicate, target), OntologyId.SplitRelation(id));
        Assert.Equal(id, OntologyId.OfRelation(source, predicate, target));
    }

    [Theory]
    [InlineData("customer--places")]
    [InlineData("customer--places--sales-order--again")]
    [InlineData("customer---places--sales-order")]
    [InlineData("customer--Places--sales-order")]
    [InlineData("--places--sales-order")]
    [InlineData("customer--places--")]
    [InlineData("customer----sales-order")]
    [InlineData("customer--places--sales_order")]
    public void AnythingElseIsNoIdOfARelation(string id)
    {
        Assert.False(OntologyId.IsOfRelation(id));
        Assert.Null(OntologyId.SplitRelation(id));
        Assert.False(OntologyId.IsValid(id));
    }

    // Each of the three parts is a plain ID, so each can be as long as one.
    [Fact]
    public void TheLongestIdIsOneOfARelationWithThreePartsOfTheLongestKind()
    {
        var part = new string('a', OntologyId.MaxPlainLength);
        var longest = OntologyId.OfRelation(part, part, part);

        Assert.Equal(220, OntologyId.MaxLength);
        Assert.Equal(OntologyId.MaxLength, longest.Length);
        Assert.True(OntologyId.IsOfRelation(longest));
        Assert.False(OntologyId.IsOfRelation(OntologyId.OfRelation(part + "a", part, part)));
    }

    // The parts are joined as they are: whether the result is an ID is asked afterwards.
    [Fact]
    public void JoiningPartsThatAreNoPlainIdsGivesNoIdOfARelation()
    {
        Assert.False(OntologyId.IsOfRelation(OntologyId.OfRelation("Customer", "places", "sales-order")));
        Assert.False(OntologyId.IsOfRelation(OntologyId.OfRelation("customer", "", "sales-order")));
    }
}
