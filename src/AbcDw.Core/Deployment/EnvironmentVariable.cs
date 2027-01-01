using System.Globalization;
using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A named value of the deployment: something that is one thing in one deployment and another
/// in the next, such as how many days of orders are kept, which month the financial year starts
/// in, or the directory files arrive in.
/// </summary>
/// <remarks>
/// <para>
/// What a warehouse holds is defined the same way in every deployment of it: a transformation
/// in development is the transformation in production. What differs is a handful of values, and
/// a variable gives each of them a name, so that a definition can say the name and leave the
/// value to the deployment it runs in.
/// </para>
/// <para>
/// A variable has a kind, and its value is written as a value of that kind is written
/// everywhere in AbcDw, in the one way <see cref="SqlValueText"/> reads it: a date as
/// <c>2026-07-01</c>, a number with a point before its decimals, <c>true</c> or <c>false</c>.
/// So a value that is not of its kind is refused when it is set, and whatever reads the variable
/// gets a value and not text to make something of.
/// </para>
/// <para>
/// A variable is no secret. Whoever reads how the deployment is set up reads it, and every
/// value it had is kept. A password, a key, or a token is a secret, and is kept as one.
/// </para>
/// <para>
/// These are AbcDw's own variables, kept in its database. They are not the variables of the
/// host's operating system, which whoever runs the host sets and which set the host up.
/// </para>
/// </remarks>
public sealed partial record EnvironmentVariable
{
    /// <summary>The longest name a variable can have.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The most characters the value of a variable can have, as it is written.</summary>
    public const int MaxValueLength = 2000;

    /// <summary>
    /// What the variable is called, by which whatever reads it names it: 1 to
    /// <see cref="MaxNameLength"/> lower-case ASCII letters, digits, and underscores, starting
    /// with a letter. It cannot be changed: a variable under another name is another variable.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The kind of value the variable holds.</summary>
    public required EnvironmentVariableKind Kind { get; init; }

    /// <summary>
    /// The value, as a value of the kind is written. A variable always has one: text can be
    /// empty, and nothing else can.
    /// </summary>
    public required string Value { get; init; }

    /// <summary>What the variable is for, in plain text, or null when that has not been said.</summary>
    public string? Description { get; init; }

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>Checks that a name can be the name of a variable.</summary>
    /// <exception cref="ArgumentException">It cannot.</exception>
    public static void CheckName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || !NamePattern().IsMatch(name))
        {
            throw new ArgumentException(
                $"The name '{name}' cannot be the name of an environment variable. A name is 1 to {MaxNameLength} " +
                "lower-case ASCII letters, digits, and underscores, and starts with a letter, such as retention_days.");
        }
    }

    /// <summary>Checks the variable against the rules its members describe.</summary>
    /// <exception cref="ArgumentException">
    /// The name is not one a variable can have, the kind is none there is, the value is too
    /// long or is not a value of the kind as it is written, or the description breaks a rule of
    /// <see cref="DescriptionRules"/>.
    /// </exception>
    public void Check()
    {
        CheckName(Name);
        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentException(
                $"'{Kind}' is not a kind of value an environment variable can hold. The kinds are " +
                $"{string.Join(", ", Enum.GetNames<EnvironmentVariableKind>())}.");
        }

        ArgumentNullException.ThrowIfNull(Value);
        if (Value.Length > MaxValueLength)
        {
            throw new ArgumentException(
                $"The value of environment variable '{Name}' has {Value.Length} characters. The most allowed is " +
                $"{MaxValueLength}.");
        }

        Read();
        DescriptionRules.Check($"environment variable '{Name}'", Description);
    }

    /// <summary>
    /// The value as what it is: a <see cref="string"/> for text, a <see cref="long"/> for an
    /// integer, a <see cref="decimal"/>, a <see cref="DateOnly"/>, or a <see cref="bool"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a value of the kind as it is written.</exception>
    public object Read()
    {
        if (Kind is EnvironmentVariableKind.Text)
        {
            return Value;
        }

        if (string.IsNullOrWhiteSpace(Value))
        {
            throw new ArgumentException(
                $"Environment variable '{Name}' is given no value. {WrittenAs(Kind)}");
        }

        var column = new SqlColumn { Name = new(Name), DataKind = DataKindOf(Kind) };
        try
        {
            var value = SqlValueText.Read(Value, column);
            SqlRowRules.CheckValue(value, column);
            return value;
        }
        catch (ArgumentException)
        {
            throw new ArgumentException(
                $"'{Value.Trim()}' is not a value environment variable '{Name}' can have. {WrittenAs(Kind)}");
        }
    }

    /// <summary>
    /// The variable with its value written the one way a value of its kind is kept: without
    /// the spaces around it, a number without what adds nothing to it, <c>true</c> or
    /// <c>false</c> in lower case. Text is kept as it is, with every space it has.
    /// </summary>
    /// <exception cref="ArgumentException">The value is not a value of the kind as it is written.</exception>
    public EnvironmentVariable Written() => this with
    {
        Value = Read() switch
        {
            string text => text,
            bool flag => flag ? "true" : "false",
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            var other => other.ToString()!,
        },
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
    };

    /// <summary>The data kind a value of a variable's kind has in the database.</summary>
    public static SqlDataKind DataKindOf(EnvironmentVariableKind kind) => kind switch
    {
        EnvironmentVariableKind.Text => SqlDataKind.String,
        EnvironmentVariableKind.Integer => SqlDataKind.Int64,
        EnvironmentVariableKind.Decimal => SqlDataKind.Decimal,
        EnvironmentVariableKind.Date => SqlDataKind.Date,
        EnvironmentVariableKind.Boolean => SqlDataKind.Boolean,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>How a value of a kind is written, as a sentence for whoever wrote one otherwise.</summary>
    private static string WrittenAs(EnvironmentVariableKind kind) => kind switch
    {
        EnvironmentVariableKind.Integer => "An integer is written as digits, with a minus sign in front of a negative one, such as 30.",
        EnvironmentVariableKind.Decimal => "A decimal is written as digits with a point before its decimals, such as 0.25.",
        EnvironmentVariableKind.Date => "A date is written as year, month, and day, such as 2026-07-01.",
        EnvironmentVariableKind.Boolean => "It is written as true or false.",
        _ => "",
    };
}

