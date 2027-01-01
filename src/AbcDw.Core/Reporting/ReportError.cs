using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>Something wrong with a report, found as it was read or described, or with the values it is read with.</summary>
/// <param name="Code">
/// What kind of thing is wrong, which stays the same whatever the message comes to say: one
/// of <see cref="ReportErrorCode"/>, or for something wrong with a query of the report, the
/// <see cref="QueryErrorCode"/> the semantic layer gives it.
/// </param>
/// <param name="Path">
/// Where it is, as a path into the report as JSON, such as <c>$.root.children[1].levels[2].columns[2].output</c>,
/// or into the values a page is read with, such as <c>$.values.period.from</c>.
/// </param>
/// <param name="Element">The ID of the element it is in, or null when it is in none or the element has no ID that can be told.</param>
/// <param name="Query">The ID of the query it is in or about, or null when it is about none.</param>
/// <param name="Node">The ID of the node of that query it is in or about, or null when it is about none.</param>
/// <param name="Message">Why, in a sentence that names what was asked for.</param>
public sealed record ReportError(string Code, string Path, string? Element, string? Query, string? Node, string Message);

/// <summary>
/// The codes of what can be wrong with a report itself. What is wrong inside one of its
/// queries keeps the code the semantic layer gives it.
/// </summary>
public static class ReportErrorCode
{
    // As the text is read

    /// <summary>The text is no JSON.</summary>
    public const string InvalidJson = "InvalidJson";

    /// <summary>Something that has to be said is left out.</summary>
    public const string MissingProperty = "MissingProperty";

    /// <summary>Something is said that what it is said of does not take: levels of a metric, children of a table.</summary>
    public const string UnknownProperty = "UnknownProperty";

    /// <summary>Something is said twice.</summary>
    public const string DuplicateProperty = "DuplicateProperty";

    /// <summary>Something is said as another kind of JSON than it is written as: a number where a text stands.</summary>
    public const string InvalidValue = "InvalidValue";

    /// <summary>The report is written in a version of the format that this code does not read.</summary>
    public const string UnsupportedVersion = "UnsupportedVersion";

    /// <summary>An element does not say which kind it is.</summary>
    public const string MissingKind = "MissingKind";

    /// <summary>An element says a kind there is not.</summary>
    public const string UnknownKind = "UnknownKind";

    /// <summary>A format is said that there is not.</summary>
    public const string UnknownFormat = "UnknownFormat";

    /// <summary>A day is written as something that is no day of the calendar, or with a time of day.</summary>
    public const string InvalidDate = "InvalidDate";

    // As the report is described

    /// <summary>An ID is not written as IDs are.</summary>
    public const string InvalidId = "InvalidId";

    /// <summary>Two queries of the report have the same ID.</summary>
    public const string DuplicateQueryId = "DuplicateQueryId";

    /// <summary>Two elements of the report have the same ID, or one element is in it twice.</summary>
    public const string DuplicateElementId = "DuplicateElementId";

    /// <summary>The report, a metric, or a table has no title, or one that says nothing.</summary>
    public const string MissingTitle = "MissingTitle";

    /// <summary>A column has no label, or one that says nothing.</summary>
    public const string MissingLabel = "MissingLabel";

    /// <summary>A title is longer than a name may be, or is not on one line.</summary>
    public const string InvalidTitle = "InvalidTitle";

    /// <summary>A label is longer than a name may be, or is not on one line.</summary>
    public const string InvalidLabel = "InvalidLabel";

    /// <summary>A flow holds no element.</summary>
    public const string NoChildren = "NoChildren";

    /// <summary>A table has no level.</summary>
    public const string NoLevels = "NoLevels";

    /// <summary>A level of a table has no column.</summary>
    public const string NoColumns = "NoColumns";

    /// <summary>An element names a query the report does not have.</summary>
    public const string UnknownQuery = "UnknownQuery";

    /// <summary>An element names a node its query does not have.</summary>
    public const string UnknownNode = "UnknownNode";

    /// <summary>An element names an output its node does not show.</summary>
    public const string UnknownOutput = "UnknownOutput";

