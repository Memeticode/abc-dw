using System.Collections;

namespace AbcDw.Host;

/// <summary>
/// Reads what the host is given for the deployment's secrets: the key the secrets it keeps
/// are encrypted with, the keys it had before, and the folder and the variables in which it
/// is given secrets from outside.
/// </summary>
/// <remarks>
/// <para>
/// The key is given apart from the database, as the setting <c>AbcDw:Secrets:Key</c>, which is
/// the variable <c>AbcDw__Secrets__Key</c>, or in a file named by <c>AbcDw:Secrets:KeyFile</c>.
/// A mistake in any of it stops the host as it starts, and what is said of the mistake never
/// repeats a key.
/// </para>
/// <para>
/// A host that is given no key starts only in development, where it keeps no secret and says
/// so. Anywhere else it does not start. A key goes missing when a deployment is moved or made
/// again and the setting is left behind, and a host that started all the same would look as it
/// should until something needed a secret it could no longer open. Refused as it starts, the
/// one who started it is told what is missing while they are looking.
/// </para>
/// </remarks>
internal static class SecretSettings
{
    /// <param name="configuration">The host's settings.</param>
    /// <param name="environment">Where the host runs, which says whether it may start without a key.</param>
    public static SecretStoreSettings Read(IConfiguration configuration, IHostEnvironment environment)
    {
        var directory = configuration[SecretStoreSettings.DirectorySetting];
        if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                $"The setting '{SecretStoreSettings.DirectorySetting}' names the folder '{directory}', which is not there. " +
                "It is the folder whose files are the deployment's secrets.");
        }

        var variables = Environment.GetEnvironmentVariables()
            .Cast<DictionaryEntry>()
            .Select(variable => KeyValuePair.Create((string)variable.Key, variable.Value as string ?? ""));
        var key = ReadKey(configuration);
        if (key is null && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "The host was given no key to encrypt secrets with, and it starts without one only in development. " +
                $"Give it the key in the setting '{SecretStoreSettings.KeySetting}', which is the variable " +
                $"'{KeyVariable}', or in a file named by '{SecretStoreSettings.KeyFileSetting}'. A deployment that " +
                "has kept secrets needs the key they were encrypted with, since no other opens them. A new " +
                "deployment is given a new one: 32 random bytes written as base64.");
        }

        return new SecretStoreSettings
        {
            Key = key,
            PreviousKeys = (configuration.GetSection(SecretStoreSettings.PreviousKeysSetting).Get<string[]>() ?? [])
                .Select((text, at) => Parse(text, $"{SecretStoreSettings.PreviousKeysSetting}:{at}"))
                .ToArray(),
            Provided = new ProvidedSecrets(directory, variables),
        };
    }

    /// <summary>The variable of the host's environment that is the setting which holds the key.</summary>
    private const string KeyVariable = "AbcDw__Secrets__Key";

    private static SecretKey? ReadKey(IConfiguration configuration)
    {
        var key = configuration[SecretStoreSettings.KeySetting];
        var file = configuration[SecretStoreSettings.KeyFileSetting];
        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(file))
        {
            throw new InvalidOperationException(
                $"Both '{SecretStoreSettings.KeySetting}' and '{SecretStoreSettings.KeyFileSetting}' are set. " +
                "The key that secrets are encrypted with is given one way or the other.");
        }

        if (!string.IsNullOrWhiteSpace(file))
        {
            if (!File.Exists(file))
            {
                throw new InvalidOperationException(
                    $"The setting '{SecretStoreSettings.KeyFileSetting}' names the file '{file}', which is not there.");
            }

            return Parse(File.ReadAllText(file), SecretStoreSettings.KeyFileSetting);
        }

        return string.IsNullOrWhiteSpace(key) ? null : Parse(key, SecretStoreSettings.KeySetting);
    }

    private static SecretKey Parse(string text, string setting)
    {
        try
        {
            return SecretKey.Parse(text);
        }
        catch (FormatException malformed)
        {
            throw new InvalidOperationException($"The setting '{setting}' does not hold a key. {malformed.Message}");
        }
    }
}
