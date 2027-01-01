using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// What a reader can choose of a selection a report declares, as a question to the semantic
/// layer: the entities of the selection's population, each with its key and with what stands
/// for it where it is shown, in the order of that.
/// </summary>
/// <remarks>
/// <para>
/// It is made by <see cref="ReportDefinition.OptionsOf"/> and asked like any query: as the
/// person asking may read the population, under what the application narrows them by. So a
/// control that offers the options shows no entity a page of the report could not show.
/// </para>
/// <para>
/// The options are those of the population, whatever else is set: a selection is not
/// narrowed by the period beside it, nor by what was chosen of it already.
/// </para>
/// </remarks>
public sealed class ReportOptions
{
    /// <summary>The ID of the one node of <see cref="Query"/>: a row for each entity that can be chosen.</summary>
    public const string Node = "options";

    /// <summary>The output that holds the key of an entity: what is given back as the value of the selection.</summary>
    public const string Key = "key";

    /// <summary>The output that holds what stands for an entity, where the population names a field for that other than its key.</summary>
    public const string Label = "label";

    /// <summary>The plural ID of the population whose entities are chosen.</summary>
    public required string Population { get; init; }

    /// <summary>
    /// The question, or null when there is none to ask: the selection does not hold against
    /// the model (<see cref="Errors"/>), or what was typed can match no entity
    /// (<see cref="MatchesNothing"/>).
    /// </summary>
    public SemanticQuery? Query { get; init; }

    /// <summary>Whether each entity comes with a <see cref="Label"/>. Without one, an entity is shown by its key.</summary>
    public bool HasLabel { get; init; }

    /// <summary>
    /// Whether what was typed can match no entity, so that there is nothing to ask: text,
    /// where entities are told apart by a number and nothing that is a text stands for them.
    /// </summary>
    public bool MatchesNothing { get; init; }

    /// <summary>
    /// Why the selection has no options as the model is now: its population is not there, or
    /// its entities are not told apart by one field that holds a text or an integer. Each as
    /// describing the report tells it, with a path into the report.
    /// </summary>
    public IReadOnlyList<ReportError> Errors { get; init; } = [];
}
