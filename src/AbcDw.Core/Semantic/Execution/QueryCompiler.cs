using System.Globalization;

namespace AbcDw.Semantic;

/// <summary>
/// Turns one node of a plan into one read of the database: the relation and what is joined to
/// it, what is worked out for a row from the members it leads to, the condition every row
/// meets, what a row returns, shown or not, the order, the keys that are made sure of with
/// the rows, and the rows above that have to be there.
/// </summary>
/// <remarks>
/// <para>
/// Every decision about which rows count is the plan's, and is taken as it stands: each
/// condition of a membership goes into the read, whatever it comes from, and none is left
/// out. What is written here names relations, columns, and values, and nothing of the
/// semantic layer: no engine learns what a population or a node is.
/// </para>
/// <para>
/// What a path filter of the context leaves of the members a row leads to is asked where
/// those members are read, before anything is made of them. Where members need one of them
/// left, the read of them is joined so that a row without one is left out: the groups hold a
/// row exactly for what has one, so nothing is counted and nothing compared.
/// </para>
/// <para>
/// A node below the root is read under rows above it, whose identities the request gives.
/// Knowing such an identity gives no leave to read under it. The read requires the row above
/// to be a row of its node for whoever asks, under every condition that node's members meet,
/// the application's restrictions among them, and gives no row where it is not.
/// </para>
/// </remarks>
internal sealed class QueryCompiler(QueryPlan plan, BindingCatalog catalog)
{
    /// <summary>The read of a node, with where in its answer each thing the page needs is found.</summary>
    /// <param name="Query">The read.</param>
    /// <param name="Shown">For each output of the node, in order: its ID, the place of its value in a row of the answer, and its kind.</param>
    /// <param name="Identity">For each part of a row's identity: its name, the place of its value, and its kind. A part that is not shown has a place after the outputs.</param>
    /// <param name="Checks">The keys the read makes sure of, in the order the read has them.</param>
    /// <param name="Above">The IDs of the nodes whose row above the read requires to be there, in the order the read has them.</param>
    /// <param name="Represented">For each output that holds an entity something stands for: its ID, the place of what stands for it, and its kind. Its place is after the outputs and the identity.</param>
    public sealed record Compiled(
        ReadQuery Query,
        IReadOnlyList<(string Id, int Place, ValueKind Kind)> Shown,
        IReadOnlyList<(string Component, int Place, ValueKind Kind)> Identity,
        IReadOnlyList<PlannedKeyCheck> Checks,
        IReadOnlyList<string> Above,
        IReadOnlyList<(string Id, int Place, ValueKind Kind)> Represented);

    private QueryPlan Plan => plan;

    /// <summary>The alias a key check reads its relation under, which is no alias of a node.</summary>
    private const string CheckAlias = "k";

    /// <summary>The alias the relation of a row above is read under where what it leads to is looked up in it.</summary>
    private const string StartAlias = "s";

    /// <summary>The values the read sends, by name: those the plan states, and those of the rows above.</summary>
    private readonly Dictionary<string, SqlReadValue> _values = new(StringComparer.Ordinal);

    /// <summary>The value of each part of the identity of each row above, by the name of its parameter.</summary>
    private readonly Dictionary<string, (ValueKind Kind, object? Value)> _above = new(StringComparer.Ordinal);

    /// <summary>
    /// The keys of the members that rows lead to, wherever the read works something out from
    /// such members: in its own rows, in rows a value is worked out once from, and in the rows
    /// above that have to be there. Each is made sure of with the rows, like a key of the node.
    /// </summary>
    private readonly List<PlannedKeyCheck> _relatedChecks = [];

