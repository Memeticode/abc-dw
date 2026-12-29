namespace AbcDw.Semantic;

/// <summary>
/// Walks a query against a model: checks each node where it stands, works out which members
/// each row and each measure is made from, and gathers everything that is wrong.
/// </summary>
/// <remarks>
/// <para>
/// The members of a row are what is left of the things of an entity after everything that
/// narrows them, and all of it holds together. A root starts from every thing of its entity
/// and takes what the context lets through. Each node then takes the members of its
/// population and of its filter. A child that starts from the members of a row has those of
/// that row, and one that follows a field starts anew, from what the row leads to.
/// </para>
/// <para>
/// Nothing stops at the first fault: a query is walked to its end, so that all that is wrong
/// with it is told at once. A node whose population cannot be found is not looked into, since
/// nothing it asks for can be told then, and its children are still walked.
/// </para>
/// </remarks>
internal sealed class QueryDescriber(SemanticModel model, QueryContext? context)
{
    private readonly List<QueryError> _errors = [];
    private readonly HashSet<string> _nodeIds = new(StringComparer.Ordinal);
    private readonly HashSet<QueryNode> _underWay = new(ReferenceEqualityComparer.Instance);

    /// <summary>What a child is told of the node above it: the node, its entity, the members of one of its rows, and the nodes down to it.</summary>
    private sealed record Above(QueryNode Node, Entity? Entity, QueryMembers? RowMembers, IReadOnlyList<string> RowPath);

    public QueryDescription Describe(SemanticQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        QueryNodeDescription? root = null;
        if (query.Root is null)
        {
            Fail(QueryErrorCode.MissingProperty, "$.root", null, "The query has no root node.");
        }
        else
        {
            root = DescribeNode(query.Root, "$.root", above: null, via: null, viaPath: null);
        }

        return _errors.Count > 0 ? new() { Errors = [.. _errors] } : new() { Root = root };
    }

    private void Fail(string code, string path, string? node, string message) => _errors.Add(new(code, path, node, message));

    private QueryNodeDescription? DescribeNode(QueryNode? node, string path, Above? above, QueryChild? via, string? viaPath)
    {
        if (node is null)
        {
            Fail(QueryErrorCode.MissingProperty, path, null, "A node is missing here.");
            return null;
        }

        // A tree read from text cannot hold a node twice. One built in code can, and would be walked without end.
        if (!_underWay.Add(node))
        {
            Fail(
                QueryErrorCode.CyclicQuery, path, node.Id,
                $"Node '{node.Id}' is its own descendant. A query is a tree: a node is asked in one place.");
            return null;
        }

        try
        {
            return DescribeNodeHere(node, path, above, via, viaPath);
        }
        finally
        {
            _underWay.Remove(node);
        }
    }

