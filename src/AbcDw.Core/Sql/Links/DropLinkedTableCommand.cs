namespace AbcDw;

/// <summary>
/// Drops a linked table. Does nothing when it does not exist. The relation it reads, on the
/// other server, is left as it is.
/// </summary>
/// <param name="Name">The schema and name of the linked table in this database.</param>
public sealed record DropLinkedTableCommand(SqlObjectName Name) : ISqlCommand;
