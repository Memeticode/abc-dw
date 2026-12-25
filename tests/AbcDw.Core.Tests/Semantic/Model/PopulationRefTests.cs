using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>How a population is named: as the universal population of an entity, or by the ID it was defined under.</summary>
public sealed class PopulationRefTests
{
    [Fact]
    public void AReferenceNamesTheUniversalPopulationOfAnEntityOrANamedPopulation()
    {
        var universal = PopulationRef.Universal("call");
        var named = PopulationRef.Named("hot-leads");

        universal.Check();
        named.Check();

        Assert.True(universal.IsUniversal);
        Assert.False(named.IsUniversal);
        Assert.Equal(("call", null), (universal.UniversalOf, universal.Population));
        Assert.Equal((null, "hot-leads"), (named.UniversalOf, named.Population));
        Assert.Equal("the universal population of entity 'call'", universal.InWords);
        Assert.Equal("population 'hot-leads'", named.InWords);
    }

    [Fact]
    public void TwoReferencesAreTheSameWhenTheyNameTheSamePopulationTheSameWay()
    {
        Assert.Equal(PopulationRef.Universal("call"), PopulationRef.Universal("call"));
        Assert.Equal(PopulationRef.Named("hot-leads"), PopulationRef.Named("hot-leads"));
        Assert.NotEqual(PopulationRef.Universal("call"), PopulationRef.Universal("person"));

        // An entity and a population never share an ID, and the two ways of naming differ all the same.
        Assert.NotEqual(PopulationRef.Universal("call"), PopulationRef.Named("call"));
    }

    [Fact]
    public void AReferenceSaysExactlyOneOfTheTwoByAnId()
    {
        static string Refusal(PopulationRef reference) => Assert.Throws<ArgumentException>(reference.Check).Message;

        Assert.Equal(
            "A reference to a population names nothing. It says universalOf with the ID of an entity, or population with " +
            "the ID of a population.",
            Refusal(new PopulationRef()));
        Assert.Equal(
            "A reference to a population names both the universal population of entity 'call' and population 'hot-leads'. " +
            "It says one of the two.",
            Refusal(new PopulationRef { UniversalOf = "call", Population = "hot-leads" }));
        Assert.StartsWith(
            "'Call' cannot be the ID of the entity whose universal population a reference names.", Refusal(PopulationRef.Universal("Call")));
        Assert.StartsWith("'' cannot be the ID of the population a reference names.", Refusal(PopulationRef.Named("")));
        Assert.StartsWith("'hot leads' cannot be the ID of the population a reference names.", Refusal(PopulationRef.Named("hot leads")));
    }
}
