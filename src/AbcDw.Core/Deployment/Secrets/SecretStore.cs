using System.Security.Cryptography;

namespace AbcDw;

/// <summary>
/// The one place a deployment's secrets are had from: passwords, keys, and whatever else lets
/// AbcDw into another system. Whatever needs a secret names it and asks here, and nothing
/// else keeps one.
/// </summary>
/// <remarks>
/// <para>
/// A secret has a name, and comes from one of two places. The deployment is given some from
/// outside, as <see cref="ProvidedSecrets"/> describes, which are read where they are and
/// changed by whoever runs the deployment. The others are kept here, in the deployment's
/// database, typed in by an administrator. Where both have a secret of one name, the one
/// the deployment was given is the one that is had.
/// </para>
/// <para>
/// A secret that is kept is never kept as it was given. It is sealed with the deployment's
/// <see cref="SecretKey"/>, which is not in the database, and only what the key made of it
/// is written: a deployment that has no key keeps no secret, and refuses to. What was kept
/// before a secret was given another value is gone: nothing keeps the values a secret had.
/// </para>
/// <para>
/// No answer of the store holds a secret but <see cref="FindAsync"/> and <see cref="GetAsync"/>,
/// which give it as a <see cref="SqlSecret"/>, to be handed on to what it lets into.
/// </para>
/// </remarks>
public sealed class SecretStore(ISqlDbController sql, SecretStoreSettings settings)
{
    /// <summary>Whether the deployment has a key, without which no secret is kept.</summary>
    public bool CanKeep => settings.Key is not null;

    /// <summary>What tells the key secrets are sealed with now from another, or null when the deployment has none.</summary>
    public string? KeyId => settings.Key?.Id;

    /// <summary>The folder the deployment is given secrets in as files, or null when it has none.</summary>
    public string? ProvidedDirectory => settings.Provided.Directory;