    private QueryNodeDescription? DescribeNodeHere(QueryNode node, string path, Above? above, QueryChild? via, string? viaPath)
    {
        var id = node.Id;
        if (CheckId("a node", id, $"{path}.id", id) && !_nodeIds.Add(id))
        {
            Fail(
                QueryErrorCode.DuplicateNodeId, $"{path}.id", id,
                $"More than one node has the ID '{id}'. An ID names one node of the query.");
        }

        var asked = ResolveSource(node, path);

        // The members the node's rows are made from, before it tells them apart.
        QueryMembers? members;
        if (via is null)
        {
            var narrowing = CheckContext(asked?.Entity);
            members = asked is null ? null : new() { Entity = asked.Entity.Id, Populations = [asked.Reference], Context = narrowing };
        }
        else
        {
            members = MembersOfChild(node, path, asked, above!, via, viaPath!);
        }

        if (node.Filter is not null && asked is not null
            && CheckCondition(asked.Entity, node.Filter, $"{path}.filter", id, $"The filter of node '{id}'"))
        {
            members = members?.WithFilterOf(id);
        }

        var outputs = new HashSet<string>(StringComparer.Ordinal);
        bool Output(string? output, string at)
        {
            if (!CheckId("an output", output, at, id))
            {
                return false;
            }

            if (!outputs.Add(output!))
            {
                Fail(
                    QueryErrorCode.DuplicateOutputId, at, id,
                    $"More than one output of node '{id}' has the ID '{output}'. Within a node an ID names one output, whatever kind it is.");
                return false;
            }

            return true;
        }

        var columns = new List<QueryColumn>();
        var identity = new List<QueryIdentity>();
        QueryMembers? rowMembers;
        QueryRows rows;
        switch (node)
        {
            case MemberQueryNode ofMembers:
                rows = QueryRows.EachMember;
                rowMembers = members?.WithinRowOf(id, [], isMember: true);
                DescribeFields(ofMembers, path, asked, Output, columns, identity);
                break;

            case AggregateQueryNode aggregate:
                rows = aggregate.Segments.Count > 0 ? QueryRows.EachCombination : QueryRows.One;
                var segments = DescribeSegments(aggregate, path, asked, Output, columns, identity);
                rowMembers = segments.Count > 0 ? members?.WithinRowOf(id, segments, isMember: false) : members;
                DescribeMeasures(aggregate, path, asked, members, rowMembers, above, via, Output, columns);
                break;

            default:
                throw new InvalidOperationException("A node is of members or of aggregates.");
        }

        var ordered = new HashSet<string>(StringComparer.Ordinal);
        for (var at = 0; at < node.Sorts.Count; at++)
        {
            var sort = node.Sorts[at];
            var where = $"{path}.sorts[{at}]";
            if (sort is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"Node '{id}' is ordered by something that is missing.");
            }
            else if (sort.Output is null || !outputs.Contains(sort.Output))
            {
                Fail(
                    QueryErrorCode.InvalidSort, $"{where}.output", id,
                    $"Node '{id}' is ordered by '{sort.Output}', which is no output of it. Rows are ordered by what they show.");
            }
            else if (!ordered.Add(sort.Output))
            {
                Fail(QueryErrorCode.InvalidSort, $"{where}.output", id, $"Node '{id}' is ordered by '{sort.Output}' more than once.");
            }
            else if (!Enum.IsDefined(sort.Direction))
            {
                Fail(QueryErrorCode.InvalidValue, $"{where}.direction", id, $"Node '{id}' is ordered by '{sort.Output}' in a direction there is not.");
            }
        }

