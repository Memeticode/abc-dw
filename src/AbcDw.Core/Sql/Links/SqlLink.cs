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

    /// <summary>
    /// How what passes between the database and the other server is protected on its way,
    /// the password the link signs in with included. A link that says nothing is encrypted
    /// when the other server offers it, which is what a link is as it comes.
    /// </summary>
    public SqlLinkEncryption Encryption { get; init; } = SqlLinkEncryption.Prefer;
}

/// <summary>How the connection a link makes to the other server is protected on its way.</summary>
public enum SqlLinkEncryption
{
    /// <summary>
    /// Encrypted when the other server offers it, and not when it does not. Nothing checks
    /// who answers. Someone on the way can make the two talk in the open.
    /// </summary>
    Prefer,

    /// <summary>
    /// Always encrypted: a server that offers no encryption is not connected to. Who answers
    /// is not checked, so it keeps out who listens and not who stands in for the server.
    /// </summary>
    Require,

    /// <summary>
    /// Always encrypted, and the server proves who it is: its certificate has to be issued by
    /// an authority that the server of this database trusts, for the name the link connects
    /// to. It keeps out who listens and who stands in for the server.
    /// </summary>
    VerifyFull,

    /// <summary>
    /// Something else, which a link was given by other means than this model. It is what
    /// such a link is read as. No link is made or changed to it.
    /// </summary>
    Other,
}

/// <summary>The kinds of server a link can go to.</summary>
public enum SqlLinkKind
{
    /// <summary>A PostgreSQL server.</summary>
    Postgres,

    /// <summary>A Microsoft SQL Server, signed in to with a login of its own and a password.</summary>
    SqlServer,
}
