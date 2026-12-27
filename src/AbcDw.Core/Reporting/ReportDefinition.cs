using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// A report as it is kept: its title, the questions it asks of the semantic layer, and the
/// elements that show the answers, in the order a person reads them.
/// </summary>
/// <remarks>
/// <para>
/// A report asks nothing by itself. Each of its <see cref="Queries"/> is a
/// <see cref="SemanticQuery"/> with an ID of its own, and each element that shows data names
/// one of them, a node of it, and the outputs of that node it shows. What is asked and how
/// it is shown are so two separate things: two elements can show the same query, a caption
/// can change, and an element can move, without the question changing.
/// </para>
/// <para>
/// A report holds no SQL, no table or column, and nothing that narrows a query from outside
/// it: who may see which rows is for the application to say when the report is read, never
/// for the report. Nor does it hold what changes while a person looks at it, such as the
/// rows that are opened, or what was read.
/// </para>
/// <para>
/// <see cref="ReportDocument"/> reads a report from JSON and writes it. Reading tells only
/// that a text is a report. Whether the report holds, in itself and against a model, is told
/// by <see cref="Describe"/>, of a report that was read and of one made in code alike.
/// </para>
/// </remarks>
public sealed class ReportDefinition
{
    /// <summary>The version of the document format that this code reads and writes.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// The version of the document format the report is written in. It says how the document
    /// is read, and is neither how often the report was changed nor how fresh its data is.
    /// </summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>A stable ID, which stays the same when the title changes. It follows <see cref="DefinitionRules.IdPattern"/>.</summary>
    public required string Id { get; init; }

    /// <summary>What the report is called where it is shown: on one line, of at most <see cref="DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Title { get; init; }

    /// <summary>The questions the report asks, in the order they were written. An element names one by its ID.</summary>
    public IReadOnlyList<ReportQuery> Queries { get; init; } = [];

    /// <summary>The element everything else of the report is inside: a flow, or a single metric or table.</summary>
    public required ReportElement Root { get; init; }

    /// <summary>Checks the report, in itself and against a model, without reading any data.</summary>
    /// <param name="model">The model whose entities, populations, and fields the queries of the report name.</param>
    /// <returns>
    /// The description of each query, and everything that was found wrong with the report,
    /// each with a code that stays the same, where in the report it is, and why. A report
    /// with nothing wrong is one whose every shown value is an output of a query that the
    /// model can describe. That a database can supply it, and that the person asking may
    /// read it, is not told here.
    /// </returns>
    public ReportDescription Describe(SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new ReportDescriber(model).Describe(this);
    }
}

/// <summary>One question a report asks, under an ID that its elements name it by.</summary>
public sealed class ReportQuery
{
    /// <summary>
    /// A stable ID, which no other query of the report has. An element may have the same
    /// ID: queries and elements are named apart. It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The question, as the semantic layer takes one.</summary>
    public required SemanticQuery Query { get; init; }
}
