namespace AbcDw;

/// <summary>A check of a reference's table: the check as the database has it, and the condition it was given.</summary>
/// <param name="Check">The check as the database has it, with its name and its definition in the engine's SQL.</param>
/// <param name="Condition">
/// The condition the check was given when it was added through AbcDw, as the reference
/// registry recorded it. Null for a check that was made by other means.
/// </param>
public sealed record ReferenceDataCheck(SqlCheck Check, SqlCheckCondition? Condition)
{
    /// <summary>
    /// The check in words, such as <c>price is at least 0</c>, or, for one made by other
    /// means, its definition in the engine's SQL.
    /// </summary>
    /// <param name="columns">The columns of the reference, which say how the values of the check are written.</param>
    public string Describe(IReadOnlyList<SqlColumn> columns) => Condition is null
        ? Check.Definition
        : SqlCheckRules.Describe(
            Condition, columns.FirstOrDefault(column => column.Name == Condition.Column)?.DataKind);
}
