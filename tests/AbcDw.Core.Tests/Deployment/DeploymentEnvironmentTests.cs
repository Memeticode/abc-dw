using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>What a deployment can call itself: the rules for its name, its tag, and its colour.</summary>
public sealed class DeploymentEnvironmentTests
{
    [Fact]
    public void ADeploymentThatWasGivenNothingHasNoNameTagOrColourAndWouldShowATag()
    {
        var none = DeploymentEnvironment.None;

        Assert.Null(none.Name);
        Assert.Null(none.Tag);
        Assert.Null(none.Color);
        Assert.True(none.ShowsTag);
        none.Check();
        Assert.Equal(new DeploymentEnvironment(), none);
    }

    [Fact]
    public void EachPartIsOptionalAndCanBeGivenWithoutTheOthers()
    {
        new DeploymentEnvironment { Name = "Marketing DW" }.Check();
        new DeploymentEnvironment { Tag = "staging" }.Check();
        new DeploymentEnvironment { Color = DeploymentColor.Red }.Check();
        new DeploymentEnvironment { Tag = "production", ShowsTag = false }.Check();
        new DeploymentEnvironment
        {
            Name = new string('n', DeploymentEnvironment.MaxNameLength),
            Tag = new string('t', DeploymentEnvironment.MaxTagLength),
            Color = DeploymentColor.Gray,
        }.Check();

        // Any writing is a name: it is shown, and names nothing in the database.
        new DeploymentEnvironment { Name = "Données – Märkte 市場", Tag = "DEV 2" }.Check();
    }

    [Fact]
    public void TheLimitsAreWhatTheFormSays()
    {
        Assert.Equal(60, DeploymentEnvironment.MaxNameLength);
        Assert.Equal(20, DeploymentEnvironment.MaxTagLength);
        Assert.Equal(
            ["Red", "Orange", "Yellow", "Green", "Teal", "Blue", "Purple", "Pink", "Gray"],
            Enum.GetNames<DeploymentColor>());
    }

    [Theory]
    [InlineData("", null, "The name of the deployment says nothing. Leave it out instead.")]
    [InlineData("   ", null, "The name of the deployment says nothing. Leave it out instead.")]
    [InlineData(null, " ", "The environment tag says nothing. Leave it out instead.")]
    [InlineData("Marketing\nDW", null, "The name of the deployment holds a line break or another character that cannot be shown. It is one line of text.")]
    [InlineData(null, "dev\tone", "The environment tag holds a line break or another character that cannot be shown. It is one line of text.")]
    [InlineData(" Marketing DW", null, "The name of the deployment begins or ends with a space. Leave the spaces around it out.")]
    [InlineData(null, "staging ", "The environment tag begins or ends with a space. Leave the spaces around it out.")]
    public void ANameOrATagThatSaysNothingOrIsNotOneLineIsRefused(string? name, string? tag, string message)
    {
        var refusal = Assert.Throws<ArgumentException>(() => new DeploymentEnvironment { Name = name, Tag = tag }.Check());

        Assert.Equal(message, refusal.Message);
    }

    [Fact]
    public void ANameOrATagThatIsTooLongIsRefusedWithHowLongItMayBe()
    {
        var name = Assert.Throws<ArgumentException>(
            () => new DeploymentEnvironment { Name = new string('n', 61) }.Check());
        var tag = Assert.Throws<ArgumentException>(
            () => new DeploymentEnvironment { Tag = new string('t', 21) }.Check());

        Assert.Equal("The name of the deployment has 61 characters. The most allowed is 60.", name.Message);
        Assert.Equal("The environment tag has 21 characters. The most allowed is 20.", tag.Message);
    }

    [Fact]
    public void AColourThatIsNotOneOfTheColoursIsRefusedWithTheOnesThereAre()
    {
        var refusal = Assert.Throws<ArgumentException>(
            () => new DeploymentEnvironment { Color = (DeploymentColor)99 }.Check());

        Assert.Equal(
            "'99' is not a colour a deployment can be marked with. The colours are Red, Orange, Yellow, Green, Teal, " +
            "Blue, Purple, Pink, Gray.",
            refusal.Message);
    }

    [Fact]
    public void TwoEnvironmentsThatSayTheSameAreTheSame()
    {
        var one = new DeploymentEnvironment { Name = "Marketing DW", Tag = "dev", Color = DeploymentColor.Green };

        Assert.Equal(one, new DeploymentEnvironment { Name = "Marketing DW", Tag = "dev", Color = DeploymentColor.Green });
        Assert.NotEqual(one, one with { ShowsTag = false });
        Assert.NotEqual(one, one with { Tag = "Dev" });
        Assert.NotEqual(one, one with { Color = null });
    }
}
