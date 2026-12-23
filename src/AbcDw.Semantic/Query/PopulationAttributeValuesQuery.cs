namespace AbcDw.Semantic;

/// <summary>
/// Asks what a population says of some of its members: its attribute fields, for the members
/// under the given segment values, and for all members whatever the segments that are left out.
/// </summary>
/// <remarks>
/// <para>
/// The segment values are the address of one cell of the population's dataset, and the
/// answer is that one row. Nothing is added together: a dataset that holds no row for the
/// address has no answer, and one that holds several is no cube.
/// </para>
/// <para>
/// The query holds no SQL. <see cref="ToRowsQuery"/> turns it into the reading of rows the
/// core already has, which each engine writes in its own SQL.
/// </para>
/// </remarks>
public sealed class PopulationAttributeValuesQuery
{
    /// <summary>The ID of the population.</summary>
    public required string Population { get; init; }

    /// <summary>The IDs of the attribute fields to read. None for every one the mapping reads.</summary>
    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>
    /// The value to take for a segment, by the segment field's ID, written as
    /// <see cref="ValueText"/> reads a value of the segment. A segment that is left out stands
    /// for all members whatever it is.
    /// </summary>
    public IReadOnlyDictionary<string, string> Segments { get; init; } = new Dictionary<string, string>();

    /// <summary>The reading of rows that answers the query: at most the one row the address names.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule or is of another population, an attribute or a segment is not
    /// read from the dataset, or a segment value does not read as a value of the segment.
    /// </exception>
    public GetRowsQuery ToRowsQuery(SemanticModel model, PopulationAggregateDatasetMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(mapping);
        mapping.Check(model);
        if (mapping.Population != Population)
        {
            throw new ArgumentException(
                $"The query asks about population '{Population}', and the mapping is of population '{mapping.Population}'.");
        }

        var dataset = $"dataset '{mapping.Dataset.Schema}.{mapping.Dataset.Name}'";
        foreach (var segment in Segments.Keys.Where(asked => mapping.Segments.All(mapped => mapped.Field != asked)))
        {
            throw new ArgumentException($"Segment '{segment}' of population '{Population}' is not read from {dataset}.");
        }

        return new GetRowsQuery(mapping.Dataset, limit: 2)
        {
            Columns = ColumnsOf(mapping, dataset).Select(attribute => attribute.Column).ToArray(),
            Filters = mapping.Segments
                .Select(segment => Segments.TryGetValue(segment.Field, out var value)
                    ? Stated(model, mapping, segment, value)
                    : mapping.FilterForAll(model, segment))
                .ToArray(),
        };
    }

    /// <summary>The answer, from the rows the reading of <see cref="ToRowsQuery"/> returned: each attribute field's value by its ID.</summary>
    /// <exception cref="ArgumentException">The dataset holds no row for the address, or more than one.</exception>
    public IReadOnlyDictionary<string, object?> Read(PopulationAggregateDatasetMapping mapping, SqlRowSet rows)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(rows);
        var dataset = $"dataset '{mapping.Dataset.Schema}.{mapping.Dataset.Name}'";
        var address = Segments.Count == 0
            ? "all its members"
            : string.Join(", ", Segments.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} '{pair.Value}'"));

        if (rows.TotalRowCount == 0)
        {
            throw new ArgumentException(
                $"{char.ToUpperInvariant(dataset[0])}{dataset[1..]} holds no row for population '{Population}' at {address}. " +
                "A dataset answers only for the combinations of segment values it holds.");
        }

        if (rows.TotalRowCount > 1)
        {
            throw new ArgumentException(
                $"{char.ToUpperInvariant(dataset[0])}{dataset[1..]} holds {rows.TotalRowCount} rows for population '{Population}' at {address}, " +
                "where it should hold one. Check how the mapping says each segment is marked for all members.");
        }

        var attributes = ColumnsOf(mapping, dataset);
        return attributes
            .Select((attribute, at) => (attribute.Field, Value: rows.Rows[0][at]))
            .ToDictionary(pair => pair.Field, pair => pair.Value, StringComparer.Ordinal);
    }

    /// <summary>The attribute fields asked for with their columns, in the order asked, or every one the mapping reads.</summary>
    private IReadOnlyList<AttributeColumn> ColumnsOf(PopulationAggregateDatasetMapping mapping, string dataset) =>
        Attributes.Count == 0
            ? mapping.Attributes
            : Attributes
                .Select(asked => mapping.Attributes.FirstOrDefault(mapped => mapped.Field == asked)
                    ?? throw new ArgumentException($"Field '{asked}' of population '{Population}' is not read from {dataset}."))
                .ToArray();

    private SqlFilter Stated(SemanticModel model, PopulationAggregateDatasetMapping mapping, SegmentColumn segment, string value)
    {
        try
        {
            return mapping.FilterFor(model, segment, value);
        }
        catch (ArgumentException refusal)
        {
            throw new ArgumentException($"Segment '{segment.Field}' of population '{Population}' cannot take that value. {refusal.Message}");
        }
    }
}
