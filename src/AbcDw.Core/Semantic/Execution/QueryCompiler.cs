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
        if (node.Kind != QueryNodeKind.Members)
        {
            throw new NotSupportedException(
                $"Node '{node.Id}' has a row for each combination of segment values. Such rows are not read yet: only the members of a node are.");
        }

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
                    var stated = plan.Constants.First(each => each.Parameter == constant.Parameter);
                    values[stated.Parameter] = new(stated.Parameter, DataKindOf(stated.Kind), ValueText.Parse(stated.Kind, stated.Text));
                    return new SqlReadParameter(stated.Parameter, DataKindOf(stated.Kind));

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

        // What a row shows comes first, in the order of the outputs. What tells a row apart
        // and is not shown follows, so that it is read and is no column of the page.
        var outputs = new List<SqlReadExpression>();
        var shown = new List<(string Id, int Place, ValueKind Kind)>();
        foreach (var output in node.Outputs)
        {
            if (output.Value is not PlannedColumn || output.Kind == ValueKind.JSON)
            {
                throw new NotSupportedException(
                    $"Output '{output.Id}' of node '{node.Id}' is not a plain field of a member, or holds JSON. Such an output is not read yet.");
            }

            shown.Add((output.Id, outputs.Count, output.Kind));
            outputs.Add(Said(output.Value));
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
        var checks = node.KeyChecks.Where(check => check.Proof == KeyProof.CheckedAtExecution).ToArray();
        return new(
            new ReadQuery
            {
                Read = new()
                {
                    From = new(node.Source.Relation, node.Source.Alias),
                    Joins = node.Source.Joins
                        .Select(join => new SqlReadJoin(
                            new(join.Relation, join.Alias),
                            new SqlReadComparison(
                                SqlReadComparisonOperator.Equal,
                                Column(join.Alias, join.Relation, join.KeyColumn),
                                Column(join.FromAlias, relations[join.FromAlias], join.FromColumn))))
                        .ToArray(),
                    Where = conditions.Length switch
                    {
                        0 => null,
                        1 => conditions[0],
                        _ => new SqlReadLogic(SqlReadLogicOperator.And, conditions),
                    },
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
