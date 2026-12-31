namespace AbcDw.Semantic;

/// <summary>Whether an expression is about one member of a population or about all of them together.</summary>
public enum ExpressionLevel
{
    /// <summary>It has a value for each member, such as the status of a sales order.</summary>
    Member,

    /// <summary>It has one value for all the members together, such as their total amount.</summary>
    Set,
}

/// <summary>
/// What an expression gives, worked out against a model: a value of a kind, one entity of a
/// population, or many entities of one, with the forms a value is held in, and whether it is
/// of one member or of the set.
/// </summary>
/// <remarks>
/// It gives one of three things, and says which by <see cref="Kind"/>, <see cref="Entity"/>,
/// or <see cref="Population"/>. Many entities of a population are no list of values: they
/// have no <see cref="Forms"/>, and what is done with them is an operation, not a function.
/// The <see cref="Level"/> is told apart from all three. The orders of a customer are many
/// entities for each member, and the members at hand are many entities that are the set.
/// </remarks>
public sealed class ExpressionResult
{
    /// <summary>
    /// Whether it is of one member or of the set. Null for what is the same either way: a
    /// stated value, and anything made of stated values alone.
    /// </summary>
    public ExpressionLevel? Level { get; init; }

    /// <summary>The kind of the value, when it gives a value.</summary>
    public ValueKind? Kind { get; init; }

    /// <summary>The singular ID of the population, when it gives one entity of it and not a value.</summary>
    public string? Entity { get; init; }

    /// <summary>The plural ID of the population, when it gives many entities of it: all of them, or some.</summary>
    public string? Population { get; init; }

    /// <summary>The forms the value or the entity is held in, the outermost first. None for one.</summary>
    public IReadOnlyList<ValueForm> Forms { get; init; } = [];

    /// <summary>
    /// Whether it ranks the members: what it gives for one takes the others to tell, such as
    /// the tenth a member falls in by its amount, or anything worked out from that.
    /// </summary>
    /// <remarks>
    /// A rank holds only where it is settled which members there are, which is where a
    /// population tells its members apart: in a segment. It is no field of one entity, no
    /// condition that says who the members are, and nothing is made one of it.
    /// </remarks>
    public bool RanksMembers { get; init; }

    /// <summary>
    /// The value as it is written, when the expression is a value that is stated. Null for
    /// everything else: a function that asks for something written out, such as a number of
    /// groups, tells by it.
    /// </summary>
    public string? Stated { get; init; }

    /// <summary>Whether it gives one plain value that can be looked into: no list, no map, no entity, no entities, and no JSON.</summary>
    public bool IsOneValue => Kind is not null and not ValueKind.JSON && Forms.Count == 0;

    /// <summary>
    /// What it gives, in the words a message uses, such as <c>List of Text</c>,
    /// <c>entity 'customer'</c>, or <c>entities of population 'sales-orders'</c>.
    /// </summary>
    public string InWords =>
        string.Concat(Forms.Select(form => $"{form} of "))
        + (Kind?.ToString() ?? (Population is null ? $"entity '{Entity}'" : $"entities of population '{Population}'"));
}
