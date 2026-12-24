namespace AbcDw.Server;

// The JSON documents the endpoints for the agent's settings take and return. A key is part of
// none of them: the settings name the secret that holds it.

/// <summary>
/// Whether the deployment offers its users an agent and who may answer for it, with who said
/// so last and when, and the providers this host can ask.
/// </summary>
/// <param name="IsEnabled">Whether the agent is offered to the users.</param>
/// <param name="Providers">The providers the deployment allows, each with the name of the secret that holds its key and the models of it that may answer, in the order they are shown.</param>
/// <param name="Default">The model that answers where no other was chosen, which is one of those allowed, or null when none is said.</param>
/// <param name="MaxRounds">How often one answer may use its tools in a row.</param>
/// <param name="AllowsAuto">Whether a user may set a chat to auto mode, in which the agent makes changes without putting each to them first.</param>
/// <param name="ChangedAt">When the settings were last changed. Null for a deployment that was never given any.</param>
/// <param name="ChangedBy">Who changed them last, when that is known.</param>
/// <param name="Available">The providers the host can ask, in order, each with the model it suggests.</param>
public sealed record AgentSettingsDto(
    bool IsEnabled,
    IReadOnlyList<AgentProviderSetupDto> Providers,
    AgentModelChoiceDto? Default,
    int MaxRounds,
    bool AllowsAuto,
    DateTimeOffset? ChangedAt,
    string? ChangedBy,
    IReadOnlyList<AgentProviderDto> Available)
{
    /// <param name="latest">The latest revision of the settings, or null when there is none.</param>
    /// <param name="providers">The providers the host can ask.</param>
    public static AgentSettingsDto From(AgentSettingsRevision? latest, IEnumerable<IAgentProvider> providers)
    {
        var settings = latest?.Settings ?? AgentSettings.None;
        return new AgentSettingsDto(
            settings.IsEnabled,
            settings.Providers.Select(provider => new AgentProviderSetupDto(provider.Kind, provider.Secret, provider.Models)).ToArray(),
            settings.Default is { } choice ? new AgentModelChoiceDto(choice.Provider, choice.Model) : null,
            settings.MaxRounds,
            settings.AllowsAuto,
            latest?.ChangedAt,
            latest?.ChangedBy,
            providers
                .OrderBy(provider => provider.Kind)
                .Select(provider => new AgentProviderDto(provider.Kind, provider.SuggestedModel))
                .ToArray());
    }
}

/// <summary>A provider the deployment allows for its agent.</summary>
/// <param name="Kind">Which provider it is.</param>
/// <param name="Secret">The name of the secret that holds the key the provider lets the deployment in with, or null when none is named yet.</param>
/// <param name="Models">The models of the provider that may answer, as the provider writes them, in the order they are shown.</param>
public sealed record AgentProviderSetupDto(AgentProviderKind Kind, string? Secret, IReadOnlyList<string> Models);

/// <summary>A model of a provider.</summary>
/// <param name="Provider">The provider.</param>
/// <param name="Model">The model, as its provider writes it.</param>
public sealed record AgentModelChoiceDto(AgentProviderKind Provider, string Model);

/// <summary>A provider the host can ask for the agent's answers.</summary>
/// <param name="Kind">Which provider it is.</param>
/// <param name="SuggestedModel">A model to allow where none is allowed yet. A deployment can allow any model the provider has.</param>
public sealed record AgentProviderDto(AgentProviderKind Kind, string SuggestedModel);