    /// <summary>A level of a table shows the same output twice.</summary>
    public const string DuplicateColumn = "DuplicateColumn";

    /// <summary>A metric, or the first level of a table, names a node that is not the root of its query.</summary>
    public const string NodeNotRoot = "NodeNotRoot";

    /// <summary>A level of a table names a node that is no child of the node of the level before.</summary>
    public const string LevelNotBelowPrevious = "LevelNotBelowPrevious";

    /// <summary>A metric names a node that gives a row for each of several things, where a metric shows one number.</summary>
    public const string MetricOfManyRows = "MetricOfManyRows";

    /// <summary>A metric names an output that is neither an integer nor a number.</summary>
    public const string MetricNotNumeric = "MetricNotNumeric";

    /// <summary>An element shows an output that is an entity, not a value.</summary>
    public const string EntityOutput = "EntityOutput";

    /// <summary>An element shows an output that holds a list or a map, where it shows one value.</summary>
    public const string MultiValuedOutput = "MultiValuedOutput";

    /// <summary>A format is asked of an output of a kind it is not for: a percentage of text.</summary>
    public const string IncompatibleFormat = "IncompatibleFormat";

    /// <summary>A report declares parameters and is written in a version of the format that has none.</summary>
    public const string ParametersNotInVersion = "ParametersNotInVersion";

    /// <summary>A report of version 2 of the format declares more parameters than one, which is as many as that version has.</summary>
    public const string TooManyParameters = "TooManyParameters";

    /// <summary>Two parameters of the report have the same ID.</summary>
    public const string DuplicateParameterId = "DuplicateParameterId";

    /// <summary>A parameter is of a kind that the version of the format the report is written in does not have: a selection in version 2.</summary>
    public const string ParameterKindNotInVersion = "ParameterKindNotInVersion";

    /// <summary>A selection names a population the model does not have.</summary>
    public const string UnknownSelectionPopulation = "UnknownSelectionPopulation";

    /// <summary>A selection names a population whose entities are not told apart by one field that holds a text or an integer.</summary>
    public const string UnsupportedSelectionKey = "UnsupportedSelectionKey";

    /// <summary>A parameter is bound to no query.</summary>
    public const string NoBindings = "NoBindings";

    /// <summary>A parameter is bound to the same query twice by the same path, or twice at all in version 2 of the format.</summary>
    public const string DuplicateBinding = "DuplicateBinding";

    /// <summary>A parameter of a report of version 2 is bound to a query that has a node about the entities of another population, which that version cannot narrow.</summary>
    public const string UnsupportedBindingScope = "UnsupportedBindingScope";

    /// <summary>A parameter is bound by a field an entity on its path does not have, or by no field at all.</summary>
    public const string UnknownBindingField = "UnknownBindingField";

    /// <summary>A path goes on through a field that does not lead to many entities: a value, or a field that leads to one entity.</summary>
    public const string BindingStepNotCollection = "BindingStepNotCollection";

    /// <summary>A parameter is bound to a field of a kind it is not for: a period to a text, a selection to a field that leads to no entity of its population.</summary>
    public const string IncompatibleBindingField = "IncompatibleBindingField";

    /// <summary>A binding says whether a match is needed where that is not said: for a path of one field, or in version 2 of the format.</summary>
    public const string UnsupportedRequireMatch = "UnsupportedRequireMatch";

    // As a page is read with what a reader set

    /// <summary>A value is given for a parameter the report does not declare.</summary>
    public const string UnknownParameter = "UnknownParameter";

    /// <summary>A period ends before it starts.</summary>
    public const string ReversedRange = "ReversedRange";

    /// <summary>A value is of another kind than its parameter takes: a period for a selection, keys for a period.</summary>
    public const string IncompatibleValue = "IncompatibleValue";

    /// <summary>A selection is given with no key in it. To choose nothing, the parameter is left out.</summary>
    public const string EmptySelection = "EmptySelection";

    /// <summary>A key is of another type than the key of the population: a number where its key is a text.</summary>
    public const string InvalidKey = "InvalidKey";

    /// <summary>A selection holds more keys than it may.</summary>
    public const string TooManyKeys = "TooManyKeys";
}