    /// <param name="node">The node to read.</param>
    /// <param name="ancestors">The rows it is read under, from the root down, as the request gives them. They are the rows the node is under: one for each, with every part of its identity.</param>
    /// <param name="offset">How many rows to skip.</param>
    /// <param name="limit">The most rows to return.</param>
    /// <param name="countsRows">Whether the read also says how many rows the node has in all under the rows above.</param>
    /// <exception cref="NotSupportedException">The node asks for something that is not read yet. The message says what.</exception>
    public Compiled Compile(PlannedNode node, IReadOnlyList<QueryRowKey> ancestors, long offset, int limit, bool countsRows = false)
    {
        foreach (var (planned, given) in node.Ancestors.Zip(ancestors))
        {
            foreach (var part in planned.Identity)
            {
                _above[part.Parameter] = (part.Kind, given.Identity[part.Component]);
            }
        }

        // A row for each member, or a row for each combination of the values of the node's
        // segments, which is one row for all members where the node has no segment.
        var isGrouped = node.Kind != QueryNodeKind.Members;
        var source = new Source(this, node);

        // The measures that are worked out once for all rows, each with the rows that count for
        // it. Those that count the same rows are read together: the rows are one thing, made
        // here once, with the joins everything worked out from them needs.
        // What an expression takes some of the members by, as a where or a subset does, is the condition of the one
        // aggregate that is made of them: the rows are read once for every total over the same members, whichever of
        // them each total counts. A condition that every one of those totals takes is asked of the rows instead, once.
        var measures = node.Outputs.SelectMany(output => MeasuresIn(output.Value)).ToArray();
        var overAll = measures
            .Where(measure => !measure.IsPerRow)
            .GroupBy(measure => MembersOf(BeforeTaken(measure.Members)))
            .ToDictionary(
                same => same.Key,
                same =>
                {
                    var byAll = TakenByAll(same.Select(measure => TakenOf(measure.Members)));
                    return (
                        ByAll: byAll,
                        Rows: source.Rows(
                            BeforeTaken(same.First().Members, byAll),
                            same.SelectMany(measure => TakenOf(measure.Members)
                                    .Where(taken => !byAll.Contains(taken.Reference))
                                    .Select(taken => taken.Condition)
                                    .Append(measure.Argument))
                                .OfType<PlannedExpression>()));
                },
                StringComparer.Ordinal);

        // A node of one row whose every total is worked out once reads nothing from rows of its own: one of the
        // sets of rows its totals are made of is then the read itself, and those totals are the aggregates of its
        // one group. It is the set of the node's own members where a total is over them, and otherwise the first
        // that is asked for. So nothing is read that nothing uses.
        var once = measures.Where(measure => !measure.IsPerRow).Select(measure => MembersOf(BeforeTaken(measure.Members))).ToArray();
        var ownMembers = MembersOf(BeforeTaken(node.Members));
        var readItself = !isGrouped || node.Identity.Count > 0 || once.Length == 0 || once.Length < measures.Length
            ? null
            : once.Contains(ownMembers, StringComparer.Ordinal) ? ownMembers : once[0];

        // What a measure is of, as a message names it: an attribute, or a subset that is counted.
        static string Named(PlannedMeasure measure) =>
            measure.Subset is { } subset
                ? $"Subset '{subset}' of {measure.DeclaredBy.InWords}"
                : $"Attribute '{measure.Attribute}' of {measure.DeclaredBy.InWords}";

        SqlReadAggregate Aggregated(PlannedMeasure measure, SqlReadExpression? when) => new(
            FunctionOf(measure.Aggregate)
                ?? throw new NotSupportedException(
                    $"{Named(measure)}, which node '{node.Id}' asks for, is worked out " +
                    $"by '{measure.Aggregate}', which is not read yet."),
            measure.Argument is { } argument ? source.Said(argument) : null,
            when);

        // A measure of the row itself is one aggregate over the rows of a group. The rows that
        // count for it are the plan's: those of the node, which the read is narrowed to, and
        // whatever more the measure asks, which is its own filter, the condition of the
        // aggregate. A measure over the row above or over all rows is an aggregate over
        // rows of its own, every condition of which the plan states: nothing is taken from
        // the rows of the node. Where those rows are the read itself, it is an aggregate of
        // the read's one group.
        var ofTheNode = node.Members.Predicates.Select(predicate => (predicate.Origin, predicate.Reference)).ToHashSet();
        var within = WithinOf(node.Members);
        SqlReadExpression Measured(PlannedMeasure measure)
        {
            if (!measure.IsPerRow)
            {
                var members = MembersOf(BeforeTaken(measure.Members));
                var (byAll, over) = overAll[members];
                var aggregate = Aggregated(
                    measure,
                    All(TakenOf(measure.Members)
                        .Where(taken => !byAll.Contains(taken.Reference))
                        .Select(taken => source.Said(taken.Condition))
                        .ToArray()));
                return members == readItself ? aggregate : new SqlReadOnce(over, aggregate);
            }

            var asked = measure.Members.Predicates.Select(predicate => (predicate.Origin, predicate.Reference)).ToHashSet();
            if (!ofTheNode.IsSubsetOf(asked) || WithinOf(measure.Members) != within)
            {
                // A measure of the row itself counts among the row's members. One that left a condition of the node out would not.
                throw new NotSupportedException(
                    $"{Named(measure)}, as node '{node.Id}' asks for it, counts rows " +
                    "the node itself does not have. Such a measure is not read yet.");
            }

            var more = measure.Members.Predicates
                .Where(predicate => !ofTheNode.Contains((predicate.Origin, predicate.Reference)))
                .Select(predicate => source.Said(predicate.Condition))
                .ToArray();
            return Aggregated(measure, All(more));
        }

        // What a row shows comes first, in the order of the outputs. What tells a row apart
        // and is not shown follows, so that it is read and is no column of the page. An output
        // is one expression, whatever it is of: what each member has, one measure, or
        // several measures calculated with, each of which is worked out over its own rows.
        source.Measured = Measured;
        var outputs = new List<SqlReadExpression>();
        var shown = new List<(string Id, int Place, ValueKind Kind)>();
        foreach (var output in node.Outputs)
        {
            if (output.Kind is ValueKind.JSON)
            {
                throw new NotSupportedException($"Output '{output.Id}' of node '{node.Id}' holds JSON, which is not read yet.");
            }

            shown.Add((output.Id, outputs.Count, output.Kind));
            outputs.Add(source.Said(output.Value));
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
            outputs.Add(source.Said(part.Expression));
        }

        // What stands for an entity is read beside its key, and is no column of the page itself.
        var represented = new List<(string Id, int Place, ValueKind Kind)>();
        foreach (var output in node.Outputs)
        {
            if (output.Shown is { } stands)
            {
                represented.Add((output.Id, outputs.Count, stands.Kind));
                outputs.Add(source.Said(stands));
            }
        }

        // An output that holds an entity is ordered by what stands for it, which is what a row shows there.
        var order = node.Sorts
            .Select(sort => new SqlReadOrder(
                sort.Output is { } output
                    ? represented.Where(each => each.Id == output).Select(each => (int?)each.Place).FirstOrDefault()
                        ?? shown.First(each => each.Id == output).Place
                    : identity.First(each => each.Component == sort.Identity).Place,
                sort.Direction == QuerySortDirection.Descending))
            .ToArray();

        // The rows of the read itself: every condition of the node's members, whatever states
        // it, within the rows above. What the read is worked out from says the joins it needs.
        // Where the totals of a node of one row are the read, its rows are theirs.
        var rows = readItself is not null
            ? overAll[readItself].Rows
            : source.Rows(
                node.Members,
                node.Identity.Select(part => part.Expression)
                    .Concat(node.Outputs.Select(output => output.Value))
                    .Concat(node.Outputs.Select(output => output.Shown).OfType<PlannedExpression>())
                    .Concat(measures
                        .Where(measure => measure.IsPerRow)
                        .SelectMany(measure => measure.Members.Predicates
                            .Where(predicate => !ofTheNode.Contains((predicate.Origin, predicate.Reference)))
                            .Select(predicate => predicate.Condition)
                            .Append(measure.Argument))
                        .OfType<PlannedExpression>()));
        var above = RowsAbove(node);
        static string Told(PlannedKeyCheck check) => $"{check.Relation.Schema}.{check.Relation.Name} ({string.Join(", ", check.Columns.Select(column => column.Name))})";
        var ownChecks = node.KeyChecks.Where(check => check.Proof == KeyProof.CheckedAtExecution).ToArray();
        var checks = ownChecks
            .Concat(_relatedChecks
                .Where(check => check.Proof == KeyProof.CheckedAtExecution && ownChecks.All(own => Told(own) != Told(check)))
                .DistinctBy(Told))
            .ToArray();
        return new(
            new ReadQuery
            {
                Read = new()
                {
                    From = rows.From,
                    Joins = rows.Joins,
                    Where = rows.Where,
                    // What stands for an entity rows are grouped by goes with its key: each entity has one, so the groups are the same.
                    GroupBy = isGrouped
                        ? node.Identity.Select(part => source.Said(part.Expression))
                            .Concat(node.Outputs.Select(output => output.Shown).OfType<PlannedExpression>().Select(source.Said))
                            .ToArray()
                        : null,
                    Outputs = outputs,
                    OrderBy = order,
                },
                KeyChecks = checks
                    .Select(check => new SqlKeyCheck(
                        new(check.Relation, CheckAlias),
                        check.Columns.Select(column => Column(CheckAlias, check.Relation, column, isNullable: true)).ToArray()))
                    .ToArray(),
                RowsRequired = above.Select(row => row.Rows).ToArray(),
                Values = _values.Values.OrderBy(value => value.Name, StringComparer.Ordinal).ToArray(),
                Offset = offset,
                Limit = limit,
                RunAs = AbcDwRoles.ConsumerReads,
                CountsRows = countsRows,
            },
            shown,
            identity,
            checks,
            above.Select(row => row.Node).ToArray(),
            represented);
    }