/// <summary>
/// The request to give the deployment other settings for its agent. It says all of them: what
/// is left out, or is empty, is taken away.
/// </summary>
/// <param name="IsEnabled">Whether the agent is to be offered to the users. Left out, it is not.</param>
/// <param name="Providers">The providers to allow, each once, with the secret that holds its key and its models. Left out, none is.</param>
/// <param name="Default">The model that is to answer where no other was chosen: one of those the request allows. Left out, none is said.</param>
/// <param name="MaxRounds">How often one answer may use its tools in a row, from 1 to 1,000. Left out, it is 200.</param>
/// <param name="AllowsAuto">Whether a user may set a chat to auto mode. Left out, they may not.</param>
/// <param name="Comment">Why they are changed. Recorded with the revision.</param>
public sealed record SetAgentSettingsRequest(
    bool IsEnabled = false,
    IReadOnlyList<SetAgentProviderRequest>? Providers = null,
    SetAgentDefaultRequest? Default = null,
    int? MaxRounds = null,
    bool AllowsAuto = false,
    string? Comment = null)
{
    /// <summary>
    /// The settings the request asks for, with the spaces around each model and each secret's
    /// name left out, and without the models that are nothing but spaces.
    /// </summary>
    /// <exception cref="ArgumentException">A provider, or the provider of the default model, is not named.</exception>
    public AgentSettings ToSettings() => new()
    {
        IsEnabled = IsEnabled,
        Providers = (Providers ?? [])
            .Select(provider => new AgentProviderSetup
            {
                Kind = provider?.Kind ?? throw new ArgumentException("A provider that is allowed is named, by its 'kind'."),
                Secret = string.IsNullOrWhiteSpace(provider.Secret) ? null : provider.Secret.Trim(),
                Models = (provider.Models ?? [])
                    .Where(model => !string.IsNullOrWhiteSpace(model))
                    .Select(model => model.Trim())
                    .ToArray(),
            })
            .ToArray(),
        Default = Default is null || (Default.Provider is null && string.IsNullOrWhiteSpace(Default.Model))
            ? null
            : new AgentModelChoice(
                Default.Provider ?? throw new ArgumentException("The default model is said with its 'provider' and its 'model'."),
                Default.Model?.Trim() ?? ""),
        MaxRounds = MaxRounds ?? AgentSettings.UsualMaxRounds,
        AllowsAuto = AllowsAuto,
    };
}

/// <summary>A provider to allow for the agent.</summary>
/// <param name="Kind">Which provider, by its name.</param>
/// <param name="Secret">The name of the secret that holds the key the provider lets the deployment in with.</param>
/// <param name="Models">The models of the provider that may answer, as the provider writes them: each at most 100 characters with no blank among them.</param>
public sealed record SetAgentProviderRequest(
    AgentProviderKind? Kind = null, string? Secret = null, IReadOnlyList<string>? Models = null);

/// <summary>The model that is to answer where no other was chosen.</summary>
/// <param name="Provider">Its provider, by its name.</param>
/// <param name="Model">The model, as its provider writes it.</param>
public sealed record SetAgentDefaultRequest(AgentProviderKind? Provider = null, string? Model = null);

/// <summary>
/// The request to ask a provider once, with settings as they are typed, which need not be the
/// ones the deployment keeps.
/// </summary>
/// <param name="Provider">Which provider to ask, by its name.</param>
/// <param name="Model">The model that is to answer, as its provider writes it.</param>
/// <param name="Secret">The name of the secret that holds the key the provider lets the deployment in with.</param>
public sealed record TryAgentRequest(AgentProviderKind? Provider = null, string? Model = null, string? Secret = null);

/// <summary>What a provider answered when it was asked once.</summary>
/// <param name="Text">What it wrote, or null when it wrote nothing.</param>
/// <param name="End">
/// Why the answer ended where it did: <c>Finished</c> for one that said what it had to say,
/// <c>CutOff</c> for one that grew too long, and <c>Declined</c> for one the provider would
/// not give.
/// </param>
/// <param name="Explanation">What the provider said of why it declined, or null.</param>
/// <param name="Model">The model that answered, as the provider names it, which can say more than the name it was asked by.</param>
/// <param name="InputTokens">How many tokens the provider counted for what it was sent, when it said.</param>
/// <param name="OutputTokens">How many tokens the provider counted for its answer, when it said.</param>
public sealed record AgentTrialDto(
    string? Text, AgentAnswerEnd End, string? Explanation, string Model, long? InputTokens, long? OutputTokens)
{
    /// <param name="answer">The answer the provider gave.</param>
    /// <param name="asked">The model that was asked, for an answer that does not say which answered.</param>
    public static AgentTrialDto From(AgentAnswered answer, string asked) => new(
        answer.Message?.Text is { Length: > 0 } text ? text : null,
        answer.End,
        answer.Explanation,
        answer.Message?.Origin?.Model ?? asked,
        answer.Message?.Origin?.InputTokens,
        answer.Message?.Origin?.OutputTokens);
}
