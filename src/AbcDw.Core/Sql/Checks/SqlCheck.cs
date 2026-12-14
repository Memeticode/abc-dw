namespace AbcDw;

/// <summary>A check of a table, as the database has it: a condition every row of the table meets.</summary>
/// <param name="Name">The name the database knows the check by.</param>
/// <param name="Columns">The columns the condition reads, in table order.</param>
/// <param name="Definition">
/// The condition in the engine's own SQL, as the database gives it back, which need not be
/// how it was written: <c>((price &gt;= (0)::numeric))</c> on PostgreSQL, or
/// <c>([price]&gt;=(0))</c> on SQL Server.
/// </param>
/// <remarks>
/// A row meets the condition when it is true, and also when it cannot be told because a
/// column it reads holds null. <see cref="CreateCheckCommand"/> adds one to a table from a
/// <see cref="SqlCheckCondition"/>, and <see cref="DropCheckCommand"/> takes one away.
/// </remarks>
public sealed record SqlCheck(string Name, IReadOnlyList<SqlColumnName> Columns, string Definition);