    /// <summary>
    /// The secrets there are, by name, in order: where each comes from, what was said of it,
    /// and who gave it its value last. Never a value.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps secrets is missing.</exception>
    public async Task<IReadOnlyList<SecretInfo>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var provided = settings.Provided.Names();
        var kept = (await ReadKeptAsync([], context, cancellationToken))
            .Where(secret => !provided.Contains(secret.Name));
        return
        [
            .. provided
                .Select(name => new SecretInfo(name, SecretOrigin.Provided, null, null, null, null))
                .Concat(kept.Select(secret => secret.Info))
                .OrderBy(secret => secret.Name, StringComparer.Ordinal),
        ];
    }

    /// <summary>The secret of a name, or null when there is none.</summary>
    /// <exception cref="ArgumentException">The name could not be the name of a secret.</exception>
    /// <exception cref="InvalidOperationException">
    /// The secret is kept, and cannot be opened: the deployment no longer has the key it was
    /// sealed with, or what is kept of it is not as it was sealed.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps secrets is missing.</exception>
    public async Task<SqlSecret?> FindAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        SecretRules.CheckName(name);
        if (settings.Provided.Find(name) is { } provided)
        {
            return provided;
        }

        var kept = (await ReadKeptAsync(DeploymentRegistry.SecretIs(name), context, cancellationToken)).FirstOrDefault();
        return kept is null ? null : Open(kept);
    }

    /// <summary>The secret of a name.</summary>
    /// <exception cref="InvalidOperationException">There is no secret of that name, or it cannot be opened.</exception>
    public async Task<SqlSecret> GetAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await FindAsync(name, context, cancellationToken)
        ?? throw new InvalidOperationException($"There is no secret named '{name}'.");

    /// <summary>
    /// Keeps a secret under a name, sealed with the deployment's key, in place of the one
    /// that is kept under that name when there is one.
    /// </summary>
    /// <param name="name">The name to keep it under.</param>
    /// <param name="value">The secret.</param>
    /// <param name="description">What the secret is for, in a few words, or null. It is no secret.</param>
    /// <param name="context">Who keeps it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The name, the secret, or the description breaks a rule.</exception>
    /// <exception cref="InvalidOperationException">
    /// The deployment has no key, so it keeps no secret, or it was given a secret of that
    /// name from outside, which is the one that would be had.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The table that keeps secrets is missing.</exception>
    public async Task KeepAsync(
        string name,
        SqlSecret value,
        string? description = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanKeepAsync(name, value, description, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that keeps the secret. What it writes is what the key made of the secret, never the secret.</summary>
    public async Task<BatchCommand> PlanKeepAsync(
        string name,
        SqlSecret value,
        string? description = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        SecretRules.CheckName(name);
        SecretRules.CheckValue(value);
        description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        DescriptionRules.Check($"secret '{name}'", description);
        await DeploymentRegistry.RequireAsync(sql, DeploymentRegistry.Secrets, context, cancellationToken);
        var key = settings.Key ?? throw new InvalidOperationException(
            "This deployment has no key to encrypt secrets with, so it keeps none. A key is given to the host, " +
            $"apart from the database, in the setting {SecretStoreSettings.KeySetting} or as a file named in " +
            $"{SecretStoreSettings.KeyFileSetting}.");
        if (settings.Provided.Find(name) is not null)
        {
            throw new InvalidOperationException(
                $"The deployment is given a secret named '{name}' from outside, which is the one that is had. " +
                "It is changed where it is given.");
        }

        return new BatchCommand(
        [
            DeploymentRegistry.Keep(new KeptSecret(
                new SecretInfo(name, SecretOrigin.Kept, description, DateTimeOffset.UtcNow, context?.User, key.Id),
                key.Seal(name, value))),
        ]);
    }

    /// <summary>Stops keeping a secret. What was kept of it is gone.</summary>
    /// <exception cref="InvalidOperationException">No secret of that name is kept.</exception>
    public async Task ForgetAsync(string name, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanForgetAsync(name, context, cancellationToken), context, cancellationToken);

    /// <summary>The command that stops keeping the secret.</summary>
    public async Task<BatchCommand> PlanForgetAsync(
        string name, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        SecretRules.CheckName(name);
        if ((await ReadKeptAsync(DeploymentRegistry.SecretIs(name), context, cancellationToken)).Count == 0)
        {
            throw new InvalidOperationException(
                settings.Provided.Find(name) is null
                    ? $"There is no secret named '{name}'."
                    : $"Secret '{name}' is given to the deployment from outside, and is taken away there.");
        }

        return new BatchCommand([DeploymentRegistry.Forget(name)]);
    }

    /// <summary>
    /// Seals every secret that is kept under another key than the one the deployment seals
    /// with now under that one, so that the other key is no longer needed. Answers with how
    /// many there were.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The deployment has no key, or one of the secrets cannot be opened, because the key it
    /// was sealed with is not among those the deployment still has.
    /// </exception>
    public async Task<int> SealAgainAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var key = settings.Key ?? throw new InvalidOperationException(
            "This deployment has no key to encrypt secrets with, so there is none to seal them under.");
        var others = (await ReadKeptAsync([], context, cancellationToken))
            .Where(secret => secret.Info.KeyId != key.Id)
            .ToArray();
        if (others.Length > 0)
        {
            // What is said of each, and who gave it its value, stay as they are: only the seal changes.
            await sql.ExecuteAsync(
                new BatchCommand(
                [
                    .. others.Select(secret => DeploymentRegistry.Keep(new KeptSecret(
                        secret.Info with { KeyId = key.Id }, key.Seal(secret.Name, Open(secret))))),
                ]),
                context,
                cancellationToken);
        }

        return others.Length;
    }

    private SqlSecret Open(KeptSecret kept)
    {
        var key = settings.KeyOf(kept.Info.KeyId!) ?? throw new InvalidOperationException(
            $"Secret '{kept.Name}' was encrypted with a key this deployment no longer has ({kept.Info.KeyId}). It has to " +
            "be given that key again, or the secret a new value.");
        try
        {
            return key.Open(kept.Name, kept.Sealed);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                $"What is kept of secret '{kept.Name}' is not as it was encrypted, so it cannot be read. Give the " +
                "secret its value again.");
        }
    }

    private async Task<List<KeptSecret>> ReadKeptAsync(
        IReadOnlyList<SqlFilter> filters, SqlContext? context, CancellationToken cancellationToken)
    {
        await DeploymentRegistry.RequireAsync(sql, DeploymentRegistry.Secrets, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(sql, DeploymentRegistry.Secrets, filters, [], context, cancellationToken);
        return rows.Select(DeploymentRegistry.ToSecret).ToList();
    }
}

