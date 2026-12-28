namespace AbcDw.Server;

// The JSON documents the connection endpoints take and return. A password is taken, and is
// part of no answer.

/// <summary>A connection as it was recorded: where it goes and the login it signs in with.</summary>
/// <param name="Id">The connection's ID.</param>
/// <param name="Kind">What kind of server it goes to.</param>
/// <param name="Server">The server's host name or address.</param>
/// <param name="Port">The port the server listens on.</param>
/// <param name="Database">The database on the server that the connection itself goes to.</param>
/// <param name="Login">The login the connection signs in with.</param>
/// <param name="Encryption">
/// How what passes between the database and the server is protected on its way, the password
/// included: <c>Prefer</c>, encrypted when the server offers it, <c>Require</c>, always
/// encrypted, or <c>VerifyFull</c>, always encrypted and with the server's certificate checked.
/// </param>
/// <param name="PasswordSecret">
/// The name of the secret the connection signs in with, or null for one whose password was
/// typed. Never the password, which no answer holds.
/// </param>
public sealed record ConnectionDto(
    string Id,
    SqlLinkKind Kind,
    string Server,
    int Port,
    string Database,
    string Login,
    SqlLinkEncryption Encryption,
    string? PasswordSecret)
{
    public static ConnectionDto From(DataConnection connection) => new(
        connection.Id,
        connection.Kind,
        connection.Server,
        connection.Port,
        connection.Database,
        connection.Login,
        connection.Encryption,
        connection.PasswordSecret);
}

/// <summary>
/// The request to make a connection, to show what making it would do, or to try where it
/// would go.
/// </summary>
/// <param name="Id">The ID the connection is to have. It plays no part in trying.</param>
/// <param name="Kind">What kind of server the connection goes to.</param>
/// <param name="Server">The server's host name or address.</param>
/// <param name="Port">The port the server listens on. Left out, it is the usual port of the kind.</param>
/// <param name="Database">The database on the server that the connection itself goes to.</param>
/// <param name="Login">The login the connection signs in with.</param>
/// <param name="Password">
/// The login's password, typed. It is handed to the database and kept nowhere else. Given, or
/// <paramref name="PasswordSecret"/> is, and not both.
/// </param>
/// <param name="Encryption">
/// How the connection is to be encrypted: <c>Prefer</c>, <c>Require</c>, or <c>VerifyFull</c>.
/// Left out, it is <c>Prefer</c>: encrypted when the server offers it.
/// </param>
/// <param name="PasswordSecret">
/// The name of a secret of the deployment whose value is the login's password. The name is
/// recorded with the connection, and the value is handed to the database.
/// </param>
public sealed record CreateConnectionRequest(
    string? Id,
    SqlLinkKind? Kind,
    string? Server,
    int? Port,
    string? Database,
    string? Login,
    string? Password,
    SqlLinkEncryption? Encryption = null,
    string? PasswordSecret = null)
{
    /// <summary>The connection the request asks for. What was left out is left for the rules to refuse.</summary>
    public DataConnection ToConnection(SqlLinkKind kind) => new()
    {
        Id = Id ?? "",
        Kind = kind,
        Server = Server ?? "",
        Port = Port ?? SqlLinkRules.DefaultPort(kind),
        Database = Database ?? "",
        Login = Login ?? "",
        Encryption = Encryption ?? SqlLinkEncryption.Prefer,
        PasswordSecret = string.IsNullOrWhiteSpace(PasswordSecret) ? null : PasswordSecret.Trim(),
    };
}

