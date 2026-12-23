namespace AbcDw.Semantic;

/// <summary>
/// Asks for the things of an entity themselves: the values of their fields, a page at a time,
/// in the order of their key, for all of them or for those that have given values.
/// </summary>
/// <remarks>
/// Each row of the entity's core dataset is one thing, so the answer is its rows as they are.
/// Like the queries of a population, this one holds no SQL: <see cref="ToRowsQuery"/> turns
/// it into the reading of rows AbcDw already has.
/// </remarks>
public sealed class EntityFieldValuesQuery
{
    /// <summary>The most things one query returns.</summary>
    public const int MaxLimit = GetRowsQuery.MaxLimit;

    /// <summary>The ID of the entity.</summary>
    public required string Entity { get; init; }

    /// <summary>The IDs of the fields to read. None for every one the mapping reads.</summary>
    public IReadOnlyList<string> Fields { get; init; } = [];

    /// <summary>
    /// The value a thing must have for a field to be returned, by the field's ID, written as
    /// <see cref="ValueText"/> reads a value of the field. For a relation field it is the key
    /// of the thing it leads to. Giving every key field a value asks for one thing.
    /// </summary>
    public IReadOnlyDictionary<string, string> Where { get; init; } = new Dictionary<string, string>();

    /// <summary>The most things to return, from 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit { get; init; } = 100;

    /// <summary>How many things to skip before the first one returned.</summary>
    public int Offset { get; init; }

    /// <summary>The reading of rows that answers the query.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule or is of another entity, a field is not read from the dataset,
    /// or a value does not read as a value of its field.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit or the offset is out of range.</exception>
    public GetRowsQuery ToRowsQuery(SemanticModel model, EntityMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(mapping);
        mapping.Check(model);
        if (mapping.Entity != Entity)
        {
            throw new ArgumentException($"The query asks about entity '{Entity}', and the mapping is of entity '{mapping.Entity}'.");
        }

        var entity = model.FindEntity(Entity)!;
        return new GetRowsQuery(mapping.Core.Dataset, Limit, Offset)
        {
            Columns = ColumnsOf(mapping).Select(mapped => mapped.Column).ToArray(),
            Filters = Where
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new SqlFilter(ColumnOf(mapping, pair.Key).Column, SqlFilterOperator.Equal, Stated(model, mapping, pair.Key, pair.Value)))
                .ToArray(),
            Sorts = entity.KeyFields.Select(key => new SqlSort(ColumnOf(mapping, key).Column)).ToArray(),
        };
    }

    /// <summary>The things, from the rows the reading of <see cref="ToRowsQuery"/> returned: for each, the value of each field by its ID.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Read(EntityMapping mapping, SqlRowSet rows)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(rows);
        var fields = ColumnsOf(mapping);
        return rows.Rows
            .Select(row => (IReadOnlyDictionary<string, object?>)fields
                .Select((mapped, at) => (mapped.Field, Value: row[at]))
                .ToDictionary(pair => pair.Field, pair => pair.Value, StringComparer.Ordinal))
            .ToArray();
    }

    /// <summary>The fields asked for with their columns, in the order asked, or every one the mapping reads.</summary>
    private IReadOnlyList<FieldColumn> ColumnsOf(EntityMapping mapping) =>
        Fields.Count == 0 ? mapping.Core.Fields : Fields.Select(asked => ColumnOf(mapping, asked)).ToArray();

    private FieldColumn ColumnOf(EntityMapping mapping, string field) =>
        mapping.Core.Fields.FirstOrDefault(mapped => mapped.Field == field)
            ?? throw new ArgumentException(
                $"Field '{field}' of entity '{Entity}' is not read from {MappingRules.NameOf(mapping.Core.Dataset)}.");

    private object Stated(SemanticModel model, EntityMapping mapping, string field, string value)
    {
        try
        {
            return ValueText.Parse(mapping.KindOf(model, field), value);
        }
        catch (ArgumentException refusal)
        {
            throw new ArgumentException($"Field '{field}' of entity '{Entity}' cannot take that value. {refusal.Message}");
        }
    }
}
