using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// The rules every database engine applies to a link before the database is asked anything.
/// They make a link accepted or rejected the same way whichever engine is to make it.
/// </summary>
public static class SqlLinkRules
{
    /// <summary>
    /// The longest name a link can have, which is the longest name PostgreSQL keeps in full.
    /// </summary>
    public const int MaxNameLength = 63;

    /// <summary>The longest host name or address a link can go to.</summary>
    public const int MaxServerLength = 255;

    /// <summary>The longest database name and the longest login a link can have.</summary>
    public const int MaxNameOnServerLength = 128;

    /// <summary>The longest password a link can sign in with.</summary>
    public const int MaxPasswordLength = 1000;

    /// <summary>What a host name or an address is made of. A path, such as a folder of sockets, is neither.</summary>
    private const string ServerPattern = @"^[A-Za-z0-9._:\-]+\z";

    /// <summary>The port a server of the kind listens on unless it was set up otherwise.</summary>
    public static int DefaultPort(SqlLinkKind kind) => kind switch
    {
        SqlLinkKind.Postgres => 5432,
        SqlLinkKind.SqlServer => 1433,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The kind of link is not known."),
    };

    /// <summary>
    /// Whether a schema of the server a link of the kind goes to is one that server keeps for
    /// itself, such as its catalog. What is in such a schema describes the server, its logins
    /// among it, and is not read through a link as data.
    /// </summary>
    /// <param name="kind">The kind of link.</param>
    /// <param name="schema">The schema's name, as the other server has it.</param>
    public static bool IsSystemSchema(SqlLinkKind kind, string schema) => kind switch
    {
        // PostgreSQL keeps every name that begins with pg_ for schemas of its own.
        SqlLinkKind.Postgres =>
            schema is "information_schema" || schema.StartsWith("pg_", StringComparison.Ordinal),

        // SQL Server keeps its catalog in sys and INFORMATION_SCHEMA, whatever case they are written in.
        SqlLinkKind.SqlServer =>
            string.Equals(schema, "sys", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schema, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The kind of link is not known."),
    };

    /// <summary>How a link is encrypted, as it is written in messages, after where it goes.</summary>
    public static string Describe(SqlLinkEncryption encryption) => encryption switch
    {
        SqlLinkEncryption.Prefer => "encrypted when the server offers it",
        SqlLinkEncryption.Require => "always encrypted",
        SqlLinkEncryption.VerifyFull => "always encrypted, with the server's certificate checked",
        _ => "encrypted in a way AbcDw did not set",
    };

    /// <summary>What a link of the kind goes to, as it is written in messages.</summary>
    public static string Describe(SqlLinkKind kind) => kind switch
    {
        SqlLinkKind.Postgres => "a PostgreSQL server",
        SqlLinkKind.SqlServer => "a SQL Server",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The kind of link is not known."),
    };

    /// <summary>Checks that a name can be the name of a link.</summary>
    /// <exception cref="ArgumentException">The name breaks a rule listed on <see cref="SqlLink.Name"/>.</exception>
    public static void CheckName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || !Regex.IsMatch(name, SqlIdentifier.Pattern))
        {
            throw new ArgumentException(
                $"The link name '{name}' must be 1 to {MaxNameLength} characters, start with a letter or " +
                "underscore, and contain only ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>Checks everything a link says about itself.</summary>
    /// <exception cref="ArgumentException">The link breaks a rule.</exception>
    public static void Check(SqlLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        CheckName(link.Name);
        if (!Enum.IsDefined(link.Kind))
        {
            throw new ArgumentException($"The kind of link '{link.Kind}' is not known.");
        }

        if (!Enum.IsDefined(link.Encryption) || link.Encryption is SqlLinkEncryption.Other)
        {
            throw new ArgumentException(
                $"A link is encrypted in one of three ways: {SqlLinkEncryption.Prefer}, when the other server offers " +
                $"it, {SqlLinkEncryption.Require}, always, or {SqlLinkEncryption.VerifyFull}, always and with the " +
                $"server's certificate checked. '{link.Encryption}' is none of them.");
        }

        if (string.IsNullOrEmpty(link.Server) || link.Server.Length > MaxServerLength || !Regex.IsMatch(link.Server, ServerPattern))
        {
            throw new ArgumentException(
                $"The server '{link.Server}' is not a host name or an address. It can hold ASCII letters, digits, " +
                $"dots, hyphens, underscores, and colons, and at most {MaxServerLength} characters.");
        }

        if (link.Port is < 1 or > 65535)
        {
            throw new ArgumentException($"The port {link.Port} is not between 1 and 65535.");
        }

        CheckNameOnServer(link.Database, "database name");
        CheckNameOnServer(link.User, "login");
    }

    /// <summary>Checks that a password can be handed to the database.</summary>
    /// <exception cref="ArgumentException">
    /// The password is empty, too long, or has a line break or another control character. The
    /// message never repeats the password.
    /// </exception>
    public static void CheckPassword(SqlSecret password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var value = password.Reveal();
        if (value.Length is 0 or > MaxPasswordLength || value.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The password must be 1 to {MaxPasswordLength} characters and have no line break or other " +
                "control character.");
        }
    }

    /// <summary>
    /// Checks a name that the other server gave to something of its own. Such a name can hold
    /// almost anything, so only what is surely a mistake is refused: nothing at all, a control
    /// character, and a space at either end.
    /// </summary>
    private static void CheckNameOnServer(string value, string what)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > MaxNameOnServerLength
            || value.Any(char.IsControl)
            || value != value.Trim())
        {
            throw new ArgumentException(
                $"The {what} '{value}' must be 1 to {MaxNameOnServerLength} characters, have no line break or " +
                "other control character, and not start or end with a space.");
        }
    }
}
