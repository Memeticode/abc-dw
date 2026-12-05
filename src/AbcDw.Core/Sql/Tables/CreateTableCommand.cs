namespace AbcDw;

/// <summary>
/// Creates a table with the given columns, key, indexes, and foreign keys. Fails when the
/// table already exists. Everything is created together: if any part fails, there is no table.
/// </summary>
/// <remarks>
/// The columns must follow <see cref="SqlColumnRules"/>, the indexes <see cref="SqlIndexRules"/>,
/// and the foreign keys <see cref="SqlForeignKeyRules"/>. A text column with no max length
/// that is part of the key, of an index's key, or of a foreign key is created with one, as
/// <see cref="SqlColumn.MaxLength"/> describes. The command fails with <see cref="InvalidOperationException"/>
/// when a foreign key refers to a table that does not exist, or when the name of an index or
/// foreign key is already taken in the schema, as <see cref="CreateIndexCommand"/> and
/// <see cref="CreateForeignKeyCommand"/> describe.
/// </remarks>
public sealed record CreateTableCommand(SqlTable Table) : ISqlCommand;
