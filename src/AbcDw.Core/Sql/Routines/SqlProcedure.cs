#nullable enable

using System.Collections.Generic;

namespace AbcDw;

public sealed class SqlProcedure : SqlObject
{
    public override SqlObjectKind Kind => SqlObjectKind.Procedure;

    /// <summary>Parameters in declaration order.</summary>
    public IReadOnlyList<SqlRoutineParameter> Parameters { get; init; } = [];

    /// <summary>The procedure body in the database engine's own SQL dialect.</summary>
    public required string Definition { get; init; }

    /// <summary>
    /// The role the procedure runs as, whoever calls it, or null for a procedure that runs
    /// as its caller. A procedure that runs as a role has the rights of the role and no
    /// others, and can be called only by those who have the role. The database has to have
    /// what <see cref="CreateRunAsRoutineCommand"/> makes for the role. An engine whose
    /// <see cref="ISqlDialect.RunsAsRoles"/> is false runs the procedure as its caller.
    /// </summary>
    public string? RunsAs { get; init; }
}
