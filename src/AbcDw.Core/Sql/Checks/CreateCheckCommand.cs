namespace AbcDw;

/// <summary>Adds a check to an existing table: from then on, every row meets the condition.</summary>
/// <param name="Table">The table.</param>
/// <param name="Name">The name the check is to have.</param>
/// <param name="Condition">The condition, which follows <see cref="SqlCheckRules"/>.</param>
/// <remarks>
/// <para>
/// The command fails with <see cref="ArgumentException"/> when the condition breaks a rule of
/// <see cref="SqlCheckRules"/> for the table's columns, and with
/// <see cref="InvalidOperationException"/> when the table does not exist, the name is already
/// taken in the schema by a constraint of any table or by a table, view, procedure, or
/// function, or rows the table already holds do not meet the condition. That last message
/// says the condition in words, how many rows do not meet it, and the keys of the first few.
/// </para>
/// <para>
/// A row that holds null in a column the condition reads meets it. Whether a column allows
/// null is how a value is required.
/// </para>
/// </remarks>
public sealed record CreateCheckCommand(SqlObjectName Table, string Name, SqlCheckCondition Condition) : ISqlCommand;
