namespace AbcDw.Semantic;

/// <summary>
/// Something each member of a population has that the population can be told apart by: the
/// status of a sales order, the country it went to, the customer who placed it.
/// </summary>
/// <remarks>
/// <para>
/// A segment gives each member exactly one value, so that every member falls under one value
/// of it and what the population says of all its members can be said again for each value:
/// the total amount of the sales orders of each status.
/// </para>
/// <para>
/// What a member has for the segment is either a plain value, of a <see cref="Kind"/>, or one
/// of an entity, which <see cref="Target"/> names. The field says one of the two.
/// </para>
/// </remarks>
public sealed class PopulationSegmentField
{
    /// <summary>
    /// A stable ID, by which queries and mappings name the field. No other field of the
    /// population has it. It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the field is called where it is shown to people, when that is not its ID.</summary>
    public string? Name { get; init; }

    /// <summary>What the field means, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the field: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>The kind of the value a member has, when it is a plain value. Never <see cref="ValueKind.JSON"/>.</summary>
    public ValueKind? Kind { get; init; }

    /// <summary>The ID of the entity a member has one of, when it is no plain value.</summary>
    public string? Target { get; init; }

    /// <summary>
    /// What a member has for the segment, worked out from the fields of the entity: often one
    /// field, such as the status, or the way to one, such as the country of the customer.
    /// Null when it is not worked out but read from a mapping.
    /// </summary>
    /// <remarks>Whether it gives what the field says is told against the model, by <see cref="SemanticModel.Check"/>.</remarks>
    public Expression? Expression { get; init; }

    /// <summary>
    /// The values the segment has, as text, when they are known beforehand, such as
    /// <c>open</c>, <c>shipped</c>, and <c>cancelled</c>. None when they are whatever the data
    /// holds. Only a segment of plain values lists any.
    /// </summary>
    /// <remarks>Each is written as <see cref="ValueText"/> reads a value of the <see cref="Kind"/>.</remarks>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="population">The population that declares the field, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, the
    /// field says neither a kind nor an entity or says both, the kind does not exist or is
    /// JSON, the entity is not named by an ID, or a value is listed for an entity, is listed
    /// twice, or does not read as a value of the kind.
    /// </exception>
    public void Check(PopulationRef population)
    {
        ArgumentNullException.ThrowIfNull(population);
        DefinitionRules.CheckId($"a field of {population.InWords}", Id);
        var of = $"field '{Id}' of {population.InWords}";
        var label = $"Field '{Id}' of {population.InWords}";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);

        if ((Kind is null) == (Target is null))
        {
            throw new ArgumentException(
                $"{label} must say what a member has for it: either a kind of value or an entity, and not both.");
        }

        if (Kind is { } kind)
        {
            if (!Enum.IsDefined(kind))
            {
                throw new ArgumentException($"{label} has a kind of value that does not exist.");
            }

            if (kind is ValueKind.JSON)
            {
                throw new ArgumentException($"{label} cannot hold JSON, which is never looked into, so nothing can be told apart by it.");
            }
        }

        if (Target is { } target)
        {
            DefinitionRules.CheckId($"the entity that {of} leads to", target);
            if (Values.Count > 0)
            {
                throw new ArgumentException($"{label} leads to an entity, so it cannot list values.");
            }
        }

        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in Values)
        {
            if (value is null)
            {
                throw new ArgumentException($"{label} lists a value that is missing.");
            }

            if (!values.Add(value))
            {
                throw new ArgumentException($"{label} lists the value '{value}' more than once.");
            }

            if (Kind is { } listed && !ValueText.Reads(listed, value))
            {
                throw new ArgumentException(
                    $"{label} lists the value '{value}', which does not read as a value of kind {listed}. " +
                    $"Write {ValueText.WritingOf(listed)}.");
            }
        }
    }
}
