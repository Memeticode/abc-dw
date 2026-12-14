namespace AbcDw;

/// <summary>
/// Reads the comments of the tables of a schema, by the name of each table. A table with no
/// comment, or with one that says nothing, is not there. Empty when the schema does not exist.
/// Views are not read.
/// </summary>
public sealed record GetTableCommentsQuery(string Schema) : ISqlQuery<IReadOnlyDictionary<string, string>>;