/// <summary>The kinds of value an environment variable can hold.</summary>
public enum EnvironmentVariableKind
{
    /// <summary>Text, with every space it has. It can be empty.</summary>
    Text,

    /// <summary>A number without decimals, as large as the database keeps one.</summary>
    Integer,

    /// <summary>A number with decimals, kept exactly.</summary>
    Decimal,

    /// <summary>A day of the calendar, without a time.</summary>
    Date,

    /// <summary>True or false.</summary>
    Boolean,
}

/// <summary>Something whose SQL names an environment variable: a transformation, or one of its validations.</summary>
/// <param name="Variable">The name of the variable.</param>
/// <param name="TransformationId">The transformation, or the one the validation is of.</param>
/// <param name="ValidationNumber">The number of the validation, or null when it is the SQL of the transformation itself.</param>
public sealed record EnvironmentVariableUse(string Variable, string? TransformationId, int? ValidationNumber)
{
    /// <summary>
    /// The data source of files whose directory, or one of whose folders, names the variable,
    /// or null when it is SQL that names it. One or the other is said, never both.
    /// </summary>
    public string? DataSourceId { get; init; }

    /// <summary>What names the variable, as a message says it.</summary>
    public override string ToString() => DataSourceId is not null
        ? $"a directory of data source '{DataSourceId}'"
        : ValidationNumber is { } number
            ? $"validation {number} of transformation '{TransformationId}'"
            : $"transformation '{TransformationId}'";
}

/// <summary>
/// One change to an environment variable: what it was given, or that it was removed, with who
/// made the change, when, and why.
/// </summary>
/// <param name="Name">The name of the variable.</param>
/// <param name="Revision">Which change to the variable of that name it is, counted from 1.</param>
/// <param name="Variable">The variable as the change left it, or null when the change removed it.</param>
/// <param name="ChangedAt">When the change was made.</param>
/// <param name="ChangedBy">Who made it, or null when that is not known.</param>
/// <param name="Comment">Why it was made, or null when that was not said.</param>
public sealed record EnvironmentVariableChange(
    string Name, int Revision, EnvironmentVariable? Variable, DateTimeOffset ChangedAt, string? ChangedBy, string? Comment);
