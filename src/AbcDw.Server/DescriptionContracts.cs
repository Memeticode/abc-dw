namespace AbcDw.Server;

/// <summary>
/// The request to give a reference, a data source, or a dataset another description, or to
/// take its description away.
/// </summary>
/// <param name="Description">
/// The description, in plain text, or null to take it away. Text that is empty or only spaces
/// counts as none. At most 2,000 characters.
/// </param>
/// <param name="Comment">Why it is described so. Kept with the change, in the history of what is described.</param>
public sealed record SetDescriptionRequest(string? Description, string? Comment = null);