/// <summary>The request to change where a connection goes, the login it signs in with, and its password.</summary>
/// <param name="Server">The server's host name or address.</param>
/// <param name="Port">The port the server listens on. Left out, it is the usual port of the connection's kind.</param>
/// <param name="Database">The database on the server that the connection itself goes to.</param>
/// <param name="Login">The login the connection signs in with.</param>
/// <param name="Password">The new password. Left out, the database keeps the one it has.</param>
/// <param name="Encryption">How the connection is to be encrypted from now on. Left out, it stays as it is.</param>
/// <param name="PasswordSecret">
/// The name of a secret whose value is the password from now on, in place of a typed one.
/// With neither this nor <paramref name="Password"/>, the connection signs in as it did.
/// </param>
public sealed record ChangeConnectionRequest(
    string? Server,
    int? Port,
    string? Database,
    string? Login,
    string? Password,
    SqlLinkEncryption? Encryption = null,
    string? PasswordSecret = null)
{
    public DataConnection ToConnection(DataConnection current) => new()
    {
        Id = current.Id,
        Kind = current.Kind,
        Server = Server ?? "",
        Port = Port ?? SqlLinkRules.DefaultPort(current.Kind),
        Database = Database ?? "",
        Login = Login ?? "",
        Encryption = Encryption ?? current.Encryption,

        // A typed password takes the place of a secret, a secret that of whatever was there,
        // and a change that gives neither leaves how the connection signs in as it is.
        PasswordSecret = !string.IsNullOrWhiteSpace(PasswordSecret) ? PasswordSecret.Trim()
            : Password is not null ? null
            : current.PasswordSecret,
    };
}

/// <summary>What trying where a connection would go found. Nothing was made or kept.</summary>
/// <param name="Reached">Whether the server answered.</param>
/// <param name="Version">The server's version in its own words, or null when it was not reached.</param>
/// <param name="Databases">The databases on the server that take connections, in order. Empty when it was not reached.</param>
/// <param name="Error">Why the server was not reached, or null when it was.</param>
public sealed record ConnectionTestDto(bool Reached, string? Version, IReadOnlyList<string> Databases, string? Error)
{
    public static ConnectionTestDto From(SqlLinkTest test) => new(test.Reached, test.Version, test.Databases, test.Error);
}

/// <summary>What a connection looks like at the moment it was asked.</summary>
/// <param name="Reached">Whether the server answered.</param>
/// <param name="Version">The server's version in its own words, or null when it was not reached.</param>
/// <param name="Databases">The databases on the server that take connections, in order. Empty when it was not reached.</param>
/// <param name="Error">Why the server was not reached, or null when it was.</param>
/// <param name="Problems">
/// What no longer agrees between the connection as it was recorded and its link in the
/// database, in words. Empty when they agree.
/// </param>
public sealed record ConnectionStateDto(
    bool Reached, string? Version, IReadOnlyList<string> Databases, string? Error, IReadOnlyList<string> Problems)
{
    public static ConnectionStateDto From(DataConnectionState state) => new(
        state.Reached, state.Version, state.Databases, state.Error, state.Problems);
}

/// <summary>What this deployment's database can do with connections of a kind.</summary>
/// <param name="Kind">The kind of connection.</param>
/// <param name="Availability">
/// <c>Available</c> when connections of the kind can be made, <c>CanBeEnabled</c> when
/// something is missing that can be installed where connections are managed, and <c>NotAvailable</c>
/// when nothing AbcDw may do changes that.
/// </param>
/// <param name="Reason">Why connections of the kind cannot be made as things are. Null when they can.</param>
/// <param name="Definitions">
/// Whether the constraints and indexes of the tables a connection of the kind reaches can be
/// read, with the same three answers. That can need more of the database than a connection
/// does: connections are made, and rows read through them, while it is missing.
/// </param>
/// <param name="DefinitionsReason">Why they cannot be read as things are. Null when they can.</param>
/// <param name="Encryptions">
/// The ways a connection of the kind can be encrypted here, the least guarded first. A
/// connection is made or changed to one of them only.
/// </param>
/// <param name="EncryptionNote">
/// Why the encryption of a connection of the kind cannot be chosen freely here, and what
/// decides it instead. Null when every way can be chosen.
/// </param>
public sealed record ConnectionKindDto(
    SqlLinkKind Kind,
    SqlLinkAvailability Availability,
    string? Reason,
    SqlLinkAvailability Definitions,
    string? DefinitionsReason,
    IReadOnlyList<SqlLinkEncryption> Encryptions,
    string? EncryptionNote)
{
    public static ConnectionKindDto From(SqlLinkKindState state) => new(
        state.Kind,
        state.Availability,
        state.Reason,
        state.Definitions,
        state.DefinitionsReason,
        state.Encryptions,
        state.EncryptionNote);
}
