namespace AbcDw.Server;

// The JSON documents the secret endpoints take and return. A secret's value is taken, and is
// part of no answer.

/// <summary>The deployment's secrets, and whether it can keep any.</summary>
/// <param name="CanKeep">
/// Whether the deployment has a key to encrypt secrets with. Without one it keeps none, and
/// has only the secrets it is given from outside.
/// </param>
/// <param name="KeyId">What tells the key secrets are encrypted with now from another. It says nothing of the key. Null when there is none.</param>
/// <param name="ProvidedDirectory">The folder the deployment is given secrets in as files, or null when it has none.</param>
/// <param name="Secrets">The secrets there are, by name, in order. Never a value.</param>
public sealed record SecretsDto(bool CanKeep, string? KeyId, string? ProvidedDirectory, IReadOnlyList<SecretDto> Secrets);

/// <summary>What is known of a secret besides the secret itself.</summary>
/// <param name="Name">The secret's name.</param>
/// <param name="Origin">
/// Where it comes from: <c>Kept</c>, by AbcDw, encrypted, in the deployment's database, or
/// <c>Provided</c>, given to the deployment from outside as a file or a variable.
/// </param>
/// <param name="Description">What it is for, as whoever kept it said, or null.</param>
/// <param name="ChangedAt">When it was given its value. Null for one that is provided, which AbcDw does not see change.</param>
/// <param name="ChangedBy">Who gave it its value, when that is known.</param>
/// <param name="IsUnderCurrentKey">
/// Whether it is encrypted with the key the deployment encrypts with now. False for one that
/// an earlier key encrypted and that has not been encrypted again since. Null for one that is provided.
/// </param>
/// <param name="UsedBy">The IDs of the connections that sign in with it, in order.</param>
/// <param name="UsedBySignInMethods">The IDs of the sign-in methods that are let into their provider with it, in order.</param>
/// <param name="UsedByAgent">Whether it holds the key a provider of the agent lets the deployment in with, as the agent's settings say.</param>
public sealed record SecretDto(
    string Name,
    SecretOrigin Origin,
    string? Description,
    DateTimeOffset? ChangedAt,
    string? ChangedBy,
    bool? IsUnderCurrentKey,
    IReadOnlyList<string> UsedBy,
    IReadOnlyList<string> UsedBySignInMethods,
    bool UsedByAgent)
{
    public static SecretDto From(
        SecretInfo secret,
        string? currentKey,
        IEnumerable<DataConnection> connections,
        IEnumerable<SignInMethod> methods,
        AgentSettings agent) => new(
        secret.Name,
        secret.Origin,
        secret.Description,
        secret.ChangedAt,
        secret.ChangedBy,
        secret.KeyId is null ? null : secret.KeyId == currentKey,
        connections
            .Where(connection => connection.PasswordSecret == secret.Name)
            .Select(connection => connection.Id)
            .Order(StringComparer.Ordinal)
            .ToArray(),
        methods
            .Where(method => method.Secret == secret.Name)
            .Select(method => method.Id)
            .Order(StringComparer.Ordinal)
            .ToArray(),
        agent.Secrets.Contains(secret.Name));
}

/// <summary>The request to keep a secret under a name, in place of the one kept under it when there is one.</summary>
/// <param name="Value">The secret. It is encrypted before it is written, and is part of no answer.</param>
/// <param name="Description">What the secret is for, in a few words. It is no secret.</param>
/// <param name="Comment">Why it is kept or changed.</param>
public sealed record KeepSecretRequest(string? Value, string? Description = null, string? Comment = null);

/// <summary>What encrypting the kept secrets again did.</summary>
/// <param name="SealedAgain">How many secrets were encrypted with another key than the current one, and now are with it.</param>
public sealed record SealAgainDto(int SealedAgain);
