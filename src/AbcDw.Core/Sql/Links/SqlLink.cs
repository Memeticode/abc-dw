namespace AbcDw;

/// <summary>
/// A link from the database to another server, through which the database itself reads that
/// server's tables where they are.
/// </summary>
/// <remarks>
/// <para>
/// A link is an object of the database, like a table: PostgreSQL keeps it as a foreign server
/// with a user mapping. The database keeps the password the link signs in with. The model
/// hands a password to the database and never reads one back: a <see cref="SqlLink"/> has no
/// place for it.
/// </para>
/// <para>
/// A link goes to one database on the other server. Which kinds of link a database can make
/// depends on its engine and on what is installed in it, as <see cref="GetLinkKindsQuery"/> tells.
/// </para>
/// </remarks>
public sealed record SqlLink
{
    /// <summary>
    /// The link's name in the database. It must be 1 to <see cref="SqlLinkRules.MaxNameLength"/>
    /// characters, start with a letter or underscore, and contain only ASCII letters, digits,
    /// and underscores.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>What kind of server the link goes to.</summary>
    public required SqlLinkKind Kind { get; init; }

    /// <summary>The other server's host name or address.</summary>
    public required string Server { get; init; }

    /// <summary>The port the other server listens on.</summary>
    public required int Port { get; init; }

    /// <summary>The database on the other server that the link goes to.</summary>
    public required string Database { get; init; }

    /// <summary>The login the link signs in with on the other server.</summary>
    public required string User { get; init; }
}

/// <summary>The kinds of server a link can go to.</summary>
public enum SqlLinkKind
{
    /// <summary>A PostgreSQL server.</summary>
    Postgres,
}
