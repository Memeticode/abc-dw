namespace AbcDw.Semantic;

/// <summary>
/// Turns one node of a plan into one read of the database: the relation and what is joined to
/// it, the condition every row meets, what a row returns, shown or not, the order, and the
/// keys that are made sure of with the rows.
/// </summary>
/// <remarks>
/// Every decision about which rows count is the plan's, and is taken as it stands: each
/// condition of the node's members goes into the read, whatever it comes from, and none is
/// left out. What is written here names relations, columns, and values, and nothing of the
/// semantic layer: no engine learns what a population or a node is.
/// </remarks>
internal sealed class QueryCompiler(QueryPlan plan, BindingCatalog catalog)
{
    /// <summary>The read of a node, with where in its answer each thing the page needs is found.</summary>
    /// <param name="Query">The read.</param>
    /// <param name="Shown">For each output of the node, in order: its ID, the place of its value in a row of the answer, and its kind.</param>
    /// <param name="Identity">For each part of a row's identity: its name, the place of its value, and its kind. A part that is not shown has a place after the outputs.</param>
    /// <param name="Checks">The keys the read makes sure of, in the order the read has them.</param>
    public sealed record Compiled(
        ReadQuery Query,
        IReadOnlyList<(string Id, int Place, ValueKind Kind)> Shown,
        IReadOnlyList<(string Component, int Place, ValueKind Kind)> Identity,
        IReadOnlyList<PlannedKeyCheck> Checks);

    /// <summary>The alias a key check reads its relation under, which is no alias of a node.</summary>
    private const string CheckAlias = "k";

    /// <exception cref="NotSupportedException">The node asks for something that is not read yet. The message says what.</exception>
    public Compiled Compile(PlannedNode node, long offset, int limit)
    {
        // A row for each member, or a row for each combination of the values of the node's
        // segments, which is one row for all members where the node has no segment.
        var isGrouped = node.Kind != QueryNodeKind.Members;

        if (node.Ancestors.Count > 0 || node.Members.Start is not null || node.Members.Rows.Count > 0)
        {
            throw new NotSupportedException(
                $"Node '{node.Id}' is read under a row of another node. Opening a row is not read yet: only the root of a query is.");
        }

        var relations = node.Source.Joins.ToDictionary(join => join.Alias, join => join.Relation, StringComparer.Ordinal);
        relations[node.Source.Alias] = node.Source.Relation;
        var values = new Dictionary<string, SqlReadValue>(StringComparer.Ordinal);

        // A column as the catalog has it, which is where it says a column is of a fixed width.
        SqlReadColumn Column(string alias, SqlObjectName relation, SqlColumnName column)
        {
            var found = catalog.Find(relation)!.Columns.First(each => each.Name == column.Name);
            return new(alias, column, found.DataKind, found.IsFixedWidth);
        }

        SqlReadExpression Said(PlannedExpression expression)
        {
            switch (expression)
            {
                case PlannedColumn column:
                    return Column(column.Alias, relations[column.Alias], column.Column);

                case PlannedConstant constant:
                    // The same value stated in two places is sent once, so that what is asked
                    // for twice, as a count and the same count in a share, reads as the same thing.
                    var stated = plan.Constants.First(each => each.Parameter == constant.Parameter);
                    var first = plan.Constants.First(each => each.Kind == stated.Kind && each.Text == stated.Text);
                    values[first.Parameter] = new(first.Parameter, DataKindOf(first.Kind), ValueText.Parse(first.Kind, first.Text));
                    return new SqlReadParameter(first.Parameter, DataKindOf(first.Kind));

                case PlannedFunction { Function: "and" or "or" or "not" } combined:
                    return new SqlReadLogic(
                        combined.Function switch
                        {
                            "and" => SqlReadLogicOperator.And,
                            "or" => SqlReadLogicOperator.Or,
                            _ => SqlReadLogicOperator.Not,
                        },
                        combined.Arguments.Select(Said).ToArray());

                case PlannedFunction { Arguments: [var left, var right] } compared when Comparisons.TryGetValue(compared.Function, out var how):
                    return new SqlReadComparison(how, Said(left), Said(right));

                case PlannedFunction function:
                    throw new NotSupportedException($"Function '{function.Function}' is not read yet.");

                default:
                    throw new NotSupportedException("An expression of the plan is of a kind that is not read yet.");
            }
        }

        // The joins a set of expressions needs: those the expressions name, and those on the way to them.
        IReadOnlyList<SqlReadJoin> JoinsFor(IEnumerable<PlannedExpression> used)
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            void Walk(PlannedExpression expression)
            {
                switch (expression)
                {
                    case PlannedColumn column:
                        named.Add(column.Alias);
                        break;
                    case PlannedFunction function:
                        foreach (var argument in function.Arguments)
                        {
                            Walk(argument);
                        }

                        break;
                }
            }

            foreach (var expression in used)
            {
                Walk(expression);
            }

            for (var grown = true; grown;)
            {
                grown = node.Source.Joins.Any(join => named.Contains(join.Alias) && named.Add(join.FromAlias));
            }

            return node.Source.Joins
                .Where(join => named.Contains(join.Alias))
                .Select(join => new SqlReadJoin(
                    new(join.Relation, join.Alias),
                    new SqlReadComparison(
                        SqlReadComparisonOperator.Equal,
                        Column(join.Alias, join.Relation, join.KeyColumn),
                        Column(join.FromAlias, relations[join.FromAlias], join.FromColumn))))
                .ToArray();
        }

