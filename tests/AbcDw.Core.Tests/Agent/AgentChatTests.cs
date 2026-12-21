using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>What a chat can be called.</summary>
public sealed class AgentChatTests
{
    [Theory]
    [InlineData("Orders by month", "Orders by month")]
    [InlineData("  Orders by month \t", "Orders by month")]
    [InlineData("Données – Märkte 市場", "Données – Märkte 市場")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void ATitleIsKeptWithoutTheBlanksAroundItAndOneThatSaysNothingIsNone(string? typed, string? title)
    {
        Assert.Equal(title, AgentChat.TitleAsTyped(typed));
    }

    [Fact]
    public void ATitleIsOneLineOfAtMostAHundredCharacters()
    {
        Assert.Equal(AgentChat.MaxTitleLength, AgentChat.TitleAsTyped(new string('t', AgentChat.MaxTitleLength))!.Length);

        Assert.Equal(
            "The title of the chat has 101 characters. The most allowed is 100.",
            Assert.Throws<ArgumentException>(() => AgentChat.TitleAsTyped(new string('t', AgentChat.MaxTitleLength + 1))).Message);
        Assert.Equal(
            "The title of the chat holds a line break or another character that cannot be shown. It is one line of text.",
            Assert.Throws<ArgumentException>(() => AgentChat.TitleAsTyped("Orders\nby month")).Message);
    }
}
