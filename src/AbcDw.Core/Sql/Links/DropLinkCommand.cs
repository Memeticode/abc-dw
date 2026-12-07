namespace AbcDw;

/// <summary>
/// Drops a link, and with it the password the database kept for it. Does nothing when there
/// is no link of that name.
/// </summary>
/// <param name="Name">The link's name.</param>
/// <remarks>
/// The command fails with <see cref="InvalidOperationException"/> when something in the
/// database still reads through the link. What reads through it is dropped first.
/// </remarks>
public sealed record DropLinkCommand(string Name) : ISqlCommand;