    /// <summary>
    /// The rows above a node that have to be there for it to be read under them, each as the
    /// members of its node that make the row up. Where one has no such member, it is no row
    /// of its node for whoever asks: it was never one, is one no longer, or is outside what
    /// they may read.
    /// </summary>
    /// <remarks>
    /// The row directly above is one of them. The rows further up are not asked about where a
    /// node's members are among those of the row above it: a row with a member then stands
    /// in a row that has one. A row that a node is reached from through a relationship is
    /// asked about, since what an entity leads to says nothing of whether the entity may be
    /// read. A node of one row has that row whenever the row above it is there.
    /// </remarks>
    private List<(string Node, SqlReadRows Rows)> RowsAbove(PlannedNode node)
    {
        var path = new List<PlannedNode>();
        bool Find(PlannedNode from)
        {
            path.Add(from);
            if (from.Id == node.Id || from.Children.Any(child => Find(child.Node)))
            {
                return true;
            }

            path.RemoveAt(path.Count - 1);
            return false;
        }

        Find(plan.Root);
        var required = new List<(string, SqlReadRows)>();
        var isAsked = true;
        for (var at = path.Count - 2; at >= 0; at--)
        {
            var above = path[at];
            var isStart = path[at + 1].Members.Start?.Node == above.Id;
            if (!isAsked && !isStart)
            {
                continue;
            }

            if (above.Identity.Count == 0)
            {
                isAsked = true;
                continue;
            }

            var source = new Source(this, above);
            var itself = above.Identity.Select(part => source.Is(part.Expression, part.Parameter)).ToArray();
            var members = source.Rows(above.Members, above.Identity.Select(part => part.Expression));
            required.Add((above.Id, members with { Where = All([.. Conditions(members.Where), .. itself]) }));
            isAsked = false;
        }

        return required;
    }

    private static IEnumerable<SqlReadExpression> Conditions(SqlReadExpression? where) => where switch
    {
        null => [],
        SqlReadLogic { Operator: SqlReadLogicOperator.And } all => all.Operands,
        _ => [where],
    };

    private static SqlReadExpression? All(IReadOnlyList<SqlReadExpression> conditions) => conditions.Count switch
    {
        0 => null,
        1 => conditions[0],
        _ => new SqlReadLogic(SqlReadLogicOperator.And, conditions),
    };

    /// <summary>What makes one of many, by the name an expression gives it. Null for what is none of them.</summary>
    private static SqlReadAggregateFunction? FunctionOf(string aggregate) => aggregate switch
    {
        "count" => SqlReadAggregateFunction.Count,
        "sum" => SqlReadAggregateFunction.Sum,
        "average" => SqlReadAggregateFunction.Average,
        "minimum" => SqlReadAggregateFunction.Minimum,
        "maximum" => SqlReadAggregateFunction.Maximum,
        _ => null,
    };

