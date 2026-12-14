namespace AbcDw;

/// <summary>
/// Drops a check from a table. Does nothing when the table does not exist or has no check of
/// that name.
/// </summary>
/// <param name="Table">The table the check is on.</param>
/// <param name="Name">The name of the check.</param>
public sealed record DropCheckCommand(SqlObjectName Table, string Name) : ISqlCommand;
