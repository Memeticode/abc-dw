using System.Text;

namespace AbcDw.Semantic;

/// <summary>Writes a plan as text, the same every time: every node with what it reads, which rows count for each value, and what a row is told by.</summary>
/// <remarks>
/// A condition is written as it is found in the data, with the parameter that holds each value
/// it states. What a plan tells one condition from another by is the condition as it was
/// written, value and all: that is for comparing, and is never written here.
/// </remarks>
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
        PlannedMeasure measure => $"{measure.Aggregate}({(measure.Argument is { } argument ? Said(argument) : "")})",
        _ => "?",
    };

    /// <summary>The measures an expression is made of, each once, in the order it names them.</summary>
    private static List<PlannedMeasure> MeasuresIn(PlannedExpression expression)
    {
        var found = new List<PlannedMeasure>();
        void Walk(PlannedExpression piece)
        {
            switch (piece)
            {
                case PlannedMeasure measure when !found.Contains(measure):
                    found.Add(measure);
                    break;
                case PlannedFunction function:
                    foreach (var argument in function.Arguments)
                    {
                        Walk(argument);
                    }

                    break;
            }
        }

        Walk(expression);
        return found;
    }

    /// <summary>The attribute a measure or a piece of one is of, as a plan says it, or that an expression makes it of the members itself.</summary>
    private static string OfAttribute(string? attribute, PopulationRef declaredBy, bool isPart) =>
        attribute is null
            ? $"which an expression makes of entities of {declaredBy.InWords}"
            : $"{(isPart ? "a piece of" : "which is")} attribute '{attribute}' of {declaredBy.InWords}";

    /// <summary>One thing the members a row leads to come to, with the conditions those it is made of meet, each as it is found in the data.</summary>
    private static string Said(PlannedRelatedMeasure measure) =>
        $"{measure.Aggregate}({(measure.Argument is { } argument ? Said(argument) : "")})"
        + (measure.Conditions.Count == 0 ? "" : $" where {string.Join(" and ", measure.Conditions.Select(each => Said(each.Condition)))}");

    /// <summary>One condition members meet: where it comes from, by the ID of what states it where it has one, and the condition as it is found in the data.</summary>
    private static string Said(PlannedPredicate predicate) =>
        $"{predicate.Origin switch
        {
            PredicateOrigin.Restriction => $"meets restriction {predicate.Reference}",
            PredicateOrigin.Filter => $"meets filter {predicate.Reference}",
            PredicateOrigin.PathFilter => $"meets path filter {predicate.Reference}",
            PredicateOrigin.PathMatch => $"leads to at least one member through {predicate.Reference}, as the path filters leave them",
            PredicateOrigin.NodeFilter => $"meets the filter of node {predicate.Reference}",
            PredicateOrigin.Taken => predicate.DeclaredBy is { } by ? $"is taken by {by}" : "is taken by an expression",
            _ => "meets the filter of the measure",
        }}: {Said(predicate.Condition)}";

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
            Line(indent, "counts each entity once when");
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
                // The members are those of the row itself, or of an entity the row leads to, which is joined for them.
                var isOfTheRow = related.Owner.Alias == source.Alias;
                Line(indent, $"works out for each row, from the members it leads to through {related.Through}, as {related.Alias}");

                // Which path filters of the context narrow these members, each with the fields it is followed by: the
                // same field is read once for each set of them.
                foreach (var filter in related.NarrowedAlong)
                {
                    Line(indent + 1, $"narrowed along path filter {filter.Id}, which is followed through {string.Join(" > ", filter.Through)}");
                }

                Reads(indent + 1, related.Source);
                WorksOut(indent + 2, related.Source);
                CountsOnce(indent + 1, related.KeyChecks);
                Line(indent + 1, "members");
                Line(indent + 2, $"leads back to {(isOfTheRow ? "the row" : "the entity the row leads to")} by {related.Relation}: " +
                                 $"{Said(related.Back)} is {Said(related.Owner)}");
                foreach (var condition in related.Conditions)
                {
                    Line(indent + 2, Said(condition));
                }

                Line(indent + 1, related.Measures.Count == 0 ? "gives nothing that is read: it is found for the path filters that go through it" : "gives");

                // What an expression takes some of the members by is written with the one thing it counts for.
                foreach (var measure in related.Measures)
                {
                    Line(indent + 2, $"{Said(measure)} {measure.Kind}, {OfAttribute(measure.Attribute, measure.DeclaredBy, measure.IsPart)}: " +
                                     (measure.IsNullable
                                         ? "nothing for a row that leads to no member, or to none that has a value"
                                         : isOfTheRow
                                             ? "zero for a row that leads to no member"
                                             : "zero where the entity leads to no member, and nothing for a row that leads to no such entity"));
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
            switch (output.Value)
            {
                case PlannedMeasure measure:
                    Line(2, $"{output.Id}: {kind} =");
                    Write(text, measure, depth + 3);
                    break;

                case PlannedFunction { Function: "divide", Arguments: [PlannedMeasure divided, PlannedMeasure by] }:
                    Line(2, $"{output.Id}: {kind} = the first divided by the second, and nothing where the second is nothing or zero");
                    Write(text, divided, depth + 3);
                    Write(text, by, depth + 3);
                    break;

                // Several measures calculated with: the expression as it is written, and then each measure with its own rows.
                case var value when MeasuresIn(value) is { Count: > 0 } pieces:
                    Line(2, $"{output.Id}: {kind} = {Said(value)}, from what is worked out first, each over its own rows:");
                    foreach (var piece in pieces)
                    {
                        Write(text, piece, depth + 3);
                    }

                    break;

                case var value:
                    Line(2, $"{output.Id}: {kind} = {Said(value)}");
                    if (output.Shown is { } shown)
                    {
                        Line(3, $"shown as its {output.ShownField} = {Said(shown)}");
                    }
                    else if (output.NotShown is { } why)
                    {
                        Line(3, $"shown as its key, since its {output.ShownField} is not read: {why}");
                    }

                    break;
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
            .Append($"{Said(measure)} {measure.Kind}, ")
            .Append(measure.Subset is { } subset
                ? $"which counts subset '{subset}' of {measure.DeclaredBy.InWords}, "
                : $"{OfAttribute(measure.Attribute, measure.DeclaredBy, measure.IsPart)}, ")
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
            Line(Said(predicate));
        }

        foreach (var row in members.Rows)
        {
            Line($"is within the row of {row.Node}: " +
                 string.Join(", ", row.Values.Select(value => $"{value.Component} = {Said(value.Expression)} is :{value.Parameter}, or both are nothing")));
        }
    }

    private static string Parameters(IReadOnlyList<string> parameters) => string.Join(", ", parameters.Select(parameter => $":{parameter}"));
}