    /// <summary>The measures an expression about all the members is made of: itself, or those a function of measures is applied to, however deep.</summary>
    private static IEnumerable<PlannedMeasure> MeasuresIn(PlannedExpression expression) => expression switch
    {
        PlannedMeasure measure => [measure],
        PlannedFunction function => function.Arguments.SelectMany(MeasuresIn),
        _ => [],
    };

    /// <summary>The ranks a set of expressions asks for. What a rank is worked out from is not looked into: it holds no rank.</summary>
    private static List<PlannedRank> RanksIn(IEnumerable<PlannedExpression> expressions)
    {
        var found = new List<PlannedRank>();
        void Walk(PlannedExpression expression)
        {
            switch (expression)
            {
                case PlannedRank rank:
                    found.Add(rank);
                    break;
                case PlannedFunction function:
                    foreach (var argument in function.Arguments)
                    {
                        Walk(argument);
                    }

                    break;
            }
        }

        foreach (var expression in expressions)
        {
            Walk(expression);
        }

        return found;
    }

    /// <summary>Everything that narrows a membership, each by what states it: its conditions, the rows it is within, and the row it starts from.</summary>
    private static HashSet<string> NarrowedBy(PlannedMembership members) =>
    [
        .. members.Predicates.Select(predicate => $"{predicate.Origin} {predicate.Reference}"),
        .. members.Rows.Select(row => $"row {row.Node}"),
        .. members.Start is { } start ? new[] { $"start {start.Node} {start.Through}" } : [],
    ];

    /// <summary>
    /// A membership without what an expression takes some of its members by: the members such
    /// conditions are asked of. Those of the conditions that are named stay, and are asked of
    /// the members with the rest.
    /// </summary>
    private static PlannedMembership BeforeTaken(PlannedMembership members, IReadOnlySet<string>? kept = null) =>
        members.Predicates.All(predicate => predicate.Origin != PredicateOrigin.Taken)
            ? members
            : new()
            {
                Start = members.Start,
                Predicates = members.Predicates
                    .Where(predicate => predicate.Origin != PredicateOrigin.Taken || kept?.Contains(predicate.Reference) == true)
                    .ToArray(),
                Rows = members.Rows,
            };

    /// <summary>The conditions an expression takes some of the members of a membership by.</summary>
    private static IEnumerable<PlannedPredicate> TakenOf(PlannedMembership members) =>
        members.Predicates.Where(predicate => predicate.Origin == PredicateOrigin.Taken);

    /// <summary>
    /// The conditions that every one of some totals takes its members by, each by what states
    /// it. Rows that are read for those totals alone are asked such a condition once, and no
    /// total asks it again: a total of no rows comes to what a total of rows that all fail
    /// its condition comes to, zero for a count and nothing for anything else.
    /// </summary>
    /// <param name="each">The conditions of each total.</param>
    private static HashSet<string> TakenByAll(IEnumerable<IEnumerable<PlannedPredicate>> each)
    {
        HashSet<string>? byAll = null;
        foreach (var conditions in each)
        {
            var stated = conditions.Select(condition => condition.Reference);
            if (byAll is null)
            {
                byAll = stated.ToHashSet(StringComparer.Ordinal);
            }
            else
            {
                byAll.IntersectWith(stated);
            }
        }

        return byAll ?? [];
    }

    /// <summary>What tells one membership from another: every condition by where it comes from, and the rows it is within.</summary>
    private static string MembersOf(PlannedMembership members) =>
        string.Join("\n", members.Predicates.Select(predicate => $"{predicate.Origin} {predicate.Reference}").Append(WithinOf(members)));

    /// <summary>The rows above a membership is within, and the row it starts from, by the IDs of their nodes.</summary>
    private static string WithinOf(PlannedMembership members) =>
        $"{members.Start?.Node}>{string.Join(",", members.Rows.Select(row => row.Node))}";

    /// <summary>A column as the catalog has it, which is where it says how a column is compared and whether it is of a fixed width.</summary>
    private SqlReadColumn Column(string alias, SqlObjectName relation, SqlColumnName column, bool isNullable)
    {
        var found = catalog.Find(relation)!.Columns.First(each => each.Name == column.Name);
        return new(alias, column, found.DataKind, found.IsFixedWidth)
        {
            ComparesExactly = found.ComparesExactly,
            Collation = found.Collation,
            IsNullable = isNullable || found.IsNullable,
            Scale = found.Scale,
        };
    }

    /// <summary>The value of a part of the identity of a row above, as a value the read sends.</summary>
    private SqlReadParameter Above(string parameter)
    {
        var (kind, value) = _above[parameter];
        var sent = (kind, value) switch
        {
            (ValueKind.Number, float or double) => SqlDataKind.Float64,
            _ => DataKindOf(kind),
        };
        _values[parameter] = new(parameter, sent, (kind, value) switch
        {
            (_, null) => null,
            (ValueKind.Integer, _) => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            (ValueKind.Number, float or double) => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            (ValueKind.Number, _) => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
            _ => value,
        });
        return new(parameter, sent);
    }

