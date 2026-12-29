namespace AbcDw.Semantic;

/// <summary>
/// Says where the entities of a population can be read: the dataset that holds one row for
/// each, and the column of each entity field.
/// </summary>
/// <remarks>
/// <para>
/// A population is defined without it, and is mapped when there is data to read. A field that
/// is left out of the mapping is still a field of the entity: it just cannot be read yet.
/// </para>
/// <para>
/// Every key field is mapped, since the key is what tells one row from another. A field that
/// leads to many is never mapped: it follows from the relation field on the other side.
/// </para>
/// </remarks>
public sealed class PopulationMapping
{
    /// <summary>The plural ID of the population.</summary>
    public required string Population { get; init; }

    /// <summary>The dataset that holds one row for each entity, with the columns of its fields.</summary>
    public required PopulationCoreDatasetMapping Core { get; init; }

    /// <summary>Checks the mapping against the model, as far as can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The model has no such population, the dataset or a column has a name that cannot be one,
    /// a field is no field of the entity or is mapped twice, a field holds a list or a map,
    /// leads to many, or leads to an entity that more than one field tells apart, or a key
    /// field is not mapped. Whether the dataset is there, has these columns, and holds one row
    /// for each entity is not checked here.
    /// </exception>
    public void Check(SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var population = model.FindByPlural(Population)
            ?? throw new ArgumentException($"A mapping names population '{Population}', which the model does not have.");
        var label = $"The mapping of population '{Population}'";

        MappingRules.CheckDataset(label, Core.Dataset);

        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mapped in Core.Fields)
        {
            if (!fields.Add(mapped.Field))
            {
                throw new ArgumentException($"{label} names field '{mapped.Field}' more than once.");
            }

            if (!MappingRules.IsIdentifier(mapped.Column.Name))
            {
                throw new ArgumentException(
                    $"{label} reads field '{mapped.Field}' from a column, '{mapped.Column.Name}', whose name cannot be one.");
            }

            KindOf(model, mapped.Field);
        }

        foreach (var key in population.KeyFields.Where(key => !fields.Contains(key)))
        {
            throw new ArgumentException(
                $"{label} does not read key field '{key}'. Every key field is read, since the key is what tells one row from another.");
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
    /// the column holds another kind of value than the field. Whether the dataset holds one
    /// row for each entity is not checked.
    /// </exception>
    public async Task CheckAgainstDatasetAsync(
        SemanticModel model, ISqlDbController sql, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        Check(model);
        var label = $"The mapping of population '{Population}'";
        var columns = await MappingRules.ColumnsOfAsync(label, Core.Dataset, sql, context, cancellationToken);
        foreach (var mapped in Core.Fields)
        {
            MappingRules.CheckFits(label, Core.Dataset, columns, mapped.Field, mapped.Column, KindOf(model, mapped.Field));
        }
    }

    /// <summary>
    /// The kind of value a field is read as: its own for an attribute field, and for a
    /// relation field the kind of the one value that tells the entities it leads to apart.
    /// </summary>
    /// <exception cref="ArgumentException">The field cannot be read from a dataset, or is no field of the entity.</exception>
    internal ValueKind KindOf(SemanticModel model, string field)
    {
        var population = model.FindByPlural(Population)!;
        var label = $"The mapping of population '{Population}'";

        if (population.EntityAttributeFields.FirstOrDefault(each => each.Id == field) is { } attribute)
        {
            if (attribute.Expression is not null)
            {
                throw new ArgumentException(
                    $"{label} names field '{field}', which an expression works out. A field has one source: it is worked out, " +
                    "or it is read from a dataset.");
            }

            return attribute.IsSingle
                ? attribute.Kind
                : throw new ArgumentException(
                    $"{label} names field '{field}', which holds a list or a map. Only fields that hold one value can be read from a dataset yet.");
        }

        if (population.EntityRelationFields.FirstOrDefault(each => each.Id == field) is { } relation)
        {
            var target = model.FindBySingular(relation.Target)
                ?? throw new ArgumentException(
                    $"{label} names field '{field}', which leads to entity '{relation.Target}', which the model does not have.");
            return MappingRules.KeyKindOf(target)
                ?? throw new ArgumentException(
                    $"{label} names field '{field}', which leads to entity '{target.SingularId}', which is not told apart by one value " +
                    "alone. Such a field cannot be read from a dataset yet.");
        }

        throw new ArgumentException(
            population.EntityPopulationFields.Any(each => each.Id == field)
                ? $"{label} names field '{field}', which leads to many. It follows from the relation field on the other " +
                  "side and is never read from a dataset."
                : $"{label} names field '{field}', which the entity does not have.");
    }
}
