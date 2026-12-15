namespace AbcDw;

/// <summary>
/// Asks the database which login the controller is signed in as, and whether that login may
/// do anything at all on the server.
/// </summary>
/// <remarks>
/// It matters because SQL that users write runs as this login, with everything the login may
/// do: as a superuser that includes reading files on the server and every database on it.
/// </remarks>
public sealed record GetLoginQuery : ISqlQuery<SqlLogin>;

/// <summary>The login a controller is signed in as.</summary>
/// <param name="Name">The login, as the database knows it.</param>
/// <param name="IsSuperuser">
/// Whether the login is one the server holds to no rule: a superuser on PostgreSQL, a member
/// of <c>sysadmin</c> on SQL Server.
/// </param>
public sealed record SqlLogin(string Name, bool IsSuperuser);
