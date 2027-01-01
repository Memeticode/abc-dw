namespace AbcDw.Semantic;

/// <summary>Something wrong with a query, found as it was read or described.</summary>
/// <param name="Code">What kind of thing is wrong: one of <see cref="QueryErrorCode"/>, which stays the same whatever the message comes to say.</param>
/// <param name="Path">
/// Where it is, as a path into the query as JSON, such as
/// <c>$.root.children[0].node.segments[0].segment</c>. Something wrong with the context has a
/// path into the context, which starts with <c>$context</c>.
/// </param>
/// <param name="Node">The ID of the node it is in, or null when it is in none or the node has no ID that can be told.</param>
/// <param name="Message">Why, in a sentence that names what was asked for.</param>
public sealed record QueryError(string Code, string Path, string? Node, string Message);

/// <summary>
/// The codes of what can be wrong with a query. A code says that the query is wrong as it is
/// written or as it stands against the model. That a database cannot supply something the
/// query rightly asks for is no error here: a description says of each column where it comes
/// from, and what reads it is another step.
/// </summary>
public static class QueryErrorCode
{
    // As the text is read

    /// <summary>The text is no JSON.</summary>
    public const string InvalidJson = "InvalidJson";

    /// <summary>Something that has to be said is left out.</summary>
    public const string MissingProperty = "MissingProperty";

    /// <summary>Something is said that what it is said of does not take: fields of an aggregate node, segments of a member node.</summary>
    public const string UnknownProperty = "UnknownProperty";

    /// <summary>Something is said twice.</summary>
    public const string DuplicateProperty = "DuplicateProperty";

    /// <summary>Something is said as another kind of JSON than it is written as: a number where a text stands.</summary>
    public const string InvalidValue = "InvalidValue";

    /// <summary>A node does not say which kind it is.</summary>
    public const string MissingKind = "MissingKind";

    /// <summary>A node says a kind there is not.</summary>
    public const string UnknownKind = "UnknownKind";

    /// <summary>A child does not say where its members start from.</summary>
    public const string MissingScope = "MissingScope";

    /// <summary>A child or a measure says a scope there is not.</summary>
    public const string UnknownScope = "UnknownScope";

    /// <summary>A reference to a population names nothing, or is not written as one.</summary>
    public const string InvalidSource = "InvalidSource";

    /// <summary>A calculation says neither a measure nor a division.</summary>
    public const string EmptyCalculation = "EmptyCalculation";

    /// <summary>A calculation says both a measure and a division.</summary>
    public const string AmbiguousCalculation = "AmbiguousCalculation";

    /// <summary>An expression cannot be read as one.</summary>
    public const string InvalidExpression = "InvalidExpression";

    // As the query is described against the model

    /// <summary>An ID is not written as IDs are.</summary>
    public const string InvalidId = "InvalidId";

    /// <summary>Two nodes of the query have the same ID.</summary>
    public const string DuplicateNodeId = "DuplicateNodeId";

    /// <summary>Two outputs of one node have the same ID.</summary>
    public const string DuplicateOutputId = "DuplicateOutputId";

    /// <summary>A node is its own descendant.</summary>
    public const string CyclicQuery = "CyclicQuery";

    /// <summary>The model has no such population.</summary>
    public const string UnknownPopulation = "UnknownPopulation";

    /// <summary>A node asks for nothing to show.</summary>
    public const string NoOutputs = "NoOutputs";

    /// <summary>A field of a member cannot be found by its path.</summary>
    public const string InvalidPath = "InvalidPath";

    /// <summary>A field of a member holds a list or a map, where a row shows one value.</summary>
    public const string MultiValuedField = "MultiValuedField";

    /// <summary>The population has no such segment.</summary>
    public const string UnknownSegment = "UnknownSegment";

    /// <summary>The population has no such attribute.</summary>
    public const string UnknownAttribute = "UnknownAttribute";

    /// <summary>The population has no such subset.</summary>
    public const string UnknownSubset = "UnknownSubset";

    /// <summary>A filter or a condition cannot be read against the model.</summary>
    public const string InvalidFilter = "InvalidFilter";

    /// <summary>A filter or a condition is not true or false for each member.</summary>
    public const string FilterNotBoolean = "FilterNotBoolean";

    /// <summary>A child asks the population of another entity than its row gives it members of.</summary>
    public const string IncompatibleChildSource = "IncompatibleChildSource";

    /// <summary>A child follows a field from a row that is not one member.</summary>
    public const string RelatedFromAggregate = "RelatedFromAggregate";

    /// <summary>A child that follows a field does not say which.</summary>
    public const string MissingRelationship = "MissingRelationship";

    /// <summary>A child names a field to follow that the entity of its row does not have, or that leads nowhere.</summary>
    public const string UnknownRelationship = "UnknownRelationship";

    /// <summary>A child that starts from the members of its row names a field to follow.</summary>
    public const string UnexpectedRelationship = "UnexpectedRelationship";

    /// <summary>A sort names no output of its node, or one it names already.</summary>
    public const string InvalidSort = "InvalidSort";

    /// <summary>A division is not of exactly two measures.</summary>
    public const string InvalidDivision = "InvalidDivision";

    /// <summary>A division is of something that is not one number.</summary>
    public const string NonNumericDivision = "NonNumericDivision";

    /// <summary>A measure is over the row above, in the root, which has none.</summary>
    public const string ParentScopeAtRoot = "ParentScopeAtRoot";

    /// <summary>A measure is over the row above, and that row is of another entity.</summary>
    public const string ParentScopeAcrossRelationship = "ParentScopeAcrossRelationship";

    /// <summary>Two things in the context have the same ID.</summary>
    public const string DuplicateContextId = "DuplicateContextId";

    /// <summary>A restriction or a filter of the context is about another entity than the root of the query. What is about another entity says the way to it, as a path filter.</summary>
    public const string IncompatibleContext = "IncompatibleContext";

    /// <summary>A path filter of the context names no field to follow.</summary>
    public const string EmptyPath = "EmptyPath";

    /// <summary>A step of a path filter names no field of the entity it is followed from.</summary>
    public const string UnknownPathStep = "UnknownPathStep";

    /// <summary>A step of a path filter names a field that leads to no collection: a value, or a field that leads to one entity.</summary>
    public const string PathStepNotCollection = "PathStepNotCollection";

    /// <summary>The condition of a path filter reads another collection than the one its path ends at.</summary>
    public const string PathConditionAcrossCollection = "PathConditionAcrossCollection";
}
