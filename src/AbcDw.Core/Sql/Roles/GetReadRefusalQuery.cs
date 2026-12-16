namespace AbcDw;

/// <summary>
/// Asks whether the rows of a table or view can be read as a role, without reading one of
/// them. The answer is null when they can, and else why they cannot, in words.
/// </summary>
/// <param name="Source">The table or view.</param>
/// <param name="RunAs">The role, and the routine that statements are run as it through.</param>
/// <remarks>
/// <para>
/// It is for saying ahead of time that a statement someone wrote, which is run as the role,
/// will be refused what it reads. Whether it is depends on how the engine holds a view to
/// what its reader may read. Where a view reads its tables with the rights of whom it belongs
/// to, the role needs the view and nothing else. Where what a view reads is asked of whoever
/// reads the view, the role needs that too, unless the view and what it reads have one owner.
/// </para>
/// <para>
/// The database has to have what <see cref="CreateRunAsRoutineCommand"/> makes for the role.
/// </para>
/// </remarks>
public sealed record GetReadRefusalQuery(SqlObjectName Source, SqlRunAs RunAs) : ISqlQuery<string?>;
