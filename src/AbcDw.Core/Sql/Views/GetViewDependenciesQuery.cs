using System.Collections.Generic;

namespace AbcDw;

/// <summary>
/// Lists the tables, views, and functions of this database that a view reads from directly,
/// in name order, according to database metadata.
/// </summary>
/// <remarks>
/// <para>
/// What is listed is what the view names. On an engine that lets a table be dropped while a
/// view reads it, a name in the answer can be that of something that is no longer there.
/// </para>
/// <para>
/// The query fails with <see cref="NotSupportedException"/> when the view names something the
/// database cannot tell the place of: something outside this database, or something named
/// without its schema.
/// </para>
/// </remarks>
public sealed record GetViewDependenciesQuery(SqlObjectName View) : ISqlQuery<IReadOnlyList<SqlObjectName>>;