        static SqlReadExpression? All(IReadOnlyList<SqlReadExpression> conditions) => conditions.Count switch
        {
            0 => null,
            1 => conditions[0],
            _ => new SqlReadLogic(SqlReadLogicOperator.And, conditions),
        };

        SqlReadAggregate Aggregated(PlannedOutput output, PlannedMeasure measure, SqlReadExpression? when) => measure.Aggregate switch
        {
            "count" => new(SqlReadAggregateFunction.Count, null, when),
            "sum" => new(SqlReadAggregateFunction.Sum, Said(measure.Argument!), when),
            "average" => new(SqlReadAggregateFunction.Average, Said(measure.Argument!), when),
            "minimum" => new(SqlReadAggregateFunction.Minimum, Said(measure.Argument!), when),
            "maximum" => new(SqlReadAggregateFunction.Maximum, Said(measure.Argument!), when),
            _ => throw new NotSupportedException(
                $"Output '{output.Id}' of node '{node.Id}' is worked out by '{measure.Aggregate}', which is not read yet."),
        };

        // The measures that are worked out once for all rows, each with the rows that count for
        // it. Those that count the same rows are read together: the rows are one thing, made
        // here once, with the joins everything worked out from them needs.
        static string MembersOf(PlannedMeasure measure) =>
            string.Join("\n", measure.Members.Predicates.Select(predicate => $"{predicate.Origin} {predicate.Reference}"));
        var overAll = node.Outputs
            .SelectMany(output => output.Divide ?? (output.Measure is { } one ? [one] : []))
            .Where(measure => !measure.IsPerRow && measure.Members.Start is null && measure.Members.Rows.Count == 0)
            .GroupBy(MembersOf)
            .ToDictionary(
                same => same.Key,
                same =>
                {
                    var conditions = same.First().Members.Predicates.Select(predicate => predicate.Condition).ToArray();
                    return new SqlReadRows(
                        new(node.Source.Relation, node.Source.Alias),
                        JoinsFor(conditions.Concat(same.Select(measure => measure.Argument).OfType<PlannedExpression>())),
                        All(conditions.Select(Said).ToArray()));
                },
                StringComparer.Ordinal);

        // A measure of the row itself is one aggregate over the rows of a group. The rows that
        // count for it are the plan's: those of the node, which the read is narrowed to, and
        // whatever more the measure asks, such as a named population, which is the condition
        // of the aggregate. A measure over all rows is an aggregate over rows of its own,
        // every condition of which the plan states: nothing is taken from the rows of the node.
        var ofTheNode = node.Members.Predicates.Select(predicate => (predicate.Origin, predicate.Reference)).ToHashSet();
        SqlReadExpression Measured(PlannedOutput output, PlannedMeasure measure)
        {
            if (measure.Members.Start is not null || measure.Members.Rows.Count > 0)
            {
                throw new NotSupportedException(
                    $"Output '{output.Id}' of node '{node.Id}' is worked out within a row above. Such a measure is not read yet.");
            }

            if (!measure.IsPerRow)
            {
                return new SqlReadOnce(overAll[MembersOf(measure)], Aggregated(output, measure, null));
            }

            var asked = measure.Members.Predicates.Select(predicate => (predicate.Origin, predicate.Reference)).ToHashSet();
            if (!ofTheNode.IsSubsetOf(asked))
            {
                // A measure of the row itself counts among the row's members. One that left a condition of the node out would not.
                throw new NotSupportedException(
                    $"Output '{output.Id}' of node '{node.Id}' counts rows the node itself does not have. Such a measure is not read yet.");
            }

            var more = measure.Members.Predicates
                .Where(predicate => !ofTheNode.Contains((predicate.Origin, predicate.Reference)))
                .Select(predicate => Said(predicate.Condition))
                .ToArray();
            return Aggregated(output, measure, All(more));
        }

        // What a row shows comes first, in the order of the outputs. What tells a row apart
        // and is not shown follows, so that it is read and is no column of the page.
        var outputs = new List<SqlReadExpression>();
        var shown = new List<(string Id, int Place, ValueKind Kind)>();
        foreach (var output in node.Outputs)
        {
            SqlReadExpression read;
            if (output.Value is PlannedColumn && output.Kind != ValueKind.JSON)
            {
                read = Said(output.Value);
            }
            else if (isGrouped && output.Measure is { } measure)
            {
                read = Measured(output, measure);
            }
            else if (isGrouped && output.Divide is [var divided, var by])
            {
                read = new SqlReadDivision(Measured(output, divided), Measured(output, by));
            }
            else
            {
                throw new NotSupportedException(
                    $"Output '{output.Id}' of node '{node.Id}' is worked out by an expression of its own, or holds JSON. Such an output " +
                    "is not read yet: a plain field, a measure, and a division of two measures are.");
            }

            shown.Add((output.Id, outputs.Count, output.Kind));
            outputs.Add(read);
        }

