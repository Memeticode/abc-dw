using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>What a tag can be: the rules for its name, its description, and its colour.</summary>
public sealed class DataTransformationTagTests
{
    [Fact]
    public void ATagNeedsOnlyAName()
    {
        new DataTransformationTag { Name = "gold" }.Check();
        new DataTransformationTag { Name = "gold", Description = "Ready for reports." }.Check();
        new DataTransformationTag { Name = "gold", Color = DataTransformationTagColor.Yellow }.Check();
        new DataTransformationTag { Name = new string('n', DataTransformationTag.MaxNameLength) }.Check();

        // Any writing on one line is a name: it is shown, and names nothing in the database.
        new DataTransformationTag { Name = "Données – Märkte 市場" }.Check();
        new DataTransformationTag { Name = "PII (restricted)" }.Check();
    }

    [Fact]
    public void TheLimitsAreWhatTheFormSays()
    {
        Assert.Equal(40, DataTransformationTag.MaxNameLength);
        Assert.Equal(
            ["Red", "Orange", "Yellow", "Green", "Teal", "Blue", "Purple", "Pink", "Gray"],
            Enum.GetNames<DataTransformationTagColor>());
    }

    [Theory]
    [InlineData("", "A tag needs a name.")]
    [InlineData("   ", "A tag needs a name.")]
    [InlineData("gold\nsilver", "The name of the tag holds a line break or another character that cannot be shown. It is one line of text.")]
    [InlineData("gold\tone", "The name of the tag holds a line break or another character that cannot be shown. It is one line of text.")]
    [InlineData(" gold", "The name of the tag begins or ends with a space. Leave the spaces around it out.")]
    [InlineData("gold ", "The name of the tag begins or ends with a space. Leave the spaces around it out.")]
    public void ANameThatSaysNothingOrIsNotOneLineIsRefused(string name, string message)
    {
        var refusal = Assert.Throws<ArgumentException>(() => new DataTransformationTag { Name = name }.Check());

        Assert.Equal(message, refusal.Message);
    }

    [Fact]
    public void ANameThatIsTooLongIsRefusedWithItsLength()
    {
        var refusal = Assert.Throws<ArgumentException>(
            () => new DataTransformationTag { Name = new string('n', DataTransformationTag.MaxNameLength + 1) }.Check());

        Assert.Equal("The name of the tag has 41 characters. The most allowed is 40.", refusal.Message);
    }

    [Fact]
    public void ADescriptionKeepsToTheRulesOfDescriptions()
    {
        var empty = Assert.Throws<ArgumentException>(() => new DataTransformationTag { Name = "gold", Description = "  " }.Check());
        var long_ = Assert.Throws<ArgumentException>(() => new DataTransformationTag
        {
            Name = "gold", Description = new string('d', DescriptionRules.MaxLength + 1),
        }.Check());

        Assert.Equal("The description of tag 'gold' says nothing. Leave it out instead.", empty.Message);
        Assert.StartsWith("The description of tag 'gold' has ", long_.Message);
    }

    [Fact]
    public void AColourThatIsNoneOfThemIsRefusedWithTheOnesThereAre()
    {
        var refusal = Assert.Throws<ArgumentException>(
            () => new DataTransformationTag { Name = "gold", Color = (DataTransformationTagColor)99 }.Check());

        Assert.Equal(
            "'99' is not a colour a tag can be shown in. The colours are Red, Orange, Yellow, Green, Teal, Blue, Purple, Pink, Gray.",
            refusal.Message);
    }

    [Fact]
    public void NamesThatDifferOnlyInTheirCapitalsCountAsTheSame()
    {
        Assert.Equal(DataTransformationTag.KeyOf("Gold"), DataTransformationTag.KeyOf("gOLD"));
        Assert.Equal(DataTransformationTag.KeyOf("MÄRKTE"), DataTransformationTag.KeyOf("märkte"));
        Assert.NotEqual(DataTransformationTag.KeyOf("gold"), DataTransformationTag.KeyOf("gold 2"));
    }

    [Fact]
    public void TwoTagsSayTheSameWhenNameDescriptionAndColourAreTheSame()
    {
        var gold = new DataTransformationTag
        {
            Id = 1, Name = "gold", Description = "Ready for reports.", Color = DataTransformationTagColor.Yellow,
        };

        // Which tag it is, and when and by whom it was saved, is not what it says.
        Assert.True(gold.SaysWhat(gold with { Id = 7, ChangedAt = DateTimeOffset.UtcNow, ChangedBy = "ada" }));
        Assert.False(gold.SaysWhat(gold with { Name = "Gold" }));
        Assert.False(gold.SaysWhat(gold with { Description = null }));
        Assert.False(gold.SaysWhat(gold with { Color = DataTransformationTagColor.Orange }));
    }
}
