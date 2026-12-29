using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>How a population is named: by its plural ID.</summary>
public sealed class PopulationRefTests
{
    [Fact]
    public void AReferenceNamesAPopulationByItsPluralId()
    {
        var calls = PopulationRef.Of("calls");

        calls.Check();

        Assert.Equal("calls", calls.Population);
        Assert.Equal("population 'calls'", calls.InWords);
    }

    [Fact]
    public void TwoReferencesAreTheSameWhenTheyNameTheSamePopulation()
    {
        Assert.Equal(PopulationRef.Of("calls"), PopulationRef.Of("calls"));
        Assert.NotEqual(PopulationRef.Of("calls"), PopulationRef.Of("people"));
    }

    [Fact]
    public void AReferenceNamesAPopulationByAnId()
    {
        static string Refusal(PopulationRef reference) => Assert.Throws<ArgumentException>(reference.Check).Message;

        Assert.Equal("A reference to a population names nothing. It says population with the plural ID of one.", Refusal(new PopulationRef()));
        Assert.StartsWith("'Calls' cannot be the ID of the population a reference names.", Refusal(PopulationRef.Of("Calls")));
        Assert.StartsWith("'' cannot be the ID of the population a reference names.", Refusal(PopulationRef.Of("")));
    }
}
