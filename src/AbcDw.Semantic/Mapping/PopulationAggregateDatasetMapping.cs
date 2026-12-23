using System.Text.RegularExpressions;

namespace AbcDw.Semantic;

/// <summary>
/// Says where what a population says of its members can be read: a dataset that holds it
/// already worked out, one row for each combination of segment values, as a cube does.
/// </summary>
/// <remarks>
/// <para>
/// Each row of the dataset is one cell. Its segment columns say which members it is about,
/// and its attribute columns say what holds for them. A row that is about all members
/// whatever a segment says so in that segment's column, in the way <see cref="SegmentColumn.All"/> tells.
/// </para>
/// <para>
/// A cell is looked up, never worked out: nothing here adds rows together. So a dataset
/// answers only for the combinations it holds, and a field can be anything the dataset's
/// author could work out in SQL.
/// </para>
/// <para>
/// A field that is worked out by an expression is not read from a dataset too: every field
/// has one source. Segments are the exception, since a dataset needs their columns to say
/// what a row is about, however the segment is drawn.
/// </para>
/// </remarks>
public sealed class PopulationAggregateDatasetMapping
{
    /// <summary>The ID of the population.</summary>
    public required string Population { get; init; }

    /// <summary>The table or view to read: one of a transformation, a reference, or a dataset of a source.</summary>
    public required SqlObjectName Dataset { get; init; }

    /// <summary>The segments the dataset is cut by, each with its column. None when it holds one row for all the members.</summary>
    public IReadOnlyList<SegmentColumn> Segments { get; init; } = [];

    /// <summary>The attribute fields the dataset holds, each with its column.</summary>
    public required IReadOnlyList<AttributeColumn> Attributes { get; init; }

    /// <summary>Checks the mapping against the model, as far as can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The model has no such population, the dataset or a column has a name that cannot be
    /// one, no attribute is mapped, a field is no field of the population or is mapped twice,
    /// a column is used twice, a segment's way of saying "all" does not read as a value of
    /// the segment, a segment leads to an entity that more than one field tells apart, or an
    /// attribute holds a list or a map, leads to a thing, or is worked out by an expression.
    /// Whether the dataset is there and has these columns is checked by <see cref="CheckAgainstDatasetAsync"/>.
    /// </exception>
    public void Check(SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var population = model.FindPopulation(Population)
            ?? throw new ArgumentException($"A mapping names population '{Population}', which the model does not have.");
        var label = $"The mapping of population '{Population}'";

        if (!IsIdentifier(Dataset.Schema) || !IsIdentifier(Dataset.Name))
        {
            throw new ArgumentException($"{label} names a dataset, '{Dataset.Schema}.{Dataset.Name}', whose name cannot be one.");
        }

        if (Attributes.Count == 0)
        {
            throw new ArgumentException($"{label} reads no attribute field, so the dataset has nothing to say.");
        }

        var fields = new HashSet<string>(StringComparer.Ordinal);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Take(string field, SqlColumnName column)
        {
            if (!fields.Add(field))
            {
                throw new ArgumentException($"{label} names field '{field}' more than once.");
            }

            if (!IsIdentifier(column.Name))
            {
                throw new ArgumentException($"{label} reads field '{field}' from a column, '{column.Name}', whose name cannot be one.");
            }

            if (!columns.Add(column.Name))
            {
                throw new ArgumentException($"{label} reads more than one field from column '{column.Name}'.");
            }
        }

        foreach (var segment in Segments)
        {
            var field = population.SegmentFields.FirstOrDefault(each => each.Id == segment.Field)
                ?? throw new ArgumentException($"{label} names segment '{segment.Field}', which the population does not have.");
            Take(segment.Field, segment.Column);
            var kind = KindOf(model, population, field);
            if (segment.All is { } all && !ValueText.Reads(kind, all))
            {
                throw new ArgumentException(
                    $"{label} says segment '{segment.Field}' is marked '{all}' for all members, which does not read as a " +
                    $"value of kind {kind}. Write {ValueText.WritingOf(kind)}.");
            }
        }

        foreach (var attribute in Attributes)
        {
            if (population.RelationFields.Any(each => each.Id == attribute.Field))
            {
                throw new ArgumentException(
                    $"{label} names field '{attribute.Field}', which leads to a thing. Only fields that hold a value can be read from a dataset yet.");
            }

            var field = population.AttributeFields.FirstOrDefault(each => each.Id == attribute.Field)
                ?? throw new ArgumentException($"{label} names attribute '{attribute.Field}', which the population does not have.");
            Take(attribute.Field, attribute.Column);
            if (!field.IsSingle)
            {
                throw new ArgumentException(
                    $"{label} names field '{attribute.Field}', which holds a list or a map. Only fields that hold one value can be read from a dataset yet.");
            }

            if (field.Expression is not null)
            {
                throw new ArgumentException(
                    $"{label} names field '{attribute.Field}', which is worked out by its expression. A field has one source: " +
                    "take the expression away, or leave the field out of the mapping.");
            }
        }
    }

