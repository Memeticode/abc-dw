namespace AbcDw.Semantic;

/// <summary>
/// Walks a query against a model: checks each node where it stands, works out which members
/// each row and each measure is made from, and gathers everything that is wrong.
/// </summary>
/// <remarks>
/// <para>
/// The members of a row are what is left of the entities of a population after everything that
/// narrows them, and all of it holds together. A root starts from every entity of its population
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
    private sealed record Above(QueryNode Node, Population? Entity, QueryMembers? RowMembers, IReadOnlyList<string> RowPath);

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
            var narrowing = CheckContext(asked);
            members = asked is null ? null : new() { Entity = asked.SingularId, Context = narrowing };
        }
        else
        {
            members = MembersOfChild(node, path, asked, above!, via, viaPath!);
        }

        if (node.Filter is not null && asked is not null
            && CheckCondition(asked, node.Filter, $"{path}.filter", id, $"The filter of node '{id}'"))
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
        var here = new Above(node, asked, rowMembers, rowPath);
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
                Entity = asked.SingularId,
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

    private Population? ResolveSource(QueryNode node, string path)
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
            Fail(QueryErrorCode.InvalidSource, where, node.Id, refusal.Message);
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
    private IReadOnlyList<string> CheckContext(Population? root)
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

                if (condition.Entity != root.SingularId)
                {
                    Fail(
                        QueryErrorCode.IncompatibleContext, $"{where}.entity", null,
                        $"The {what} '{condition.Id}' of the context is about entity '{condition.Entity}', and the query starts " +
                        $"from entity '{root.SingularId}'. For now, what narrows a query from outside is about the entity its root asks.");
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
    private QueryMembers? MembersOfChild(QueryNode node, string path, Population? asked, Above above, QueryChild via, string viaPath)
    {
        var id = node.Id;

        // What is gone on with after a refusal, so that the rest of the node can still be checked.
        QueryMembers? Alone() => asked is null ? null : new() { Entity = asked.SingularId };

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

                if (asked.SingularId != above.Entity.SingularId)
                {
                    Fail(
                        QueryErrorCode.IncompatibleChildSource, $"{path}.source", id,
                        $"Node '{id}' starts from the members of a row of node '{above.Node.Id}', which are of " +
                        $"{above.Entity.Reference.InWords}, and asks {asked.Reference.InWords}. To go from one population to " +
                        "another, follow a field, with the scope related.");
                    return Alone();
                }

                return above.RowMembers ?? Alone();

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

                if (TargetOf(above.Entity, via.Through, id, $"{viaPath}.through") is not { } target)
                {
                    return Alone();
                }

                if (asked is null)
                {
                    return null;
                }

                if (asked.SingularId != target)
                {
                    Fail(
                        QueryErrorCode.IncompatibleChildSource, $"{path}.source", id,
                        $"Node '{id}' follows field '{via.Through}' of entity '{above.Entity.SingularId}', which leads to entity " +
                        $"'{target}', and asks {asked.Reference.InWords}, whose entities go by '{asked.SingularId}'.");
                    return Alone();
                }

                // What the row leads to through the field: the one entity, or the many the field leads to.
                return new() { Entity = target, Start = new(above.Node.Id, via.Through) };

            default:
                Fail(QueryErrorCode.UnknownScope, $"{viaPath}.scope", id, $"Node '{id}' hangs under the row above it in a way there is not.");
                return Alone();
        }
    }

    /// <summary>
    /// Where one field of an entity leads: the singular ID of the population it leads to one
    /// entity of, or to many. Null, with the fault told, when it leads nowhere.
    /// </summary>
    private string? TargetOf(Population from, string field, string node, string where)
    {
        if (from.EntityRelationFields.FirstOrDefault(each => each.Id == field) is { } relation)
        {
            return relation.Target;
        }

        if (from.EntityPopulationFields.FirstOrDefault(each => each.Id == field) is { } many && model.FindByPlural(many.Target) is { } members)
        {
            return members.SingularId;
        }

        var label = $"Node '{node}' follows field '{field}' of entity '{from.SingularId}'";
        Fail(
            QueryErrorCode.UnknownRelationship, where, node,
            field.Contains('.')
                ? $"{label}, which is a path. One field is followed at a time: follow the first, and the next in a child of that node."
                : from.EntityAttributeFields.Any(each => each.Id == field)
                    ? $"{label}, which is a value and leads nowhere. A field that is followed leads to one entity, or to many."
                    : $"{label}, which the entity does not have.");
        return null;
    }

    // What a node shows

    private void DescribeFields(
        MemberQueryNode node,
        string path,
        Population? asked,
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
                result = model.ResultOf(asked, new FieldExpression { Path = steps });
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
            var related = RelatedOf(asked, steps, id, out var isCount);
            columns.Add(new()
            {
                Id = field.Id,
                Kind = result.Kind,
                Entity = result.Entity,
                Nullable = !(steps.Length == 1 && asked.KeyFields.Contains(steps[0])) && !isCount,
                Path = field.Path,
                Related = related,
            });
        }

        // A member is told from another by the key of its entity, whether a field shows it or not.
        foreach (var key in asked?.KeyFields ?? [])
        {
            var shown = node.Fields.FirstOrDefault(field => field?.Path == key)?.Id;
            identity.Add(new(
                shown,
                Segment: null,
                Field: key,
                asked!.EntityAttributeFields.FirstOrDefault(each => each.Id == key)?.Kind,
                asked.EntityRelationFields.FirstOrDefault(each => each.Id == key)?.Target));
        }
    }

    /// <summary>
    /// Whether what a population says of all its members is how many there are, of all of
    /// them or of those an expression takes: a number whichever members are asked, zero where
    /// there are none.
    /// </summary>
    private static bool IsCount(Expression? expression) => expression is OperationExpression { Operation: "count" };

    /// <summary>
    /// What a field of a member comes to when it is what is said of the members the member
    /// itself leads to: the way goes through a field of its entity that leads to many entities,
    /// straight away or once the expressions that work fields out as a way are followed. Null
    /// for any other field, and for one that reaches such entities only by way of another entity.
    /// </summary>
    /// <param name="isCount">Whether what the population says is a count, which is a number for every member: zero for one that leads to none.</param>
    private QueryRelatedDescription? RelatedOf(Population entity, IReadOnlyList<string> path, string node, out bool isCount)
    {
        isCount = false;
        var way = model.Unfold(entity, path);
        if (way.Circle is not null
            || way.Steps is not [var through, var said]
            || entity.EntityPopulationFields.FirstOrDefault(each => each.Id == through) is not { } many
            || model.FindByPlural(many.Target) is not { } members
            || members.FindAttribute(said) is not { } attribute)
        {
            return null;
        }

        isCount = IsCount(attribute.Expression);
        return new()
        {
            Through = through,
            Attribute = attribute.Id,
            DeclaredBy = members.Reference,
            IsWorkedOut = attribute.Expression is not null,
            Members = new() { Entity = members.SingularId, Start = new(node, through) },
        };
    }

    /// <summary>Describes the segments a node tells its members apart by, and gives the IDs of those the population has.</summary>
    private List<string> DescribeSegments(
        AggregateQueryNode node,
        string path,
        Population? asked,
        Func<string?, string, bool> output,
        List<QueryColumn> columns,
        List<QueryIdentity> identity)
    {
        var id = node.Id;
        var segments = new List<string>();
        if (node.Segments.Count == 0 && node.Attributes.Count == 0 && node.Calculations.Count == 0 && node.Subsets.Count == 0)
        {
            Fail(
                QueryErrorCode.NoOutputs, path, id,
                $"Node '{id}' shows nothing of its population. Ask for a segment, an attribute, a calculation, or a subset.");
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
            identity.Add(new(segment.Id, segment.Segment, Field: null, found.Kind, found.Target));
            columns.Add(new()
            {
                Id = segment.Id,
                Kind = found.Kind,
                Entity = found.Target,
                Nullable = true,
                Segment = new(segment.Segment, asked.Reference, found.Expression is not null),
            });
        }

        return segments;
    }

    private void DescribeMeasures(
        AggregateQueryNode node,
        string path,
        Population? asked,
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
            Nullable = !IsCount(field.Expression),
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

        // A subset is asked for how many of the members of the row it holds: a number whatever it holds, zero for none.
        for (var at = 0; at < node.Subsets.Count; at++)
        {
            var subset = node.Subsets[at];
            var where = $"{path}.subsets[{at}]";
            if (subset is null)
            {
                Fail(QueryErrorCode.MissingProperty, where, id, $"A subset of node '{id}' is missing.");
                continue;
            }

            var named = output(subset.Id, $"{where}.id");
            if (asked is null)
            {
                continue;
            }

            if (subset.Subset is null || asked.FindSubset(subset.Subset) is null)
            {
                Fail(
                    QueryErrorCode.UnknownSubset, $"{where}.subset", id,
                    $"Node '{id}' asks for subset '{subset.Subset}', which {asked.Reference.InWords} does not have." +
                    (subset.Subset is not null && asked.FindAttribute(subset.Subset) is not null
                        ? " It has an attribute of that ID, which is asked for among the attributes."
                        : subset.Subset is not null && asked.FindSegment(subset.Subset) is not null
                            ? " It has a segment of that ID, which is asked for among the segments."
                            : ""));
                continue;
            }

            if (named && rowMembers is not null)
            {
                columns.Add(new()
                {
                    Id = subset.Id,
                    Kind = ValueKind.Integer,
                    Nullable = false,
                    Subset = new(subset.Subset, asked.Reference, rowMembers),
                });
            }
        }
    }

    /// <summary>
    /// Finds the attribute a measure names and the members it is worked out over. The
    /// attribute is defined by the population the node asks. The members are those of the
    /// measure's scope that meet its filter, when it states one.
    /// </summary>
    private (QueryMeasureDescription Measure, PopulationAttributeField Field)? DescribeMeasure(
        QueryMeasure? measure,
        string where,
        string node,
        Population? asked,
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

        // A measure counts among the members that meet its filter, which is about one member of the node's entity.
        var isFiltered = measure.Filter is null
            || CheckCondition(asked, measure.Filter, $"{where}.filter", node, $"The filter of a measure of node '{node}'");

        var attribute = measure.Attribute is null ? null : asked.FindAttribute(measure.Attribute);
        if (attribute is null)
        {
            Fail(
                QueryErrorCode.UnknownAttribute, $"{where}.attribute", node,
                $"Node '{node}' asks for attribute '{measure.Attribute}', which {asked.Reference.InWords} does not have." +
                (measure.Attribute is not null && asked.FindSegment(measure.Attribute) is not null
                    ? " It has a segment of that ID, which is asked for among the segments."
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

        if (attribute is null || over is null || !isFiltered)
        {
            return null;
        }

        return (
            new()
            {
                Attribute = attribute.Id,
                Scope = measure.Scope,
                Filter = measure.Filter,
                DeclaredBy = asked.Reference,
                IsWorkedOut = attribute.Expression is not null,
                Members = over,
            },
            attribute);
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

    /// <summary>Checks that an expression is true or false for each entity of a population, and tells whether it is.</summary>
    private bool CheckCondition(Population about, Expression condition, string where, string? node, string what)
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
