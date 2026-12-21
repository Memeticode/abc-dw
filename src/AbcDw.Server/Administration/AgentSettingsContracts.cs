namespace AbcDw.Server;

// The JSON documents the endpoints for the agent's settings take and return. A key is part of
// none of them: the settings name the secret that holds it.

/// <summary>
/// Whether the deployment offers its users an agent and which provider answers for it, with
/// who said so last and when, and the providers this host can ask.
/// </summary>
/// <param name="IsEnabled">Whether the agent is offered to the users.</param>
/// <param name="Provider">Which provider answers for the agent, or null when none is named.</param>
/// <param name="Model">The model that answers, by the name its provider knows it by, or null when none is named.</param>
/// <param name="Secret">The name of the secret that holds the key the provider lets the deployment in with, or null when none is named.</param>
/// <param name="ChangedAt">When the settings were last changed. Null for a deployment that was never given any.</param>
/// <param name="ChangedBy">Who changed them last, when that is known.</param>
/// <param name="Providers">The providers the host can ask, in order, each with the model it suggests.</param>
public sealed record AgentSettingsDto(
    bool IsEnabled,
    AgentProviderKind? Provider,
    string? Model,
    string? Secret,
    DateTimeOffset? ChangedAt,
    string? ChangedBy,
    IReadOnlyList<AgentProviderDto> Providers)
{
    /// <param name="latest">The latest revision of the settings, or null when there is none.</param>
    /// <param name="providers">The providers the host can ask.</param>
    public static AgentSettingsDto From(AgentSettingsRevision? latest, IEnumerable<IAgentProvider> providers)
    {
        var settings = latest?.Settings ?? AgentSettings.None;
        return new AgentSettingsDto(
            settings.IsEnabled,
            settings.Provider,
            settings.Model,
            settings.Secret,
            latest?.ChangedAt,
            latest?.ChangedBy,
            providers
                .OrderBy(provider => provider.Kind)
                .Select(provider => new AgentProviderDto(provider.Kind, provider.SuggestedModel))
                .ToArray());
    }
}

/// <summary>A provider the host can ask for the agent's answers.</summary>
/// <param name="Kind">Which provider it is.</param>
/// <param name="SuggestedModel">The model to name where none is named yet. A deployment can name any model the provider has.</param>
public sealed record AgentProviderDto(AgentProviderKind Kind, string SuggestedModel);

/// <summary>
/// The request to give the deployment other settings for its agent. It says all of them: what
/// is left out, or is empty, is taken away.
/// </summary>
/// <param name="IsEnabled">Whether the agent is to be offered to the users. Left out, it is not.</param>
/// <param name="Provider">Which provider is to answer for the agent, by its name, or null for none.</param>
/// <param name="Model">The model that is to answer, as its provider writes it. At most 100 characters with no blank among them.</param>
/// <param name="Secret">The name of the secret that holds the key the provider lets the deployment in with.</param>
/// <param name="Comment">Why they are changed. Recorded with the revision.</param>
public sealed record SetAgentSettingsRequest(
    bool IsEnabled = false,
    AgentProviderKind? Provider = null,
    string? Model = null,
    string? Secret = null,
    string? Comment = null)
{
    /// <summary>The settings the request asks for, with the spaces around the model and the secret's name left out.</summary>
    public AgentSettings ToSettings() => new()
    {
        IsEnabled = IsEnabled,
        Provider = Provider,
        Model = string.IsNullOrWhiteSpace(Model) ? null : Model.Trim(),
        Secret = string.IsNullOrWhiteSpace(Secret) ? null : Secret.Trim(),
    };
}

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
