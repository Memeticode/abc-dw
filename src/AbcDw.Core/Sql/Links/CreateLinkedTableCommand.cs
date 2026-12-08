namespace AbcDw;

/// <summary>
/// Creates a linked table: a table in this database that holds no rows of its own and reads
/// a relation at the other end of a link whenever it is read. PostgreSQL calls it a foreign table.
/// </summary>
/// <param name="Name">The schema and name the linked table is to have in this database.</param>
/// <param name="Link">The name of the link it reads through.</param>
/// <param name="Relation">The schema and name of the relation in the other database.</param>
/// <param name="Columns">
/// The columns of that relation the linked table is to have, under the names they have
/// there. At least one is needed.
/// </param>
/// <remarks>
/// <para>
/// Each column gets the type its column has in the other database at this moment. From then
/// on the linked table holds every value it reads to that type: when the other column later
/// holds something that does not fit, reading fails instead of passing it on.
/// </para>
/// <para>
/// The command reads through the new table once, so a relation the link's login may not read
/// is refused here and not when it is first used. It fails with
/// <see cref="InvalidOperationException"/> when there is no such link, relation, or column,
/// when a column has a type no <see cref="SqlDataKind"/> represents, when the other server
/// cannot be reached or refuses, and when something already has the name.
/// </para>
/// </remarks>
public sealed record CreateLinkedTableCommand(
    SqlObjectName Name, string Link, SqlObjectName Relation, IReadOnlyList<SqlColumnName> Columns) : ISqlCommand;
