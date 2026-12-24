using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>What a deployment can say of its agent: whether it is offered, who may answer for it, and how long an answer may go on.</summary>
public sealed class AgentSettingsTests
{
    private static readonly AgentProviderSetup Claude = new()
    {
        Kind = AgentProviderKind.Claude, Secret = "claude_key", Models = ["claude-opus-5-6", "claude-sonnet-5-6"],
    };

    private static readonly AgentSettings Offered = new()
    {
        IsEnabled = true, Providers = [Claude], Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-opus-5-6"),
    };

    private static AgentSettings With(AgentProviderSetup provider) => Offered with { Providers = [provider] };

    [Fact]
    public void ADeploymentThatWasGivenNoSettingsOffersNoAgentAndAllowsNoProvider()
    {
        var none = AgentSettings.None;

        Assert.False(none.IsEnabled);
        Assert.Empty(none.Providers);
        Assert.Null(none.Default);
        Assert.Empty(none.Secrets);
        Assert.Equal(200, none.MaxRounds);
        none.Check();
        Assert.Equal(new AgentSettings(), none);
    }

    [Fact]
    public void AnAgentThatIsOfferedSaysItsDefaultModelAndNamesASecretAndAModelForEachProvider()
    {
        Offered.Check();

        var noDefault = Assert.Throws<ArgumentException>((Offered with { Default = null }).Check);
        Assert.Equal(
            "An agent that is offered allows at least one model of a provider, and says which model is the default.",
            noDefault.Message);
        Assert.Equal(noDefault.Message, Assert.Throws<ArgumentException>(new AgentSettings { IsEnabled = true }.Check).Message);

        var noSecret = Assert.Throws<ArgumentException>(With(Claude with { Secret = null }).Check);
        Assert.Equal(
            "An agent that is offered names, for each provider it allows, the secret that holds the key the provider " +
            "lets the deployment in with, and at least one model. Claude lacks its secret.",
            noSecret.Message);
    }

    [Fact]
    public void WhatIsSaidOfAProviderCanBeKeptWithoutTheAgentBeingOffered()
    {
        (Offered with { IsEnabled = false }).Check();
        (Offered with { IsEnabled = false, Default = null }).Check();
        new AgentSettings { Providers = [new AgentProviderSetup { Kind = AgentProviderKind.Claude }] }.Check();
        new AgentSettings { Providers = [Claude with { Secret = null }] }.Check();
        new AgentSettings { Providers = [Claude with { Models = [] }] }.Check();
    }