    /// <summary>
    /// The relation one node reads and what is joined to it, by the names the plan gives
    /// them: what turns an expression of that node's plan into a piece of a read.
    /// </summary>
    private sealed class Source(QueryCompiler compiler, PlannedNode node)
    {
        // Every relation the node reads, by the name the plan reads it under: its own, those of the members its rows
        // lead to, and those of the members these lead to in turn, each with what is joined to it.
        private readonly Dictionary<string, SqlObjectName> _relations = SourcesOf(node.Source)
            .SelectMany(source => source.Joins.Select(join => (join.Alias, join.Relation)).Append((source.Alias, source.Relation)))
            .ToDictionary(named => named.Alias, named => named.Relation, StringComparer.Ordinal);

        private readonly HashSet<string> _joined = SourcesOf(node.Source)
            .SelectMany(source => source.Joins.Select(join => join.Alias))
            .ToHashSet(StringComparer.Ordinal);

        // What is worked out from the members an entity leads to, by the name the plan knows it by, at whatever depth.
        private readonly Dictionary<string, PlannedRelated> _related = SourcesOf(node.Source)
            .SelectMany(source => source.Related)
            .ToDictionary(related => related.Alias, StringComparer.Ordinal);

        /// <summary>A source, and every source of the members its rows lead to, however deep.</summary>
        private static IEnumerable<PlannedSource> SourcesOf(PlannedSource source) =>
            source.Related.SelectMany(related => SourcesOf(related.Source)).Prepend(source);

        /// <summary>
        /// Gives what works a measure out over the rows that count for it, where the node
        /// takes rows together: an aggregate of the rows of a group, or a value worked out
        /// once from rows of its own. It is for whoever reads the node to say.
        /// </summary>
        public Func<PlannedMeasure, SqlReadExpression>? Measured { get; set; }

        // What is joined may be missing for a row, whatever its own column allows.
        private SqlReadColumn Column(string alias, SqlColumnName column) =>
            compiler.Column(alias, _relations[alias], column, isNullable: _joined.Contains(alias));

        public SqlReadExpression Said(PlannedExpression expression)
        {
            switch (expression)
            {
                case PlannedColumn column:
                    return Column(column.Alias, column.Column);

                case PlannedConstant constant:
                    // The same value stated in two places is sent once, so that what is asked
                    // for twice, as a count and the same count in a share, reads as the same thing.
                    var stated = compiler.Plan.Constants.First(each => each.Parameter == constant.Parameter);
                    var first = compiler.Plan.Constants.First(each => each.Kind == stated.Kind && each.Text == stated.Text);
                    var sent = ValueText.Parse(first.Kind, first.Text);
                    compiler._values[first.Parameter] = new(first.Parameter, DataKindOf(first.Kind), sent);

                    // How many decimal places a number is stated with is told, for a calculation it is a part of.
                    return new SqlReadParameter(first.Parameter, DataKindOf(first.Kind)) { Scale = sent is decimal number ? number.Scale : null };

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

                // A calculation is worked out two numbers at a time, from the first on: three numbers added up are the
                // first two added, and the third added to that.
                case PlannedFunction { Arguments.Count: >= 2 } calculated when Calculations.TryGetValue(calculated.Function, out var does):
                    return calculated.Arguments.Skip(1).Aggregate(
                        Said(calculated.Arguments[0]), (worked, next) => new SqlReadArithmetic(does, worked, Said(next)));

                // What is looked for is a stated text, which the plan made sure of. It goes with the search, and is no value of its own.
                case PlannedFunction { Function: "contains" or "starts-with", Arguments: [var text, PlannedConstant sought] } search:
                    return new SqlReadTextSearch(
                        Said(text),
                        compiler.Plan.Constants.First(each => each.Parameter == sought.Parameter).Text,
                        AtStart: search.Function is "starts-with");

                case PlannedFunction { Function: "is-empty", Arguments: [var asked] }:
                    return new SqlReadIsNothing(Said(asked));

                case PlannedFunction { Function: "year" or "month", Arguments: [var date] } part:
                    return new SqlReadDatePart(part.Function is "year" ? SqlReadDatePartOf.Year : SqlReadDatePartOf.Month, Said(date));

                // A rank is read from the rows that are ranked, which Rows makes the source of whatever asks for it.
                case PlannedRank rank:
                    return new SqlReadRank(node.Source.Alias, Tile(rank));

                // What a population says of the members a row leads to is read from those members taken together for each
                // row, which Rows joins to whatever asks for it. Where they are the members of an entity the row leads to,
                // a row that leads to no such entity has nothing, which is told by the key they are set against.
                case PlannedRelatedValue related:
                    return new SqlReadGroupedValue(related.Input, Aggregate(_related[related.Input], related.Measure))
                    {
                        Owner = related.IsOfAnEntityLedTo ? (SqlReadColumn)Said(_related[related.Input].Owner) : null,
                    };

                // One of many is worked out over the rows that count for it, and is a value like any other from there on:
                // it is calculated with, compared, and set beside what other measures come to.
                case PlannedMeasure measure:
                    return Measured?.Invoke(measure)
                        ?? throw new NotSupportedException($"Node '{node.Id}' asks for what its members come to together where no rows are taken together.");

                case PlannedFunction function:
                    throw new NotSupportedException($"Function '{function.Function}' is not read yet.");

                default:
                    throw new NotSupportedException("An expression of the plan is of a kind that is not read yet.");
            }
        }

