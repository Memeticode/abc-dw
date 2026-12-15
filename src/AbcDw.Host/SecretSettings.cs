using System.Collections;

namespace AbcDw.Host;

/// <summary>
/// Reads what the host is given for the deployment's secrets: the key the secrets it keeps
/// are encrypted with, the keys it had before, and the folder and the variables in which it
/// is given secrets from outside.
/// </summary>
/// <remarks>
/// The key is given apart from the database, as the setting <c>AbcDw:Secrets:Key</c>, which is
/// the variable <c>AbcDw__Secrets__Key</c>, or in a file named by <c>AbcDw:Secrets:KeyFile</c>.
/// A host that is given neither keeps no secret. A mistake in any of it stops the host as it
/// starts, and what is said of the mistake never repeats a key.
/// </remarks>
internal static class SecretSettings
{
    public static SecretStoreSettings Read(IConfiguration configuration)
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
        return new SecretStoreSettings
        {
            Key = ReadKey(configuration),
            PreviousKeys = (configuration.GetSection(SecretStoreSettings.PreviousKeysSetting).Get<string[]>() ?? [])
                .Select((text, at) => Parse(text, $"{SecretStoreSettings.PreviousKeysSetting}:{at}"))
                .ToArray(),
            Provided = new ProvidedSecrets(directory, variables),
        };
    }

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
