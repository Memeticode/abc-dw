namespace AbcDw.Semantic;

/// <summary>
/// The path filters of a context that apply at one place of a query, each with how far along
/// its path the place is: at the root every one with its whole path ahead, and at the members
/// a field leads to those that go through the field, a step further.
/// </summary>
/// <remarks>
/// <para>
/// It is made once for a query, where the context is checked against the model, and is handed
/// on as the query is walked: unchanged to the members of the row above, and through the
/// field to what a row leads to. Nothing else says what a path filter narrows.
/// </para>
/// <para>
/// A path names its fields, and a field is narrowed by what names it and by what names a
/// field it is worked out from: the open orders of a customer by what is said of its open
/// orders and by what is said of its orders. It is not narrowed by what names a field that is
/// worked out from it: what is said of the open orders leaves the orders as they are.
/// </para>
/// </remarks>
internal sealed class QueryPaths
{
    private QueryPaths(IReadOnlyList<Applied> all) => All = all;

    /// <summary>No path filter applies.</summary>
    public static QueryPaths None { get; } = new([]);

    /// <summary>Every path filter that was found in the model, at the entity of the root: each with its whole path ahead.</summary>
    public static QueryPaths At(IEnumerable<QueryPathFound> found) => new(found.Select(path => new Applied(path, 0, null)).ToArray());

    /// <summary>Those that apply at this place, in the order the context has them.</summary>
    public IReadOnlyList<Applied> All { get; }

    /// <summary>
    /// What tells one set of applied filters from another: each filter by its place in the
    /// context, with how far along its path it is. Two places with the same key are narrowed
    /// alike, by whichever fields they were reached.
    /// </summary>
    public string Key => string.Join(",", All.Select(each => $"{each.Path.At}@{each.Next}"));

    /// <summary>Those whose condition is about the members at this place: their path ends here.</summary>
    public IEnumerable<Applied> Here => All.Where(each => each.IsHere);

    /// <summary>Those that go on from the members at this place.</summary>
    public IEnumerable<Applied> Ahead => All.Where(each => !each.IsHere);

    /// <summary>
    /// The fields the paths that go on from here name as their next step, each once, in the
    /// order they are first named, with whether a path that names it as its first step asks
    /// for a match, and the first path that names it.
    /// </summary>
    public IEnumerable<(EntityPopulationField Field, bool IsRequired, Applied First)> Next() => Ahead
        .GroupBy(each => each.Step.Field.Id, StringComparer.Ordinal)
        .Select(named => (named.First().Step.Field, named.Any(each => each.Next == 0 && each.Path.Filter.RequireMatch), named.First()));

    /// <summary>
    /// What applies to the members a field of the entity at this place leads to: every path
    /// whose next step is the field, and every one whose next step is a field the field is
    /// worked out from, each a step further.
    /// </summary>
    /// <param name="owner">The population whose entity has the field: that of the members at this place.</param>
    /// <param name="field">The field that is followed.</param>
    public QueryPaths Through(Population owner, EntityPopulationField field)
    {
        var chain = SemanticModel.ChainOf(owner, field).Select(each => each.Id).ToArray();
        var further = Ahead
            .Where(each => each.Step.Owner.SingularId == owner.SingularId && chain.Contains(each.Step.Field.Id, StringComparer.Ordinal))
            .Select(each => new Applied(each.Path, each.Next + 1, each.Step.Field.Id == field.Id ? null : each.Step.Field.Id))
            .ToArray();
        return further.Length == 0 ? None : new(further);
    }

