namespace AbcDw;

/// <summary>
/// Whether a deployment offers its users an agent, which they chat with and which reads and
/// changes what the deployment holds on their behalf, and who may answer for it: the
/// providers it allows, each with the models of it that it allows.
/// </summary>
/// <remarks>
/// <para>
/// The agent is AbcDw's own: the chats, what the agent may do for whom, and what a person
/// confirms are the same whichever provider answers. A provider is asked one thing, as
/// <see cref="IAgentProvider"/> says, so another provider is another answer to that and
/// nothing else of the agent changes with it.
/// </para>
/// <para>
/// A deployment can allow several providers, and several models of each. One of those models
/// is the default: the one that answers where no other was chosen.
/// </para>
/// <para>
/// The settings are kept in the deployment's database, as
/// <see cref="AgentSettingsController"/> describes. They hold no key: the key a provider lets
/// the deployment in with is a secret of the deployment, and is here by its name.
/// </para>
/// </remarks>
public sealed record AgentSettings
{
    /// <summary>The longest name of a model allowed, in characters.</summary>
    public const int MaxModelLength = 100;

    /// <summary>The most models a deployment allows of one provider.</summary>
    public const int MaxModelsOfAProvider = 50;

    /// <summary>How often an answer may use its tools in a row where a deployment has not said.</summary>
    public const int UsualMaxRounds = 200;

    /// <summary>The most a deployment can let an answer use its tools in a row.</summary>
    public const int MostRounds = 1000;

    /// <summary>The settings of a deployment that was given none: no agent is offered, and no provider is allowed.</summary>
    public static AgentSettings None { get; } = new();

    /// <summary>
    /// Whether the agent is offered to the users. A deployment can keep what it says of its
    /// providers and not offer the agent, and offer it again later.
    /// </summary>
    public bool IsEnabled { get; init; }

    /// <summary>The providers the deployment allows, each once, in the order they are shown.</summary>
    public IReadOnlyList<AgentProviderSetup> Providers { get; init; } = [];

    /// <summary>
    /// The model that answers where no other was chosen, which is one of the models that
    /// <see cref="Providers"/> allow, or null when none is said.
    /// </summary>
    public AgentModelChoice? Default { get; init; }

    /// <summary>
    /// How often one answer may use its tools in a row: how often the provider is asked for
    /// it, each time but the first with the results of the calls it made the time before.
    /// From 1 to <see cref="MostRounds"/>. An answer that comes to that many ends there, and
    /// can be asked to go on.
    /// </summary>
    public int MaxRounds { get; init; } = UsualMaxRounds;

    /// <summary>
    /// Whether a user may set a chat to <see cref="AgentChatMode.Auto"/>, in which the agent
    /// makes changes without putting each to them first. Where it is not allowed, every chat
    /// is in manual mode, whatever it was set to before.
    /// </summary>
    public bool AllowsAuto { get; init; }

    /// <summary>What the deployment says of a provider, or null for one it does not allow.</summary>
    public AgentProviderSetup? Find(AgentProviderKind kind) => Providers.FirstOrDefault(provider => provider.Kind == kind);

    /// <summary>Whether a model is one the deployment allows: its provider is allowed, and lists it.</summary>
    public bool Allows(AgentModelChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return Find(choice.Provider)?.Models.Contains(choice.Model, StringComparer.Ordinal) == true;
    }

    /// <summary>The names of the secrets the settings name, each once.</summary>
    public IReadOnlyList<string> Secrets =>
        Providers.Select(provider => provider.Secret).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>Checks that the settings can be kept.</summary>
    /// <exception cref="ArgumentException">
    /// A provider is not one of <see cref="AgentProviderKind"/> or is allowed twice, a model or
    /// a secret is not a name either can have, a model is listed twice or a provider lists
    /// more than <see cref="MaxModelsOfAProvider"/>, the default is not a model that is
    /// allowed, an answer may use its tools less than once or more than
    /// <see cref="MostRounds"/> times, or the agent is offered without a default, or with a
    /// provider that lacks its secret or a model.
    /// </exception>
    public void Check()
    {
        ArgumentNullException.ThrowIfNull(Providers);
        foreach (var provider in Providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            provider.Check();
        }

        if (Providers.GroupBy(provider => provider.Kind).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException(
                $"The provider {twice.Key} is allowed twice. A provider is said once, with its key and all its models.");
        }

        if (Default is { } choice)
        {
            AgentProviderSetup.CheckKind(choice.Provider);
            if (!Allows(choice))
            {
                throw new ArgumentException(
                    $"The default model is one of the models that are allowed, and '{choice.Model}' of {choice.Provider} " +
                    "is not among them. Allow it, or say another.");
            }
        }

        if (MaxRounds is < 1 or > MostRounds)
        {
            throw new ArgumentException(
                $"An answer may use its tools from 1 to {MostRounds:N0} times in a row. {MaxRounds:N0} is not that.");
        }

        if (!IsEnabled)
        {
            return;
        }

        if (Default is null)
        {
            throw new ArgumentException(
                "An agent that is offered allows at least one model of a provider, and says which model is the default.");
        }

        if (Providers.FirstOrDefault(provider => provider.Secret is null || provider.Models.Count == 0) is { } lacking)
        {
            throw new ArgumentException(
                "An agent that is offered names, for each provider it allows, the secret that holds the key the " +
                $"provider lets the deployment in with, and at least one model. {lacking.Kind} lacks " +
                $"{(lacking.Secret is null ? "its secret" : "a model")}.");
        }
    }

