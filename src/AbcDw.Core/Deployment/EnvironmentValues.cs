using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// The deployment's <see cref="EnvironmentVariable"/>s as SQL reads them: each by a tag,
/// <c>{env:name}</c>, which gives way to the variable's value written as one database engine
/// writes a value of its kind.
/// </summary>
/// <remarks>
/// <para>
/// SQL that users write for a transformation or a validation names a variable where the value
/// is to stand: <c>WHERE ordered_on &gt;= CURRENT_DATE - {env:retention_days}</c>. What the
/// database is given has the value there, as a value and not as text that was typed: text is
/// quoted, a date is a date, and a number is a number, so a value can break nothing of the SQL
/// around it. The tag stands bare, without quotes of its own.
/// </para>
/// <para>
/// A tag is replaced wherever it stands, as the tags of incremental SQL are: nothing of the
/// SQL is understood here. A tag that names no variable is refused, with the name.
/// </para>
/// <para>
/// The value is in what is made of the SQL from then on: a view holds the value the variable
/// had when the view was made. So a variable that is given another value has what names it
/// made again, which <see cref="EnvironmentVariableController"/> sees to.
/// </para>
/// </remarks>
public sealed partial class EnvironmentValues
{
    /// <summary>How a tag is written, for a message that refuses one that is not.</summary>
    private const string HowATagIsWritten =
        "A tag is written {env:name}, with the name of an environment variable, which is lower-case letters, digits, " +
        "and underscores after a letter.";

    private readonly IReadOnlyDictionary<string, string> _written;

    /// <summary>The value of each variable as plain text, by its name: what a path takes in place of a tag.</summary>
    private readonly IReadOnlyDictionary<string, string> _text;

    /// <summary>Why no variable can be read, when the database keeps none yet. Null otherwise.</summary>
    private readonly string? _notKept;

    /// <summary>No variables at all, for SQL that names none.</summary>
    public static EnvironmentValues None { get; } = new(new Dictionary<string, string>(), null);

    private EnvironmentValues(Dictionary<string, string> written, string? notKept)
    {
        _written = written;
        _text = written;
        _notKept = notKept;
    }

    /// <summary>The variables given, each with its value written as the engine of the dialect writes it.</summary>
    public EnvironmentValues(IEnumerable<EnvironmentVariable> variables, ISqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(dialect);
        var given = variables.ToArray();
        _written = given.ToDictionary(variable => variable.Name, variable => dialect.Literal(variable.Read()));
        _text = given.ToDictionary(variable => variable.Name, variable => variable.Written().Value);
    }

    /// <summary>
    /// The variables the deployment has now. In a database that was set up before variables
    /// were kept there are none, and SQL that names one is told that setting it up again is
    /// what it takes.
    /// </summary>
    public static async Task<EnvironmentValues> ReadAsync(
        ISqlDbController sql, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (!await sql.QueryAsync(
                new ObjectExistsQuery(DeploymentRegistry.Variables, SqlObjectKind.Table), context, cancellationToken))
        {
            return new EnvironmentValues(
                [],
                "Environment variables are kept in a table the database does not have yet. Setting it up again on the " +
                "Administration page creates it.");
        }

        var variables = await new EnvironmentVariableController(sql).ListAsync(context, cancellationToken);
        return new EnvironmentValues(variables.Select(latest => latest.Variable!), sql.Dialect);
    }

    /// <summary>Anything in braces that starts with the word, on one line: a tag, or what was meant to be one.</summary>
    [GeneratedRegex(@"\{\s*env\b[^{}\r\n]*\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LikeATag();

    /// <summary>A tag as it is to be written.</summary>
    [GeneratedRegex(@"^\{env:(?<name>[a-z][a-z0-9_]*)\}$", RegexOptions.CultureInvariant)]
    private static partial Regex ATag();

    /// <summary>Whether a text holds a tag, or something that was meant to be one.</summary>
    public static bool AreNamedIn(string? sql) => sql is not null && LikeATag().IsMatch(sql);

    /// <summary>
    /// The names of the variables a text names with a tag, each once, in the order they first
    /// stand in it. Empty for a text without tags.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The text holds something that was meant to be a tag and is not written as one, such as
    /// <c>{env.retention_days}</c> or <c>{ENV:retention_days}</c>.
    /// </exception>
    public static IReadOnlyList<string> NamesIn(string? sql)
    {
        var names = new List<string>();
        foreach (Match found in LikeATag().Matches(sql ?? ""))
        {
            var name = NameOf(found.Value);
            if (!names.Contains(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static string NameOf(string tag) =>
        ATag().Match(tag) is { Success: true } read && read.Groups["name"].Length <= EnvironmentVariable.MaxNameLength
            ? read.Groups["name"].Value
            : throw new ArgumentException($"'{tag}' is not a tag that can be read. {HowATagIsWritten}");

    /// <summary>
    /// The text with each tag replaced by the value of the variable it names, written as the
    /// engine writes a value of the variable's kind. A text without tags is returned as it is.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A tag is not written as one, or names a variable there is none of.
    /// </exception>
    public string Apply(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return LikeATag().Replace(sql, found =>
        {
            var name = NameOf(found.Value);
            return _written.TryGetValue(name, out var written) ? written : throw Missing(name, "SQL");
        });
    }

    /// <summary>
    /// Text with the value of each variable it names in place of the tag, as plain text and
    /// not as an engine writes a value: what the directory of a source of files takes, where a
    /// date is 2026-12-31 and text stands as it is.
    /// </summary>
    /// <param name="text">The text, with tags written <c>{env:name}</c>.</param>
    /// <param name="what">What the text is, for a message that says it names a variable there is none of: such as <c>directory</c>.</param>
    /// <exception cref="ArgumentException">A tag cannot be read, or names a variable there is none of.</exception>
    public string ApplyAsText(string text, string what)
    {
        ArgumentNullException.ThrowIfNull(text);
        return LikeATag().Replace(text, found =>
        {
            var name = NameOf(found.Value);
            return _text.TryGetValue(name, out var value) ? value : throw Missing(name, what);
        });
    }

    /// <summary>Text with something else in place of each tag, and of what looks like one, for what is checked of the text around them.</summary>
    public static string InPlaceOfTags(string text, string inPlace)
    {
        ArgumentNullException.ThrowIfNull(text);
        return LikeATag().Replace(text, inPlace);
    }

    private ArgumentException Missing(string name, string what) => new(_notKept is null
        ? $"The {what} names the environment variable '{name}', and there is no variable of that name. Variables " +
          "are set under Environment on the Administration page."
        : $"The {what} names the environment variable '{name}'. {_notKept}");
}