        if (isGrouped && node.Identity.Any(part => part.Expression is not PlannedColumn))
        {
            throw new NotSupportedException(
                $"A segment of node '{node.Id}' is worked out by an expression of its own. Such a segment is not read yet: one that is a field is.");
        }

        var identity = new List<(string Component, int Place, ValueKind Kind)>();
        foreach (var part in node.Identity)
        {
            if (part.Output is { } id)
            {
                identity.Add((part.Component, shown.First(each => each.Id == id).Place, part.Expression.Kind));
                continue;
            }

            identity.Add((part.Component, outputs.Count, part.Expression.Kind));
            outputs.Add(Said(part.Expression));
        }

        var order = node.Sorts
            .Select(sort => new SqlReadOrder(
                sort.Output is { } output
                    ? shown.First(each => each.Id == output).Place
                    : identity.First(each => each.Component == sort.Identity).Place,
                sort.Direction == QuerySortDirection.Descending))
            .ToArray();

        // Every condition of the members, whatever states it: the population, the application, the person, the node.
        var conditions = node.Members.Predicates.Select(predicate => Said(predicate.Condition)).ToArray();

        // What the read itself is worked out from, which says the joins it needs: what a row
        // shows and is told by, its conditions, and the measures of the row itself.
        var ofTheRead = node.Members.Predicates.Select(predicate => predicate.Condition)
            .Concat(node.Identity.Select(part => part.Expression))
            .Concat(node.Outputs.Select(output => output.Value).OfType<PlannedExpression>())
            .Concat(node.Outputs
                .SelectMany(output => output.Divide ?? (output.Measure is { } one ? [one] : []))
                .Where(measure => measure.IsPerRow)
                .SelectMany(measure => measure.Members.Predicates.Select(predicate => predicate.Condition).Append(measure.Argument))
                .OfType<PlannedExpression>());
        var checks = node.KeyChecks.Where(check => check.Proof == KeyProof.CheckedAtExecution).ToArray();
        return new(
            new ReadQuery
            {
                Read = new()
                {
                    From = new(node.Source.Relation, node.Source.Alias),
                    Joins = JoinsFor(ofTheRead),
                    Where = All(conditions),
                    GroupBy = isGrouped ? node.Identity.Select(part => Said(part.Expression)).ToArray() : null,
                    Outputs = outputs,
                    OrderBy = order,
                },
                KeyChecks = checks
                    .Select(check => new SqlKeyCheck(
                        new(check.Relation, CheckAlias),
                        check.Columns.Select(column => Column(CheckAlias, check.Relation, column)).ToArray()))
                    .ToArray(),
                Values = values.Values.OrderBy(value => value.Name, StringComparer.Ordinal).ToArray(),
                Offset = offset,
                Limit = limit,
                RunAs = AbcDwRoles.ConsumerReads,
            },
            shown,
            identity,
            checks);
    }

    private static readonly Dictionary<string, SqlReadComparisonOperator> Comparisons = new(StringComparer.Ordinal)
    {
        ["equals"] = SqlReadComparisonOperator.Equal,
        ["not-equals"] = SqlReadComparisonOperator.NotEqual,
        ["less-than"] = SqlReadComparisonOperator.LessThan,
        ["less-than-or-equals"] = SqlReadComparisonOperator.LessThanOrEqual,
        ["greater-than"] = SqlReadComparisonOperator.GreaterThan,
        ["greater-than-or-equals"] = SqlReadComparisonOperator.GreaterThanOrEqual,
    };

    /// <summary>The kind of data a stated value is sent as, which is what <see cref="ValueText.Parse"/> gives for its kind.</summary>
    private static SqlDataKind DataKindOf(ValueKind kind) => kind switch
    {
        ValueKind.Text => SqlDataKind.String,
        ValueKind.Integer => SqlDataKind.Int64,
        ValueKind.Number => SqlDataKind.Decimal,
        ValueKind.Boolean => SqlDataKind.Boolean,
        ValueKind.Date => SqlDataKind.Date,
        ValueKind.DateTime => SqlDataKind.DateTime,
        _ => throw new NotSupportedException($"A value of kind {kind} is not read yet."),
    };

    /// <summary>
    /// A value as a page gives it for its kind: an integer as a <see cref="long"/> whatever
    /// the width of its column, and a number as a <see cref="decimal"/> where its column is
    /// exact and as a <see cref="double"/> where it is not, so that an exact value stays exact.
    /// </summary>
    public static object? AsKind(object? value, ValueKind kind) => (value, kind) switch
    {
        (null, _) => null,
        (_, ValueKind.Integer) => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
        (float or double, ValueKind.Number) => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
        (_, ValueKind.Number) => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture),
        _ => value,
    };
}
