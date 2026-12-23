namespace AbcDw.Semantic;

/// <summary>
/// The kinds of value a field or an expression of the semantic layer can have: one plain
/// value each, such as a name, an amount, or a date.
/// </summary>
/// <remarks>
/// <para>
/// A kind is never made of other kinds. A list or a map of values is said with
/// <see cref="ValueForm"/> beside the kind, and a value whose parts are of different kinds
/// is no kind either: it is an entity, which a field leads to.
/// </para>
/// <para>
/// The list is the semantic layer's own and short. It says what a value is to the people who
/// read it, not how a database stores it: which columns can hold a kind is for the mappings
/// to say.
/// </para>
/// </remarks>
public enum ValueKind
{
    /// <summary>Text, such as a name or a code.</summary>
    Text,

    /// <summary>A number with no fraction, such as a count.</summary>
    WholeNumber,

    /// <summary>A number that may have a fraction, such as an amount.</summary>
    Number,

    /// <summary>True or false.</summary>
    Boolean,

    /// <summary>A calendar date with no time of day.</summary>
    Date,

    /// <summary>A date with a time of day.</summary>
    DateTime,

    /// <summary>
    /// A JSON document: anything at all, shown as it is and never looked into. It is the kind
    /// to give a list or a map whose values are not all of one kind.
    /// </summary>
    JSON,
}