/// <summary>What a deployment gives its <see cref="SecretStore"/>: the key it seals with, and the secrets it is given from outside.</summary>
public sealed class SecretStoreSettings
{
    /// <summary>The name of the setting that holds the key, as base64.</summary>
    public const string KeySetting = "AbcDw:Secrets:Key";

    /// <summary>The name of the setting that names a file which holds the key, as base64.</summary>
    public const string KeyFileSetting = "AbcDw:Secrets:KeyFile";

    /// <summary>The name of the setting that lists keys the deployment had before, which still open what they sealed.</summary>
    public const string PreviousKeysSetting = "AbcDw:Secrets:PreviousKeys";

    /// <summary>The name of the setting that names the folder whose files are secrets.</summary>
    public const string DirectorySetting = "AbcDw:Secrets:Directory";

    /// <summary>A deployment that was given no key and no secrets: it keeps none, and has none.</summary>
    public static SecretStoreSettings None { get; } = new();

    /// <summary>The key secrets are sealed with, or null for a deployment that keeps none.</summary>
    public SecretKey? Key { get; init; }

    /// <summary>
    /// Keys the deployment sealed with before. A secret that one of them sealed is still
    /// opened with it, until it is sealed again or given a new value.
    /// </summary>
    public IReadOnlyList<SecretKey> PreviousKeys { get; init; } = [];

    /// <summary>The secrets the deployment is given from outside.</summary>
    public ProvidedSecrets Provided { get; init; } = ProvidedSecrets.None;

    /// <summary>The key of an ID among those the deployment has, or null when it has none of that ID.</summary>
    public SecretKey? KeyOf(string id) =>
        Key?.Id == id ? Key : PreviousKeys.FirstOrDefault(key => key.Id == id);
}

/// <summary>Where a secret comes from.</summary>
public enum SecretOrigin
{
    /// <summary>It is kept by AbcDw, encrypted, in the deployment's database.</summary>
    Kept,

    /// <summary>The deployment is given it from outside, as a variable of its environment or a file.</summary>
    Provided,
}

/// <summary>What is known of a secret besides the secret itself, which this never holds.</summary>
/// <param name="Name">The secret's name.</param>
/// <param name="Origin">Where it comes from.</param>
/// <param name="Description">What it is for, as whoever kept it said. Null for one that says nothing, and for one the deployment is given.</param>
/// <param name="ChangedAt">When it was given its value. Null for one the deployment is given, which AbcDw does not see change.</param>
/// <param name="ChangedBy">Who gave it its value, when that is known.</param>
/// <param name="KeyId">Which key sealed it. Null for one the deployment is given, which is not kept.</param>
public sealed record SecretInfo(
    string Name, SecretOrigin Origin, string? Description, DateTimeOffset? ChangedAt, string? ChangedBy, string? KeyId);

/// <summary>A secret as it is kept: what is known of it, and what the key made of it.</summary>
internal sealed record KeptSecret(SecretInfo Info, byte[] Sealed)
{
    public string Name => Info.Name;
}
