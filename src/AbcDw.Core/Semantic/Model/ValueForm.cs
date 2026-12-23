namespace AbcDw.Semantic;

/// <summary>
/// A way several values are held as one: in a list, or in a map under names. A field says
/// the kind of its value and, beside it, the forms that value is held in, the outermost first.
/// </summary>
/// <remarks>
/// <para>
/// A field with no form holds one value of its kind. With <see cref="List"/> beside
/// <see cref="ValueKind.Text"/> it holds a list of text. With <see cref="List"/> twice beside
/// <see cref="ValueKind.Number"/> it holds a list of lists of numbers, which is how a matrix
/// is said, and with <see cref="Map"/> and then <see cref="List"/> a map of lists of numbers.
/// </para>
/// <para>
/// Forms go inside each other to any depth, and stay simple, because each holds exactly one
/// thing: what a field holds is always a row of forms that ends in a kind, never a tree. Two
/// rules keep it so. The names of a map are always text, since names of a kind of their own
/// would be a second thing inside: values by date or by customer are a segment or an entity,
/// not a map. And a value whose parts are of different kinds is no form: it is an entity,
/// with a name and fields of its own.
/// </para>
/// </remarks>
public enum ValueForm
{
    /// <summary>Values in an order, such as the tags of a customer.</summary>
    List,

    /// <summary>Values that each have a name, such as a price for each currency code.</summary>
    Map,
}