    /// <summary>
    /// Checks the mapping against the dataset as the database has it: that it is there, that
    /// it has every column the mapping reads, and that each column can hold what its field is.
    /// </summary>
    /// <param name="model">The model, which the mapping is checked against first, as <see cref="Check"/> does.</param>
    /// <param name="sql">The controller that reaches the database.</param>
    /// <param name="context">Who is checking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule of <see cref="Check"/>, the database has no such table or
    /// view, it has no column of a name the mapping reads, the model cannot use that column, or
    /// the column holds another kind of value than the field: text for a number, say.
    /// </exception>
    public async Task CheckAgainstDatasetAsync(
        SemanticModel model, ISqlDbController sql, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        Check(model);
        var population = model.FindPopulation(Population)!;
        var label = $"The mapping of population '{Population}'";
        var dataset = $"dataset '{Dataset.Schema}.{Dataset.Name}'";
        var columns = await sql.QueryAsync(new GetRelationColumnsQuery(Dataset), context, cancellationToken)
            ?? throw new ArgumentException($"{label} names {dataset}, which the database does not have.");

        void Fit(string field, SqlColumnName name, ValueKind kind)
        {
            var column = columns.FirstOrDefault(each => each.Name == name.Name)
                ?? throw new ArgumentException($"{label} reads field '{field}' from column '{name.Name}', which {dataset} does not have.");
            if (column.Column is null)
            {
                throw new ArgumentException(
                    $"{label} reads field '{field}' from column '{name.Name}' of {dataset}, which cannot be used. {column.Unusable}");
            }

            if (!CanHold(column.Column.DataKind, kind))
            {
                throw new ArgumentException(
                    $"{label} reads field '{field}', which is {kind}, from column '{name.Name}' of {dataset}, which holds " +
                    $"{column.Column.DataKind} values.");
            }
        }

        foreach (var segment in Segments)
        {
            Fit(segment.Field, segment.Column, KindOf(model, population, population.SegmentFields.First(each => each.Id == segment.Field)));
        }

        foreach (var attribute in Attributes)
        {
            Fit(attribute.Field, attribute.Column, population.AttributeFields.First(each => each.Id == attribute.Field).Kind);
        }
    }

    /// <summary>Whether a column of a data kind can hold values of a kind of the semantic layer. A whole number is a number too.</summary>
    private static bool CanHold(SqlDataKind column, ValueKind kind) => kind switch
    {
        ValueKind.Text => column is SqlDataKind.String,
        ValueKind.WholeNumber => column is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64,
        ValueKind.Number => column is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64
            or SqlDataKind.Decimal or SqlDataKind.Float32 or SqlDataKind.Float64,
        ValueKind.Boolean => column is SqlDataKind.Boolean,
        ValueKind.Date => column is SqlDataKind.Date,
        ValueKind.DateTime => column is SqlDataKind.DateTime,
        ValueKind.JSON => column is SqlDataKind.JSON,
        _ => false,
    };

    /// <summary>The condition that keeps the rows which are about the members with one value of a segment.</summary>
    internal SqlFilter FilterFor(SemanticModel model, SegmentColumn segment, string value)
    {
        var population = model.FindPopulation(Population)!;
        var kind = KindOf(model, population, population.SegmentFields.First(each => each.Id == segment.Field));
        return new(segment.Column, SqlFilterOperator.Equal, ValueText.Parse(kind, value));
    }

    /// <summary>The condition that keeps the rows which are about all members whatever a segment, or the rows which are not.</summary>
    internal SqlFilter FilterForAll(SemanticModel model, SegmentColumn segment, bool isAll = true)
    {
        if (segment.All is null)
        {
            return new(segment.Column, isAll ? SqlFilterOperator.IsNull : SqlFilterOperator.IsNotNull);
        }

        var all = FilterFor(model, segment, segment.All);
        return isAll ? all : all with { Operator = SqlFilterOperator.NotEqual };
    }

    /// <summary>
    /// The kind a segment's values are written in: its own, or, when it leads to an entity,
    /// the kind of the one field that tells that entity's things apart.
    /// </summary>
    private static ValueKind KindOf(SemanticModel model, Population population, PopulationSegmentField segment)
    {
        if (segment.Kind is { } kind)
        {
            return kind;
        }

        var entity = model.FindEntity(segment.Target!)
            ?? throw new ArgumentException(
                $"Segment '{segment.Id}' of population '{population.Id}' leads to entity '{segment.Target}', which the model does not have.");
        var key = entity.KeyFields.Count == 1 ? entity.AttributeFields.FirstOrDefault(each => each.Id == entity.KeyFields[0]) : null;
        return key?.Kind
            ?? throw new ArgumentException(
                $"Segment '{segment.Id}' of population '{population.Id}' leads to entity '{entity.Id}', which is not told apart by " +
                "one value alone. Such a segment cannot be read from a dataset yet.");
    }

    private static bool IsIdentifier(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= SqlIdentifier.MaxLength && Regex.IsMatch(name, SqlIdentifier.Pattern);
}

/// <summary>The column a dataset keeps a segment in, and how it marks a row that is about all members whatever the segment.</summary>
/// <param name="Field">The ID of the segment field.</param>
/// <param name="Column">The column.</param>
/// <param name="All">
/// What the column holds in a row that is about all members whatever this segment, written as
/// <see cref="ValueText"/> reads a value of the segment. Null when the column is left empty
/// in such a row, which is what <c>GROUP BY CUBE</c> does. State a value when the segment
/// itself can be empty, so the two are not taken for each other.
/// </param>
public sealed record SegmentColumn(string Field, SqlColumnName Column, string? All = null);

/// <summary>The column a dataset keeps an attribute field in.</summary>
/// <param name="Field">The ID of the attribute field.</param>
/// <param name="Column">The column.</param>
public sealed record AttributeColumn(string Field, SqlColumnName Column);
