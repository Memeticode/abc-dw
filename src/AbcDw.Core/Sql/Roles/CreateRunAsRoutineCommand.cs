namespace AbcDw;

/// <summary>
/// Creates the routine through which a statement is run as a role, for
/// <see cref="GetRowsQuery.RunAs"/>, or makes it anew when it is there.
/// </summary>
/// <param name="RunAs">The role, and the name the routine is to have.</param>
/// <remarks>
/// <para>
/// A statement that is run through it has the rights of the role and no others, whoever
/// asked for it to be run, and nothing in the statement can give it more: the database does
/// not let what runs inside the routine become anyone else. So SQL that was written by
/// someone who is held to the role can be run by a login that may do more.
/// </para>
/// <para>
/// Only those who have the role may use the routine, since using it is doing what the role
/// may do. The schema it is made in is one the role may own objects in.
/// </para>
/// <para>
/// How it is done is the engine's own. Where a routine can run with the rights of the role
/// it belongs to, the routine is the role's. Where statements run as users and never as
/// roles, the command also makes a user that nobody signs in as, which has the role and
/// nothing else, and the routine runs as that user: so does a procedure whose
/// <see cref="SqlProcedure.RunsAs"/> is the role.
/// </para>
/// </remarks>
public sealed record CreateRunAsRoutineCommand(SqlRunAs RunAs) : ISqlCommand;

/// <summary>A role that statements are run as, and the routine they are run through.</summary>
/// <param name="Role">The role.</param>
/// <param name="Routine">The routine that <see cref="CreateRunAsRoutineCommand"/> made for the role.</param>
public sealed record SqlRunAs(string Role, SqlObjectName Routine);
