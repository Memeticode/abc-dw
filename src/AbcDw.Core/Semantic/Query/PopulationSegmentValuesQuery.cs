namespace AbcDw.Semantic;

/// <summary>
/// Asks which values a segment of a population has: the values its dataset holds a row for,
/// with all members taken whatever the other segments.
/// </summary>
/// <remarks>
/// The rows that answer are those that are about one value of this segment and about all
/// members whatever every other segment, so each value comes once. Like
/// <see cref="PopulationAttributeValuesQuery"/>, the query holds no SQL of its own.
/// </remarks>
public sealed class PopulationSegmentValuesQuery
{
    /// <summary>The most values one query returns.</summary>
    public const int MaxLimit = GetRowsQuery.MaxLimit;

    /// <summary>The ID of the population.</summary>
    public required string Population { get; init; }

    /// <summary>The ID of the segment field.</summary>
    public required string Segment { get; init; }

    /// <summary>The most values to return, from 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit { get; init; } = MaxLimit;

    /// <summary>How many values to skip before the first one returned.</summary>
    public int Offset { get; init; }

    /// <summary>The reading of rows that answers the query, in the order of the values.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule or is of another population, or the segment is not read from the dataset.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit or the offset is out of range.</exception>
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

        var asked = mapping.Segments.FirstOrDefault(mapped => mapped.Field == Segment)
            ?? throw new ArgumentException(
                $"Segment '{Segment}' of population '{Population}' is not read from dataset " +
                $"'{mapping.Dataset.Schema}.{mapping.Dataset.Name}'.");

        return new GetRowsQuery(mapping.Dataset, Limit, Offset)
        {
            Columns = [asked.Column],
            Filters = mapping.Segments.Select(segment => mapping.FilterForAll(model, segment, isAll: segment != asked)).ToArray(),
            Sorts = [new SqlSort(asked.Column)],
        };
    }

    /// <summary>The values, from the rows the reading of <see cref="ToRowsQuery"/> returned.</summary>
    public IReadOnlyList<object?> Read(SqlRowSet rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows.Rows.Select(row => row[0]).ToArray();
    }
}
