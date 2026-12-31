namespace AbcDw.Semantic;

/// <summary>
/// Names one population: every entity of it, taken together.
/// </summary>
/// <remarks>
/// A population is named by its plural ID: <c>{"population": "calls"}</c>. Some of a
/// population's entities are no population of their own: they are a subset of it, or are
/// said by a condition where they are meant, as what an expression takes of them with
/// <c>where</c>, or the filter of a node of a query or of a measure.
/// </remarks>
public sealed record PopulationRef
{
    /// <summary>The plural ID of the population that is meant.</summary>
    public string? Population { get; init; }

    /// <summary>The reference to the population with a plural ID.</summary>
    public static PopulationRef Of(string pluralId) => new() { Population = pluralId };

    /// <summary>What it names, as a message says it: <c>population 'calls'</c>.</summary>
    public string InWords => $"population '{Population}'";

    /// <summary>Checks that the reference names a population by an ID.</summary>
    /// <exception cref="ArgumentException">
    /// It names nothing, or names what cannot be an ID. Whether the model has the population
    /// it names is told by <see cref="SemanticModel.ResolvePopulation"/>.
    /// </exception>
    public void Check()
    {
        if (Population is not { } population)
        {
            throw new ArgumentException("A reference to a population names nothing. It says population with the plural ID of one.");
        }

        DefinitionRules.CheckId("the population a reference names", population);
    }
}
