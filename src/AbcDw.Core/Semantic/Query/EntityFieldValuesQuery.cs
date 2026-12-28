namespace AbcDw.Semantic;

/// <summary>
/// Asks for the things of an entity themselves: the values of their fields, a page at a time,
/// for all of them or for those that meet given conditions, in the order of their key or in
/// an order that is asked for.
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

    /// <summary>
    /// The conditions a thing must meet to be returned, each on one field, beside what
    /// <see cref="Where"/> says. A thing is returned when it meets every one of them.
    /// </summary>
    public IReadOnlyList<EntityFieldFilter> Filters { get; init; } = [];

    /// <summary>
    /// The fields the things are ordered by, the first one first. The key fields that are not
    /// among them follow, so that the order is settled down to the one thing and a page holds
    /// the same things each time it is asked. None for the order of the key alone.
    /// </summary>
    public IReadOnlyList<EntityFieldSort> Sorts { get; init; } = [];

    /// <summary>The most things to return, from 1 to <see cref="MaxLimit"/>.</summary>
    public int Limit { get; init; } = 100;

    /// <summary>How many things to skip before the first one returned.</summary>
    public int Offset { get; init; }

    /// <summary>The reading of rows that answers the query.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule or is of another entity, a field is not read from the dataset,
    /// a value does not read as a value of its field, a condition compares a field in a way
    /// values of its kind cannot be compared, or the things are ordered by a field that holds
    /// JSON or by the same field twice.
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
            Filters =
            [
                .. Where
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new SqlFilter(ColumnOf(mapping, pair.Key).Column, SqlFilterOperator.Equal, Stated(model, mapping, pair.Key, pair.Value))),
                .. Filters.Select(filter => FilterOf(model, mapping, filter)),
            ],
            Sorts = SortsOf(model, mapping, entity),
        };
    }

    /// <summary>A condition on a field as one on its column, once it is known that values of the field's kind can be compared that way.</summary>
    private SqlFilter FilterOf(SemanticModel model, EntityMapping mapping, EntityFieldFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var column = ColumnOf(mapping, filter.Field).Column;
        var kind = mapping.KindOf(model, filter.Field);
        if (filter.Operator is SqlFilterOperator.IsNull or SqlFilterOperator.IsNotNull)
        {
            return new SqlFilter(column, filter.Operator);
        }

        var fits = filter.Operator switch
        {
            SqlFilterOperator.Equal or SqlFilterOperator.NotEqual => kind is not ValueKind.JSON,
            SqlFilterOperator.LessThan or SqlFilterOperator.LessThanOrEqual
                or SqlFilterOperator.GreaterThan or SqlFilterOperator.GreaterThanOrEqual =>
                kind is not (ValueKind.JSON or ValueKind.Boolean),
            SqlFilterOperator.Contains or SqlFilterOperator.StartsWith => kind is ValueKind.Text,
            _ => throw new ArgumentException($"'{filter.Operator}' is not a known way to compare."),
        };
        if (!fits)
        {
            throw new ArgumentException(
                $"Field '{filter.Field}' of entity '{Entity}' cannot be compared with {filter.Operator}, because it holds {kind} values.");
        }

        if (filter.Value is null)
        {
            throw new ArgumentException(
                $"The {filter.Operator} condition on field '{filter.Field}' of entity '{Entity}' needs a value. " +
                $"{nameof(SqlFilterOperator.IsNull)} and {nameof(SqlFilterOperator.IsNotNull)} tell whether it has one.");
        }

        // What a text is searched for is text as it stands. Everything else is a value of the field.
        return new SqlFilter(
            column,
            filter.Operator,
            filter.Operator is SqlFilterOperator.Contains or SqlFilterOperator.StartsWith
                ? filter.Value
                : Stated(model, mapping, filter.Field, filter.Value));
    }

    /// <summary>The order asked for, and after it the key fields it does not name, which settle it down to the one thing.</summary>
    private SqlSort[] SortsOf(SemanticModel model, EntityMapping mapping, Entity entity)
    {
        var sorted = new HashSet<string>(StringComparer.Ordinal);
        var sorts = new List<SqlSort>();
        foreach (var sort in Sorts)
        {
            ArgumentNullException.ThrowIfNull(sort);
            var column = ColumnOf(mapping, sort.Field).Column;
            if (!sorted.Add(sort.Field))
            {
                throw new ArgumentException($"The things of entity '{Entity}' are ordered by field '{sort.Field}' more than once.");
            }

            if (mapping.KindOf(model, sort.Field) is ValueKind.JSON)
            {
                throw new ArgumentException(
                    $"The things of entity '{Entity}' cannot be ordered by field '{sort.Field}', because it holds JSON, which is never looked into.");
            }

            sorts.Add(new SqlSort(column, sort.Descending));
        }

        sorts.AddRange(entity.KeyFields.Where(sorted.Add).Select(key => new SqlSort(ColumnOf(mapping, key).Column)));
        return [.. sorts];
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

/// <summary>A condition a thing of an entity must meet to be returned: how one of its fields compares with a value.</summary>
/// <param name="Field">The ID of the field, which the mapping reads.</param>
/// <param name="Operator">
/// How the field is compared. Values of every kind but JSON can be told to be the same or not,
/// values of every kind but JSON and Boolean to come before or after, and only text is searched
/// with <see cref="SqlFilterOperator.Contains"/> and <see cref="SqlFilterOperator.StartsWith"/>.
/// Whether a field has a value at all can be asked of every field.
/// </param>
/// <param name="Value">
/// The value to compare with, written as <see cref="ValueText"/> reads a value of the field,
/// and for a relation field the key of the thing it leads to. What a text is searched for is
/// taken as it stands. Null for <see cref="SqlFilterOperator.IsNull"/> and
/// <see cref="SqlFilterOperator.IsNotNull"/>, which compare with nothing.
/// </param>
public sealed record EntityFieldFilter(string Field, SqlFilterOperator Operator, string? Value = null);

/// <summary>A field the things of an entity are ordered by.</summary>
/// <param name="Field">The ID of the field, which the mapping reads. A relation field orders by the key of what it leads to.</param>
/// <param name="Descending">Whether the greatest comes first.</param>
public sealed record EntityFieldSort(string Field, bool Descending = false);
