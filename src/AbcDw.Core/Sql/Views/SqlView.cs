#nullable enable

using System.Collections.Generic;

namespace AbcDw;

public sealed class SqlView : SqlObject
{
    public override SqlObjectKind Kind => SqlObjectKind.View;

    /// <summary>The view's SELECT statement in the database engine's own SQL dialect.</summary>
    public required string Definition { get; init; }

    /// <summary>
    /// Output columns in select order, as reported by the database.
    /// Empty when the view has not been created yet.
    /// </summary>
    public IReadOnlyList<SqlColumn> Columns { get; init; } = [];

    /// <summary>
    /// The role the view belongs to, or null for a view that is left with the login that
    /// makes it. A view reads its tables with the rights of whom it belongs to, so a view
    /// that belongs to a role can read only what the role may read, whoever reads the view.
    /// As a view is read back from the database, this is whom it belongs to there. An engine
    /// whose <see cref="ISqlDialect.RunsAsRoles"/> is false leaves the view with its maker.
    /// </summary>
    public string? Owner { get; init; }
}
