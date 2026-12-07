namespace AbcDw;

/// <summary>
/// Changes where a link goes and the login it signs in with, and its password when one is given.
/// </summary>
/// <param name="Link">
/// The link as it is to be. It is found by its name. Its kind cannot be changed.
/// </param>
/// <param name="Password">The new password, or null to keep the one the database has.</param>
/// <remarks>
/// Everything that reads through the link reads from where it goes after the change. The
/// command fails with <see cref="InvalidOperationException"/> when there is no link of that
/// name or it is of another kind.
/// </remarks>
public sealed record AlterLinkCommand(SqlLink Link, SqlSecret? Password = null) : ISqlCommand;
