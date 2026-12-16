using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A connection: how the database gets into a server that holds data. It says where the
/// server is and which login to use, and it is made once, however many data sources are
/// later read from that server.
/// </summary>
/// <remarks>
/// <para>
/// A connection is a record in the <c>data_source_registry</c> schema and a link in the
/// database, as <see cref="SqlLink"/> describes, managed as one by
/// <see cref="DataConnectionController"/>. The database keeps the password with the link.
/// It is handed over when the connection is made or changed, and is no part of this class
/// or of the record.
/// </para>
/// <para>
/// A PostgreSQL connection always goes to one database on its server, so a connection names
/// the database it connects through. The other databases of the server are what it can see.
/// </para>
/// </remarks>
public sealed class DataConnection
{
    /// <summary>What the name of every connection's link starts with.</summary>
    public const string LinkPrefix = "connection_";

    /// <summary>
    /// The longest connection ID allowed. A link's name is at most
    /// <see cref="SqlLinkRules.MaxNameLength"/> characters, and <see cref="LinkPrefix"/> takes 11 of them.
    /// </summary>
    public const int MaxIdLength = 52;

    /// <summary>
    /// A stable ID, from which the name of the connection's link is made. It must be at most
    /// <see cref="MaxIdLength"/> characters, start with a lower-case letter or underscore, and
    /// contain only lower-case ASCII letters, digits, and underscores.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What kind of server the connection goes to.</summary>
    public SqlLinkKind Kind { get; init; } = SqlLinkKind.Postgres;

    /// <summary>The server's host name or address.</summary>
    public required string Server { get; init; }

    /// <summary>The port the server listens on.</summary>
    public required int Port { get; init; }

    /// <summary>The database on the server that the connection itself goes to.</summary>
    public required string Database { get; init; }

    /// <summary>The login the connection signs in with on the server.</summary>
    public required string Login { get; init; }

    /// <summary>
    /// How what passes between the database and the server is protected on its way, the
    /// password included. A connection that says nothing is encrypted when the server offers
    /// it, as a connection was before this could be said.
    /// </summary>
    public SqlLinkEncryption Encryption { get; init; } = SqlLinkEncryption.Prefer;

    /// <summary>
    /// The name of the secret whose value the connection signs in with, in the deployment's
    /// <see cref="SecretStore"/>, or null for a connection whose password was typed when it
    /// was made or changed.
    /// </summary>
    /// <remarks>
    /// Only the name is recorded. The value is handed to the database when the connection is
    /// made, and again whenever the secret is given another value, or the connection is told
    /// to take it again. A password that was typed is recorded nowhere.
    /// </remarks>
    public string? PasswordSecret { get; init; }

    /// <summary>The name of the link that the database keeps for the connection.</summary>
    public string Link => LinkOf(Id);

    /// <summary>The name of the link of the connection with the given ID.</summary>
    public static string LinkOf(string id) => LinkPrefix + id;

    /// <summary>Checks that an ID can name a connection.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="Id"/>.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, DataSource.IdPattern))
        {
            throw new ArgumentException(
                $"The connection ID '{id}' must be 1 to {MaxIdLength} characters, start with a lower-case letter " +
                "or underscore, and contain only lower-case ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>Checks that the connection can be made.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, or where the connection goes breaks a rule of <see cref="SqlLinkRules"/>.
    /// </exception>
    public void Check()
    {
        CheckId(Id);
        SqlLinkRules.Check(ToLink());
        if (PasswordSecret is not null)
        {
            SecretRules.CheckName(PasswordSecret);
        }
    }

    /// <summary>
    /// Whether this connection and another go to the same server, going by its kind, its name
    /// or address, and its port, whichever login and database each has. One server that is
    /// written in two ways, such as by its name and by its address, is not recognized.
    /// </summary>
    public bool IsToSameServerAs(DataConnection other) =>
        Kind == other.Kind && Port == other.Port && string.Equals(Server, other.Server, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a link goes and the login it signs in with, as it is written in messages.</summary>
    internal static string Describe(SqlLink link) =>
        $"{link.Server}:{link.Port}, database {link.Database}, as {link.User}, {SqlLinkRules.Describe(link.Encryption)}";

    /// <summary>The link the database keeps for the connection.</summary>
    public SqlLink ToLink() => new()
    {
        Name = Link,
        Kind = Kind,
        Server = Server,
        Port = Port,
        Database = Database,
        User = Login,
        Encryption = Encryption,
    };
}

/// <summary>What a connection looks like at the moment it was asked.</summary>
/// <param name="Version">The server's version in its own words, or null when it was not reached.</param>
/// <param name="Databases">
/// The names of the databases on the server that take connections, in order. Empty when the
/// server was not reached.
/// </param>
/// <param name="Error">Why the server was not reached, or null when it was. It never holds the password.</param>
/// <param name="Problems">
/// What no longer agrees between the connection as it was recorded and its link in the
/// database, in words. Empty when they agree.
/// </param>
public sealed record DataConnectionState(
    string? Version, IReadOnlyList<string> Databases, string? Error, IReadOnlyList<string> Problems)
{
    /// <summary>True when the server answered.</summary>
    public bool Reached => Error is null;
}
