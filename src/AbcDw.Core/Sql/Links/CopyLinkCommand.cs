namespace AbcDw;

/// <summary>
/// Makes a link the same as another link, except for the database it goes to: the same
/// server, port, login, and password. The link is created when there is none of that name,
/// and changed when there is.
/// </summary>
/// <param name="From">The name of the link to copy.</param>
/// <param name="Name">The name of the link to make or change.</param>
/// <param name="Database">The database on the other server that the link is to go to.</param>
/// <remarks>
/// <para>
/// One login on a server usually reaches several of its databases, and a link goes to one.
/// So the login is typed once, for one link, and this command gives it to the link of every
/// other database. The password is copied inside the database: it is in no value that is
/// sent, and in no statement.
/// </para>
/// <para>
/// The command fails with <see cref="InvalidOperationException"/> when there is no link
/// named <paramref name="From"/>.
/// </para>
/// </remarks>
public sealed record CopyLinkCommand(string From, string Name, string Database) : ISqlCommand;
