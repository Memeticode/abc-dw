using System.Text;

namespace AbcDw.Semantic;

/// <summary>Writes a plan as text, the same every time: every node with what it reads, which rows count for each value, and what a row is told by.</summary>
internal static class QueryPlanText
{
    public static string Write(QueryPlan plan)
    {
        var text = new StringBuilder();
        Write(text, plan.Root, 0);
        text.Append("made from\n");
        foreach (var dependency in plan.Dependencies)
        {
            text.Append($"  {dependency.Kind} {dependency.Id}: {dependency.Signature}\n");
        }

        text.Append("parameters of stated values\n");
        foreach (var constant in plan.Constants)
        {
            text.Append($"  :{constant.Parameter} {constant.Kind}\n");
        }

        return text.ToString();
    }

    private static string Named(SqlObjectName relation) => $"{relation.Schema}.{relation.Name}";

    private static string Columns(IEnumerable<SqlColumnName> columns) => string.Join(", ", columns.Select(column => column.Name));

    private static string Proof(KeyProof proof) => proof switch
    {
        KeyProof.EnforcedByDatabase => "the database holds it to one row for each",
        _ => "to be checked as the node is read",
    };

    private static string Said(PlannedExpression expression) => expression switch
    {
        PlannedColumn column => $"{column.Alias}.{column.Column.Name}",
        PlannedConstant constant => $":{constant.Parameter}",
        PlannedFunction function => $"{function.Function}({string.Join(", ", function.Arguments.Select(Said))})",
        PlannedRank rank =>
            $"{rank.Function}({Said(rank.Value)}{(rank.Function is "ntile" ? $", {rank.Groups}" : "")}) among the members of {rank.Node}",
        PlannedRelatedValue related => $"{Said(related.Measure)} of {related.Input}",
        _ => "?",
    };

    private static string Said(PlannedRelatedMeasure measure) =>
        $"{measure.Aggregate}({(measure.Argument is { } argument ? Said(argument) : "")})";

    private static string Kind(ValueKind kind, string? entity, bool isNullable) =>
        (entity is null ? kind.ToString() : $"entity '{entity}' by {kind}") + (isNullable ? ", may be empty" : "");

    private static void Write(StringBuilder text, PlannedNode node, int depth)
    {
        var pad = new string(' ', depth * 2);
        void Line(int indent, string line) => text.Append(pad).Append(new string(' ', indent * 2)).Append(line).Append('\n');

        // A relation as it is read, with its key and what is joined to it.
        void Reads(int indent, PlannedSource source)
        {
            Line(indent, $"reads entity '{source.Entity}' from {Named(source.Relation)} as {source.Alias} ({Columns(source.Columns)})");
            Line(indent + 1, $"key: {string.Join(", ", source.Key.Select(key => $"{key.Field} = {source.Alias}.{key.Column.Name} {key.Kind}"))}");
            foreach (var join in source.Joins)
            {
                Line(indent + 1, $"joins entity '{join.Entity}' by way of {string.Join('.', join.Path)} from {Named(join.Relation)} as {join.Alias}, where " +
                                 $"{join.FromAlias}.{join.FromColumn.Name} = {join.Alias}.{join.KeyColumn.Name}; a row with none keeps its place ({Columns(join.Columns)})");
            }
        }

        void CountsOnce(int indent, IReadOnlyList<PlannedKeyCheck> checks)
        {
            Line(indent, "counts each thing once when");
            foreach (var check in checks)
            {
                Line(indent + 1, $"{Named(check.Relation)} has one row for each ({Columns(check.Columns)}) and none empty: {Proof(check.Proof)}");
            }
        }

        Line(0, $"node {node.Id}: {(node.Kind is QueryNodeKind.Members ? "a row for each member" : node.Identity.Count > 0 ? "a row for each combination of segment values" : "one row")}, at {node.Path}");
        Reads(1, node.Source);

        // What a population says of the members each row of a source leads to: where they are read, what sets them
        // against the row, which of them count, and what is worked out from them. The members are a source of their
        // own, so what is worked out for each of them from the members it leads to is said the same way, one level in.
        void WorksOut(int indent, PlannedSource source)
        {
            foreach (var related in source.Related)
            {
                Line(indent, $"works out for each row, from the members it leads to through {related.Through}, as {related.Alias}");
                Reads(indent + 1, related.Source);
                WorksOut(indent + 2, related.Source);
                CountsOnce(indent + 1, related.KeyChecks);
                Line(indent + 1, "members");
                Line(indent + 2, $"leads back to the row by {related.Relation}: {Said(related.Back)} is {Said(related.Owner)}");
                if (related.Predicates.Count == 0)
                {
                    Line(indent + 2, $"is of population {related.Population}, which has no condition");
                }

                foreach (var predicate in related.Predicates)
                {
                    Line(indent + 2, $"is of population {predicate.Reference}: {Said(predicate.Condition)}");
                }

                Line(indent + 1, "gives");
                foreach (var measure in related.Measures)
                {
                    Line(indent + 2, $"{Said(measure)} {measure.Kind}, which is attribute '{measure.Attribute}' of {measure.DeclaredBy.InWords}: " +
                                     (measure.IsNullable
                                         ? "nothing for a row that leads to no member, or to none that has a value"
                                         : "zero for a row that leads to no member"));
                }
            }
        }

        WorksOut(2, node.Source);
        CountsOnce(1, node.KeyChecks);

        Line(1, "members");
        Write(text, node.Members, depth + 2);

        Line(1, "a row is told by");
        if (node.Identity.Count == 0)
        {
            Line(2, "nothing: there is one");
        }

        foreach (var part in node.Identity)
        {
            Line(2, $"{part.Component} = {Said(part.Expression)}, {Kind(part.Expression.Kind, part.Expression.Entity, part.IsNullable)}, " +
                    $"as :{part.Parameter} below" + (part.Output is null ? ", not shown" : $", shown as {part.Output}"));
        }

        Line(1, "outputs");
        foreach (var output in node.Outputs)
        {
            var kind = Kind(output.Kind, output.Entity, output.IsNullable);
            if (output.Value is { } value)
            {
                Line(2, $"{output.Id}: {kind} = {Said(value)}");
                if (output.Shown is { } shown)
                {
                    Line(3, $"shown as its {output.ShownField} = {Said(shown)}");
                }
                else if (output.NotShown is { } why)
                {
                    Line(3, $"shown as its key, since its {output.ShownField} is not read: {why}");
                }
            }
            else if (output.Measure is { } measure)
            {
                Line(2, $"{output.Id}: {kind} =");
                Write(text, measure, depth + 3);
            }
            else
            {
                Line(2, $"{output.Id}: {kind} = the first divided by the second, and nothing where the second is nothing or zero");
                foreach (var part in output.Divide!)
                {
                    Write(text, part, depth + 3);
                }
            }
        }

        Line(1, "ordered by");
        foreach (var sort in node.Sorts)
        {
            Line(2, $"{sort.Output ?? $"{sort.Identity}, which is not shown"} {(sort.Direction is QuerySortDirection.Ascending ? "ascending" : "descending")}, nothing last" +
                    (sort.IsTieBreaker ? ", to keep one order" : ""));
        }

        Line(1, "is read within");
        if (node.Ancestors.Count == 0)
        {
            Line(2, "no row: it is the root");
        }

        foreach (var ancestor in node.Ancestors)
        {
            Line(2, ancestor.Identity.Count == 0
                ? $"the one row of {ancestor.Node}"
                : $"a row of {ancestor.Node}: {string.Join(", ", ancestor.Identity.Select(part => $":{part.Parameter} {Kind(part.Kind, null, part.IsNullable)}"))}");
        }

        foreach (var child in node.Children)
        {
            Line(1, child.Scope is QueryChildScope.Related ? $"each row opens, through {child.Through}, into" : "each row opens, for its members, into");
            Write(text, child.Node, depth + 2);
        }
    }

