namespace AbcDw;

/// <summary>
/// Where a controller connects, as its connection settings say: enough for a person to tell
/// which database it is, and nothing that would let them connect to it, such as a password.
/// </summary>
/// <param name="Server">
/// The server as the settings name it, with its port when the engine connects by port, for
/// example <c>db.example.com:5432</c>. Null when the settings name none.
/// </param>
/// <param name="Database">
/// The database on that server. Null when the settings leave the choice to the server.
/// </param>
/// <param name="User">
/// The login the controller connects as. Null when the settings name none, for example when
/// the server recognizes the account the application runs under.
/// </param>
/// <remarks>
/// This is what the settings say, not what the server answers. It is known without
/// connecting, so it can be shown for a database that does not answer.
/// </remarks>
public sealed record SqlConnectionInfo(string? Server, string? Database, string? User);
