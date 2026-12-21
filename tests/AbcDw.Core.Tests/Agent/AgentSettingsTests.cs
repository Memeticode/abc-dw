using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>What a deployment can say of its agent: whether it is offered, and what it names of a provider.</summary>
public sealed class AgentSettingsTests
{
    private static readonly AgentSettings Offered = new()
    {
        IsEnabled = true, Provider = AgentProviderKind.Claude, Model = "claude-opus-5-5", Secret = "claude_key",
    };

    [Fact]
    public void ADeploymentThatWasGivenNoSettingsOffersNoAgentAndNamesNoProvider()
    {
        var none = AgentSettings.None;

        Assert.False(none.IsEnabled);
        Assert.Null(none.Provider);
        Assert.Null(none.Model);
        Assert.Null(none.Secret);
        none.Check();
        Assert.Equal(new AgentSettings(), none);
    }

    [Fact]
    public void AnAgentThatIsOfferedNamesItsProviderItsModelAndItsSecret()
    {
        Offered.Check();

        foreach (var lacking in new[]
        {
            Offered with { Model = null },
            Offered with { Secret = null },
            new AgentSettings { IsEnabled = true },
        })
        {
            var refusal = Assert.Throws<ArgumentException>(lacking.Check);
            Assert.Equal(
                "An agent that is offered names its provider, the model that answers, and the secret that holds " +
                "the key the provider lets the deployment in with.",
                refusal.Message);
        }
    }

    [Fact]
    public void WhatIsSaidOfAProviderCanBeKeptWithoutTheAgentBeingOffered()
    {
        (Offered with { IsEnabled = false }).Check();
        new AgentSettings { Provider = AgentProviderKind.Claude }.Check();
        new AgentSettings { Provider = AgentProviderKind.Claude, Model = "claude-opus-5-5" }.Check();
        new AgentSettings { Provider = AgentProviderKind.Claude, Secret = "claude_key" }.Check();
    }

    [Fact]
    public void AModelAndASecretAreThoseOfAProvider()
    {
        foreach (var orphaned in new[] { new AgentSettings { Model = "claude-opus-5-5" }, new AgentSettings { Secret = "claude_key" } })
        {
            var refusal = Assert.Throws<ArgumentException>(orphaned.Check);
            Assert.Equal(
                "A model and the secret that holds a key are those of a provider. Name the provider too, or leave them out.",
                refusal.Message);
        }
    }

    [Theory]
    [InlineData("claude-opus-5-5")]
    [InlineData("gpt-5.1")]
    [InlineData("anthropic.claude-opus-5-5:0")]
    [InlineData("m")]
    public void AModelIsNamedAsItsProviderWritesIt(string model)
    {
        (Offered with { Model = model }).Check();
        (Offered with { Model = new string('m', AgentSettings.MaxModelLength) }).Check();
    }

    [Theory]
    [InlineData("")]
    [InlineData("claude opus")]
    [InlineData(" claude-opus-5-5")]
    [InlineData("claude-opus-5-5\n")]
    [InlineData("claude\topus")]
    public void AModelWithABlankInItOrNoNameAtAllIsRefused(string model)
    {
        var refusal = Assert.Throws<ArgumentException>((Offered with { Model = model }).Check);

        Assert.Equal(
            "The name of a model is 1 to 100 characters with no blank among them, as its provider writes it.",
            refusal.Message);
        Assert.Throws<ArgumentException>(
            (Offered with { Model = new string('m', AgentSettings.MaxModelLength + 1) }).Check);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Claude_Key")]
    [InlineData("claude key")]
    [InlineData("sk-ant-not-a-name")]
    public void TheSecretIsNamedAsASecretIsAndIsNoKey(string secret)
    {
        var refusal = Assert.Throws<ArgumentException>((Offered with { Secret = secret }).Check);

        Assert.StartsWith($"The secret name '{secret}' must be 1 to 60 characters", refusal.Message);
    }

    [Fact]
    public void AProviderThatIsNoneOfThemIsRefused()
    {
        var refusal = Assert.Throws<ArgumentException>((Offered with { Provider = (AgentProviderKind)42 }).Check);

        Assert.Equal("'42' is not a provider an agent can have. The providers are Claude.", refusal.Message);
    }
}
