namespace AbcDw;

/// <summary>
/// Reads the constraints of anything rows can be read from, as the database has them, in order
/// of their names. The answer is null when there is no such relation, and empty when it has
/// none, as a view never has.
/// </summary>
/// <remarks>
/// <para>
/// The constraints are described and not modelled. Whatever the engine allows is among them,
/// also what <see cref="SqlForeignKey"/> cannot describe, such as a foreign key that can be
/// deferred, and each comes with the engine's own words for it. So the answer is for showing
/// what a relation is made of, not for making another one like it.
/// </para>
/// <para>
/// That a column must have a value is not among them: it is told with the column, by
/// <see cref="GetRelationColumnsQuery"/>. The query fails with <see cref="ArgumentException"/>
/// for a relation whose schema or name the model cannot write, which
/// <see cref="GetRelationsQuery"/> does not list either.
/// </para>
/// </remarks>
public sealed record GetRelationConstraintsQuery(SqlObjectName Relation) : ISqlQuery<IReadOnlyList<SqlRelationConstraint>?>
{
    /// <summary>
    /// Whether only the constraints that say which columns tell a row from every other are
    /// read: the primary key and the unique constraints. Some engines are asked for the other
    /// kinds apart, so whoever asks after keys often and shows no other constraint leaves
    /// them out. False unless it is set.
    /// </summary>
    public bool KeysOnly { get; init; }
}

/// <summary>A rule the rows of a relation keep, as the database that holds the relation has it.</summary>
/// <param name="Name">The constraint's name.</param>
/// <param name="Kind">What kind of rule it is.</param>
/// <param name="Columns">
/// The columns the rule is about, in the order the constraint has them. For a check they are
/// the columns its condition names.
/// </param>
/// <param name="ReferencedRelation">The relation the rows of a foreign key refer to. Null for every other kind.</param>
/// <param name="ReferencedColumns">
/// The columns of that relation that <paramref name="Columns"/> match, one for each and in the
/// same order. Empty for every kind but a foreign key.
/// </param>
/// <param name="Definition">
/// The whole rule in the engine's own SQL, such as <c>CHECK (amount > 0)</c> or
/// <c>FOREIGN KEY (customer_id) REFERENCES sales.customers(customer_id) ON DELETE CASCADE</c>.
/// PostgreSQL writes it. For SQL Server, which does not, it is written the way the constraint
/// would be declared. SQL Server shows the condition of a check only to a login that may see
/// definitions: for any other, the rule says in place of the condition that there is one the
/// login may not see.
/// </param>
/// <param name="IsValidated">
/// Whether the database vouches that every row keeps the rule. False when the constraint was
/// added without the rows that were there being checked, or is switched off.
/// </param>
public sealed record SqlRelationConstraint(
    string Name,
    SqlRelationConstraintKind Kind,
    IReadOnlyList<string> Columns,
    SqlObjectName? ReferencedRelation,
    IReadOnlyList<string> ReferencedColumns,
    string Definition,
    bool IsValidated);

/// <summary>The kinds of rule a relation's rows can be held to.</summary>
public enum SqlRelationConstraintKind
{
    /// <summary>The columns that identify a row: no two rows hold the same values in them, and none holds null.</summary>
    PrimaryKey,

    /// <summary>No two rows hold the same values in the columns.</summary>
    Unique,

    /// <summary>The values in the columns match those of a row of another relation, or of the same one.</summary>
    ForeignKey,

    /// <summary>A condition every row meets.</summary>
    Check,

    /// <summary>No two rows are in each other's way, as told by an operator for each column. PostgreSQL only.</summary>
    Exclusion,
}