    [Fact]
    public void TheDefaultIsOneOfTheModelsThatAreAllowed()
    {
        Assert.True(Offered.Allows(new AgentModelChoice(AgentProviderKind.Claude, "claude-sonnet-5-6")));
        Assert.False(Offered.Allows(new AgentModelChoice(AgentProviderKind.Claude, "claude-haiku-5-5")));
        Assert.False(Offered.Allows(new AgentModelChoice(AgentProviderKind.Claude, "CLAUDE-OPUS-5-6")));

        foreach (var settings in new[]
        {
            Offered with { Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-haiku-5-5") },
            new AgentSettings { Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-opus-5-6") },
            Offered with { IsEnabled = false, Providers = [Claude with { Models = [] }] },
        })
        {
            var refusal = Assert.Throws<ArgumentException>(settings.Check);
            Assert.Equal(
                $"The default model is one of the models that are allowed, and '{settings.Default!.Model}' of Claude is not " +
                "among them. Allow it, or say another.",
                refusal.Message);
        }
    }

    [Fact]
    public void AProviderIsAllowedOnceAndListsAModelOnce()
    {
        var twice = Assert.Throws<ArgumentException>((Offered with { Providers = [Claude, Claude with { Secret = "other_key" }] }).Check);
        Assert.Equal(
            "The provider Claude is allowed twice. A provider is said once, with its key and all its models.", twice.Message);

        var again = Assert.Throws<ArgumentException>(With(Claude with { Models = ["claude-opus-5-6", "claude-opus-5-6"] }).Check);
        Assert.Equal("Claude lists the model 'claude-opus-5-6' twice. A model is listed once.", again.Message);

        var many = Enumerable.Range(1, AgentSettings.MaxModelsOfAProvider).Select(number => $"model-{number}").ToArray();
        (Offered with { IsEnabled = false, Default = null, Providers = [Claude with { Models = many }] }).Check();
        var tooMany = Assert.Throws<ArgumentException>(
            (Offered with { IsEnabled = false, Default = null, Providers = [Claude with { Models = [.. many, "one-more"] }] }).Check);
        Assert.Equal("Claude lists 51 models. The most a provider lists is 50.", tooMany.Message);
    }

    [Theory]
    [InlineData("claude-opus-5-6")]
    [InlineData("gpt-5.1")]
    [InlineData("anthropic.claude-opus-5-6:0")]
    [InlineData("m")]
    public void AModelIsNamedAsItsProviderWritesIt(string model)
    {
        var longest = new string('m', AgentSettings.MaxModelLength);

        (Offered with { Providers = [Claude with { Models = [model, longest] }], Default = new AgentModelChoice(AgentProviderKind.Claude, model) })
            .Check();
    }

    [Theory]
    [InlineData("")]
    [InlineData("claude opus")]
    [InlineData(" claude-opus-5-6")]
    [InlineData("claude-opus-5-6\n")]
    [InlineData("claude\topus")]
    public void AModelWithABlankInItOrNoNameAtAllIsRefused(string model)
    {
        var refusal = Assert.Throws<ArgumentException>(With(Claude with { Models = ["claude-opus-5-6", model] }).Check);

        Assert.Equal(
            "The name of a model is 1 to 100 characters with no blank among them, as its provider writes it.",
            refusal.Message);
        Assert.Throws<ArgumentException>(
            With(Claude with { Models = ["claude-opus-5-6", new string('m', AgentSettings.MaxModelLength + 1)] }).Check);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Claude_Key")]
    [InlineData("claude key")]
    [InlineData("sk-ant-not-a-name")]
    public void TheSecretIsNamedAsASecretIsAndIsNoKey(string secret)
    {
        var refusal = Assert.Throws<ArgumentException>(With(Claude with { Secret = secret }).Check);

        Assert.StartsWith($"The secret name '{secret}' must be 1 to 60 characters", refusal.Message);
    }

    [Fact]
    public void AProviderThatIsNoneOfThemIsRefused()
    {
        var refusal = Assert.Throws<ArgumentException>(With(Claude with { Kind = (AgentProviderKind)42 }).Check);

        Assert.Equal(
            $"'42' is not a provider an agent can have. The providers are {string.Join(", ", Enum.GetNames<AgentProviderKind>())}.",
            refusal.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    [InlineData(1000)]
    public void AnAnswerMayUseItsToolsAsOftenAsTheDeploymentSays(int rounds)
    {
        (Offered with { MaxRounds = rounds }).Check();
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(-3, "-3")]
    [InlineData(1001, "1,001")]
    public void LessThanOnceOrMoreThanAThousandTimesIsRefused(int rounds, string written)
    {
        var refusal = Assert.Throws<ArgumentException>((Offered with { MaxRounds = rounds }).Check);

        Assert.Equal($"An answer may use its tools from 1 to 1,000 times in a row. {written} is not that.", refusal.Message);
    }

    [Fact]
    public void TwoSettingsAreTheSameWhenTheySayTheSameOfEveryProviderInTheSameOrder()
    {
        var same = new AgentSettings
        {
            IsEnabled = true,
            Providers = [new AgentProviderSetup { Kind = AgentProviderKind.Claude, Secret = "claude_key", Models = ["claude-opus-5-6", "claude-sonnet-5-6"] }],
            Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-opus-5-6"),
        };

        Assert.Equal(Offered, same);
        Assert.Equal(Offered.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(Offered, With(Claude with { Models = ["claude-sonnet-5-6", "claude-opus-5-6"] }));
        Assert.NotEqual(Offered, With(Claude with { Secret = "other_key" }));
        Assert.NotEqual(Offered, Offered with { MaxRounds = 50 });
        Assert.Equal(["claude_key"], Offered.Secrets);
    }

    [Fact]
    public void AutoModeIsNotAllowedUnlessTheDeploymentSaysSo()
    {
        Assert.False(AgentSettings.None.AllowsAuto);
        Assert.False(Offered.AllowsAuto);
        (Offered with { AllowsAuto = true }).Check();
        (AgentSettings.None with { AllowsAuto = true }).Check();
        Assert.NotEqual(Offered, Offered with { AllowsAuto = true });
    }

    [Fact]
    public void AModelThatIsChosenNamesAProviderThereIsAndAModelAsOneIsNamed()
    {
        new AgentModelChoice(AgentProviderKind.OpenAI, "gpt-6.3-astra").Check();
        Assert.Throws<ArgumentException>(new AgentModelChoice((AgentProviderKind)42, "a-model").Check);
        Assert.Throws<ArgumentException>(new AgentModelChoice(AgentProviderKind.Claude, "a model").Check);
        Assert.Throws<ArgumentException>(new AgentModelChoice(AgentProviderKind.Claude, "").Check);
    }
}
