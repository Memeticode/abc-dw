namespace AbcDw.Semantic;

/// <summary>
/// Why a query that is rightly asked cannot be read from the data as it is mapped: something
/// between what the query names and the columns that hold it is missing, or is not safe.
/// </summary>
/// <param name="Code">What kind of thing is in the way: one of <see cref="BindingDiagnosticCode"/>, which stays the same whatever the message comes to say.</param>
/// <param name="Path">Where in the query it is asked for, as a path into the query as JSON, or into the context with <c>$context</c>.</param>
/// <param name="Node">The ID of the node that asks for it, or null when no node does.</param>
/// <param name="Reference">What of the semantic layer it is about, in its own terms, such as <c>field 'duration' of entity 'call'</c>.</param>
/// <param name="Message">Why, and what to do about it, with no name of a table or a column in it.</param>
/// <param name="Physical">
/// The table and the column it is about, for someone who may know where data is kept. Null
/// when it is about nothing physical. Leave it out of what is shown to anyone else.
/// </param>
public sealed record BindingDiagnostic(string Code, string Path, string? Node, string Reference, string Message, string? Physical = null);

/// <summary>The codes of what can keep a described query from being read.</summary>
public static class BindingDiagnosticCode
{
    /// <summary>An entity the query reads has no mapping.</summary>
    public const string EntityNotMapped = "EntityNotMapped";

    /// <summary>A field the query reads is not in its entity's mapping.</summary>
    public const string FieldNotMapped = "FieldNotMapped";

    /// <summary>An entity is mapped to a relation that a query does not read: it is no dataset of a source, reference, or table of a transformation, or it is not there.</summary>
    public const string DatasetNotEligible = "DatasetNotEligible";

    /// <summary>An entity is mapped to a relation the role queries run as cannot read.</summary>
    public const string DatasetNotReadable = "DatasetNotReadable";

    /// <summary>A column a mapping names is not in its relation.</summary>
    public const string ColumnMissing = "ColumnMissing";

    /// <summary>A column holds another kind of data than its field says.</summary>
    public const string IncompatibleColumnType = "IncompatibleColumnType";

    /// <summary>Nothing shows that a relation holds one row for each key, and it cannot be checked as the query is asked.</summary>
    public const string UnprovenKey = "UnprovenKey";

    /// <summary>A field leads to an entity that more than one field tells apart, which a query cannot follow yet.</summary>
    public const string CompositeRelationTarget = "CompositeRelationTarget";

    /// <summary>A condition the description names, by the ID of a node or of something in the context, is not there to be applied.</summary>
    public const string UnboundCondition = "UnboundCondition";

    /// <summary>An expression says something a query cannot work out from the data yet.</summary>
    public const string UnsupportedExpression = "UnsupportedExpression";

    /// <summary>An attribute has no expression: it is held by a mapped dataset cell by cell, and a query cannot work it out.</summary>
    public const string AttributeNotWorkedOut = "AttributeNotWorkedOut";

    /// <summary>A segment has no expression to tell from each member which value it has.</summary>
    public const string SegmentNotWorkedOut = "SegmentNotWorkedOut";

    /// <summary>
    /// A field is worked out from itself, by way of the expressions of other fields. A model
    /// that was checked holds no such field: this is told of one that was not.
    /// </summary>
    public const string CircularDefinition = "CircularDefinition";
}
