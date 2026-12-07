namespace AbcDw;

/// <summary>
/// Reads a link as the database has it: where it goes and the login it signs in with. The
/// answer is null when there is no link of that name. A password is never part of it.
/// </summary>
/// <param name="Name">The link's name.</param>
public sealed record GetLinkQuery(string Name) : ISqlQuery<SqlLink?>;
