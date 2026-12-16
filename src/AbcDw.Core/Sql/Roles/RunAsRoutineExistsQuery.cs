namespace AbcDw;

/// <summary>
/// Asks whether the database has the routine that <see cref="CreateRunAsRoutineCommand"/>
/// makes for a role: whether statements can be run as the role here.
/// </summary>
/// <param name="RunAs">The role, and the name of its routine.</param>
/// <remarks>
/// What kind of routine it is depends on the engine, so it is asked for by what it is for
/// and not as a function or a procedure.
/// </remarks>
public sealed record RunAsRoutineExistsQuery(SqlRunAs RunAs) : ISqlQuery<bool>;
