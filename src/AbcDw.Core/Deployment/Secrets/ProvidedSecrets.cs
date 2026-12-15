namespace AbcDw;

/// <summary>
/// The secrets a deployment is given from outside, by whoever runs it: each a variable of the
/// host's environment, or a file in a folder the host is pointed at, as a container platform
/// mounts its secrets. AbcDw reads them and changes none.
/// </summary>
/// <remarks>
/// <para>
/// A secret named <c>erp_reader</c> is the variable <c>ABCDW_SECRET_ERP_READER</c>, or the
/// file <c>erp_reader</c> in the folder. Where there are both, the file is the one: it can be
/// given a new value while the host runs, which a variable cannot.
/// </para>
/// <para>
/// A file is read each time its secret is asked for, so a secret that is given a new value
/// there has it from then on. One line break at the end of a file is not part of the secret,
/// since most tools that write a file leave one.
/// </para>
/// </remarks>
public sealed class ProvidedSecrets
{
    /// <summary>What the name of a variable that holds a secret begins with. The secret's name follows, in capitals.</summary>
    public const string VariablePrefix = "ABCDW_SECRET_";

    private readonly string? _directory;
    private readonly Dictionary<string, string> _variables;

    /// <param name="directory">The folder whose files are secrets, or null when there is none.</param>
    /// <param name="variables">
    /// The variables of the host's environment as they were when it started, by name. Those
    /// that are no secret are passed over.
    /// </param>
    public ProvidedSecrets(string? directory = null, IEnumerable<KeyValuePair<string, string>>? variables = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        _variables = (variables ?? [])
            .Where(variable => variable.Key.StartsWith(VariablePrefix, StringComparison.OrdinalIgnoreCase))
            .Select(variable => (Name: variable.Key[VariablePrefix.Length..].ToLowerInvariant(), variable.Value))
            .Where(variable => SecretRules.IsName(variable.Name) && variable.Value.Length > 0)
            .GroupBy(variable => variable.Name)
            .ToDictionary(group => group.Key, group => group.First().Value);
    }

    /// <summary>No secrets: a deployment that was given none.</summary>
    public static ProvidedSecrets None { get; } = new();

    /// <summary>The folder whose files are secrets, or null when the deployment has none.</summary>
    public string? Directory => _directory;

    /// <summary>
    /// The names of the secrets the deployment was given, in order. A file whose name could
    /// not be the name of a secret is no secret.
    /// </summary>
    public IReadOnlyList<string> Names() =>
    [
        .. FileNames().Concat(_variables.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
    ];

    /// <summary>The secret of a name, or null when the deployment was given none of that name.</summary>
    public SqlSecret? Find(string name)
    {
        if (!SecretRules.IsName(name))
        {
            return null;
        }

        if (_directory is not null && File.Exists(Path.Combine(_directory, name)))
        {
            var text = File.ReadAllText(Path.Combine(_directory, name));
            var value = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
            return value.Length == 0 ? null : new SqlSecret(value);
        }

        return _variables.TryGetValue(name, out var variable) ? new SqlSecret(variable) : null;
    }

    private IEnumerable<string> FileNames() =>
        _directory is not null && System.IO.Directory.Exists(_directory)
            ? System.IO.Directory.EnumerateFiles(_directory)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => SecretRules.IsName(name) && new FileInfo(Path.Combine(_directory, name)).Length > 0)
            : [];
}