    private static void Write(StringBuilder text, PlannedMeasure measure, int depth)
    {
        var pad = new string(' ', depth * 2);
        text.Append(pad)
            .Append($"{measure.Aggregate}({(measure.Argument is { } argument ? Said(argument) : "")}) {measure.Kind}, which is attribute '{measure.Attribute}' of {measure.DeclaredBy.InWords}, ")
            .Append(measure.Scope switch
            {
                QueryMeasureScope.Current => "over the row itself",
                QueryMeasureScope.Parent => "over the row above",
                _ => "over all rows",
            })
            .Append(measure.IsPerRow ? ": once for each row of the node, over" : ": once for all rows of the node, over")
            .Append('\n');
        Write(text, measure.Members, depth + 1);
    }

    private static void Write(StringBuilder text, PlannedMembership members, int depth)
    {
        var pad = new string(' ', depth * 2);
        void Line(string line) => text.Append(pad).Append(line).Append('\n');

        if (members.Start is { } start)
        {
            Line(start.IsToMany
                ? $"starts from what the row of {start.Node} leads to through {start.Through}: {Said(start.Column)} is {Parameters(start.Parameters)}"
                : $"starts from what the row of {start.Node} leads to through {start.Through}: {Said(start.Column)} is what " +
                  $"{Named(start.ParentRelation!.Value)}.{start.ParentColumn!.Value.Name} holds where ({Columns(start.ParentKeyColumns)}) is {Parameters(start.Parameters)}");
        }
        else
        {
            Line("starts from every row of the source");
        }

        foreach (var predicate in members.Predicates)
        {
            Line($"{predicate.Origin switch
            {
                PredicateOrigin.Population => "is of population",
                PredicateOrigin.Restriction => "meets restriction",
                PredicateOrigin.Filter => "meets filter",
                _ => "meets the filter of node",
            }} {predicate.Reference}: {Said(predicate.Condition)}");
        }

        foreach (var row in members.Rows)
        {
            Line($"is within the row of {row.Node}: " +
                 string.Join(", ", row.Values.Select(value => $"{value.Component} = {Said(value.Expression)} is :{value.Parameter}, or both are nothing")));
        }
    }

    private static string Parameters(IReadOnlyList<string> parameters) => string.Join(", ", parameters.Select(parameter => $":{parameter}"));
}