        IReadOnlyList<string> rowPath = [.. above?.RowPath ?? [], id];
        var here = new Above(node, asked?.Entity, rowMembers, rowPath);
        var children = new List<QueryChildDescription>();
        for (var at = 0; at < node.Children.Count; at++)
        {
            var child = node.Children[at];
            var where = $"{path}.children[{at}]";
            if (child is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"A child of node '{id}' is missing.");
            }
            else if (DescribeNode(child.Node, $"{where}.node", here, child, where) is { } described)
            {
                children.Add(new(child.Scope, child.Through, described));
            }
        }

        return asked is null || members is null
            ? null
            : new()
            {
                Id = id,
                Kind = node is MemberQueryNode ? QueryNodeKind.Members : QueryNodeKind.Aggregate,
                Source = asked.Reference,
                Entity = asked.Entity.Id,
                Rows = rows,
                RowPath = rowPath,
                Identity = identity,
                Members = members,
                Columns = columns,
                Sorts = node.Sorts,
                Children = children,
            };
    }

    // What a node asks

    private ResolvedPopulation? ResolveSource(QueryNode node, string path)
    {
        var where = $"{path}.source";
        if (node.Source is not { } source)
        {
            Fail(QueryErrorCode.MissingProperty, where, node.Id, $"Node '{node.Id}' does not say which population it asks.");
            return null;
        }

        try
        {
            source.Check();
        }
        catch (ArgumentException refusal)
        {
            var both = source.UniversalOf is not null && source.Population is not null;
            Fail(both ? QueryErrorCode.AmbiguousSource : QueryErrorCode.InvalidSource, where, node.Id, refusal.Message);
            return null;
        }

        try
        {
            return model.ResolvePopulation(source);
        }
        catch (ArgumentException refusal)
        {
            Fail(
                QueryErrorCode.UnknownPopulation, where, node.Id,
                $"Node '{node.Id}' cannot ask {source.InWords}. {refusal.Message}");
            return null;
        }
    }

    /// <summary>Checks what narrows the query from outside, and gives the IDs of what does.</summary>
    private IReadOnlyList<string> CheckContext(Entity? root)
    {
        if (context is null)
        {
            return [];
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var narrowing = new List<string>();
        void Each(IReadOnlyList<QueryCondition> conditions, string list, string what)
        {
            for (var at = 0; at < conditions.Count; at++)
            {
                var condition = conditions[at];
                var where = $"$context.{list}[{at}]";
                if (condition is null)
                {
                    Fail(QueryErrorCode.MissingProperty, where, null, $"A {what} of the context is missing.");
                    continue;
                }

                var named = CheckId($"a {what} of the context", condition.Id, $"{where}.id", null);
                if (named && !ids.Add(condition.Id))
                {
                    Fail(
                        QueryErrorCode.DuplicateContextId, $"{where}.id", null,
                        $"More than one restriction or filter of the context has the ID '{condition.Id}'.");
                    named = false;
                }

                if (root is null)
                {
                    continue;
                }

                if (condition.Entity != root.Id)
                {
                    Fail(
                        QueryErrorCode.IncompatibleContext, $"{where}.entity", null,
                        $"The {what} '{condition.Id}' of the context is about entity '{condition.Entity}', and the query starts " +
                        $"from entity '{root.Id}'. For now, what narrows a query from outside is about the entity its root asks.");
                }
                else if (condition.Condition is null)
                {
                    Fail(QueryErrorCode.MissingProperty, $"{where}.condition", null, $"The {what} '{condition.Id}' of the context has no condition.");
                }
                else if (CheckCondition(root, condition.Condition, $"{where}.condition", null, $"The condition of {what} '{condition.Id}' of the context")
                         && named)
                {
                    narrowing.Add(condition.Id);
                }
            }
        }

        Each(context.Restrictions, "restrictions", "restriction");
        Each(context.Filters, "filters", "filter");
        return narrowing;
    }

    /// <summary>The members a child starts from, which depends on how it hangs under the row above.</summary>
    private QueryMembers? MembersOfChild(QueryNode node, string path, ResolvedPopulation? asked, Above above, QueryChild via, string viaPath)
    {
        var id = node.Id;

        // What is gone on with after a refusal, so that the rest of the node can still be checked.
        QueryMembers? Alone() => asked is null ? null : new() { Entity = asked.Entity.Id, Populations = [asked.Reference] };

        switch (via.Scope)
        {
            case QueryChildScope.ParentMembers:
                if (via.Through is not null)
                {
                    Fail(
                        QueryErrorCode.UnexpectedRelationship, $"{viaPath}.through", id,
                        $"Node '{id}' starts from the members of the row above it, and names field '{via.Through}' to follow. " +
                        "Leave the field out, or start from what the row leads to, with the scope related.");
                }

                if (asked is null || above.Entity is null)
                {
                    return Alone();
                }

                if (asked.Entity.Id != above.Entity.Id)
                {
                    Fail(
                        QueryErrorCode.IncompatibleChildSource, $"{path}.source", id,
                        $"Node '{id}' starts from the members of a row of node '{above.Node.Id}', which are things of entity " +
                        $"'{above.Entity.Id}', and asks {asked.Reference.InWords}, whose members are things of entity " +
                        $"'{asked.Entity.Id}'. To go from one entity to another, follow a field, with the scope related.");
                    return Alone();
                }

                return above.RowMembers?.With(asked.Reference) ?? Alone();

            case QueryChildScope.Related:
                if (above.Node is not MemberQueryNode)
                {
                    Fail(
                        QueryErrorCode.RelatedFromAggregate, $"{viaPath}.scope", id,
                        $"Node '{id}' follows a field from a row of node '{above.Node.Id}', which is about many members at " +
                        "once. A field is followed from one member: put a node of members between the two.");
                }

                if (string.IsNullOrEmpty(via.Through))
                {
                    Fail(
                        QueryErrorCode.MissingRelationship, $"{viaPath}.through", id,
                        $"Node '{id}' starts from what the row above it leads to, and does not say through which field.");
                    return Alone();
                }

                if (above.Entity is null)
                {
                    return Alone();
                }

                if (TargetOf(above.Entity, via.Through, id, $"{viaPath}.through") is not var (target, through))
                {
                    return Alone();
                }

                if (asked is null)
                {
                    return null;
                }

                if (asked.Entity.Id != target)
                {
                    Fail(
                        QueryErrorCode.IncompatibleChildSource, $"{path}.source", id,
                        $"Node '{id}' follows field '{via.Through}' of entity '{above.Entity.Id}', which leads to entity " +
                        $"'{target}', and asks {asked.Reference.InWords}, whose members are things of entity '{asked.Entity.Id}'.");
                    return Alone();
                }

                // A field that leads to a population leads to that population's members: they are of it, and of the one asked.
                var related = new QueryMembers
                {
                    Entity = target,
                    Start = new(above.Node.Id, via.Through),
                    Populations = through is null ? [] : [through],
                };
                return related.With(asked.Reference);

            default:
                Fail(QueryErrorCode.UnknownScope, $"{viaPath}.scope", id, $"Node '{id}' hangs under the row above it in a way there is not.");
                return Alone();
        }
    }

    /// <summary>
    /// Where one field of an entity leads: the entity it leads to, and the population when it
    /// leads to one. Null, with the fault told, when it leads nowhere.
    /// </summary>
    private (string Entity, PopulationRef? Population)? TargetOf(Entity from, string field, string node, string where)
    {
        if (from.RelationFields.FirstOrDefault(each => each.Id == field) is { } relation)
        {
            return (relation.Target, null);
        }

        if (from.PopulationFields.FirstOrDefault(each => each.Id == field) is { } many
            && model.FindPopulation(many.Target) is { } population)
        {
            return (population.ComprisedOf, PopulationRef.Named(population.Id));
        }

        var label = $"Node '{node}' follows field '{field}' of entity '{from.Id}'";
        Fail(
            QueryErrorCode.UnknownRelationship, where, node,
            field.Contains('.')
                ? $"{label}, which is a path. One field is followed at a time: follow the first, and the next in a child of that node."
                : from.AttributeFields.Any(each => each.Id == field)
                    ? $"{label}, which is a value and leads nowhere. A field that is followed leads to one of another entity, or to a population."
                    : $"{label}, which the entity does not have.");
        return null;
    }

    // What a node shows

    private void DescribeFields(
        MemberQueryNode node,
        string path,
        ResolvedPopulation? asked,
        Func<string?, string, bool> output,
        List<QueryColumn> columns,
        List<QueryIdentity> identity)
    {
        var id = node.Id;
        if (node.Fields.Count == 0)
        {
            Fail(QueryErrorCode.NoOutputs, $"{path}.fields", id, $"Node '{id}' shows nothing of its members. Ask for at least one field.");
        }

        for (var at = 0; at < node.Fields.Count; at++)
        {
            var field = node.Fields[at];
            var where = $"{path}.fields[{at}]";
            if (field is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"A field of node '{id}' is missing.");
                continue;
            }

            output(field.Id, $"{where}.id");
            if (asked is null)
            {
                continue;
            }

            var steps = field.Path?.Split('.') ?? [];
            if (steps.Length == 0 || steps.Any(string.IsNullOrEmpty))
            {
                Fail(
                    QueryErrorCode.InvalidPath, $"{where}.path", id,
                    $"Field '{field.Id}' of node '{id}' names no field. A path is the ID of a field, or the way to one with a dot between the steps.");
                continue;
            }

            ExpressionResult result;
            try
            {
                result = model.ResultOf(asked.Entity, new FieldExpression { Path = steps });
            }
            catch (ArgumentException refusal)
            {
                Fail(QueryErrorCode.InvalidPath, $"{where}.path", id, $"Field '{field.Id}' of node '{id}' cannot be read. {refusal.Message}");
                continue;
            }

            if (result.Forms.Count > 0)
            {
                Fail(
                    QueryErrorCode.MultiValuedField, $"{where}.path", id,
                    $"Field '{field.Id}' of node '{id}' is '{field.Path}', which holds {result.InWords} for each member. A row " +
                    "shows one value for each field: what a member has many of is asked in a child node.");
                continue;
            }

            // A member has its own key, and a count of the members it leads to, whatever else it lacks.
            var related = RelatedOf(asked.Entity, steps, id, out var isCount);
            columns.Add(new()
            {
                Id = field.Id,
                Kind = result.Kind,
                Entity = result.Entity,
                Nullable = !(steps.Length == 1 && asked.Entity.KeyFields.Contains(steps[0])) && !isCount,
                Path = field.Path,
                Related = related,
            });
        }

        // A member is told from another by the key of its entity, whether a field shows it or not.
        foreach (var key in asked?.Entity.KeyFields ?? [])
        {
            var shown = node.Fields.FirstOrDefault(field => field?.Path == key)?.Id;
            identity.Add(new(
                shown,
                Segment: null,
                Field: key,
                asked!.Entity.AttributeFields.FirstOrDefault(each => each.Id == key)?.Kind,
                asked.Entity.RelationFields.FirstOrDefault(each => each.Id == key)?.Target));
        }
    }

    /// <summary>
    /// What a field of a member comes to when it is what a population says of the members the
    /// member itself leads to: the way goes through a field of its entity that leads to a
    /// population, straight away or once the expressions that work fields out as a way are
    /// followed. Null for any other field, and for one that reaches such a population only
    /// by way of another thing.
    /// </summary>
    /// <param name="isCount">Whether what the population says is a count, which is a number for every member: zero for one that leads to none.</param>
    private QueryRelatedDescription? RelatedOf(Entity entity, IReadOnlyList<string> path, string node, out bool isCount)
    {
        isCount = false;
        var way = model.Unfold(entity, path);
        if (way.Circle is not null
            || way.Steps is not [var through, var said]
            || entity.PopulationFields.FirstOrDefault(each => each.Id == through) is not { } many
            || model.FindPopulation(many.Target) is not { } population
            || model.FindEntity(population.ComprisedOf) is null
            || model.ResolvePopulation(PopulationRef.Named(population.Id)).FindAttribute(said) is not { } attribute)
        {
            return null;
        }

        isCount = attribute.Field.Expression is FunctionExpression { Function: "count", Arguments.Count: 0 };
        return new()
        {
            Through = through,
            Population = population.Id,
            Attribute = attribute.Field.Id,
            DeclaredBy = attribute.DeclaredBy,
            IsWorkedOut = attribute.IsWorkedOut,
            Members = new()
            {
                Entity = population.ComprisedOf,
                Start = new(node, through),
                Populations = [PopulationRef.Named(population.Id)],
            },
        };
    }

    /// <summary>Describes the segments a node tells its members apart by, and gives the IDs of those the population has.</summary>
    private List<string> DescribeSegments(
        AggregateQueryNode node,
        string path,
        ResolvedPopulation? asked,
        Func<string?, string, bool> output,
        List<QueryColumn> columns,
        List<QueryIdentity> identity)
    {
        var id = node.Id;
        var segments = new List<string>();
        if (node.Segments.Count == 0 && node.Attributes.Count == 0 && node.Calculations.Count == 0)
        {
            Fail(
                QueryErrorCode.NoOutputs, path, id,
                $"Node '{id}' shows nothing of its population. Ask for a segment, an attribute, or a calculation.");
        }

        for (var at = 0; at < node.Segments.Count; at++)
        {
            var segment = node.Segments[at];
            var where = $"{path}.segments[{at}]";
            if (segment is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"A segment of node '{id}' is missing.");
                continue;
            }

            output(segment.Id, $"{where}.id");
            if (asked is null)
            {
                continue;
            }

            if (segment.Segment is null || asked.FindSegment(segment.Segment) is not { } found)
            {
                Fail(
                    QueryErrorCode.UnknownSegment, $"{where}.segment", id,
                    $"Node '{id}' asks for segment '{segment.Segment}', which {asked.Reference.InWords} does not have." +
                    (segment.Segment is not null && asked.FindAttribute(segment.Segment) is not null
                        ? " It has an attribute of that ID, which is asked for among the attributes."
                        : ""));
                continue;
            }

            segments.Add(segment.Segment);
            identity.Add(new(segment.Id, segment.Segment, Field: null, found.Field.Kind, found.Field.Target));
            columns.Add(new()
            {
                Id = segment.Id,
                Kind = found.Field.Kind,
                Entity = found.Field.Target,
                Nullable = true,
                Segment = new(segment.Segment, found.DeclaredBy, found.IsWorkedOut),
            });
        }

        return segments;
    }

    private void DescribeMeasures(
        AggregateQueryNode node,
        string path,
        ResolvedPopulation? asked,
        QueryMembers? members,
        QueryMembers? rowMembers,
        Above? above,
        QueryChild? via,
        Func<string?, string, bool> output,
        List<QueryColumn> columns)
    {
        var id = node.Id;
        (QueryMeasureDescription Measure, PopulationAttributeField Field)? Measure(QueryMeasure? measure, string where) =>
            DescribeMeasure(measure, where, id, asked, members, rowMembers, above, via);

        static QueryColumn Of(string output, QueryMeasureDescription measure, PopulationAttributeField field) => new()
        {
            Id = output,
            Kind = field.Kind,
            Forms = field.Forms,

            // A count is a number whatever it counts, also when it counts nothing. Anything else can come to nothing.
            Nullable = field.Expression is not FunctionExpression { Function: "count", Arguments.Count: 0 },
            Measure = measure,
        };

        for (var at = 0; at < node.Attributes.Count; at++)
        {
            var attribute = node.Attributes[at];
            var where = $"{path}.attributes[{at}]";
            if (attribute is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"An attribute of node '{id}' is missing.");
                continue;
            }

            var named = output(attribute.Id, $"{where}.id");
            if (Measure(new(attribute.Attribute), where) is var (measure, field) && named)
            {
                columns.Add(Of(attribute.Id, measure, field));
            }
        }

        for (var at = 0; at < node.Calculations.Count; at++)
        {
            var calculation = node.Calculations[at];
            var where = $"{path}.calculations[{at}]";
            if (calculation is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"A calculation of node '{id}' is missing.");
                continue;
            }

            var named = output(calculation.Id, $"{where}.id");
            if (calculation.Measure is not null && calculation.Divide is not null)
            {
                Fail(
                    QueryErrorCode.AmbiguousCalculation, where, id,
                    $"Calculation '{calculation.Id}' of node '{id}' says both a measure and a division. It is one of the two.");
            }
            else if (calculation.Measure is not null)
            {
                if (Measure(calculation.Measure, $"{where}.measure") is var (measure, field) && named)
                {
                    columns.Add(Of(calculation.Id, measure, field));
                }
            }
            else if (calculation.Divide is null)
            {
                Fail(
                    QueryErrorCode.EmptyCalculation, where, id,
                    $"Calculation '{calculation.Id}' of node '{id}' says neither a measure nor a division.");
            }
            else if (calculation.Divide.Count != 2)
            {
                Fail(
                    QueryErrorCode.InvalidDivision, $"{where}.divide", id,
                    $"Calculation '{calculation.Id}' of node '{id}' divides {calculation.Divide.Count} measures. A division is of two: " +
                    "the one that is divided, and the one it is divided by.");
            }
            else
            {
                var parts = new List<QueryMeasureDescription>();
                for (var part = 0; part < 2; part++)
                {
                    var partAt = $"{where}.divide[{part}]";
                    if (Measure(calculation.Divide[part], partAt) is not var (measure, field))
                    {
                        continue;
                    }

                    if (field.Kind is not (ValueKind.Integer or ValueKind.Number) || !field.IsSingle)
                    {
                        var holds = new ExpressionResult { Kind = field.Kind, Forms = field.Forms }.InWords;
                        Fail(
                            QueryErrorCode.NonNumericDivision, $"{partAt}.attribute", id,
                            $"Calculation '{calculation.Id}' of node '{id}' divides attribute '{field.Id}', which is {holds}. " +
                            "What is divided, and what it is divided by, is one number.");
                        continue;
                    }

                    parts.Add(measure);
                }

                if (parts.Count == 2 && named)
                {
                    // A share may have a fraction whatever is divided, and is nothing where there is nothing to divide by.
                    columns.Add(new() { Id = calculation.Id, Kind = ValueKind.Number, Nullable = true, Divide = parts });
                }
            }
        }
    }

    /// <summary>
    /// Finds the attribute a measure names and the members it is worked out over. The
    /// attribute is defined by the population the measure names, or by the one the node asks.
    /// The members are those of the measure's scope, and of the named population too.
    /// </summary>
    private (QueryMeasureDescription Measure, PopulationAttributeField Field)? DescribeMeasure(
        QueryMeasure? measure,
        string where,
        string node,
        ResolvedPopulation? asked,
        QueryMembers? members,
        QueryMembers? rowMembers,
        Above? above,
        QueryChild? via)
    {
        if (measure is null)
        {
            Fail(QueryErrorCode.MissingProperty, where, node, $"A measure of node '{node}' is missing.");
            return null;
        }

        if (asked is null)
        {
            return null;
        }

        var defines = asked;
        if (measure.Population is { } named)
        {
            if (model.FindPopulation(named) is not { } among)
            {
                Fail(
                    QueryErrorCode.UnknownPopulation, $"{where}.population", node,
                    $"A measure of node '{node}' counts among the members of population '{named}', which the model does not " +
                    "have. A measure names a population that was defined under an ID.");
                return null;
            }

            if (among.ComprisedOf != asked.Entity.Id)
            {
                Fail(
                    QueryErrorCode.IncompatibleMeasurePopulation, $"{where}.population", node,
                    $"A measure of node '{node}' counts among the members of population '{named}', which are things of entity " +
                    $"'{among.ComprisedOf}', and the node asks about things of entity '{asked.Entity.Id}'.");
                return null;
            }

            defines = model.ResolvePopulation(PopulationRef.Named(named));
        }

        var attribute = measure.Attribute is null ? null : defines.FindAttribute(measure.Attribute);
        if (attribute is null)
        {
            Fail(
                QueryErrorCode.UnknownAttribute, $"{where}.attribute", node,
                $"Node '{node}' asks for attribute '{measure.Attribute}', which {defines.Reference.InWords} does not have." +
                (measure.Attribute is null ? ""
                    : defines.FindSegment(measure.Attribute) is not null ? " It has a segment of that ID, which is asked for among the segments."
                    : defines.FindRelation(measure.Attribute) is not null ? " It has a field of that ID that leads to things, which a query does not show yet."
                    : ""));
        }

        QueryMembers? over;
        switch (measure.Scope)
        {
            case QueryMeasureScope.Current:
                over = rowMembers;
                break;

            case QueryMeasureScope.Total:
                over = members?.WithoutRows();
                break;

            case QueryMeasureScope.Parent when via is null:
                Fail(
                    QueryErrorCode.ParentScopeAtRoot, $"{where}.scope", node,
                    $"A measure of node '{node}' is over the row above, and the root of a query has no row above it.");
                return null;

            case QueryMeasureScope.Parent when via.Scope is not QueryChildScope.ParentMembers:
                Fail(
                    QueryErrorCode.ParentScopeAcrossRelationship, $"{where}.scope", node,
                    $"A measure of node '{node}' is over the row above, which is a row of node '{above!.Node.Id}' and of another " +
                    "entity. For everything that row leads to, before this node groups it, the scope is total.");
                return null;

            case QueryMeasureScope.Parent:
                over = above!.RowMembers;
                break;

            default:
                Fail(QueryErrorCode.UnknownScope, $"{where}.scope", node, $"A measure of node '{node}' is over members in a way there is not.");
                return null;
        }

        if (attribute is null || over is null)
        {
            return null;
        }

        return (
            new()
            {
                Attribute = attribute.Field.Id,
                Scope = measure.Scope,
                Population = measure.Population,
                DeclaredBy = attribute.DeclaredBy,
                IsWorkedOut = attribute.IsWorkedOut,
                Members = measure.Population is null ? over : over.With(PopulationRef.Named(measure.Population)),
            },
            attribute.Field);
    }

    // Shared checks

    /// <summary>Checks an ID, and tells whether it can be used.</summary>
    private bool CheckId(string what, string? id, string where, string? node)
    {
        if (id is null)
        {
            Fail(QueryErrorCode.MissingProperty, where, node, $"The ID of {what} is missing.");
            return false;
        }

        try
        {
            DefinitionRules.CheckId(what, id);
            return true;
        }
        catch (ArgumentException refusal)
        {
            Fail(QueryErrorCode.InvalidId, where, node, refusal.Message);
            return false;
        }
    }

    /// <summary>Checks that an expression is true or false for each thing of an entity, and tells whether it is.</summary>
    private bool CheckCondition(Entity about, Expression condition, string where, string? node, string what)
    {
        ExpressionResult result;
        try
        {
            result = model.ResultOf(about, condition);
        }
        catch (ArgumentException refusal)
        {
            Fail(QueryErrorCode.InvalidFilter, where, node, $"{what} cannot be read. {refusal.Message}");
            return false;
        }

        if (result.Level is ExpressionLevel.Set || !result.IsOneValue || result.Kind is not ValueKind.Boolean)
        {
            Fail(
                QueryErrorCode.FilterNotBoolean, where, node,
                $"{what} must be true or false for each member, and its expression gives {SemanticModel.InWords(result)}.");
            return false;
        }

        if (result.RanksMembers)
        {
            Fail(
                QueryErrorCode.InvalidFilter, where, node,
                $"{what} ranks each member among the others, and it is what says which members there are. A rank is asked " +
                "for as a segment, which a node tells its members apart by.");
            return false;
        }

        return true;
    }
}
