namespace AbcDw;

/// <summary>
/// Whether a deployment offers its users an agent, which they chat with and which reads and
/// changes what the deployment holds on their behalf, and which provider answers for it.
/// </summary>
/// <remarks>
/// <para>
/// The agent is AbcDw's own: the chats, what the agent may do for whom, and what a person
/// confirms are the same whichever provider answers. A provider is asked one thing, as
/// <see cref="IAgentProvider"/> says, so another provider is another answer to that and
/// nothing else of the agent changes with it.
/// </para>
/// <para>
/// The settings are kept in the deployment's database, as
/// <see cref="AgentSettingsController"/> describes. They hold no key: the key the provider
/// lets the deployment in with is a secret of the deployment, and is here by its name.
/// </para>
/// </remarks>
public sealed record AgentSettings
{
    /// <summary>The longest name of a model allowed, in characters.</summary>
    public const int MaxModelLength = 100;

    /// <summary>The settings of a deployment that was given none: no agent is offered, and no provider is named.</summary>
    public static AgentSettings None { get; } = new();

    /// <summary>
    /// Whether the agent is offered to the users. A deployment can keep what it says of its
    /// provider and not offer the agent, and offer it again later.
    /// </summary>
    public bool IsEnabled { get; init; }

    /// <summary>Which provider answers for the agent, or null when none is named.</summary>
    public AgentProviderKind? Provider { get; init; }

    /// <summary>
    /// The model of the provider that answers, by the name the provider knows it by, such as
    /// <c>claude-opus-5-5</c>, or null when none is named. At most
    /// <see cref="MaxModelLength"/> characters with no blank among them. Which models there
    /// are is the provider's to say, so a name is not checked against a list.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>
    /// The name of the secret that holds the key the provider lets the deployment in with, by
    /// which the deployment's secrets have it, or null when none is named. Only the name is kept.
    /// </summary>
    public string? Secret { get; init; }

    /// <summary>Checks that the settings can be kept.</summary>
    /// <exception cref="ArgumentException">
    /// The provider is not one of <see cref="AgentProviderKind"/>, the model or the secret is
    /// not a name either can have, a model or a secret is named and no provider, or the agent
    /// is offered without a provider, a model, and a secret.
    /// </exception>
    public void Check()
    {
        if (Provider is { } provider && !Enum.IsDefined(provider))
        {
            throw new ArgumentException(
                $"'{provider}' is not a provider an agent can have. The providers are " +
                $"{string.Join(", ", Enum.GetNames<AgentProviderKind>())}.");
        }

        if (Model is not null && (Model.Length is 0 or > MaxModelLength || Model.Any(IsNoPartOfAName)))
        {
            throw new ArgumentException(
                $"The name of a model is 1 to {MaxModelLength} characters with no blank among them, as its " +
                "provider writes it.");
        }

        if (Secret is not null)
        {
            SecretRules.CheckName(Secret);
        }

        if (Provider is null && (Model is not null || Secret is not null))
        {
            throw new ArgumentException(
                "A model and the secret that holds a key are those of a provider. Name the provider too, or leave " +
                "them out.");
        }

        if (IsEnabled && (Provider is null || Model is null || Secret is null))
        {
            throw new ArgumentException(
                "An agent that is offered names its provider, the model that answers, and the secret that holds " +
                "the key the provider lets the deployment in with.");
        }
    }

    private static bool IsNoPartOfAName(char character) => char.IsWhiteSpace(character) || char.IsControl(character);
}

/// <summary>
/// The providers that can answer for the agent. Each is asked through an
/// <see cref="IAgentProvider"/> of its kind.
/// </summary>
public enum AgentProviderKind
{
    /// <summary>Claude, asked through the API of Anthropic.</summary>
    Claude,
}

/// <summary>
/// One revision of a deployment's agent settings: what they said from then on, who made it,
/// when, and why. Every revision is kept, and none is ever changed.
/// </summary>
/// <remarks>
/// The revisions are numbered from 1 in the order they were made, and what the deployment is
/// set to now is what the latest of them says.
/// </remarks>
/// <param name="Revision">Which revision it is, from 1.</param>
/// <param name="Settings">What the deployment said of its agent from then on.</param>
/// <param name="ChangedAt">When the revision was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when whoever made it said so.</param>
public sealed record AgentSettingsRevision(
    int Revision, AgentSettings Settings, DateTimeOffset ChangedAt, string? ChangedBy, string? Comment);
