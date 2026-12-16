namespace AbcDw;

/// <summary>
/// Reads the primary keys and the foreign keys of several relations at once, as the database
/// has them: one relation's next to another's, so that what refers to what among them can be
/// drawn. A relation that is not there, or has no key, has nothing in the answer.
/// </summary>
/// <param name="Relations">The relations. One that is named twice is read once.</param>
/// <remarks>
/// <para>
/// Each key is described as <see cref="GetRelationConstraintsQuery"/> describes it, and the
/// relations are read together, in one question to the database, however many there are.
/// What a foreign key refers to is told whether or not it is among the relations asked about.
/// </para>
/// <para>
/// The answer is in order of the relations' schemas and names, and the keys of each in order
/// of their names. The query fails with <see cref="ArgumentException"/> for a relation whose
/// schema or name the model cannot write.
/// </para>
/// </remarks>
public sealed record GetRelationKeysQuery(IReadOnlyList<SqlObjectName> Relations)
    : ISqlQuery<IReadOnlyList<SqlRelationKeys>>;

/// <summary>The keys of one relation.</summary>
/// <param name="Relation">The relation.</param>
/// <param name="Keys">
/// Its primary key, when it has one, and its foreign keys, in order of their names. Each is
/// of kind <see cref="SqlRelationConstraintKind.PrimaryKey"/> or
/// <see cref="SqlRelationConstraintKind.ForeignKey"/>.
/// </param>
public sealed record SqlRelationKeys(SqlObjectName Relation, IReadOnlyList<SqlRelationConstraint> Keys);
