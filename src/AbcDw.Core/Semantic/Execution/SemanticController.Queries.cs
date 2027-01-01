namespace AbcDw.Semantic;

// Answering a query from the data.
public sealed partial class SemanticController
{
    /// <summary>
    /// Reads one page of the rows of one node of a query from the data, as the layer, its
    /// mappings, and the database are now.
    /// </summary>
    /// <param name="query">What is asked.</param>
    /// <param name="context">
    /// The restrictions the application requires for whoever asks, and the filters that
    /// person has set. It comes from the code that calls this, which knows who asks: nothing
    /// in <paramref name="query"/> or <paramref name="request"/> adds to it or takes from it.
    /// </param>
    /// <param name="request">Which node, under which rows, and which page of it.</param>
    /// <param name="caller">Who asked, for what records it. It gives no leave to read: see the remarks.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The page, or a page that says why it was not read.</returns>
    /// <remarks>
    /// <para>
    /// The rows are read as the role <see cref="AbcDwRoles.Consumer"/> and with no other
    /// rights, whoever asks and whatever the login AbcDw connects with may do. Where the
    /// database lacks the routine that is done through, or does not give a statement one
    /// view of the data, nothing is read, and the page says so.
    /// </para>
    /// <para>
    /// Nothing is taken from an earlier page: the query is described, found in the data, and
    /// planned anew each time, so a page is of the definitions and the columns as they are
    /// when it is read. One page is one statement to the database, with the keys it counts
    /// by made sure of in that statement.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit of the request is out of range.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer, or those that record what a query may read, are missing.</exception>
    public Task<QueryPage> ExecuteAsync(
        SemanticQuery query,
        QueryContext? context,
        QueryPageRequest request,
        SqlContext? caller = null,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(query, layer: null, without: null, context, request, caller, cancellationToken);

    /// <summary>
    /// Reads one page as <see cref="ExecuteAsync(SemanticQuery, QueryContext?, QueryPageRequest, SqlContext?, CancellationToken)"/>
    /// does, from definitions and mappings that whoever asks has just read, so that they are
    /// not read a second time for the same request: what is asked under is often worked out
    /// from them first.
    /// </summary>
    /// <param name="layer">The definitions and the mappings, as <see cref="GetAsync"/> gave them for this request.</param>
    /// <param name="query">What is asked.</param>
    /// <param name="context">The restrictions the application requires for whoever asks, and the filters that person has set.</param>
    /// <param name="request">Which node, under which rows, and which page of it.</param>
    /// <param name="caller">Who asked, for what records it. It gives no leave to read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The page, or a page that says why it was not read.</returns>
    /// <remarks>
    /// The layer is for one request and is kept for no other. The database is looked at anew
    /// as for any page: its columns, its keys, and what the consumer may read are as they are
    /// when the page is read.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit of the request is out of range.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that record what a query may read are missing.</exception>
    public Task<QueryPage> ExecuteAsync(
        SemanticLayer layer,
        SemanticQuery query,
        QueryContext? context,
        QueryPageRequest request,
        SqlContext? caller = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return ExecuteAsync(query, layer, without: null, context, request, caller, cancellationToken);
    }

    /// <summary>
    /// Reads one page of a list of members that AbcDw wrote the query of: the list as it can
    /// be read, in one go. A field of the list that cannot be found in the data is left out,
    /// and the page says which and why. Everything else is as <see cref="ExecuteAsync(SemanticQuery, QueryContext?, QueryPageRequest, SqlContext?, CancellationToken)"/>
    /// has it: the same rights, the same checks, and one statement to the database.
    /// </summary>
    /// <param name="list">The list, as <see cref="MemberList.Of"/> wrote it. It is read from the definitions and the mappings it was written from.</param>
    /// <param name="context">The restrictions the application requires for whoever asks, and the filters that person has set.</param>
    /// <param name="request">Which page: the node <see cref="MemberList.Node"/>, under the row of the values chosen when segments are named.</param>
    /// <param name="caller">Who asked, for what records it. It gives no leave to read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The page with what the list came to show, or a page that says why it was not read.</returns>
    /// <remarks>
    /// Leaving a field out is settled while the query is found in the data, which reads
    /// nothing of any member: the database is asked once for the rows, of the fields that are left.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit of the request is out of range.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer, or those that record what a query may read, are missing.</exception>
    public async Task<MemberListPage> ExecuteAsync(
        MemberList list,
        QueryContext? context,
        QueryPageRequest request,
        SqlContext? caller = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        var shown = list;
        var page = await ExecuteAsync(
            list.Query,
            list.Layer,
            inTheWay =>
            {
                if (shown.Without(inTheWay) is not { } fewer)
                {
                    return null;
                }

                shown = fewer;
                return fewer.Query;
            },
            context,
            request,
            caller,
            cancellationToken);
        return new() { Page = page, Fields = shown.Fields, LeftOut = shown.LeftOut };
    }

    /// <param name="layer">The definitions and the mappings to read from, when whoever asks has read them already. Null to read them now.</param>
    /// <param name="without">
    /// For a query AbcDw wrote itself: given what is in the way of it, the query to ask in its
    /// place, or null when there is none and what is in the way is to be told. Null for a
    /// query that is asked as it is written.
    /// </param>
    private async Task<QueryPage> ExecuteAsync(
        SemanticQuery query,
        SemanticLayer? layer,
        Func<IReadOnlyList<BindingDiagnostic>, SemanticQuery?>? without,
        QueryContext? context,
        QueryPageRequest request,
        SqlContext? caller,
        CancellationToken cancellationToken)
    {
        var (refused, ready) = await PrepareAsync(query, layer, without, context, request, caller, cancellationToken);
        if (ready is not { } read)
        {
            return refused!;
        }

        QueryPage Refused(string code, string message, string? physical = null) => new()
        {
            Node = request.Node,
            Failure = new(code, message) { Physical = physical },
            Offset = request.Offset,
            Limit = request.Limit,
            Version = read.Version,
        };

        SqlReadResult answer;
        try
        {
            answer = await sql.QueryAsync(read.Compiled.Query, caller, cancellationToken);
        }
        catch (SnapshotReadsRequiredException)
        {
            // It was on a moment ago: someone turned it off in between.
            return Refused(
                QueryPageFailureCode.SnapshotReadsOff,
                "The database does not give a statement one view of the data. An administrator can turn consistent reads on " +
                "for the database on the Administration page.");
        }

        catch (SqlNumberOutOfRangeException)
        {
            // What works a number out: a sum, an average, or a calculation, wherever in the expression it stands.
            static bool WorksOut(PlannedExpression? expression) => expression switch
            {
                PlannedMeasure measure => measure.Aggregate is "sum" or "average" || WorksOut(measure.Argument),
                PlannedRelatedValue { Measure: var measure } => measure.Aggregate is "sum" or "average" || WorksOut(measure.Argument),
                PlannedFunction function => function.Function is "add" or "subtract" or "multiply" or "divide" || function.Arguments.Any(WorksOut),
                PlannedRank rank => WorksOut(rank.Value),
                _ => false,
            };
            var worked = read.Node.Outputs.Where(output => WorksOut(output.Value)).Select(output => $"'{output.Id}'").ToArray();
            return Refused(
                QueryPageFailureCode.NumberOutOfRange,
                $"A number worked out for node '{read.Node.Id}' does not fit what holds it: a sum or another decimal of more than " +
                "28 digits, a whole number beyond 64 bits, a division whose first number has more than sixteen digits before its " +
                "decimal point, or a product whose numbers have more than thirteen and fourteen. Nothing was given less exactly " +
                "in its place. " +
                (worked.Length > 0
                    ? $"The outputs that add up, divide, or calculate are {string.Join(", ", worked)}."
                    : "It is worked out by a condition, and by nothing a row shows."));
        }

        if (answer.BrokenKeyCheck is { } broken)
        {
            var check = read.Compiled.Checks[broken];
            return Refused(
                QueryPageFailureCode.KeyDoesNotHold,
                $"The dataset population '{check.Population}' is mapped to has more than one row for the same key, or a row with " +
                "an empty key. An entity would be counted twice, so nothing was read. Remove the rows that repeat or lack a " +
                "key, or map the population to a dataset that holds one row for each entity.",
                $"{check.Relation.Schema}.{check.Relation.Name} ({string.Join(", ", check.Columns.Select(column => column.Name))})");
        }

        if (answer.MissingRows is { } missing)
        {
            // The same is said whether the row was never there, is there no longer, or is outside what may be read.
            return Refused(
                QueryPageFailureCode.PathNotFound,
                $"The row of node '{read.Compiled.Above[missing]}' that node '{read.Node.Id}' was asked under is not a row of that node " +
                "now. Read the page it was taken from again.");
        }

        return new()
        {
            Node = read.Node.Id,
            Version = read.Version,
            Columns = read.Columns,
            Rows = answer.Rows
                .Select(row => new QueryPageRow(
                    read.Compiled.Identity.ToDictionary(part => part.Component, part => QueryCompiler.AsKind(row[part.Place], part.Kind)),
                    read.Compiled.Shown.ToDictionary(output => output.Id, output => QueryCompiler.AsKind(row[output.Place], output.Kind)))
                {
                    Shown = read.Compiled.Represented.ToDictionary(
                        output => output.Id, output => QueryCompiler.AsKind(row[output.Place], output.Kind)),
                })
                .ToArray(),
            Representations = read.Node.Outputs
                .Where(output => output.ShownField is not null)
                .Select(output => new QueryPageRepresentation(
                    output.Id, output.Entity!, output.ShownField!, output.Shown?.Kind, output.NotShown))
                .ToArray(),
            Children = read.Node.Children.Select(child => new QueryPageChild(child.Node.Id, child.Scope, child.Through)).ToArray(),
            Offset = request.Offset,
            Limit = request.Limit,
            HasMore = answer.HasMore,
            Total = answer.TotalRows,
        };
    }

    /// <summary>
    /// The statement <see cref="ExecuteAsync"/> would run for a page, without running it, with
    /// the kind of each value it sends and no value: for reading what is asked of the
    /// database. Null when the page would be refused before a statement is written.
    /// </summary>
    /// <remarks>It names tables and columns, so it is for those who may know where data is kept.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit of the request is out of range.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer, or those that record what a query may read, are missing.</exception>
    public async Task<SqlReadStatementText?> GetStatementAsync(
        SemanticQuery query,
        QueryContext? context,
        QueryPageRequest request,
        SqlContext? caller = null,
        CancellationToken cancellationToken = default) =>
        (await PrepareAsync(query, given: null, without: null, context, request, caller, cancellationToken)).Ready is { } read
            ? await sql.QueryAsync(new GetReadStatementQuery(read.Compiled.Query), caller, cancellationToken)
            : null;

    /// <summary>A page that is ready to be read: its node, what it shows, and the read that gives it.</summary>
    private sealed record ReadyPage(PlannedNode Node, IReadOnlyList<QueryColumn> Columns, QueryCompiler.Compiled Compiled, string Version);

    /// <summary>
    /// Everything that comes before a page is read: the query is described and found in the
    /// data as both are now, the database is looked at for what reading needs, and the node
    /// is turned into one read. It gives the page that says why not, or what is ready.
    /// </summary>
    /// <param name="given">The definitions and the mappings to read from, or null to read them now.</param>
    /// <param name="without">Gives the query to ask in place of one that something is in the way of, or null. Null for a query that is asked as it is written.</param>
    private async Task<(QueryPage? Refused, ReadyPage? Ready)> PrepareAsync(
        SemanticQuery query,
        SemanticLayer? given,
        Func<IReadOnlyList<BindingDiagnostic>, SemanticQuery?>? without,
        QueryContext? context,
        QueryPageRequest request,
        SqlContext? caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset, nameof(request.Offset));
        if (request.Limit is < 1 or > QueryPageRequest.MaxLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.Limit), request.Limit, $"The limit must be between 1 and {QueryPageRequest.MaxLimit}.");
        }

        string? version = null;
        (QueryPage?, ReadyPage?) Refused(string code, string message, QueryPageFailure? with = null) => (
            new()
            {
                Node = request.Node,
                Failure = (with ?? new QueryPageFailure(code, message)) with { Code = code, Message = message },
                Offset = request.Offset,
                Limit = request.Limit,
                Version = version,
            },
            null);

        var layer = given ?? await GetAsync(caller, cancellationToken);
        var description = query.Describe(layer.Model, context);
        if (!description.IsValid)
        {
            return Refused(
                QueryPageFailureCode.InvalidQuery,
                "The query asks for something the semantic layer does not have, or cannot give that way.",
                new("", "") { Errors = description.Errors });
        }

        // Nothing is read with more than the consumer's rights because the way to read as the consumer is missing.
        if (!sql.Dialect.RunsAsRoles
            || !await sql.QueryAsync(new RunAsRoutineExistsQuery(AbcDwRoles.ConsumerReads), caller, cancellationToken))
        {
            return Refused(
                QueryPageFailureCode.ConsumerReadsNotSetUp,
                "The database lacks what a query is read through as the consumer. An administrator can set the database up " +
                "again on the Administration page, which makes it and changes nothing else.");
        }

        if (!await sql.QueryAsync(new GetSnapshotReadsQuery(), caller, cancellationToken))
        {
            return Refused(
                QueryPageFailureCode.SnapshotReadsOff,
                "The database does not give a statement one view of the data, so a count and the total it is a share of " +
                "could be of two moments. An administrator can turn consistent reads on for the database on the " +
                "Administration page.");
        }

        var catalog = await DatabaseCatalog.ReadAsync(sql, layer, caller, cancellationToken);
        var binding = query.Bind(layer, catalog, context);

        // A query AbcDw wrote itself is asked again without what is in the way of it, for as long as whoever wrote
        // it has another to ask. Each is found in the same data, and nothing of any row is read for it.
        while (binding.Plan is null && binding.Description.IsValid && without?.Invoke(binding.Diagnostics) is { } fewer)
        {
            query = fewer;
            binding = query.Bind(layer, catalog, context);
        }

        if (binding.Plan is not { } plan)
        {
            return Refused(
                QueryPageFailureCode.NotBound,
                "Something the query asks for is not found in the data as it is mapped now.",
                new("", "") { Errors = binding.Description.Errors, Diagnostics = binding.Diagnostics });
        }

        // What the page is read from, as a mark. A request that carries the mark of the page its
        // rows above were taken from is answered only while nothing of that has changed.
        version = VersionOf(plan, context);
        if (request.Version is { } seen && seen != version)
        {
            return Refused(
                QueryPageFailureCode.StaleRequest,
                "The definitions, the columns, or what narrows the query from outside has changed since the rows this page is " +
                "asked under were read. Read the pages above it again.");
        }

        if (Find(plan.Root, request.Node) is not { } node)
        {
            return Refused(QueryPageFailureCode.NodeNotFound, $"The query has no node '{request.Node}'.");
        }

        if (!IsPathOf(node, request.Ancestors))
        {
            return Refused(
                QueryPageFailureCode.InvalidPath,
                $"The rows given as those above node '{request.Node}' are not the rows it is under: the node is read under " +
                (node.Ancestors.Count == 0
                    ? "no row."
                    : $"a row of each of {string.Join(", ", node.Ancestors.Select(above => $"'{above.Node}'"))}, each told by every part of its identity."));
        }

        QueryCompiler.Compiled compiled;
        try
        {
            compiled = new QueryCompiler(plan, catalog).Compile(node, request.Ancestors, request.Offset, request.Limit, request.IncludeTotal);
        }
        catch (NotSupportedException notYet)
        {
            return Refused(QueryPageFailureCode.NotReadYet, notYet.Message);
        }

        return (null, new(node, FindDescription(binding.Description.Root!, node.Id)!.Columns, compiled, version));
    }

    /// <summary>
    /// A mark of what a plan was made from and the context it was asked under: another text
    /// for another state of any definition, mapping, or column the query reads, or that what
    /// narrows it reads, for other restrictions or filters, and for other path filters:
    /// another selection, another way, or another answer to whether a match is needed. It
    /// tells states apart and says nothing of what either holds.
    /// </summary>
    /// <remarks>
    /// Each thing is written with its length before it, so that no two contexts come to the
    /// same text: what one condition states cannot be read as the start of the next thing.
    /// </remarks>
    private static string VersionOf(QueryPlan plan, QueryContext? context)
    {
        static string Told(params string[] said) => string.Concat(said.Select(each => $"{each.Length}:{each}"));

        var parts = plan.Dependencies.Select(part => Told(part.Kind, part.Id, part.Signature))
            .Concat((context?.Restrictions ?? []).Select(each => Told("restriction", each.Id, each.Entity, ExpressionText.Write(each.Condition))))
            .Concat((context?.Filters ?? []).Select(each => Told("filter", each.Id, each.Entity, ExpressionText.Write(each.Condition))))
            .Concat((context?.PathFilters ?? []).Select(each => Told(
                "pathFilter", each.Id, each.RequireMatch ? "match" : "no match", Told([.. each.Through]), ExpressionText.Write(each.Condition))));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Concat(parts)));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private static PlannedNode? Find(PlannedNode node, string id) =>
        node.Id == id ? node : node.Children.Select(child => Find(child.Node, id)).FirstOrDefault(found => found is not null);

    private static QueryNodeDescription? FindDescription(QueryNodeDescription node, string id) =>
        node.Id == id ? node : node.Children.Select(child => FindDescription(child.Node, id)).FirstOrDefault(found => found is not null);

    /// <summary>
    /// Whether the rows a request gives are the rows a node is under: one for each node above
    /// it, in order, each with every part of its identity and nothing else, each part nothing
    /// or a value of its kind.
    /// </summary>
    private static bool IsPathOf(PlannedNode node, IReadOnlyList<QueryRowKey> given) =>
        given.Count == node.Ancestors.Count
        && node.Ancestors.Zip(given).All(pair =>
            pair.First.Node == pair.Second.Node
            && pair.Second.Identity.Count == pair.First.Identity.Count
            && pair.First.Identity.All(part =>
                pair.Second.Identity.TryGetValue(part.Component, out var value)
                && (value is null ? part.IsNullable : IsOfKind(value, part.Kind))));

    private static bool IsOfKind(object value, ValueKind kind) => kind switch
    {
        ValueKind.Text => value is string,
        ValueKind.Integer => value is long or int or short,
        ValueKind.Number => value is decimal or double or float or long or int or short,
        ValueKind.Boolean => value is bool,
        ValueKind.Date => value is DateOnly,
        ValueKind.DateTime => value is DateTime,
        _ => false,
    };
}