    /// <summary>Whether two say the same: the same of every provider, in the same order.</summary>
    public bool Equals(AgentSettings? other) =>
        other is not null
        && IsEnabled == other.IsEnabled
        && AllowsAuto == other.AllowsAuto
        && MaxRounds == other.MaxRounds
        && Default == other.Default
        && Providers.SequenceEqual(other.Providers);

    public override int GetHashCode() => HashCode.Combine(IsEnabled, MaxRounds, Default, Providers.Count);
}

/// <summary>
/// What a deployment says of one provider it allows for its agent: the secret that holds the
/// key the provider lets the deployment in with, and the models of the provider that may answer.
/// </summary>
public sealed record AgentProviderSetup
{
    /// <summary>Which provider it is.</summary>
    public required AgentProviderKind Kind { get; init; }

    /// <summary>
    /// The name of the secret that holds the key the provider lets the deployment in with, by
    /// which the deployment's secrets have it, or null when none is named yet. Only the name
    /// is kept.
    /// </summary>
    public string? Secret { get; init; }

    /// <summary>
    /// The models of the provider that may answer, each by the name the provider knows it by,
    /// such as <c>claude-opus-5-6</c>, in the order they are shown. Each is at most
    /// <see cref="AgentSettings.MaxModelLength"/> characters with no blank among them. Which
    /// models there are is the provider's to say, so a name is not checked against a list.
    /// </summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>Checks that this can be kept.</summary>
    /// <exception cref="ArgumentException">
    /// The provider is not one of <see cref="AgentProviderKind"/>, the secret or a model is
    /// not a name either can have, a model is listed twice, or there are more models than
    /// <see cref="AgentSettings.MaxModelsOfAProvider"/>.
    /// </exception>
    public void Check()
    {
        CheckKind(Kind);
        if (Secret is not null)
        {
            SecretRules.CheckName(Secret);
        }

        ArgumentNullException.ThrowIfNull(Models);
        if (Models.Count > AgentSettings.MaxModelsOfAProvider)
        {
            throw new ArgumentException(
                $"{Kind} lists {Models.Count} models. The most a provider lists is {AgentSettings.MaxModelsOfAProvider}.");
        }

        foreach (var model in Models)
        {
            AgentModelChoice.CheckModel(model);
        }

        if (Models.GroupBy(model => model, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"{Kind} lists the model '{twice.Key}' twice. A model is listed once.");
        }
    }

    /// <exception cref="ArgumentException">The provider is not one of <see cref="AgentProviderKind"/>.</exception>
    internal static void CheckKind(AgentProviderKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentException(
                $"'{kind}' is not a provider an agent can have. The providers are " +
                $"{string.Join(", ", Enum.GetNames<AgentProviderKind>())}.");
        }
    }

    /// <summary>Whether two say the same: the same provider and secret, and the same models in the same order.</summary>
    public bool Equals(AgentProviderSetup? other) =>
        other is not null
        && Kind == other.Kind
        && Secret == other.Secret
        && Models.SequenceEqual(other.Models, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Kind, Secret, Models.Count);
}

/// <summary>A model of a provider: who answers, and with what.</summary>
/// <param name="Provider">The provider.</param>
/// <param name="Model">The model, by the name the provider knows it by.</param>
public sealed record AgentModelChoice(AgentProviderKind Provider, string Model)
{
    /// <summary>Checks that this names a provider there is and a model as one is named.</summary>
    /// <exception cref="ArgumentException">The provider is not one of <see cref="AgentProviderKind"/>, or the name is not one a model can have.</exception>
    public void Check()
    {
        AgentProviderSetup.CheckKind(Provider);
        CheckModel(Model);
    }

    /// <exception cref="ArgumentException">The name is not one a model can have.</exception>
    internal static void CheckModel(string? model)
    {
        if (model is null || model.Length is 0 or > AgentSettings.MaxModelLength || model.Any(IsNoPartOfAName))
        {
            throw new ArgumentException(
                $"The name of a model is 1 to {AgentSettings.MaxModelLength} characters with no blank among them, as its " +
                "provider writes it.");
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

    /// <summary>The models of OpenAI, asked through its Responses API.</summary>
    OpenAI,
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