        /// <summary>
        /// The condition that something each row has is what a row above has there: equal to
        /// its value, or nothing where the row above has nothing, which is a value of its own.
        /// </summary>
        /// <remarks>
        /// Where what each row has is itself a condition, it is asked as it stands: that it
        /// holds for a row above it holds for, that it does not for one it does not hold for,
        /// and that neither can be told for one it could not be told for. Nothing is sent to
        /// set it against.
        /// </remarks>
        public SqlReadExpression Is(PlannedExpression expression, string parameter)
        {
            var said = Said(expression);
            var above = compiler._above[parameter].Value;
            return said switch
            {
                SqlReadComparison or SqlReadLogic or SqlReadTextSearch or SqlReadIsNothing => above switch
                {
                    true => said,
                    false => new SqlReadLogic(SqlReadLogicOperator.Not, [said]),
                    _ => new SqlReadIsNothing(said),
                },
                _ => new SqlReadComparison(
                    above is null ? SqlReadComparisonOperator.Same : SqlReadComparisonOperator.Equal, said, compiler.Above(parameter)),
            };
        }

        /// <summary>The rank a read gives rows for a planned rank: by what, and in how many groups.</summary>
        private SqlReadTile Tile(PlannedRank rank) => new(Said(rank.Value), rank.Groups);

        /// <summary>
        /// One thing the members a row leads to come to, as an aggregate over the rows of those
        /// members: of all of them, or of those that meet the conditions an expression took
        /// some of them by, which are the condition of the aggregate. A condition that
        /// everything asked of those members takes is none of the aggregate's: the members
        /// are asked it once, before anything is made of them.
        /// </summary>
        /// <param name="of">The members the row leads to, with everything that is asked of them.</param>
        /// <param name="measure">The one thing of what is asked of them.</param>
        private SqlReadAggregate Aggregate(PlannedRelated of, PlannedRelatedMeasure measure)
        {
            var byAll = TakenByAll(of.Measures.Select(each => each.Conditions));
            return new(
                FunctionOf(measure.Aggregate)
                    ?? throw new NotSupportedException(
                        $"Node '{node.Id}' asks for '{measure.Aggregate}' of the members a row leads to, which is not read yet."),
                measure.Argument is { } argument ? Said(argument) : null,
                All(measure.Conditions
                    .Where(condition => !byAll.Contains(condition.Reference))
                    .Select(condition => Said(condition.Condition))
                    .ToArray()));
        }

        /// <summary>
        /// The rows of a membership: every condition it has, whatever states it, the rows
        /// above it is within, and the row it starts from, with the joins those and whatever
        /// else is worked out from the rows need.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Where something asked of the rows is a rank, the members it is among are read
        /// first, each with its rank, and the rows are taken from those. What those members
        /// met already is not asked again, and what is left is asked of the ranked rows: the
        /// rank itself among it, where the rows are within a row a rank tells apart. A rank
        /// among members that an earlier rank narrowed is read the same way, one inside the other.
        /// </para>
        /// <para>
        /// Where something asked of the rows is what a population says of the members a row
        /// leads to, those members are joined to the rows as one row for each row they lead
        /// back to. Where the rows are ranked, they are joined where the rows are ranked, and
        /// what is asked of them is handed on with the ranked rows, so that they are read once.
        /// </para>
        /// </remarks>
        public SqlReadRows Rows(PlannedMembership members, IEnumerable<PlannedExpression> alsoUsed)
        {
            var worked = alsoUsed.ToList();
            var within = members.Rows.SelectMany(row => row.Values).ToList();

            // The ranks that are asked of these rows, and the members that are ranked first: the
            // widest any of them is among, which everything narrower is within.
            var among = RanksIn(within.Select(value => value.Expression).Concat(worked))
                .Select(rank => rank.Among)
                .MaxBy(each => NarrowedBy(each).Count);
            var metAlready = among is null ? [] : NarrowedBy(among);
            if (!metAlready.IsSubsetOf(NarrowedBy(members)))
            {
                throw new NotSupportedException(
                    $"Node '{node.Id}' asks for a rank among members that its own rows are not all among. That is not read yet.");
            }

            var conditions = new List<SqlReadExpression>();
            var used = new List<PlannedExpression>(worked);
            var needed = new List<string>();
            foreach (var predicate in members.Predicates.Where(predicate => !metAlready.Contains($"{predicate.Origin} {predicate.Reference}")))
            {
                // That a row leads to at least one member is asked by how the members are joined, where it can be.
                if (Needed(predicate, node.Source.Related) is { } one)
                {
                    needed.Add(one);
                    continue;
                }

                conditions.Add(Said(predicate.Condition));
                used.Add(predicate.Condition);
            }

            foreach (var value in members.Rows.Where(row => !metAlready.Contains($"row {row.Node}")).SelectMany(row => row.Values))
            {
                conditions.Add(Is(value.Expression, value.Parameter));
                used.Add(value.Expression);
            }

            if (members.Start is { } start && !metAlready.Contains($"start {start.Node} {start.Through}"))
            {
                conditions.Add(From(start));
                used.Add(start.Column);
            }

            // What is worked out from the members of an entity a row leads to is set against that entity, which is joined
            // for it. Where the rows are ranked first, it is worked out where they are ranked, and joined there.
            var related = RelatedIn(used, node.Source.Related, needed);
            var joins = JoinsFor(among is null ? [.. used, .. related.Select(each => each.Input.Owner)] : used, node.Source.Joins);
            var relation = new SqlReadSource(node.Source.Relation, node.Source.Alias);
            if (among is not null)
            {
                // Every rank that is still asked for is one of the ranks of those members: one
                // among others would be of rows that are not read here.
                var ranks = RanksIn(used);
                if (ranks.FirstOrDefault(rank => MembersOf(rank.Among) != MembersOf(among)) is { } other)
                {
                    throw new NotSupportedException(
                        $"Node '{node.Id}' asks for the rank node '{other.Node}' gives its members beside a rank among other " +
                        "members. That is not read yet.");
                }

                // Members with the same value are put in the order of their key.
                var key = node.Source.Key
                    .Select(part => new PlannedColumn
                    {
                        Kind = part.Kind,
                        Alias = node.Source.Alias,
                        Column = part.Column,
                        DataKind = part.DataKind,
                        Path = part.Field,
                        IsNullable = false,
                    })
                    .ToArray();
                // What is asked here of the members the rows lead to is read where the rows are ranked, beside what the
                // ranks are worked out from, and handed on from there.
                var handed = related.SelectMany(each => each.Values).ToArray();
                relation = relation with
                {
                    Ranked = new(
                        Rows(among, ranks.Select(rank => rank.Value).Concat(key).Concat(handed)),
                        ColumnsOfTheSource(used, joins),
                        ranks.Select(Tile).Distinct().ToArray(),
                        key.Select(column => Column(column.Alias, column.Column)).ToArray())
                    {
                        Handed = handed.Select(value => (SqlReadGroupedValue)Said(value)).Distinct().ToArray(),
                    },
                };
                related = [];
            }

            return new(
                relation,
                [.. joins.Select(Joined), .. related.Select(each => Joined(each.Input, each.Measures, needed.Contains(each.Input.Alias)))],
                All(conditions));
        }

