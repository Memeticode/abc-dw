using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>How a population is named: by the entity whose things it holds, all of them.</summary>
public sealed class PopulationRefTests
{
    [Fact]
    public void AReferenceNamesTheUniversalPopulationOfAnEntity()
    {
        var universal = PopulationRef.Universal("call");

        universal.Check();

        Assert.Equal("call", universal.UniversalOf);
        Assert.Equal("the universal population of entity 'call'", universal.InWords);
    }

    [Fact]
    public void TwoReferencesAreTheSameWhenTheyNameTheSameEntity()
    {
        Assert.Equal(PopulationRef.Universal("call"), PopulationRef.Universal("call"));
        Assert.NotEqual(PopulationRef.Universal("call"), PopulationRef.Universal("person"));
    }

    [Fact]
    public void AReferenceNamesAnEntityByAnId()
    {
        static string Refusal(PopulationRef reference) => Assert.Throws<ArgumentException>(reference.Check).Message;

        Assert.Equal("A reference to a population names nothing. It says universalOf with the ID of an entity.", Refusal(new PopulationRef()));
        Assert.StartsWith(
            "'Call' cannot be the ID of the entity whose universal population a reference names.", Refusal(PopulationRef.Universal("Call")));
        Assert.StartsWith("'' cannot be the ID of the entity whose universal population a reference names.", Refusal(PopulationRef.Universal("")));
    }
}