    /// <summary>
    /// Follows fields that lead to many entities from an entity on, each on the entity the
    /// one before leads to. It is the one place that says which fields a path can be
    /// followed by: a path filter of a context and a binding of a report's parameter are
    /// followed alike, and each words for itself what is told of a step that leads nowhere.
    /// </summary>
    /// <param name="model">The model the populations are found in.</param>
    /// <param name="from">The population whose entity the first field is a field of.</param>
    /// <param name="through">The IDs of the fields, in order. None is a path that ends where it starts.</param>
    public static QueryPathFollowed Follow(SemanticModel model, Population from, IReadOnlyList<string?> through)
    {
        var steps = new List<QueryPathStepFound>();
        var entity = from;
        for (var step = 0; step < through.Count; step++)
        {
            var id = through[step];
            if (id is not null && entity.EntityPopulationFields.FirstOrDefault(each => each.Id == id) is { } many)
            {
                if (model.FindByPlural(many.Target) is not { } members)
                {
                    return new(steps, entity, step, QueryPathFault.UnknownPopulation);
                }

                steps.Add(new(entity, many, members));
                entity = members;
                continue;
            }

            return new(
                steps, entity, step,
                string.IsNullOrEmpty(id) ? QueryPathFault.NoField
                : id.Contains('.') ? QueryPathFault.SeveralFields
                : entity.EntityAttributeFields.Any(each => each.Id == id) ? QueryPathFault.Value
                : entity.EntityRelationFields.Any(each => each.Id == id) ? QueryPathFault.LeadsToOne
                : QueryPathFault.UnknownField);
        }

        return new(steps, entity, null, null);
    }

    /// <summary>A path filter as it applies at one place.</summary>
    /// <param name="Path">The filter, with its path found in the model.</param>
    /// <param name="Next">How many of its steps are behind, which is the place of the step that is followed from here. All of them where the path ends here.</param>
    /// <param name="InheritedFrom">
    /// The ID of the field the path names as the step that led here, where the place was
    /// reached through a field that an expression works out from that one. Null where it was
    /// reached through the field the path names, and at the root.
    /// </param>
    public sealed record Applied(QueryPathFound Path, int Next, string? InheritedFrom)
    {
        /// <summary>Whether the path ends here: its condition is about the members at this place.</summary>
        public bool IsHere => Next == Path.Steps.Count;

        /// <summary>The step that is followed from here. There is none where the path ends here.</summary>
        public QueryPathStepFound Step => Path.Steps[Next];

        /// <summary>The IDs of the fields still to be followed from here, in order.</summary>
        public IReadOnlyList<string> Remaining => Path.Steps.Skip(Next).Select(step => step.Field.Id).ToArray();

        /// <summary>Where the context says the step that is followed from here, as a path into it.</summary>
        public string StepAt => $"$context.pathFilters[{Path.At}].through[{Next}]";

        /// <summary>Where the context says the condition, as a path into it.</summary>
        public string ConditionAt => $"$context.pathFilters[{Path.At}].condition";
    }
}

/// <summary>A path filter with every step of its path found in the model.</summary>
/// <param name="Filter">The filter.</param>
/// <param name="At">Its place among the path filters of the context.</param>
/// <param name="Steps">Its steps, in order. At least one.</param>
internal sealed record QueryPathFound(QueryPathFilter Filter, int At, IReadOnlyList<QueryPathStepFound> Steps)
{
    /// <summary>The population whose entity the condition is about: that of the members the last step leads to.</summary>
    public Population About => Steps[^1].Members;
}

/// <summary>One step of a path, found in the model.</summary>
/// <param name="Owner">The population whose entity has the field.</param>
/// <param name="Field">The field that is followed, which leads to many entities.</param>
/// <param name="Members">The population of the entities it leads to.</param>
internal sealed record QueryPathStepFound(Population Owner, EntityPopulationField Field, Population Members);

/// <summary>What following the fields of a path came to: every step, or as far as the steps go and why no further.</summary>
/// <param name="Steps">The steps that were found, in order.</param>
/// <param name="End">The population the steps end at: where the path ends when every step was found, and otherwise the one whose entity the next field was looked for on.</param>
/// <param name="FailedAt">The place of the field that cannot be followed, or null when every one was.</param>
/// <param name="Fault">Why that field cannot be followed, or null when every one was.</param>
internal sealed record QueryPathFollowed(IReadOnlyList<QueryPathStepFound> Steps, Population End, int? FailedAt, QueryPathFault? Fault);

/// <summary>Why a field cannot be followed as a step of a path.</summary>
internal enum QueryPathFault
{
    /// <summary>No field is named.</summary>
    NoField,

    /// <summary>A way through several fields is named as one step.</summary>
    SeveralFields,

    /// <summary>The field is a value, which leads nowhere.</summary>
    Value,

    /// <summary>The field leads to one entity, and a step leads to many.</summary>
    LeadsToOne,

    /// <summary>The entity has no such field.</summary>
    UnknownField,

    /// <summary>The field leads to a population the model does not have.</summary>
    UnknownPopulation,
}