        /// <summary>
        /// The members a row has to lead to at least one of, where that is asked by joining
        /// them and not by counting: the name the plan knows them by. A row has one exactly
        /// when the members, taken together for each row, hold a group for it, as long as
        /// what counts them takes none away that the read of them does not take away for
        /// everything it works out. Null for any other condition, and for a count that takes
        /// some of the members by a condition of its own, which is compared as it stands.
        /// </summary>
        /// <param name="among">What is worked out beside the rows of the source the condition is asked of.</param>
        private static string? Needed(PlannedPredicate predicate, IReadOnlyList<PlannedRelated> among)
        {
            if (predicate is not
                {
                    Origin: PredicateOrigin.PathMatch,
                    Condition: PlannedFunction { Function: "greater-than", Arguments: [PlannedRelatedValue { IsOfAnEntityLedTo: false } counted, PlannedConstant] },
                }
                || counted.Measure is not { Aggregate: "count", Argument: null }
                || among.FirstOrDefault(each => each.Alias == counted.Input) is not { } members)
            {
                return null;
            }

            var byAll = TakenByAll(members.Measures.Select(each => each.Conditions));
            return counted.Measure.Conditions.All(condition => byAll.Contains(condition.Reference)) ? members.Alias : null;
        }

        /// <summary>
        /// What a set of expressions asks of the members the rows of a source lead to: each
        /// field that leads to such members, with what is asked of them. What a rank is
        /// worked out from is not looked into: it is asked where the rows are ranked.
        /// </summary>
        /// <param name="among">What is worked out beside the rows of the source the expressions are of: the node's own, or that of members a row leads to.</param>
        /// <param name="needed">The names of the members a row has to lead to at least one of: they are read whether or not anything is asked of them.</param>
        private static (PlannedRelated Input, PlannedRelatedMeasure[] Measures, PlannedRelatedValue[] Values)[] RelatedIn(
            IEnumerable<PlannedExpression> used, IReadOnlyList<PlannedRelated> among, IReadOnlyList<string>? needed = null)
        {
            var asked = new List<PlannedRelatedValue>();
            void Walk(PlannedExpression expression)
            {
                switch (expression)
                {
                    case PlannedRelatedValue value:
                        asked.Add(value);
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

            return among
                .Select(input => (
                    Input: input,
                    Measures: input.Measures.Where(measure => asked.Any(value => value.Input == input.Alias && ReferenceEquals(value.Measure, measure))).ToArray(),
                    Values: asked.Where(value => value.Input == input.Alias).ToArray()))
                .Where(each => each.Measures.Length > 0 || needed?.Contains(each.Input.Alias) == true)
                .ToArray();
        }

        /// <summary>
        /// The members each row leads to through one field, joined to the rows as one row for
        /// each row they lead back to: the rows of their relation that meet the filter of the
        /// field, taken together by the column that names the row they belong to,
        /// with what is asked of them worked out for each. A row that leads to none keeps its
        /// place, and a member that names no row belongs to none.
        /// </summary>
        /// <remarks>
        /// <para>
        /// What a member gives, and what a member meets, is whatever its source binds it to,
        /// a column or not. Where it is what a population says of the members the member
        /// itself leads to, those are joined to the members the same way, one row for each
        /// member, before the members are taken together for the row: each level is made one
        /// of at its own grain.
        /// </para>
        /// <para>
        /// What an expression takes some of the members by is the condition of each aggregate
        /// that is made of those. Where everything asked of the members takes the same
        /// condition, the members are asked it once instead, where they are read. A row that
        /// leads to none that meet it then has no row joined, which reads as one that leads
        /// to none at all: a count of zero, and nothing for anything else.
        /// </para>
        /// </remarks>
        /// <param name="isNeeded">Whether a row has to lead to at least one of the members: a row that finds no group of them is then left out.</param>
        private SqlReadJoin Joined(PlannedRelated related, IReadOnlyList<PlannedRelatedMeasure> measures, bool isNeeded = false)
        {
            compiler._relatedChecks.AddRange(related.KeyChecks);

            // What the path filters of the context leave of the members is asked of them where they are read, before
            // anything is made of them: the condition of each filter that ends at them, and for each collection a
            // path goes on through, that a member has one left, which is asked by how that collection is joined.
            var needed = new List<string>();
            var left = new List<PlannedExpression>();
            foreach (var condition in related.Conditions)
            {
                if (Needed(condition, related.Source.Related) is { } one)
                {
                    needed.Add(one);
                }
                else
                {
                    left.Add(condition.Condition);
                }
            }

            var byAll = TakenByAll(related.Measures.Select(each => each.Conditions));
            var conditions = left
                .Concat(related.Measures
                    .Take(1)
                    .SelectMany(first => first.Conditions.Where(condition => byAll.Contains(condition.Reference)).Select(condition => condition.Condition)))
                .ToArray();
            var used = conditions
                .Concat(measures.SelectMany(measure => measure.Conditions.Select(condition => condition.Condition).Append(measure.Argument)).OfType<PlannedExpression>())
                .ToArray();
            var deeper = RelatedIn(used, related.Source.Related, needed);
            var rows = new SqlReadRows(
                new(related.Source.Relation, related.Alias),
                [
                    .. JoinsFor([.. used, .. deeper.Select(each => each.Input.Owner)], related.Source.Joins).Select(Joined),
                    .. deeper.Select(each => Joined(each.Input, each.Measures, needed.Contains(each.Input.Alias))),
                ],
                All(conditions.Select(Said).ToArray()));
            var back = (SqlReadColumn)Said(related.Back);
            return new(
                new SqlReadSource(related.Source.Relation, related.Alias)
                {
                    Grouped = new(rows, [back], measures.Select(measure => Aggregate(related, measure)).ToArray()),
                },
                new SqlReadComparison(SqlReadComparisonOperator.Equal, back, Said(related.Owner)))
            {
                IsRequired = isNeeded,
            };
        }

        /// <summary>The condition that a member is what a row of another entity leads to through one field.</summary>
        private SqlReadExpression From(PlannedStart start)
        {
            if (start.IsToMany)
            {
                // The members that lead back to the row: the column that holds its key has the key.
                return start.Parameters is [var key]
                    ? new SqlReadComparison(SqlReadComparisonOperator.Equal, Said(start.Column), compiler.Above(key))
                    : throw new NotSupportedException(
                        $"Node '{node.Id}' starts from a row that more than one value tells apart. Such a branch is not read yet.");
            }

            // The one entity the row leads to: its key is what the row holds for the field, which
            // is looked up in the row's own relation by the row's key.
            var of = new SqlReadSource(start.ParentRelation!.Value, StartAlias);
            var itsKey = start.ParentKeyColumns
                .Zip(start.Parameters)
                .Select(pair => (SqlReadExpression)new SqlReadComparison(
                    SqlReadComparisonOperator.Equal,
                    compiler.Column(StartAlias, of.Relation, pair.First, isNullable: true),
                    compiler.Above(pair.Second)))
                .ToArray();
            return new SqlReadAmong(
                Said(start.Column),
                new(of, [], All(itsKey)),
                compiler.Column(StartAlias, of.Relation, start.ParentColumn!.Value, isNullable: true));
        }

        /// <summary>
        /// The joins a set of expressions needs among those of a source, the node's own or
        /// that of the members its rows lead to: those the expressions name, and those on the
        /// way to them. What a rank is worked out from is joined where the rows are ranked,
        /// and not where the rank is read.
        /// </summary>
        private static IReadOnlyList<PlannedJoin> JoinsFor(IEnumerable<PlannedExpression> used, IReadOnlyList<PlannedJoin> among)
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
                grown = among.Any(join => named.Contains(join.Alias) && named.Add(join.FromAlias));
            }

            return among.Where(join => named.Contains(join.Alias)).ToArray();
        }

        private SqlReadJoin Joined(PlannedJoin join) => new(
            new(join.Relation, join.Alias),
            new SqlReadComparison(
                SqlReadComparisonOperator.Equal, Column(join.Alias, join.KeyColumn), Column(join.FromAlias, join.FromColumn)));

        /// <summary>
        /// The columns of the node's own relation that a set of expressions and joins names,
        /// in the order of their names: what rows that are ranked first have to hand on.
        /// </summary>
        private IReadOnlyList<SqlColumnName> ColumnsOfTheSource(IEnumerable<PlannedExpression> used, IReadOnlyList<PlannedJoin> joins)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            void Walk(PlannedExpression expression)
            {
                switch (expression)
                {
                    case PlannedColumn column when column.Alias == node.Source.Alias:
                        names.Add(column.Column.Name);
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

            foreach (var join in joins.Where(join => join.FromAlias == node.Source.Alias))
            {
                names.Add(join.FromColumn.Name);
            }

            return names.Select(name => new SqlColumnName(name)).ToArray();
        }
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

    private static readonly Dictionary<string, SqlReadArithmeticOperator> Calculations = new(StringComparer.Ordinal)
    {
        ["add"] = SqlReadArithmeticOperator.Add,
        ["subtract"] = SqlReadArithmeticOperator.Subtract,
        ["multiply"] = SqlReadArithmeticOperator.Multiply,
        ["divide"] = SqlReadArithmeticOperator.Divide,
    };

    /// <summary>The kind of data a value of a kind is sent as, which is what <see cref="ValueText.Parse"/> gives for the kind.</summary>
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
        (_, ValueKind.Integer) => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        (float or double, ValueKind.Number) => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        (_, ValueKind.Number) => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        _ => value,
    };
}
