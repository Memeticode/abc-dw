using System.Data.Common;

namespace AbcDw;

/// <summary>
/// Registers, changes, and removes transformations, reads what is registered, says what the database
/// makes of a SELECT statement that is to be an input, and compares a registered
/// transformation with the database.
/// </summary>
/// <remarks>
/// <para>
/// Every change is one <see cref="BatchCommand"/>, so a transformation is never left half
/// made. The <c>Plan</c> methods return that batch without running it, for use with
/// <see cref="PreviewBatchQuery"/> or as part of a larger batch.
/// </para>
/// <para>
/// The first command of each such batch shares the lock that a refresh run holds for itself,
/// as <see cref="DataRefreshController"/> describes. So a transformation cannot be registered
/// or removed while a run is going on, however the batch is run, and a preview says so.
/// </para>
/// <para>
/// Registering records the definition and creates its five SQL objects, as
/// <see cref="DataTransformationInternalDefinition"/> describes them. It copies no rows: the
/// transformation's table is empty until the transformation is refreshed.
/// </para>
/// <para>
/// A transformation whose SQL holds the tags of incremental SQL has two objects more, the view
/// of its incremental query and the procedure that adds and changes rows from it, as
/// <see cref="DataTransformationIncrementalFragment"/> describes. They are made, made again,
/// and dropped with the incremental SQL, by registering, changing, and removing.
/// </para>
/// <para>
/// A transformation has validations, which <see cref="DataValidationController"/> keeps.
/// Registering gives it the first one, <see cref="DataValidation.HasRows"/>, and more can be
/// added. Their views read the transformation's table, so they are made again when the table
/// gets a column, and they go when the transformation is removed.
/// </para>
/// </remarks>
public sealed class DataTransformationController(ISqlDbController sql)
{
    // Reading what is registered

    /// <summary>The registered transformations, in order of their IDs.</summary>
    /// <remarks>
    /// The order is worked out here and not by the database, because the engines do not agree
    /// on where an underscore or a digit comes among letters.
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the transformations do not exist.</exception>
    public async Task<IReadOnlyList<DataTransformationSummary>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(DataTransformationRegistry.Transformations, [], [], context, cancellationToken);
        return rows
            .Select(DataTransformationRegistry.ToSummary)
            .OrderBy(transformation => transformation.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Reads a transformation as it is registered: its definition, with the columns as its
    /// table has them and the revision it is at. Null when there is none of that ID.
    /// </summary>
    public async Task<DataTransformation?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataTransformationRegistry.Transformations,
            DataTransformationRegistry.TransformationIs(id),
            [],
            context,
            cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var revision = DataTransformationRegistry.ToSummary(rows[0]).Revision;
        var revisions = await ReadAllAsync(
            DataTransformationRegistry.Revisions,
            DataTransformationRegistry.RevisionIs(id, revision),
            [],
            context,
            cancellationToken);
        if (revisions.Count == 0)
        {
            throw new InvalidOperationException(
                $"The SQL of revision {revision} of transformation '{id}' is not recorded.");
        }

        var columns = await ReadAllAsync(
            DataTransformationRegistry.Columns,
            DataTransformationRegistry.OfTransformation(id),
            DataTransformationRegistry.ColumnOrder,
            context,
            cancellationToken);
        var identity = await ReadAllAsync(
            DataTransformationRegistry.IdentityColumns,
            DataTransformationRegistry.RevisionIs(id, revision),
            [],
            context,
            cancellationToken);
        var fragments = await ReadAllAsync(
            DataTransformationRegistry.IncrementalFragments,
            DataTransformationRegistry.RevisionIs(id, revision),
            [],
            context,
            cancellationToken);
        var tags = await ReadAllAsync(
            DataTransformationTagRegistry.Assignments,
            DataTransformationTagRegistry.OfTransformation(id),
            [],
            context,
            cancellationToken);
        return DataTransformationRegistry.ToTransformation(
            rows[0],
            revisions[0],
            columns,
            identity.Count == 0 ? null : DataTransformationRegistry.IdentityColumnOf(identity[0]),
            fragments,
            tags.Select(row => DataTransformationTagRegistry.ToAssignment(row).TagId).Order().ToArray());
    }

    /// <summary>
    /// The revisions of a registered transformation, the newest first: the SQL of each, who
    /// made it, when and why, and the columns it gave the table. Empty when there is no such
    /// transformation.
    /// </summary>
    /// <remarks>
    /// The first is the current one. The table holds what the revision it was last refreshed
    /// at produced, which is the current one only once it has been refreshed since. What the
    /// transformation was called at each revision, and the changes that made no revision, are
    /// what <see cref="GetChangesAsync"/> reads.
    /// </remarks>
    public async Task<IReadOnlyList<DataTransformationRevision>> GetRevisionsAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var revisions = await ReadAllAsync(
            DataTransformationRegistry.Revisions, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken);
        var columns = (await ReadAllAsync(
                DataTransformationRegistry.RevisionColumns,
                DataTransformationRegistry.OfTransformation(id),
                [],
                context,
                cancellationToken))
            .ToLookup(DataTransformationRegistry.RevisionOf);
        var identities = (await ReadAllAsync(
                DataTransformationRegistry.IdentityColumns,
                DataTransformationRegistry.OfTransformation(id),
                [],
                context,
                cancellationToken))
            .ToDictionary(DataTransformationRegistry.RevisionOf, DataTransformationRegistry.IdentityColumnOf);
        var fragments = (await ReadAllAsync(
                DataTransformationRegistry.IncrementalFragments,
                DataTransformationRegistry.OfTransformation(id),
                [],
                context,
                cancellationToken))
            .ToLookup(DataTransformationRegistry.RevisionOf);
        return revisions
            .OrderByDescending(DataTransformationRegistry.RevisionOf)
            .Select(row => DataTransformationRegistry.ToRevision(
                row,
                columns[DataTransformationRegistry.RevisionOf(row)].ToArray(),
                identities.TryGetValue(DataTransformationRegistry.RevisionOf(row), out var identity) ? identity : null,
                fragments[DataTransformationRegistry.RevisionOf(row)].ToArray()))
            .ToArray();
    }

    /// <summary>
    /// What the input of a registered transformation reads, in name order, as it was found
    /// when its current revision was registered. Empty when there is no such transformation.
    /// </summary>
    public async Task<IReadOnlyList<DataTransformationDependency>> GetDependenciesAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataTransformationRegistry.Dependencies,
            DataTransformationRegistry.OfTransformation(id),
            [],
            context,
            cancellationToken);

        // Put in order here and not by the database, as the transformations themselves are.
        return rows
            .Select(DataTransformationRegistry.ToDependency)
            .OrderBy(dependency => dependency.Relation.Schema, StringComparer.Ordinal)
            .ThenBy(dependency => dependency.Relation.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// The registered transformations with what the input of each reads, as it was found when
    /// its current revision was registered, and what the foreign keys of its table refer to,
    /// as a graph: what a transformation is built on, what is built on something, and the
    /// order to refresh in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A foreign key counts as reading what it refers to. A transformation whose rows refer to
    /// the rows of another is refreshed after it, so that a row it refers to is there first.
    /// </para>
    /// <para>
    /// The transformations are read first and what they read second. So a transformation that
    /// is being removed at that moment can be in the graph as one that reads nothing, and one
    /// that is being registered is not in it at all.
    /// </para>
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the transformations do not exist.</exception>
    public async Task<DataTransformationGraph> GetGraphAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var transformations = await ReadAllAsync(DataTransformationRegistry.Transformations, [], [], context, cancellationToken);
        var reads = (await ReadAllAsync(DataTransformationRegistry.Dependencies, [], [], context, cancellationToken))
            .Select(row => (Id: DataTransformationRegistry.TransformationOf(row), Read: DataTransformationRegistry.ToDependency(row)))
            .Concat((await ReadForeignKeysAsync(context, cancellationToken))
                .Select(foreignKey => (Id: foreignKey.TransformationId, Read: foreignKey.Constraint.Target!.Dependency)))
            .ToLookup(pair => pair.Id, pair => pair.Read);
        return new DataTransformationGraph(transformations
            .Select(row => DataTransformationRegistry.ToSummary(row).Id)
            .ToDictionary(id => id, id => (IReadOnlyList<DataTransformationDependency>)reads[id].ToArray()));
    }

    /// <summary>
    /// What a transformation depends on besides what its input reads: what the foreign keys of
    /// its table refer to.
    /// </summary>
    private async Task<IReadOnlyList<DataTransformationDependency>> ReadReferredToAsync(
        string id, SqlContext? context, CancellationToken cancellationToken) =>
        (await GetConstraintsAsync(id, context, cancellationToken))
            .Where(constraint => constraint.Target is not null)
            .Select(constraint => constraint.Target!.Dependency)
            .ToArray();

    /// <summary>The foreign keys the tables of the transformations have, of every transformation.</summary>
    private async Task<IReadOnlyList<DataTransformationRegistry.RecordedConstraint>> ReadForeignKeysAsync(
        SqlContext? context, CancellationToken cancellationToken)
    {
        var constraints = await ReadAllAsync(
            DataTransformationRegistry.Constraints,
            DataTransformationRegistry.ConstraintKindIs(DataTransformationConstraintKind.ForeignKey),
            [],
            context,
            cancellationToken);
        if (constraints.Count == 0)
        {
            return [];
        }

        // The tables of the columns and targets are small, and hold nothing else that is asked for here.
        var columns = await ReadAllAsync(DataTransformationRegistry.ConstraintColumns, [], [], context, cancellationToken);
        var targets = await ReadAllAsync(DataTransformationRegistry.ConstraintTargets, [], [], context, cancellationToken);
        return DataTransformationRegistry.ToConstraints(constraints, columns, targets)
            .Where(foreignKey => foreignKey.DroppedSequence is null && foreignKey.Constraint.Target is not null)
            .ToArray();
    }

    /// <summary>
    /// The foreign keys of other transformations that refer to the table of a transformation,
    /// in order of those transformations' IDs and then of when each was added. Empty when none do.
    /// </summary>
    /// <param name="id">The transformation referred to.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Each foreign key with the transformation whose table has it.</returns>
    /// <remarks>
    /// While rows of those tables refer to a row of this one, a refresh of it that would leave
    /// that row out fails.
    /// </remarks>
    public async Task<IReadOnlyList<(string TransformationId, DataTransformationConstraint ForeignKey)>> GetReferringAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var table = DataTransformationInternalDefinition.OutputTableOf(id);
        return (await ReadForeignKeysAsync(context, cancellationToken))
            .Where(foreignKey => foreignKey.Constraint.Target!.Table == table)
            .Select(foreignKey => (foreignKey.TransformationId, foreignKey.Constraint))
            .ToArray();
    }

    // Looking at a SELECT statement before it is registered

    /// <summary>
    /// Asks the database what a SELECT statement returns and what it reads, without running
    /// it for its rows, and refuses a statement that cannot be the input of a transformation.
    /// </summary>
    /// <param name="inputSql">One SELECT statement in the database engine's own SQL.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">No SQL was given.</exception>
    /// <exception cref="InvalidOperationException">
    /// The statement is not valid or is more than one statement, a column has no name, a name
    /// the model cannot use, or the name of another column, the statement cannot be made into
    /// a view, or it reads something other than a registered dataset, a reference, or the
    /// table of a transformation. When the fault has a place in the statement, the exception
    /// is a <see cref="SqlStatementException"/> that tells it.
    /// </exception>
    /// <exception cref="NotSupportedException">A column's type has no data kind.</exception>
    /// <remarks>
    /// <para>
    /// What a statement reads is known to the database only of a view. So the statement is
    /// made into a view in a transaction that is then undone: nothing is left behind, and
    /// while it lasts the database does the work of creating a view.
    /// </para>
    /// <para>
    /// What the database engine itself provides, such as its own functions and its catalog, is
    /// not recorded by the database as something a view reads. So a statement can use those,
    /// and they are not among what it is said to read.
    /// </para>
    /// <para>
    /// SQL that holds the tags of incremental SQL is looked at as its full query, which is the
    /// SQL with every tag left out: that is what says which columns the transformation has. A
    /// fault is at the same place in the SQL as in the full query. What the incremental query
    /// reads besides is found when the transformation is registered or changed.
    /// </para>
    /// </remarks>
    public Task<DataTransformationInspection> InspectAsync(
        string inputSql, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        InspectAsync(FullSqlOf(inputSql), "input", context, cancellationToken);

    /// <summary>The full query of SQL that someone wrote, which is the SQL itself when it has no tags.</summary>
    /// <exception cref="ArgumentException">The SQL holds something that was meant to be a tag and is not written as one.</exception>
    private static string FullSqlOf(string? inputSql)
    {
        // A tag that is not written as one would be left in, and the database would say something about braces.
        DataTransformationIncrementalFragment.TagsIn(inputSql ?? "");
        return DataTransformationIncrementalFragment.FullSqlOf(inputSql ?? "");
    }

    /// <summary>
    /// Asks the database what a SELECT statement returns and what it reads, as
    /// <see cref="InspectAsync(string, SqlContext, CancellationToken)"/> does, for a statement
    /// that is held to what an input may read without being one, such as a validation.
    /// </summary>
    /// <param name="inputSql">One SELECT statement in the database engine's own SQL.</param>
    /// <param name="reader">What the statement is to be, as a refusal names it: <c>input</c> or <c>validation</c>.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<DataTransformationInspection> InspectAsync(
        string inputSql, string reader, SqlContext? context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(inputSql))
        {
            throw new ArgumentException("There is no SQL to look at.");
        }

        await RequireRegistryAsync(context, cancellationToken);
        await AbcDwRoles.RequireAsync(sql, context, cancellationToken);

        // What the database looks at has the values of the variables the SQL names, as its view will.
        inputSql = (await ValuesForAsync([inputSql], context, cancellationToken)).Apply(inputSql);
        var columns = await sql.QueryAsync(new GetQueryColumnsQuery(inputSql), context, cancellationToken);
        var (_, reads) = await DescribeAsViewAsync(inputSql, context, cancellationToken);
        return new DataTransformationInspection(
            columns, await RequireManagedAsync(reads, reader, inputSql, context, cancellationToken));
    }

    /// <summary>
    /// What a statement reads, as what each is to AbcDw, after checking that every one of them
    /// is a registered dataset, a reference, or the table of a registered transformation.
    /// </summary>
    /// <param name="reads">The relations the statement reads, as the database tells them of its view.</param>
    /// <param name="reader">What the statement is, as a refusal names it.</param>
    /// <param name="inputSql">The statement, in which the place of what is refused is looked for.</param>
    /// <param name="context">Who is asking and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="SqlStatementException">The statement reads something else.</exception>
    private async Task<IReadOnlyList<DataTransformationDependency>> RequireManagedAsync(
        IReadOnlyList<SqlObjectName> reads, string reader, string inputSql, SqlContext? context, CancellationToken cancellationToken)
    {
        var dependencies = new List<DataTransformationDependency>();
        var unmanaged = new List<SqlObjectName>();
        foreach (var relation in reads)
        {
            var dependency = DataTransformationDependency.Of(relation);
            if (dependency is not null && await IsManagedAsync(dependency, context, cancellationToken))
            {
                dependencies.Add(dependency);
            }
            else
            {
                unmanaged.Add(relation);
            }
        }

        if (unmanaged.Count > 0)
        {
            var linked = unmanaged
                .Where(relation => relation.Schema.StartsWith(DataSource.LinkedSchemaPrefix, StringComparison.Ordinal))
                .ToList();
            // The place is where the first of them is named, as it is likeliest to have been written.
            var first = unmanaged[0];
            throw SqlStatementException.Naming(
                $"The {reader} reads {string.Join(", ", unmanaged.Select(Label))}, which " +
                $"{(unmanaged.Count == 1 ? "is" : "are")} not a registered dataset, a reference, or the table of a " +
                $"transformation. {("aeiou".Contains(reader[0]) ? "An" : "A")} {reader} can read nothing else." +
                (linked.Count > 0
                    ? $" A table in a schema like {linked[0].Schema} is what stands behind a dataset: read the " +
                      $"dataset itself, in {DataSource.SchemaPrefix}{linked[0].Schema[DataSource.LinkedSchemaPrefix.Length..]}."
                    : ""),
                inputSql,
                [Label(first), sql.Dialect.Quote(first), $"{first.Schema}.{sql.Dialect.Quote(first.Name)}", first.Name]);
        }

        return dependencies;
    }

    /// <summary>
    /// What a definition reads: what its full query reads, and, for one that can be refreshed
    /// incrementally, what its incremental query reads besides, in name order. The incremental
    /// query is looked at as the full query was, and has to return the same columns.
    /// </summary>
    /// <param name="transformation">The definition, which has passed <see cref="DataTransformation.Check"/>.</param>
    /// <param name="full">What the database said about its full query.</param>
    /// <param name="shaping">
    /// The commands that give the transformation's table the columns the definition gives it,
    /// in a database that does not have the table so yet. The incremental query may read that
    /// table, so it is looked at with them done, in a transaction that is then undone.
    /// </param>
    /// <param name="context">Who is asking and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="ArgumentException">The incremental query does not return the columns the full query returns.</exception>
    /// <exception cref="InvalidOperationException">
    /// The incremental query is not valid, is more than one statement, cannot be made into a
    /// view, or reads something other than a registered dataset, a reference, the table of a
    /// transformation, or the transformation's own table. Or a command that shapes the table
    /// is refused, as it is while a refresh runs.
    /// </exception>
    /// <remarks>
    /// The transformation's own table is not among what it reads: the incremental query reads
    /// it to tell what the table already holds, and nothing is refreshed before itself. A fault
    /// of the incremental query is told without its place, which would be a place in a text
    /// nobody wrote as it stands.
    /// </remarks>
    private async Task<IReadOnlyList<DataTransformationDependency>> InspectIncrementalAsync(
        DataTransformation transformation,
        DataTransformationInspection full,
        IReadOnlyList<ISqlCommand> shaping,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        if (transformation.IncrementalSql is not { } written)
        {
            return full.Dependencies;
        }

        var id = transformation.Id;
        var incrementalSql = written.Trim();
        var (columns, reads) = await DescribeIncrementalAsync(id, incrementalSql, shaping, context, cancellationToken);

        if (!columns.Select(column => column.Name).SequenceEqual(full.Columns.Select(column => column.Name)))
        {
            throw new ArgumentException(
                $"The incremental query of transformation '{id}' must return the columns its SQL returns without the " +
                $"incremental SQL, in the same order: {Names(full.Columns)}. It returns {Names(columns)}.");
        }

        foreach (var (incremental, whole) in columns.Zip(full.Columns))
        {
            if (incremental.DataKind != whole.DataKind)
            {
                throw new ArgumentException(
                    $"Column '{whole.Name.Name}' of transformation '{id}' holds {incremental.DataKind} values in its " +
                    $"incremental query, and {whole.DataKind} values without the incremental SQL.");
            }
        }

        // The batch is over by now: what is asked next is asked outside it, and waits for nothing it held.
        var besides = await RequireManagedIncrementalAsync(id, reads, incrementalSql, context, cancellationToken);
        return full.Dependencies
            .Concat(besides)
            .DistinctBy(dependency => dependency.Relation)
            .OrderBy(dependency => dependency.Relation.Schema, StringComparer.Ordinal)
            .ThenBy(dependency => dependency.Relation.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// What the database says an incremental query returns and reads, asked in a transaction
    /// that is then undone, after the commands that give the transformation's table the shape
    /// the query is to be looked at with. None of them for the table as it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The query is not valid, is more than one statement, or cannot be made into a view, or a
    /// command that shapes the table is refused.
    /// </exception>
    private async Task<(IReadOnlyList<SqlColumn> Columns, IReadOnlyList<SqlObjectName> Reads)> DescribeIncrementalAsync(
        string id,
        string incrementalSql,
        IReadOnlyList<ISqlCommand> shaping,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        incrementalSql = (await ValuesForAsync([incrementalSql], context, cancellationToken)).Apply(incrementalSql);
        var scratch = new SqlObjectName(DataTransformationInternalDefinition.InputSchema, $"v_inspect_{Guid.NewGuid():N}");
        await using var batch = await sql.BeginBatchAsync(context, cancellationToken: cancellationToken);
        foreach (var command in shaping)
        {
            await batch.ExecuteAsync(command, cancellationToken);
        }

        try
        {
            var columns = await batch.QueryAsync(new GetQueryColumnsQuery(incrementalSql), cancellationToken);
            await batch.ExecuteAsync(
                new CreateOrReplaceViewCommand(new SqlView { Name = scratch, Definition = incrementalSql }), cancellationToken);
            return (columns, await batch.QueryAsync(new GetViewDependenciesQuery(scratch), cancellationToken));
        }
        catch (Exception refused) when (refused is InvalidOperationException or NotSupportedException or DbException)
        {
            throw new InvalidOperationException(
                $"The incremental query of transformation '{id}' cannot be used. {refused.Message}", refused);
        }
    }

    /// <summary>
    /// What an incremental query reads besides the table of its own transformation, after
    /// checking that each is something an input may read. A refusal is told without a place.
    /// </summary>
    private async Task<IReadOnlyList<DataTransformationDependency>> RequireManagedIncrementalAsync(
        string id, IReadOnlyList<SqlObjectName> reads, string incrementalSql, SqlContext? context, CancellationToken cancellationToken)
    {
        var own = DataTransformationInternalDefinition.OutputTableOf(id);
        try
        {
            return await RequireManagedAsync(
                reads.Where(read => read != own).ToArray(), "incremental query", incrementalSql, context, cancellationToken);
        }
        catch (SqlStatementException unmanaged)
        {
            throw new InvalidOperationException(unmanaged.Message);
        }
    }

    /// <summary>
    /// Checks that transformations would not read each other in a circle with one of them
    /// reading what is given, going by the record of what each reads as it is.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="reads">What it is to read, what the foreign keys of its table refer to included.</param>
    /// <param name="done">What is being done to it, as the refusal says it: <c>registered</c> or <c>changed</c>.</param>
    /// <param name="context">Who is asking and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="InvalidOperationException">They would.</exception>
    private async Task RequireNoCircleAsync(
        string id,
        IReadOnlyList<DataTransformationDependency> reads,
        string done,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var graph = (await GetGraphAsync(context, cancellationToken)).With(id, reads);
        if (graph.GetCycle(id) is { Count: > 0 } circle)
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot be {done} because transformations would then read each other " +
                $"in a circle: {DataTransformationGraph.DescribeCycle(circle)}.");
        }
    }

    /// <summary>
    /// Everything the input of a transformation may read, with the columns of each, in name
    /// order: the registered datasets, the references with the tables that record their
    /// changes, and the tables of the registered transformations.
    /// </summary>
    /// <remarks>
    /// The columns of a dataset and of a transformation are the registered ones, and those of
    /// a reference are read from its table. So this is what <see cref="InspectAsync"/> lets an
    /// input read, as far as the registry knows it: a dataset whose view is gone is still
    /// listed. It is meant for offering names while SQL is written, and decides nothing.
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the transformations and datasets do not exist.</exception>
    public async Task<IReadOnlyList<DataTransformationReadable>> GetReadableAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        await AbcDwDatabase.RequireTablesAsync(sql, [DataSourceRegistry.DatasetColumns], context, cancellationToken);
        var readable = new List<(SqlObjectName Relation, IReadOnlyList<SqlColumn> Columns)>();

        var datasetColumns = (await ReadAllAsync(
                DataSourceRegistry.DatasetColumns, [], DataSourceRegistry.ColumnOrder, context, cancellationToken))
            .ToLookup(DataSourceRegistry.DatasetOf);
        foreach (var row in await ReadAllAsync(DataSourceRegistry.Datasets, [], [], context, cancellationToken))
        {
            var dataset = DataSourceRegistry.ToDataset(row, datasetColumns[DataSourceRegistry.KeyOf(row)], []);
            readable.Add((dataset.Relation, dataset.Columns));
        }

        // A reference is whatever tables its schema holds, so those are asked of the database.
        foreach (var name in await sql.QueryAsync(new GetTablesQuery(ReferenceData.Schema), context, cancellationToken))
        {
            if (await sql.QueryAsync(new GetTableQuery(name), context, cancellationToken) is { } table)
            {
                readable.Add((name, table.Columns));
            }
        }

        var columns = (await ReadAllAsync(
                DataTransformationRegistry.Columns, [], DataTransformationRegistry.ColumnOrder, context, cancellationToken))
            .ToLookup(DataTransformationRegistry.TransformationOf, DataTransformationRegistry.ToColumn);

        // A table with an identity key has that column too, which an input can read like the others.
        var identities = (await ReadAllAsync(DataTransformationRegistry.IdentityColumns, [], [], context, cancellationToken))
            .ToDictionary(
                identity => (DataTransformationRegistry.TransformationOf(identity), DataTransformationRegistry.RevisionOf(identity)),
                DataTransformationRegistry.IdentityColumnOf);
        foreach (var row in await ReadAllAsync(DataTransformationRegistry.Transformations, [], [], context, cancellationToken))
        {
            var summary = DataTransformationRegistry.ToSummary(row);
            IEnumerable<SqlColumn> key = identities.TryGetValue((summary.Id, summary.Revision), out var identity)
                ? [IdentityKey(identity)]
                : [];
            readable.Add((DataTransformationInternalDefinition.OutputTableOf(summary.Id), [.. key, .. columns[summary.Id]]));
        }

        return readable
            .OrderBy(each => each.Relation.Schema, StringComparer.Ordinal)
            .ThenBy(each => each.Relation.Name, StringComparer.Ordinal)
            .Select(each => new DataTransformationReadable(DataTransformationDependency.Of(each.Relation)!, each.Columns))
            .ToArray();
    }

    /// <summary>
    /// Which of some relations the input of a transformation may read, each as what it is to
    /// an input, in the order given: the ones that are the view of a registered dataset, a
    /// table of the references, or the table of a registered transformation.
    /// </summary>
    /// <param name="relations">The relations asked after.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <remarks>
    /// A relation is among them exactly where <see cref="GetReadableAsync(SqlContext?, CancellationToken)"/>
    /// lists it. No column is read, and a kind of thing is looked up only where a relation
    /// asked after could be of that kind, each kind in one go: this is for what asks after a
    /// few relations often, as every page of a query does.
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the transformations and the datasets do not exist.</exception>
    public async Task<IReadOnlyList<DataTransformationDependency>> GetReadableAsync(
        IReadOnlyCollection<SqlObjectName> relations, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relations);
        await AbcDwDatabase.RequireTablesAsync(
            sql, [DataTransformationRegistry.Transformations, DataSourceRegistry.Datasets], context, cancellationToken);

        // What a relation would be is told by its schema. Whether there is such a thing is what is looked up.
        var asked = relations.Select(DataTransformationDependency.Of).OfType<DataTransformationDependency>().ToArray();
        bool IsAsked(DataTransformationDependencyKind kind) => asked.Any(each => each.Kind == kind);
        var there = new HashSet<SqlObjectName>();
        if (IsAsked(DataTransformationDependencyKind.SourceDataset))
        {
            foreach (var row in await ReadAllAsync(DataSourceRegistry.Datasets, [], [], context, cancellationToken))
            {
                var (sourceId, datasetId) = DataSourceRegistry.KeyOf(row);
                there.Add(SourceDataset.RelationOf(sourceId, datasetId));
            }
        }

        if (IsAsked(DataTransformationDependencyKind.Reference))
        {
            // A reference is whatever tables its schema holds, so those are asked of the database.
            there.UnionWith(await sql.QueryAsync(new GetTablesQuery(ReferenceData.Schema), context, cancellationToken));
        }

        if (IsAsked(DataTransformationDependencyKind.Transformation))
        {
            foreach (var row in await ReadAllAsync(DataTransformationRegistry.Transformations, [], [], context, cancellationToken))
            {
                there.Add(DataTransformationInternalDefinition.OutputTableOf(DataTransformationRegistry.ToSummary(row).Id));
            }
        }

        return asked.Where(each => there.Contains(each.Relation)).ToArray();
    }

    /// <summary>
    /// Reads a page of the rows the table of a registered transformation holds: what was
    /// published when it was last refreshed.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many rows to skip before the first one returned.</param>
    /// <param name="sorts">The order of the rows. When none is given, the order of the merge key.</param>
    /// <remarks>
    /// The rows have the transformation's columns, after its identity key when it has one,
    /// which can be sorted and filtered by like the others.
    /// </remarks>
    /// <param name="filters">
    /// What a row has to meet to be among the rows, every one of them. With none, all rows
    /// are. The total the answer gives is of the rows that meet them.
    /// </param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">
    /// A column to sort or filter by is not one of the transformation's, cannot be sorted by,
    /// or cannot be compared the way a filter asks, or a filter lacks the value it needs.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, or its table is gone or no longer has the
    /// registered columns.
    /// </exception>
    public async Task<SqlRowSet> GetRowsAsync(
        string id,
        int limit,
        int offset = 0,
        IReadOnlyList<SqlSort>? sorts = null,
        IReadOnlyList<SqlFilter>? filters = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        var columns = transformation.TableColumns;
        SqlColumn Registered(SqlColumnName name) =>
            columns.FirstOrDefault(column => column.Name == name)
            ?? throw new ArgumentException($"Transformation '{id}' has no column named '{name.Name}'.");
        foreach (var sort in sorts ?? [])
        {
            SqlRowRules.CheckSort(Registered(sort.Column));
        }

        // A filter that cannot be applied is the request's fault and is said so here, before
        // the database is asked and what goes wrong there is taken for the table's.
        foreach (var filter in filters ?? [])
        {
            SqlRowRules.CheckFilter(filter, Registered(filter.Column));
        }

        var query = new GetRowsQuery(DataTransformationInternalDefinition.OutputTableOf(id), limit, offset)
        {
            Columns = columns.Select(column => column.Name).ToArray(),
            Filters = filters ?? [],
            Sorts = sorts is { Count: > 0 } ? sorts : transformation.MergeKeyColumns.Select(column => new SqlSort(column)).ToArray(),
        };
        try
        {
            return await sql.QueryAsync(query, context, cancellationToken);
        }
        catch (Exception unreadable) when (unreadable is ArgumentException or DbException)
        {
            throw new InvalidOperationException($"The rows of transformation '{id}' could not be read. {unreadable.Message}");
        }
    }

    /// <summary>
    /// Runs a SELECT statement that could be the input of a transformation and returns the
    /// first rows it returns, with how many it returns in all. Nothing is registered or kept.
    /// </summary>
    /// <param name="inputSql">One SELECT statement in the database engine's own SQL.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">
    /// The statement cannot be the input of a transformation, as <see cref="InspectAsync"/>
    /// tells, or the database refused to run it.
    /// </exception>
    /// <exception cref="TimeoutException">The statement ran longer than a statement is given.</exception>
    /// <remarks>
    /// Only SQL that passes <see cref="InspectAsync"/> is run, so it is one statement that
    /// reads nothing but registered datasets, references, and tables of transformations. It
    /// is run as a view that is made in a transaction and undone with it, and the statement
    /// does run: one that reads another server reads it now. Of SQL that holds the tags of
    /// incremental SQL, the full query is run.
    /// </remarks>
    public async Task<SqlRowSet> PreviewRowsAsync(
        string inputSql, int limit, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var fullSql = FullSqlOf(inputSql);
        await InspectAsync(fullSql, "input", context, cancellationToken);
        return await ReadAsViewAsync(fullSql, limit, context, cancellationToken);
    }

    /// <summary>
    /// Runs the incremental query of a definition against the table of its transformation as
    /// the table is now, and returns the first rows it returns, with how many it returns in
    /// all: what an incremental refresh would add or change at this moment. Nothing is
    /// registered or kept.
    /// </summary>
    /// <param name="id">The transformation, which is registered: its table is what the incremental query reads.</param>
    /// <param name="inputSql">The SQL of the definition, with its tags.</param>
    /// <param name="fragments">Its incremental SQL, one piece for each tag.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="context">Who is asking and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">
    /// The tags and the pieces do not go together, as <see cref="DataTransformationIncrementalFragment.Check"/>
    /// tells, or there is no incremental SQL.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, the incremental query cannot be used with its
    /// table as it is, as it cannot when it reads a column a change is yet to give the table,
    /// it reads something it may not, or the database refused to run it.
    /// </exception>
    /// <exception cref="TimeoutException">The statement ran longer than a statement is given.</exception>
    public async Task<SqlRowSet> PreviewIncrementalRowsAsync(
        string id,
        string inputSql,
        IReadOnlyList<DataTransformationIncrementalFragment> fragments,
        int limit,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        DataTransformation.CheckId(id);
        DataTransformationIncrementalFragment.Check(id, inputSql ?? "", fragments);
        if (fragments.Count == 0)
        {
            throw new ArgumentException($"Transformation '{id}' has no incremental SQL, so it has no incremental query to run.");
        }

        await RequireRegistryAsync(context, cancellationToken);
        await AbcDwRoles.RequireAsync(sql, context, cancellationToken);
        if (!await IsRegisteredAsync(id, context, cancellationToken))
        {
            throw new InvalidOperationException(
                $"The incremental query of transformation '{id}' reads against the table of the transformation, which " +
                "is there once the transformation is registered. Its rows can be looked at then.");
        }

        var incrementalSql = DataTransformationIncrementalFragment.IncrementalSqlOf(inputSql!, fragments).Trim();
        var (_, reads) = await DescribeIncrementalAsync(id, incrementalSql, [], context, cancellationToken);
        await RequireManagedIncrementalAsync(id, reads, incrementalSql, context, cancellationToken);
        return await ReadAsViewAsync(incrementalSql, limit, context, cancellationToken);
    }

    /// <summary>
    /// Runs a SELECT statement as a view that is made in a transaction and undone with it, and
    /// returns the first rows it returns, with how many it returns in all. It is for a
    /// statement that has been looked at already and found to read only what it may.
    /// </summary>
    /// <remarks>
    /// The statement was written by a user, so the view belongs to the engineer's role and is
    /// read as that role: what it reads, and whatever it calls, has the rights of that role
    /// and no others, whatever the login AbcDw connects with may do.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The database refused to run the statement.</exception>
    /// <exception cref="TimeoutException">The statement ran longer than <see cref="PreviewStatementTimeout"/>.</exception>
    internal async Task<SqlRowSet> ReadAsViewAsync(
        string inputSql, int limit, SqlContext? context, CancellationToken cancellationToken)
    {
        inputSql = (await ValuesForAsync([inputSql], context, cancellationToken)).Apply(inputSql);
        var scratch = new SqlObjectName(DataTransformationInternalDefinition.InputSchema, $"v_inspect_{Guid.NewGuid():N}");
        await using var batch = await sql.BeginBatchAsync(context, PreviewStatementTimeout, cancellationToken);
        try
        {
            await batch.ExecuteAsync(
                new CreateOrReplaceViewCommand(
                    new SqlView { Name = scratch, Definition = inputSql.Trim(), Owner = AbcDwRoles.Engineer }),
                cancellationToken);
            return await batch.QueryAsync(new GetRowsQuery(scratch, limit) { RunAs = AbcDwRoles.UserSql }, cancellationToken);
        }
        catch (DbException refused)
        {
            throw new InvalidOperationException($"The rows of the SQL could not be read. {refused.Message}", refused);
        }
    }

    /// <summary>How long the database is given to return the first rows of SQL that is being looked at.</summary>
    public static TimeSpan PreviewStatementTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The commands that give what holds SQL users wrote to the engineer's role, in a
    /// database that had transformations before it had the role: the input view of every
    /// transformation and the view of every validation, as the database has them, and the
    /// procedure that loads each table, which is made again to run as the role.
    /// </summary>
    internal async Task<IReadOnlyList<ISqlCommand>> PlanRunAsEngineerAsync(CancellationToken cancellationToken)
    {
        var commands = new List<ISqlCommand>();
        foreach (var listed in await ListAsync(cancellationToken: cancellationToken))
        {
            if (await GetAsync(listed.Id, cancellationToken: cancellationToken) is not { } transformation)
            {
                continue;
            }

            var objects = new DataTransformationInternalDefinition(
                transformation, sql.Dialect, await ValuesOfAsync(transformation, null, cancellationToken));
            var views = ViewsOf(objects)
                .Select(view => view.Name)
                .Concat((await ReadValidationsAsync(transformation.Id, null, cancellationToken))
                    .Select(DataValidationView.NameOf));
            foreach (var name in views)
            {
                // A view that is missing is a problem of its own, which is said where the transformation is shown.
                if (await sql.QueryAsync(new GetViewQuery(name), cancellationToken: cancellationToken) is { } view)
                {
                    commands.Add(new CreateOrReplaceViewCommand(
                        new SqlView { Name = name, Definition = view.Definition, Owner = AbcDwRoles.Engineer }));
                }
            }

            commands.Add(new CreateOrReplaceProcedureCommand(objects.LoadProcedure));
            if (objects.UpsertProcedure is { } upsert)
            {
                commands.Add(new CreateOrReplaceProcedureCommand(upsert));
            }
        }

        return commands;
    }

    /// <summary>
    /// The procedures of the registered transformations that the database does not have as
    /// AbcDw generates them from what is registered: one that is missing, one whose body is
    /// another, as it is in a database whose procedures were made by a version of AbcDw that
    /// wrote them differently or changed by hand, and one that runs as another role. Each is
    /// given as it is to be, in order of the transformations and then create, load, delete,
    /// and last the one that adds and changes rows from an incremental query, where there is one.
    /// </summary>
    /// <remarks>
    /// Setting the database up makes them again, as <see cref="AbcDwDatabase.PlanSetUpAsync"/>
    /// describes. The tables are not looked at, and neither are the input views.
    /// </remarks>
    internal async Task<IReadOnlyList<SqlProcedure>> GetOutdatedProceduresAsync(CancellationToken cancellationToken)
    {
        var outdated = new List<SqlProcedure>();
        foreach (var listed in await ListAsync(cancellationToken: cancellationToken))
        {
            if (await GetAsync(listed.Id, cancellationToken: cancellationToken) is not { } transformation)
            {
                continue;
            }

            var objects = await ObjectsOfAsync(transformation, null, null, null, null, cancellationToken);
            foreach (var procedure in ProceduresOf(objects))
            {
                if (await GetDifferenceAsync(procedure, null, cancellationToken) is not null)
                {
                    outdated.Add(procedure);
                }
            }
        }

        return outdated;
    }

    /// <summary>
    /// How a procedure in the database differs from the one AbcDw generates, as the end of a
    /// sentence about it, or null when it is that procedure.
    /// </summary>
    private async Task<string?> GetDifferenceAsync(
        SqlProcedure procedure, SqlContext? context, CancellationToken cancellationToken)
    {
        try
        {
            var actual = await sql.QueryAsync(new GetProcedureQuery(procedure.Name), context, cancellationToken);
            if (actual is null)
            {
                return "is missing.";
            }

            if (actual.Definition != procedure.Definition)
            {
                return "is not the one AbcDw generates for what is registered.";
            }

            if (sql.Dialect.RunsAsRoles && actual.RunsAs != procedure.RunsAs)
            {
                return procedure.RunsAs is { } role
                    ? $"does not run as role {role}, so what the input calls has the rights of whoever refreshes it."
                    : $"runs as role {actual.RunsAs}, and is to run as whoever calls it.";
            }

            return null;
        }
        catch (NotSupportedException changed)
        {
            // A procedure of AbcDw's takes no parameters, so there is nothing in one that
            // the model cannot describe.
            return $"is not the one AbcDw generates for what is registered. {changed.Message}";
        }
    }

    // Registering and removing

    /// <summary>
    /// Registers a transformation: records its definition and what its input reads, creates
    /// its input view, its three procedures, and its table, and gives it its first validation,
    /// that the table has rows, all of it or none. The table is empty until the transformation
    /// is refreshed, and the validation has yet to be checked until then.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The definition breaks a rule that <see cref="DataTransformation.Check"/> checks, its
    /// columns are not the ones its SQL returns, in the same order and of the same kinds, or
    /// its incremental query does not return those columns.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A transformation of that ID is registered already, something else has a name one of
    /// its objects would have, its SQL cannot be the input of a transformation, as
    /// <see cref="InspectAsync"/> tells, its incremental query cannot be used, or
    /// transformations would read each other in a circle with it.
    /// </exception>
    /// <exception cref="NotSupportedException">A column of the SQL has a type no data kind represents.</exception>
    /// <exception cref="SqlBatchException">The database refused a step, or a refresh is running.</exception>
    /// <remarks>
    /// A transformation that can be refreshed incrementally is given two objects more: the view
    /// of its incremental query and the procedure that adds and changes rows from it. That
    /// query may read the transformation's own table, which is not there yet, so it is looked
    /// at in a transaction in which the table is created and which is then undone.
    /// </remarks>
    public async Task RegisterAsync(
        DataTransformation transformation, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanRegisterAsync(transformation, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that register the transformation, with what its input reads as it is now.</summary>
    /// <remarks>
    /// Every check that registering makes is made here, and nothing is created. So this is
    /// also how a definition is checked before it is registered: it throws what
    /// <see cref="RegisterAsync"/> would throw, and what it returns can be given to
    /// <see cref="PreviewBatchQuery"/> to see what the database makes of each step.
    /// </remarks>
    public async Task<BatchCommand> PlanRegisterAsync(
        DataTransformation transformation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        transformation.Check();
        var id = transformation.Id;
        if (await GetAsync(id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Transformation '{id}' is already registered.");
        }

        // What is recorded is the definition as its table has it: a column of the merge key
        // always has a value, and a text column of it has the size a key can have.
        var values = await ValuesOfAsync(transformation, context, cancellationToken);
        var objects = new DataTransformationInternalDefinition(transformation, sql.Dialect, values);
        var inputSql = transformation.InputSql.Trim();
        var registered = new DataTransformation
        {
            Id = id,
            Name = Given(transformation.Name),
            Description = Given(transformation.Description),
            InputSql = inputSql,
            IncrementalFragments = DataTransformationIncrementalFragment.InOrder(inputSql, transformation.IncrementalFragments),
            Columns = objects.Columns,
            MergeKeyColumns = transformation.MergeKeyColumns,
            IdentityColumn = transformation.IdentityColumn,
            LoadStrategy = transformation.LoadStrategy,
            Revision = 1,
        };

        // Its first validation, which every transformation starts with.
        var hasRows = DataValidation.HasRows(DataValidationSubject.Transformation(id), objects.OutputTable.Name, sql.Dialect);
        await RequireNamesAreFreeAsync(id, objects, DataValidationView.NameOf(hasRows), context, cancellationToken);
        var inspection = await InspectAsync(registered.FullSql, "input", context, cancellationToken);
        CheckColumns(registered, inspection.Columns);

        // Its table is not there yet, and its incremental query may read it.
        var reads = await InspectIncrementalAsync(
            registered, inspection, [new CreateTableCommand(objects.OutputTable)], context, cancellationToken);

        // An input can only read the table of a transformation that is registered already, so
        // this cannot happen while the record of what each one reads is right. It is checked
        // all the same, against the record as it is.
        await RequireNoCircleAsync(id, reads, "registered", context, cancellationToken);

        // Nothing is registered while a refresh runs. The procedure that creates the table
        // also creates the view of the validation, which reads the table.
        var made = ObjectsOf(transformation, [], [], [hasRows], values);
        ISqlCommand[] commands =
        [
            DataRefreshRegistry.ShareLock(),
            new CreateOrReplaceViewCommand(objects.InputView),
            .. DataTransformationRegistry.Insert(registered, reads, context),
            new CreateOrReplaceProcedureCommand(made.CreateProcedure),
            new CreateOrReplaceProcedureCommand(objects.LoadProcedure),
            new CreateOrReplaceProcedureCommand(made.DeleteProcedure),
            new ExecuteProcedureCommand(made.CreateProcedure.Name),
            .. MakeIncremental(objects),
            .. DataValidationRegistry.Insert(hasRows, DateTimeOffset.UtcNow, context),
        ];

        // The tags it is registered with are part of the entry that says it was registered.
        return new BatchCommand(
        [
            .. commands,
            .. await PlanTagsAsync(registered, transformation.TagIds ?? [], commands, DateTimeOffset.UtcNow, context, cancellationToken),
        ]);
    }

    /// <summary>
    /// The commands that make the view of a transformation's incremental query and the
    /// procedure that adds and changes rows from it, or make them again. None for a
    /// transformation that is not refreshed incrementally. The view may read the
    /// transformation's table, so they come once the table is there as it is to be.
    /// </summary>
    private static IEnumerable<ISqlCommand> MakeIncremental(DataTransformationInternalDefinition objects) =>
        objects.IncrementalView is { } view
            ? [new CreateOrReplaceViewCommand(view), new CreateOrReplaceProcedureCommand(objects.UpsertProcedure!)]
            : [];

    /// <summary>
    /// The commands that drop the view of a transformation's incremental query and the
    /// procedure that reads it. The view may read the transformation's table, so they come
    /// before the table is deleted.
    /// </summary>
    private static IEnumerable<ISqlCommand> DropIncremental(string id) =>
    [
        new DropObjectCommand(DataTransformationInternalDefinition.UpsertProcedureOf(id), SqlObjectKind.Procedure),
        new DropObjectCommand(DataTransformationInternalDefinition.IncrementalViewOf(id), SqlObjectKind.View),
    ];

    /// <summary>
    /// Reads what was done to a registered transformation, the latest first: that it was
    /// registered, and each change to it, each with who did it, when, and why, and with what
    /// it was called and which revision of its definition it was at from then on. Empty when
    /// there is no such transformation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The SQL and the columns of the revision an entry names are read with
    /// <see cref="GetRevisionsAsync"/>. A change to the name or the description is an entry
    /// that leaves the revision as it was.
    /// </para>
    /// <para>
    /// A transformation that was registered before changes were kept, and that was not
    /// changed since, has no entries. What is returned for it is the one entry that
    /// <see cref="DataTransformationChange.Unrecorded"/> makes of the transformation itself,
    /// of the kind <see cref="DataTransformationChangeKind.Existing"/>. Its revisions from
    /// before are kept, and are older than the revision that entry names.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<DataTransformationChange>> GetChangesAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataTransformationRegistry.Changes,
            DataTransformationRegistry.OfTransformation(id),
            DataTransformationRegistry.LatestChangeFirst,
            context,
            cancellationToken);
        if (rows.Count > 0)
        {
            // An entry that added an index or dropped one says which, also once the index is gone.
            var indexes = await ReadIndexesAsync(id, context, cancellationToken);
            var added = indexes.ToDictionary(index => index.AddedSequence, index => index.Index);
            var dropped = indexes
                .Where(index => index.DroppedSequence is not null)
                .ToDictionary(index => index.DroppedSequence!.Value, index => index.Index);
            var constraints = await ReadConstraintsAsync(id, context, cancellationToken);
            var given = constraints.ToDictionary(constraint => constraint.AddedSequence, constraint => constraint.Constraint);
            var taken = constraints
                .Where(constraint => constraint.DroppedSequence is not null)
                .ToDictionary(constraint => constraint.DroppedSequence!.Value, constraint => constraint.Constraint);
            var clearings = DataTransformationRegistry.ToClearings(await ReadAllAsync(
                DataTransformationRegistry.Clearings, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken));
            var tags = DataTransformationTagRegistry.ToChanges(await ReadAllAsync(
                DataTransformationTagRegistry.ChangeTags, DataTransformationTagRegistry.OfTransformation(id), [], context, cancellationToken));
            return rows
                .Select(DataTransformationRegistry.ToChange)
                .Select(change => change.Kind switch
                {
                    DataTransformationChangeKind.IndexAdded => change with { Index = added.GetValueOrDefault(change.Sequence) },
                    DataTransformationChangeKind.IndexDropped => change with { Index = dropped.GetValueOrDefault(change.Sequence) },
                    DataTransformationChangeKind.ConstraintAdded =>
                        change with { Constraint = given.GetValueOrDefault(change.Sequence) },
                    DataTransformationChangeKind.ConstraintDropped =>
                        change with { Constraint = taken.GetValueOrDefault(change.Sequence) },
                    _ => change,
                })

                // A change that could not be made to the table with its rows in it says which tables it cleared.
                .Select(change => clearings.TryGetValue(change.Sequence, out var cleared) ? change with { ClearedTables = cleared } : change)

                // An entry that gave the transformation tags, or took some, says which, by the names they had then.
                .Select(change => tags.TryGetValue(change.Sequence, out var tagged)
                    ? change with { TagsAdded = tagged.Added, TagsRemoved = tagged.Removed }
                    : change)
                .ToArray();
        }

        return await ReadUnrecordedAsync(id, context, cancellationToken) is { } existing ? [existing] : [];
    }

    /// <summary>
    /// What a transformation none of whose changes were recorded is now, as the entry that
    /// stands for it. Null when there is no such transformation.
    /// </summary>
    private async Task<DataTransformationChange?> ReadUnrecordedAsync(
        string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(
            DataTransformationRegistry.Transformations,
            DataTransformationRegistry.TransformationIs(id),
            [],
            context,
            cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        var summary = DataTransformationRegistry.ToSummary(rows[0]);
        var revisions = await ReadAllAsync(
            DataTransformationRegistry.Revisions,
            DataTransformationRegistry.RevisionIs(id, summary.Revision),
            [],
            context,
            cancellationToken);
        return revisions.Count == 0
            ? throw new InvalidOperationException(
                $"The SQL of revision {summary.Revision} of transformation '{id}' is not recorded.")
            : DataTransformationChange.Unrecorded(summary, DataTransformationRegistry.ToRevision(revisions[0], []));
    }

    /// <summary>
    /// The commands that add a change to a transformation to the record of its changes, as
    /// its next entry. None when the change leaves its name, its description, and its
    /// revision as they are.
    /// </summary>
    /// <param name="current">The transformation as it is registered now.</param>
    /// <param name="changed">The transformation as it is from then on.</param>
    /// <param name="at">When the change is made.</param>
    /// <param name="context">Who makes the change and why.</param>
    /// <param name="cancellationToken">Cancels the read of the entries there are.</param>
    /// <remarks>
    /// A transformation that was registered before changes were kept has no entries yet. It
    /// is given one first that says what it was until now, so that what this change did can
    /// be told.
    /// </remarks>
    private async Task<IReadOnlyList<ISqlCommand>> RecordChangeAsync(
        DataTransformation current,
        DataTransformation changed,
        DateTimeOffset at,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        if (!DataTransformationChange.Differ(current, changed))
        {
            return [];
        }

        var (commands, _) = await RecordEntryAsync(changed, DataTransformationChangeKind.Changed, at, context, cancellationToken);
        return commands;
    }

    /// <summary>
    /// The commands that add an entry to the record of a transformation's changes, as its
    /// next, and which entry that is.
    /// </summary>
    /// <param name="transformation">The transformation as it is from then on.</param>
    /// <param name="kind">What was done.</param>
    /// <param name="at">When it is done.</param>
    /// <param name="context">Who does it and why.</param>
    /// <param name="cancellationToken">Cancels the read of the entries there are.</param>
    /// <remarks>
    /// A transformation that was registered before changes were kept has no entries yet. It
    /// is given one first that says what it was until now.
    /// </remarks>
    private async Task<(IReadOnlyList<ISqlCommand> Commands, int Sequence)> RecordEntryAsync(
        DataTransformation transformation,
        DataTransformationChangeKind kind,
        DateTimeOffset at,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var recorded = await RegistryRow.ReadAllAsync(
            sql,
            DataTransformationRegistry.Changes,
            DataTransformationRegistry.SequenceColumns,
            DataTransformationRegistry.OfTransformation(transformation.Id),
            [],
            context,
            cancellationToken);

        var commands = new List<ISqlCommand>();
        var last = recorded.Count == 0 ? 0 : recorded.Max(DataTransformationRegistry.SequenceOf);
        if (last == 0 && await ReadUnrecordedAsync(transformation.Id, context, cancellationToken) is { } existing)
        {
            commands.Add(DataTransformationRegistry.Record(existing));
            last = existing.Sequence;
        }

        commands.Add(DataTransformationRegistry.Record(DataTransformationChange.Of(transformation, last + 1, kind, at, context)));
        return (commands, last + 1);
    }

    // Tags

    /// <summary>
    /// Which transformation is marked with which tags: for each transformation that has any,
    /// the numbers of its tags, in order. One that has none is not among them.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that record the transformations and their tags do not exist.</exception>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<int>>> GetTagIdsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(DataTransformationTagRegistry.Assignments, [], [], context, cancellationToken);
        return rows
            .Select(DataTransformationTagRegistry.ToAssignment)
            .GroupBy(marked => marked.TransformationId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<int>)group.Select(marked => marked.TagId).Order().ToArray(),
                StringComparer.Ordinal);
    }

    /// <summary>
    /// Marks a transformation with the tags given, and with no others: a tag it has and that
    /// is not among them is taken from it. Its definition stays as it is, at the revision it
    /// is at, and what was done is added to the record of its changes, with the names of the
    /// tags as they are now. Given the tags it has already, nothing is changed or recorded.
    /// </summary>
    /// <param name="id">The transformation's ID.</param>
    /// <param name="tagIds">The tags it is to be marked with, by their numbers, each once. Empty for none.</param>
    /// <param name="context">Who is doing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">A tag is listed twice.</exception>
    /// <exception cref="InvalidOperationException">The transformation is not registered, or there is no tag of one of the numbers.</exception>
    /// <exception cref="SqlBatchException">Another change to the transformation was recorded since it was read.</exception>
    /// <remarks>
    /// Unlike a change to its definition, this can be done while a refresh runs: a refresh
    /// does not look at tags.
    /// </remarks>
    public async Task SetTagsAsync(
        string id, IReadOnlyList<int> tagIds, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanSetTagsAsync(id, tagIds, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that mark the transformation with the tags given, or none when it has exactly those.</summary>
    public async Task<BatchCommand> PlanSetTagsAsync(
        string id, IReadOnlyList<int> tagIds, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tagIds);
        var current = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        return new BatchCommand(
            [.. await PlanTagsAsync(current, tagIds, [], DateTimeOffset.UtcNow, context, cancellationToken)]);
    }

    /// <summary>
    /// The commands that take a tag from every transformation that is marked with it, each
    /// with an entry in the record of the transformation's changes that says so: what
    /// deleting the tag does to them. None when no transformation is marked with it.
    /// </summary>
    internal async Task<IReadOnlyList<ISqlCommand>> PlanUntagAsync(
        DataTransformationTag tag, DateTimeOffset at, SqlContext? context, CancellationToken cancellationToken)
    {
        var commands = new List<ISqlCommand>();
        var marked = (await GetTagIdsAsync(context, cancellationToken))
            .Where(each => each.Value.Contains(tag.Id))
            .Select(each => each.Key)
            .Order(StringComparer.Ordinal);
        foreach (var id in marked)
        {
            if (await GetAsync(id, context, cancellationToken) is { TagIds: { } has } current)
            {
                commands.AddRange(await PlanTagsAsync(
                    current, has.Where(each => each != tag.Id).ToArray(), [], at, context, cancellationToken));
            }
        }

        return commands;
    }

    /// <summary>
    /// The commands that give a transformation the tags it is to have and take the others
    /// from it, and record which were given and taken. None when it has exactly those.
    /// </summary>
    /// <param name="transformation">
    /// The transformation as it is registered, with the tags it has, or as it is being
    /// registered, with none yet.
    /// </param>
    /// <param name="tagIds">The tags it is to be marked with, each once.</param>
    /// <param name="earlier">
    /// The commands of the same change that come before these, which may add to the record of
    /// the transformation's changes themselves.
    /// </param>
    /// <param name="at">When it is done.</param>
    /// <param name="context">Who does it and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <remarks>
    /// What was given and taken is recorded with an entry of the transformation's changes.
    /// When the commands before these end on the entry that says the transformation was
    /// registered or changed, it is that entry: the tags were said with the definition, in one
    /// act. Otherwise it is an entry of its own, the next, which says only that.
    /// </remarks>
    private async Task<IReadOnlyList<ISqlCommand>> PlanTagsAsync(
        DataTransformation transformation,
        IReadOnlyList<int> tagIds,
        IReadOnlyList<ISqlCommand> earlier,
        DateTimeOffset at,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var id = transformation.Id;
        DataTransformation.CheckTagIds(id, tagIds);
        var has = transformation.TagIds ?? [];
        var added = tagIds.Except(has).ToArray();
        var removed = has.Except(tagIds).ToArray();
        if (added.Length == 0 && removed.Length == 0)
        {
            return [];
        }

        var tags = (await new DataTransformationTagController(sql).ListAsync(context, cancellationToken))
            .ToDictionary(tag => tag.Id, tag => tag.Name);
        if (added.Where(tag => !tags.ContainsKey(tag)).Select(tag => (int?)tag).FirstOrDefault() is { } missing)
        {
            throw new InvalidOperationException($"There is no tag with the number {missing}.");
        }

        // By the names they have now, in order of those names, capitals aside.
        string[] Named(IEnumerable<int> these) => these
            .Select(tag => tags.GetValueOrDefault(tag, $"tag {tag}"))
            .OrderBy(DataTransformationTag.KeyOf, StringComparer.Ordinal)
            .ToArray();

        var commands = new List<ISqlCommand>();
        int sequence;
        switch (DataTransformationRegistry.LastRecorded(earlier))
        {
            case { Kind: DataTransformationChangeKind.Registered or DataTransformationChangeKind.Changed } said:
                sequence = said.Sequence;
                break;
            case { } last:
                sequence = last.Sequence + 1;
                commands.Add(DataTransformationRegistry.Record(last with
                {
                    Sequence = sequence,
                    Kind = DataTransformationChangeKind.TagsChanged,
                    ChangedAt = at,
                    ChangedBy = context?.User,
                    Comment = context?.Comment,
                }));
                break;
            default:
                (var entry, sequence) = await RecordEntryAsync(
                    transformation, DataTransformationChangeKind.TagsChanged, at, context, cancellationToken);
                commands.AddRange(entry);
                break;
        }

        commands.AddRange(removed.Select(tag => DataTransformationTagRegistry.Unassign(id, tag)));
        if (added.Length > 0)
        {
            commands.Add(DataTransformationTagRegistry.Assign(id, added));
        }

        commands.Add(DataTransformationTagRegistry.RecordChange(id, sequence, Named(added), Named(removed)));
        return commands;
    }

    // Constraints

    /// <summary>
    /// The constraints the table of a registered transformation has, in the order they were
    /// added. Empty when it has none, or there is no such transformation.
    /// </summary>
    /// <remarks>
    /// They are the ones that were added here, as they were recorded. Whether the table still
    /// has each of them is what <see cref="GetProblemsAsync"/> tells. The table's key, and the
    /// constraint that keeps its merge key unique beside an identity key, are not among them:
    /// those come with the table.
    /// </remarks>
    public async Task<IReadOnlyList<DataTransformationConstraint>> GetConstraintsAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        return (await ReadConstraintsAsync(id, context, cancellationToken))
            .Where(constraint => constraint.DroppedSequence is null)
            .Select(constraint => constraint.Constraint)
            .ToArray();
    }

    /// <summary>Every constraint the table of a transformation has or had, with the entries that added and dropped each.</summary>
    private async Task<IReadOnlyList<DataTransformationRegistry.RecordedConstraint>> ReadConstraintsAsync(
        string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var constraints = await ReadAllAsync(
            DataTransformationRegistry.Constraints, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken);
        if (constraints.Count == 0)
        {
            return [];
        }

        var columns = await ReadAllAsync(
            DataTransformationRegistry.ConstraintColumns, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken);
        var targets = await ReadAllAsync(
            DataTransformationRegistry.ConstraintTargets, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken);
        return DataTransformationRegistry.ToConstraints(constraints, columns, targets);
    }

    /// <summary>
    /// Holds the rows of a transformation's table to being unique in some of its columns: no
    /// two rows may hold the same values in them. Null counts as a value. A refresh whose rows
    /// would break that fails, and the table is left as it was.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="columns">
    /// The columns that are to be unique together. At least one. They are columns of the
    /// table: those the SQL returns, and its identity key when it has one.
    /// </param>
    /// <param name="context">Who is adding it and why, which the entry of the change records, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// The constraint is not given a name by the caller, as <see cref="DataTransformationConstraint.Name"/>
    /// describes, and makes no revision. It is judged when a load is done: a refresh in which a
    /// value passes from one row to another is not refused when no two rows hold it in the end.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, or the columns are unique already: they are its
    /// merge key or its identity key, or its table has a constraint that keeps them unique.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// No column is given, or more than <see cref="SqlIndexRules.MaxColumns"/>, one is given
    /// twice or is not a column of the table, or one holds JSON, binary values, text of any
    /// length, or text of more than <see cref="SqlColumnRules.MaxIndexedLength"/> characters.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database refused, which it does when rows of the table already hold the same values
    /// in the columns, or a refresh is running.
    /// </exception>
    public async Task AddUniqueConstraintAsync(
        string id, IReadOnlyList<SqlColumnName> columns, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanAddUniqueConstraintAsync(id, columns, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that keep the columns unique in the table of the transformation as it is now.</summary>
    public async Task<BatchCommand> PlanAddUniqueConstraintAsync(
        string id, IReadOnlyList<SqlColumnName> columns, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        if (columns.Count == 0)
        {
            throw new ArgumentException($"A unique constraint of transformation '{id}' needs at least one column.");
        }

        if (columns.Count > SqlIndexRules.MaxColumns)
        {
            throw new ArgumentException(
                $"A unique constraint of transformation '{id}' can have at most {SqlIndexRules.MaxColumns} columns, " +
                $"not {columns.Count}.");
        }

        var known = transformation.TableColumns.ToDictionary(column => column.Name);
        var given = new HashSet<SqlColumnName>();
        foreach (var name in columns)
        {
            if (!known.TryGetValue(name, out var column))
            {
                throw new ArgumentException(
                    $"The table of transformation '{id}' has no column named '{name.Name}' to keep unique.");
            }

            if (!given.Add(name))
            {
                throw new ArgumentException(
                    $"A unique constraint of transformation '{id}' cannot name column '{name.Name}' more than once.");
            }

            if (WhyNotIndexed(column) is { } reason)
            {
                throw new ArgumentException(
                    $"Column '{name.Name}' of transformation '{id}' cannot be kept unique: {reason}");
            }
        }

        var constraint = new DataTransformationConstraint(
            DataTransformationConstraint.NewName(DataTransformationConstraintKind.Unique),
            DataTransformationConstraintKind.Unique,
            columns.ToArray(),
            null);
        var words = constraint.Describe(transformation.TableColumns);

        // What is unique already needs no second rule to say so.
        if (given.SetEquals(transformation.MergeKeyColumns))
        {
            throw new InvalidOperationException(
                $"In the table of transformation '{id}', {words} already: {(columns.Count == 1 ? "it is" : "they are")} its merge key.");
        }

        if (transformation.IdentityColumn is { } identity && given.SetEquals([identity]))
        {
            throw new InvalidOperationException(
                $"In the table of transformation '{id}', {words} already: it is its identity key.");
        }

        return await PlanAddConstraintAsync(
            transformation,
            constraint,
            new CreateUniqueConstraintCommand(DataTransformationInternalDefinition.OutputTableOf(id), constraint.Name, constraint.Columns),
            context,
            cancellationToken);
    }

    /// <summary>
    /// Holds the rows of a transformation's table to a condition: a check. A row that holds
    /// null in a column the condition reads meets it. A refresh whose rows would break it
    /// fails, and the table is left as it was.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="condition">What the check asks of every row, as <see cref="SqlCheckCondition"/> describes.</param>
    /// <param name="context">Who is adding it and why, which the entry of the change records, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// The check is not given a name by the caller, as <see cref="DataTransformationConstraint.Name"/>
    /// describes, and makes no revision.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, or its table already has a check that asks the same.
    /// </exception>
    /// <exception cref="ArgumentException">The condition breaks a rule of <see cref="SqlCheckRules"/> for the table's columns.</exception>
    /// <exception cref="SqlBatchException">
    /// The database refused. That includes a check that rows of the table do not meet, which
    /// says how many and gives the keys of the first few. Also when a refresh is running.
    /// </exception>
    public async Task AddCheckAsync(
        string id, SqlCheckCondition condition, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanAddCheckAsync(id, condition, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that give the table of the transformation, as it is now, the check.</summary>
    public async Task<BatchCommand> PlanAddCheckAsync(
        string id, SqlCheckCondition condition, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        var table = DataTransformationInternalDefinition.OutputTableOf(id);
        SqlCheckRules.Check(table, transformation.TableColumns, condition);
        var constraint = new DataTransformationConstraint(
            DataTransformationConstraint.NewName(DataTransformationConstraintKind.Check),
            DataTransformationConstraintKind.Check,
            condition.Columns,
            condition);
        return await PlanAddConstraintAsync(
            transformation, constraint, new CreateCheckCommand(table, constraint.Name, condition), context, cancellationToken);
    }

    /// <summary>
    /// Holds the rows of a transformation's table to referring to rows of a reference or of
    /// another transformation: a foreign key. Each row then holds, in the columns that are
    /// given, the key of a row that is there, or null in one of them. A refresh whose rows
    /// would refer to a row that is not there fails, and the table is left as it was.
    /// </summary>
    /// <param name="id">The transformation whose table is to have the foreign key.</param>
    /// <param name="columns">
    /// The columns of its table that refer to the other: one for each column of the key that is
    /// referred to, paired with them in the order of <paramref name="targetColumns"/>.
    /// </param>
    /// <param name="targetKind">Whether a reference or a transformation is referred to.</param>
    /// <param name="targetId">The ID of the reference, or of a transformation other than this one.</param>
    /// <param name="targetColumns">
    /// The key that is referred to, its columns in any order: the key of a reference, or of a
    /// transformation its merge key or, when it has one, its identity key. Left out, the key
    /// of the reference, or the key of the transformation's table: its identity key when it has
    /// one, and its merge key otherwise.
    /// </param>
    /// <param name="context">Who is adding it and why, which the entry of the change records, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// <para>
    /// The foreign key is not given a name by the caller, as <see cref="DataTransformationConstraint.Name"/>
    /// describes, and makes no revision. A column refers to a key column that holds the same
    /// kind of value in the same size, as <see cref="ReferenceDataController.WhyNotReferring"/> tells.
    /// </para>
    /// <para>
    /// A row that rows of the table refer to cannot be deleted while they do. So a refresh of
    /// the transformation referred to that would leave such a row out fails, and a row of a
    /// reference that is referred to cannot be removed.
    /// </para>
    /// <para>
    /// A foreign key to another transformation makes this one depend on it, as reading its
    /// table would, as <see cref="GetGraphAsync"/> describes. So it is refused when the other
    /// is built on this one, which would make each depend on the other.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The transformation, or the one referred to, is not registered, the reference referred to
    /// does not exist, the one referred to is built on this one, or the table has a foreign key
    /// from the same columns to the same key already.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The transformation is to refer to itself, what is referred to is neither a reference nor
    /// a transformation, the columns are not one for each column of the key, one is given twice
    /// or is not a column of the table, the key columns are not a key of what is referred to,
    /// or a column does not hold what the key column it refers to holds.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database refused, which it does when rows of the table refer to rows that are not
    /// there, or a refresh is running.
    /// </exception>
    public async Task AddForeignKeyAsync(
        string id,
        IReadOnlyList<SqlColumnName> columns,
        DataTransformationDependencyKind targetKind,
        string targetId,
        IReadOnlyList<SqlColumnName>? targetColumns = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanAddForeignKeyAsync(id, columns, targetKind, targetId, targetColumns, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The commands that give the table of the transformation, as it is now, the foreign key.</summary>
    public async Task<BatchCommand> PlanAddForeignKeyAsync(
        string id,
        IReadOnlyList<SqlColumnName> columns,
        DataTransformationDependencyKind targetKind,
        string targetId,
        IReadOnlyList<SqlColumnName>? targetColumns = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        if (string.IsNullOrEmpty(targetId))
        {
            throw new ArgumentException(
                $"A foreign key of transformation '{id}' needs a reference or a transformation to refer to.");
        }

        // What is referred to: its table, its columns, and the keys a foreign key can refer to.
        SqlObjectName table;
        IReadOnlyList<SqlColumn> targetTableColumns;
        IReadOnlyList<SqlColumnName>[] keys;
        string what;
        switch (targetKind)
        {
            case DataTransformationDependencyKind.Reference:
                var reference = await new ReferenceDataController(sql).GetAsync(targetId, context, cancellationToken)
                    ?? throw new InvalidOperationException(
                        $"Reference '{targetId}', which transformation '{id}' is to refer to, does not exist.");
                table = reference.Table;
                targetTableColumns = reference.Columns;
                keys = [reference.KeyColumns];
                what = $"reference '{targetId}'";
                break;

            case DataTransformationDependencyKind.Transformation:
                if (targetId == id)
                {
                    throw new ArgumentException(
                        $"Transformation '{id}' cannot refer to its own table. A foreign key refers to the key of a " +
                        "reference or of another transformation.");
                }

                var other = await GetAsync(targetId, context, cancellationToken)
                    ?? throw new InvalidOperationException(
                        $"Transformation '{targetId}', which transformation '{id}' is to refer to, is not registered.");
                table = DataTransformationInternalDefinition.OutputTableOf(targetId);
                targetTableColumns = other.TableColumns;
                keys = other.IdentityColumn is { } identity ? [[identity], other.MergeKeyColumns] : [other.MergeKeyColumns];
                what = $"transformation '{targetId}'";
                break;

            default:
                throw new ArgumentException(
                    $"A foreign key of transformation '{id}' refers to a reference or to a transformation, not to " +
                    $"{targetKind}.");
        }

        // A key, all of it and nothing else, each column of it once, in any order.
        var asked = targetColumns ?? keys[0];
        var key = keys.FirstOrDefault(candidate =>
                asked.Count == candidate.Count && asked.Distinct().Count() == candidate.Count && asked.All(candidate.Contains))
            ?? throw new ArgumentException(
                $"A foreign key to {what} refers to " +
                (keys.Length == 1
                    ? $"its key, which is {Listed(keys[0])},"
                    : $"its identity key, {Listed(keys[0])}, or to its merge key, {Listed(keys[1])},") +
                $" and not to {(asked.Count == 0 ? "no columns" : Listed(asked))}.");

        if (columns.Count != key.Count)
        {
            throw new ArgumentException(
                $"A foreign key to {Listed(key)} of {what} needs one column for each of them, not " +
                $"{(columns.Count == 1 ? "1 column" : $"{columns.Count} columns")}.");
        }

        var known = transformation.TableColumns.ToDictionary(column => column.Name);
        var keyColumns = targetTableColumns.ToDictionary(column => column.Name);
        var given = new HashSet<SqlColumnName>();
        for (var i = 0; i < columns.Count; i++)
        {
            if (!known.TryGetValue(columns[i], out var column))
            {
                throw new ArgumentException(
                    $"The table of transformation '{id}' has no column named '{columns[i].Name}' to refer to {what} with.");
            }

            if (!given.Add(columns[i]))
            {
                throw new ArgumentException(
                    $"A foreign key of transformation '{id}' cannot use column '{columns[i].Name}' more than once.");
            }

            if (ReferenceDataController.WhyNotReferring(column, keyColumns[asked[i]], canBeResized: false) is { } reason)
            {
                throw new ArgumentException(
                    $"Column '{columns[i].Name}' of transformation '{id}' cannot refer to '{asked[i].Name}' of {what}: {reason}");
            }
        }

        // Kept in the order of the key that is referred to, whatever order it was asked for in,
        // so that the same foreign key is always written, and told apart, the same way.
        var referring = asked
            .Select((target, i) => (Target: target, Column: columns[i]))
            .ToDictionary(pair => pair.Target, pair => pair.Column);
        var constraint = new DataTransformationConstraint(
            DataTransformationConstraint.NewName(DataTransformationConstraintKind.ForeignKey),
            DataTransformationConstraintKind.ForeignKey,
            key.Select(target => referring[target]).ToArray(),
            null,
            new DataTransformationForeignKeyTarget(table, key.ToArray()));

        // A transformation is refreshed after what it refers to, so the two cannot refer to each
        // other, or to each other through others.
        if (targetKind is DataTransformationDependencyKind.Transformation
            && (await GetGraphAsync(context, cancellationToken)).GetUpstream(targetId, transitive: true)
                .Any(read => read.Kind is DataTransformationDependencyKind.Transformation && read.Id == id))
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot refer to transformation '{targetId}', because '{targetId}' is built on " +
                $"'{id}'. Each would then have to be refreshed before the other.");
        }

        return await PlanAddConstraintAsync(
            transformation,
            constraint,
            new CreateForeignKeyCommand(DataTransformationInternalDefinition.OutputTableOf(id), constraint.ToForeignKey()),
            context,
            cancellationToken);

        static string Listed(IEnumerable<SqlColumnName> names) => string.Join(", ", names.Select(name => name.Name));
    }

    /// <summary>
    /// The commands that add a constraint to the table of a transformation: the entry in its
    /// changes, the record of the constraint, and the constraint itself.
    /// </summary>
    private async Task<BatchCommand> PlanAddConstraintAsync(
        DataTransformation transformation,
        DataTransformationConstraint constraint,
        ISqlCommand create,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var id = transformation.Id;

        // A second one that asks the same would keep nothing out that the first does not.
        if ((await GetConstraintsAsync(id, context, cancellationToken)).Any(constraint.SameAs))
        {
            throw new InvalidOperationException(
                $"The table of transformation '{id}' already has the constraint that " +
                $"{constraint.Describe(transformation.TableColumns)}.");
        }

        // Nothing is changed while a refresh runs.
        var (entries, sequence) = await RecordEntryAsync(
            transformation, DataTransformationChangeKind.ConstraintAdded, DateTimeOffset.UtcNow, context, cancellationToken);
        return new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            .. entries,
            .. DataTransformationRegistry.InsertConstraint(id, constraint, sequence),

            // The procedure that creates the table gives it its constraints.
            .. await RemakeTableProceduresAsync(
                transformation,
                null,
                [.. await GetConstraintsAsync(id, context, cancellationToken), constraint],
                null,
                context,
                cancellationToken),
            create,
        ]);
    }

    /// <summary>
    /// Takes a constraint away from the table of a transformation. The rows and the columns
    /// are left as they are, and rows can then hold what it kept out. It is added to the record
    /// of the transformation's changes, as an entry of the kind
    /// <see cref="DataTransformationChangeKind.ConstraintDropped"/>.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="constraint">The name of the constraint, as <see cref="GetConstraintsAsync"/> reports it.</param>
    /// <param name="context">Who is dropping it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The transformation is not registered, or its table has no constraint of that name.</exception>
    /// <exception cref="SqlBatchException">The database refused, or a refresh is running.</exception>
    public async Task DropConstraintAsync(
        string id, string constraint, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropConstraintAsync(id, constraint, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that take the constraint away from the table of the transformation as it is now.</summary>
    public async Task<BatchCommand> PlanDropConstraintAsync(
        string id, string constraint, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        var dropped = (await GetConstraintsAsync(id, context, cancellationToken)).FirstOrDefault(existing => existing.Name == constraint)
            ?? throw new InvalidOperationException($"The table of transformation '{id}' has no constraint named '{constraint}'.");
        var table = DataTransformationInternalDefinition.OutputTableOf(id);

        var (entries, sequence) = await RecordEntryAsync(
            transformation, DataTransformationChangeKind.ConstraintDropped, DateTimeOffset.UtcNow, context, cancellationToken);
        return new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            .. entries,
            DataTransformationRegistry.DropConstraint(id, constraint, sequence),
            .. await RemakeTableProceduresAsync(
                transformation,
                null,
                (await GetConstraintsAsync(id, context, cancellationToken)).Where(each => each.Name != constraint).ToArray(),
                null,
                context,
                cancellationToken),
            dropped.Kind switch
            {
                DataTransformationConstraintKind.Unique => new DropUniqueConstraintCommand(table, constraint),
                DataTransformationConstraintKind.ForeignKey => new DropForeignKeyCommand(table, constraint),
                _ => new DropCheckCommand(table, constraint),
            },
        ]);
    }

    // Indexes

    /// <summary>
    /// The indexes the table of a registered transformation has, in the order they were
    /// added. Empty when it has none, or there is no such transformation.
    /// </summary>
    /// <remarks>
    /// They are the ones that were added here, as they were recorded. Whether the table still
    /// has each of them is what <see cref="GetProblemsAsync"/> tells. The index that keeps the
    /// table's key, and the one that keeps its merge key unique beside an identity key, are
    /// not among them: those come with the table.
    /// </remarks>
    public async Task<IReadOnlyList<DataTransformationIndex>> GetIndexesAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        return (await ReadIndexesAsync(id, context, cancellationToken))
            .Where(index => index.DroppedSequence is null)
            .Select(index => index.Index)
            .ToArray();
    }

    /// <summary>Every index the table of a transformation has or had, with the entries that added and dropped each.</summary>
    private async Task<IReadOnlyList<DataTransformationRegistry.RecordedIndex>> ReadIndexesAsync(
        string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var indexes = await ReadAllAsync(
            DataTransformationRegistry.Indexes, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken);
        if (indexes.Count == 0)
        {
            return [];
        }

        var columns = await ReadAllAsync(
            DataTransformationRegistry.IndexColumns, DataTransformationRegistry.OfTransformation(id), [], context, cancellationToken);
        return DataTransformationRegistry.ToIndexes(indexes, columns);
    }

    /// <summary>
    /// Gives the table of a transformation an index: an ordered copy of some of its columns,
    /// which makes finding and sorting its rows by them faster. The rows are left as they are.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="columns">
    /// The columns the index is ordered by, most significant first, each from the smallest
    /// value to the largest or the other way round. At least one is needed. They are columns
    /// of the table: those the SQL returns, and its identity key when it has one.
    /// </param>
    /// <param name="context">Who is adding it and why, which the entry of the change records, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// <para>
    /// The index is not given a name by the caller. It gets one that no other index has, as
    /// <see cref="DataTransformationIndex.Name"/> describes, which <see cref="GetIndexesAsync"/>
    /// then reports with it.
    /// </para>
    /// <para>
    /// An index is no part of what produces the rows, so it makes no revision. It is added to
    /// the record of the transformation's changes, as an entry of the kind
    /// <see cref="DataTransformationChangeKind.IndexAdded"/>. The index is not unique.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, or its table already has an index ordered by the
    /// same columns in the same way.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// No column is given, or more than <see cref="SqlIndexRules.MaxColumns"/>, one is given
    /// twice or is not a column of the table, or one holds JSON, binary values, text of any
    /// length, or text of more than <see cref="SqlColumnRules.MaxIndexedLength"/> characters.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused, or a refresh is running.</exception>
    public async Task AddIndexAsync(
        string id, IReadOnlyList<SqlSort> columns, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanAddIndexAsync(id, columns, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that give the table of the transformation, as it is now, the index.</summary>
    public async Task<BatchCommand> PlanAddIndexAsync(
        string id, IReadOnlyList<SqlSort> columns, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");

        // Checked here, in the words of the transformation: the index has a name that nobody
        // who asked for it has seen, so the table's own refusals, which name it, would say little.
        if (columns.Count == 0)
        {
            throw new ArgumentException($"An index of transformation '{id}' needs at least one column to be ordered by.");
        }

        if (columns.Count > SqlIndexRules.MaxColumns)
        {
            throw new ArgumentException(
                $"An index of transformation '{id}' can be ordered by at most {SqlIndexRules.MaxColumns} columns, " +
                $"not {columns.Count}.");
        }

        var known = transformation.TableColumns.ToDictionary(column => column.Name);
        var given = new HashSet<SqlColumnName>();
        foreach (var sort in columns)
        {
            if (!known.TryGetValue(sort.Column, out var column))
            {
                throw new ArgumentException(
                    $"The table of transformation '{id}' has no column named '{sort.Column.Name}' to order an index by.");
            }

            if (!given.Add(sort.Column))
            {
                throw new ArgumentException(
                    $"An index of transformation '{id}' cannot be ordered by column '{sort.Column.Name}' more than once.");
            }

            if (WhyNotIndexed(column) is { } reason)
            {
                throw new ArgumentException(
                    $"An index of transformation '{id}' cannot be ordered by column '{sort.Column.Name}': {reason}");
            }
        }

        var index = new DataTransformationIndex(DataTransformationIndex.NewName(), columns.ToArray(), []);

        // A second index in the same order would serve nothing the first does not.
        if ((await GetIndexesAsync(id, context, cancellationToken)).Any(existing => existing.KeyColumns.SequenceEqual(columns)))
        {
            throw new InvalidOperationException(
                $"The table of transformation '{id}' already has an index ordered by {index.OrderedBy}.");
        }

        // Nothing is changed while a refresh runs.
        var (entries, sequence) = await RecordEntryAsync(
            transformation, DataTransformationChangeKind.IndexAdded, DateTimeOffset.UtcNow, context, cancellationToken);
        return new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            .. entries,
            .. DataTransformationRegistry.InsertIndex(id, index, sequence),

            // The procedure that creates the table gives it its indexes.
            .. await RemakeTableProceduresAsync(
                transformation, [.. await GetIndexesAsync(id, context, cancellationToken), index], null, null, context, cancellationToken),
            new CreateIndexCommand(DataTransformationInternalDefinition.OutputTableOf(id), index.ToIndex()),
        ]);
    }

    /// <summary>
    /// Why a column of a transformation's table cannot be one that an index is ordered by, in
    /// a sentence, or null when it can.
    /// </summary>
    /// <remarks>
    /// Not every engine can order by a value of any size, and the one that cannot would cut
    /// the column down to what it can. A column of a transformation keeps the size it was
    /// registered with, so one that is to be indexed is given its size then.
    /// </remarks>
    public static string? WhyNotIndexed(SqlColumn column) => column switch
    {
        { DataKind: SqlDataKind.JSON } => "it holds JSON values, which have no order.",
        { DataKind: SqlDataKind.Binary } => "it holds binary values, which can be of any length.",
        { DataKind: SqlDataKind.Geography or SqlDataKind.Geometry } => "it holds shapes, which have no order.",
        { DataKind: SqlDataKind.String, MaxLength: null } =>
            "it holds text of any length. A column that an index is ordered by holds at most " +
            $"{SqlColumnRules.MaxIndexedLength} characters, and a column of a transformation keeps the size it was " +
            "registered with.",
        { DataKind: SqlDataKind.String, MaxLength: > SqlColumnRules.MaxIndexedLength } =>
            $"it holds up to {column.MaxLength} characters, and a column an index is ordered by can hold at " +
            $"most {SqlColumnRules.MaxIndexedLength}.",
        _ => null,
    };

    /// <summary>
    /// Takes an index away from the table of a transformation. The rows and the columns are
    /// left as they are, and so is the key. It is added to the record of the transformation's
    /// changes, as an entry of the kind <see cref="DataTransformationChangeKind.IndexDropped"/>.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="index">The name of the index, as <see cref="GetIndexesAsync"/> reports it.</param>
    /// <param name="context">Who is dropping it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="InvalidOperationException">The transformation is not registered, or its table has no index of that name.</exception>
    /// <exception cref="SqlBatchException">The database refused, or a refresh is running.</exception>
    public async Task DropIndexAsync(
        string id, string index, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropIndexAsync(id, index, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that take the index away from the table of the transformation as it is now.</summary>
    public async Task<BatchCommand> PlanDropIndexAsync(
        string id, string index, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        if ((await GetIndexesAsync(id, context, cancellationToken)).All(existing => existing.Name != index))
        {
            throw new InvalidOperationException($"The table of transformation '{id}' has no index named '{index}'.");
        }

        var (entries, sequence) = await RecordEntryAsync(
            transformation, DataTransformationChangeKind.IndexDropped, DateTimeOffset.UtcNow, context, cancellationToken);
        return new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            .. entries,
            DataTransformationRegistry.DropIndex(id, index, sequence),
            .. await RemakeTableProceduresAsync(
                transformation,
                (await GetIndexesAsync(id, context, cancellationToken)).Where(each => each.Name != index).ToArray(),
                null,
                null,
                context,
                cancellationToken),
            new DropIndexCommand(DataTransformationInternalDefinition.OutputTableOf(id), index),
        ]);
    }

    /// <summary>
    /// Changes a transformation that is registered, all of it or none: its name and
    /// description, its SQL, and columns added after the ones it has. Its table keeps the
    /// rows it holds.
    /// </summary>
    /// <param name="transformation">
    /// The definition as it is to be, under the ID it is registered with. Its columns are the
    /// ones it has, as they are, followed by the ones to add.
    /// </param>
    /// <param name="context">Who is changing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The definition breaks a rule that <see cref="DataTransformation.Check"/> checks, or its
    /// columns are not the ones its SQL returns, in the same order and of the same kinds.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, a column it has is changed or left out, its ID
    /// columns are other ones, a column that must have a value is added while its table holds
    /// rows, its SQL cannot be the input of a transformation, as
    /// <see cref="InspectAsync"/> tells, or transformations would read each other in a circle.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step, or a refresh is running.</exception>
    /// <remarks>
    /// <para>
    /// A change to the SQL, the incremental SQL, or the columns makes a new revision, and a change to the name or
    /// the description alone does not. The ID cannot be changed: it is what the table is
    /// called, and what the transformations that read the table name.
    /// </para>
    /// <para>
    /// Either kind of change is added to the record of the transformation's changes, which
    /// <see cref="GetChangesAsync"/> reads, with who made it and why. A definition that is
    /// what the transformation already is changes nothing and is not recorded.
    /// </para>
    /// <para>
    /// After a new revision the table still holds what the revision before it produced, with
    /// nothing in a column that was added, and what is recorded of the table says so. The
    /// next refresh brings it to what the new revision returns, as every refresh does: rows
    /// are added, changed, and deleted, and a row that stays keeps its place.
    /// </para>
    /// <para>
    /// When columns are added, the views of the transformation's validations are made again
    /// from their SQL, so that one that selects every column of the table returns the new
    /// ones too. What checking them found still holds, since the rows are as they were. It can
    /// be given an identity key when it has none, as <see cref="DataTransformation.IdentityColumn"/>
    /// describes: its table keeps its rows, each of which is given a number. Any other change
    /// to its columns or keys clears the table, which is refused here: see
    /// <see cref="PlanChangeWithClearingAsync"/>.
    /// </para>
    /// </remarks>
    public async Task ChangeAsync(
        DataTransformation transformation, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await ChangeAsync(transformation, clearTable: false, context, cancellationToken);

    /// <summary>
    /// Changes a transformation, as <see cref="ChangeAsync(DataTransformation, SqlContext?, CancellationToken)"/>
    /// does, and clears its table when the change cannot be made with its rows in it and that is allowed.
    /// </summary>
    /// <param name="transformation">The definition as it is to be.</param>
    /// <param name="clearTable">
    /// Whether the table may be cleared, which <see cref="PlanChangeWithClearingAsync"/> tells. When
    /// false, a change that would clear it is refused.
    /// </param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    public async Task ChangeAsync(
        DataTransformation transformation, bool clearTable, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            (await PlanChangeWithClearingAsync(transformation, clearTable, context, cancellationToken)).Plan,
            context,
            cancellationToken);

    /// <summary>The commands that change the transformation, with what its input reads as it is now.</summary>
    /// <remarks>
    /// Every check that changing makes is made here, and nothing is changed, as for <see cref="PlanRegisterAsync"/>.
    /// A change that would clear the table is refused.
    /// </remarks>
    public async Task<BatchCommand> PlanChangeAsync(
        DataTransformation transformation, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        (await PlanChangeWithClearingAsync(transformation, clearTable: false, context, cancellationToken)).Plan;

    /// <summary>
    /// The commands that change the transformation, and what the change clears: null for a
    /// change its table takes with its rows in it.
    /// </summary>
    /// <param name="transformation">The definition as it is to be.</param>
    /// <param name="clearTable">Whether the table may be cleared. When false, a change that would clear it is refused.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <remarks>
    /// <para>
    /// A table keeps its rows through a change of its name, its description, its SQL, or its
    /// incremental SQL, through
    /// columns that are added after the ones it has, and through an identity key it is given
    /// when it has none. Any other change to its columns or its keys clears it: a column that is
    /// taken away, renamed, moved, or made to hold something else, a merge key of other columns,
    /// an identity key that is taken away or renamed, and a column that must have a value when
    /// the rows the table holds have none for it.
    /// </para>
    /// <para>
    /// The table is then deleted and created again, empty, by its procedures, which the change
    /// makes again: with its constraints and indexes, but for those the new columns leave no
    /// room for, which go and are entries of their own in the record of its changes, and with
    /// the views of its validations. The tables of the transformations whose rows refer to its
    /// rows, directly or through others, are cleared first, and their foreign keys to it are put
    /// back once it is there again. The views of other transformations that read it are made
    /// again. Every table that was cleared is empty until it is next refreshed, and the entry of
    /// the change says which they were.
    /// </para>
    /// <para>
    /// A change that clears the table is refused when it takes away a column that something
    /// else reads or refers to: the SQL of another transformation, a validation, or a foreign
    /// key of another transformation, which would also be refused a key that is no longer one
    /// or a column that holds something else. It is refused, too, while a view AbcDw does not
    /// manage reads the table.
    /// </para>
    /// </remarks>
    public async Task<(BatchCommand Plan, DataTransformationClearing? Clearing)> PlanChangeWithClearingAsync(
        DataTransformation transformation, bool clearTable, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        transformation.Check();
        var current = await GetAsync(transformation.Id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{transformation.Id}' is not registered.");
        var (plan, clearing) = await PlanDefinitionChangeAsync(transformation, current, clearTable, context, cancellationToken);

        // A definition that does not say its tags leaves them as they are. One that does has
        // them changed in the same act, after everything else, and recorded with it.
        if (transformation.TagIds is not { } tagIds)
        {
            return (plan, clearing);
        }

        var tags = await PlanTagsAsync(current, tagIds, plan.Commands, DateTimeOffset.UtcNow, context, cancellationToken);
        return tags.Count == 0 ? (plan, clearing) : (new BatchCommand([.. plan.Commands, .. tags]), clearing);
    }

    /// <summary>
    /// The commands that change everything of a transformation but its tags, and what the
    /// change clears, as <see cref="PlanChangeWithClearingAsync"/> describes.
    /// </summary>
    /// <param name="transformation">The definition as it is to be, which was checked.</param>
    /// <param name="current">The transformation as it is registered now.</param>
    /// <param name="clearTable">Whether the table may be cleared.</param>
    /// <param name="context">Who is making the change and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    private async Task<(BatchCommand Plan, DataTransformationClearing? Clearing)> PlanDefinitionChangeAsync(
        DataTransformation transformation,
        DataTransformation current,
        bool clearTable,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var id = transformation.Id;
        var objects = new DataTransformationInternalDefinition(
            transformation, sql.Dialect, await ValuesOfAsync(transformation, context, cancellationToken));
        var columns = objects.Columns;
        var table = objects.OutputTable.Name;

        if (transformation.LoadStrategy != current.LoadStrategy)
        {
            throw new InvalidOperationException($"How the table of transformation '{id}' is loaded cannot be changed.");
        }

        // Why the table cannot keep its rows through the change. None when it can.
        var reasons = new List<string>();
        if (!objects.MergeKeyColumns.SequenceEqual(current.MergeKeyColumns))
        {
            reasons.Add($"its merge key becomes {Listed(objects.MergeKeyColumns)}");
        }

        if (current.IdentityColumn is { } key && transformation.IdentityColumn != key)
        {
            reasons.Add(transformation.IdentityColumn is { } renamed
                ? $"its identity key, {key.Name}, is renamed {renamed.Name}"
                : $"its identity key, {key.Name}, is taken away");
        }

        var names = columns.Select(column => column.Name).ToList();
        var had = current.Columns.Select(column => column.Name).ToList();
        reasons.AddRange(had.Where(name => !names.Contains(name)).Select(name => $"column '{name.Name}' is taken away"));
        foreach (var has in current.Columns)
        {
            if (columns.FirstOrDefault(column => column.Name == has.Name) is { } becomes
                && KindSizeAndNull(becomes) != KindSizeAndNull(has))
            {
                reasons.Add($"column '{has.Name.Name}' changes from {KindSizeAndNull(has)} to {KindSizeAndNull(becomes)}");
            }
        }

        var kept = had.Where(names.Contains).ToList();
        if (!kept.SequenceEqual(names.Where(kept.Contains)))
        {
            reasons.Add("its columns are put in another order");
        }
        else if (kept.Count == had.Count && !names.Take(had.Count).SequenceEqual(had))
        {
            reasons.Add($"column '{names.First(name => !had.Contains(name)).Name}' comes before columns it has");
        }

        var added = columns.Where(column => !had.Contains(column.Name)).ToArray();

        // How many rows the table holds is asked only of a change that may clear them.
        var required = added.FirstOrDefault(column => !column.IsNullable);
        var rows = reasons.Count > 0 || required is not null
            ? (await sql.QueryAsync(
                new GetRowsQuery(table, 1) { Columns = [current.MergeKeyColumns[0]] }, context, cancellationToken)).TotalRowCount
            : 0;

        // The rows that are in the table have nothing to put in a new column, and nothing is made up for them.
        if (reasons.Count == 0 && rows > 0 && required is not null)
        {
            reasons.Add($"column '{required!.Name.Name}' must have a value, and the rows it holds have none for it");
        }

        var keyed = current.IdentityColumn is null && objects.IdentityColumn is not null;
        var clears = reasons.Count > 0;
        var inputSql = transformation.InputSql.Trim();
        var fragments = DataTransformationIncrementalFragment.InOrder(inputSql, transformation.IncrementalFragments);
        var isNewRevision = clears || added.Length > 0 || keyed || inputSql != current.InputSql
            || !fragments.SequenceEqual(current.IncrementalFragments);
        var changed = new DataTransformation
        {
            Id = id,
            Name = Given(transformation.Name),
            Description = Given(transformation.Description),
            InputSql = inputSql,
            IncrementalFragments = fragments,
            Columns = columns,
            MergeKeyColumns = objects.MergeKeyColumns,
            IdentityColumn = transformation.IdentityColumn,
            LoadStrategy = current.LoadStrategy,
            Revision = current.Revision + (isNewRevision ? 1 : 0),
        };

        // Nothing is changed while a refresh runs.
        // One moment for the change: the revision it makes and the entry that records it say the same.
        var now = DateTimeOffset.UtcNow;
        if (!isNewRevision)
        {
            return (new BatchCommand(
            [
                DataRefreshRegistry.ShareLock(),
                .. DataTransformationRegistry.Change(changed, [], isNewRevision, now, context),
                .. await RecordChangeAsync(current, changed, now, context, cancellationToken),
            ]), null);
        }

        if (clears && !clearTable)
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' can only be changed this way by clearing its table, because " +
                $"{DataTransformationClearing.Joined(reasons)}. Allow its table to be cleared to make the change.");
        }

        var inspection = await InspectAsync(changed.FullSql, "input", context, cancellationToken);
        CheckColumns(changed, inspection.Columns);

        // What its foreign keys refer to, it still depends on.
        await RequireNoCircleAsync(
            id,
            [.. inspection.Dependencies, .. await ReadReferredToAsync(id, context, cancellationToken)],
            "changed",
            context,
            cancellationToken);

        // The names of the two objects of an incremental query are taken from nothing that is not a transformation's.
        if (changed.IsIncremental && !current.IsIncremental)
        {
            await RequireIncrementalNamesAreFreeAsync(id, "changed", context, cancellationToken);
        }

        return clears
            ? await PlanClearingChangeAsync(current, changed, objects, reasons, rows, inspection, now, context, cancellationToken)
            : (await PlanKeepingChangeAsync(current, changed, objects, added, keyed, inspection, now, context, cancellationToken), null);
    }

    /// <summary>The commands of a change that the table takes with its rows in it.</summary>
    private async Task<BatchCommand> PlanKeepingChangeAsync(
        DataTransformation current,
        DataTransformation changed,
        DataTransformationInternalDefinition objects,
        IReadOnlyList<SqlColumn> added,
        bool keyed,
        DataTransformationInspection inspection,
        DateTimeOffset now,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var id = changed.Id;

        // A view keeps the columns its table had when it was made, on every engine. So the
        // views of the validations are made again once the table has its new columns.
        var validationViews = added.Count == 0 && !keyed
            ? []
            : await ValidationViewsAsync(await ReadValidationsAsync(id, context, cancellationToken), context, cancellationToken);

        // The key of a table cannot be replaced while foreign keys refer to it. Those that refer
        // to the merge key go while the identity key comes, and come back to the merge key,
        // which stays unique. They keep their names, and nothing is recorded of it.
        var referring = keyed
            ? (await GetReferringAsync(id, context, cancellationToken))
                .Select(each => (Table: DataTransformationInternalDefinition.OutputTableOf(each.TransformationId), each.ForeignKey))
                .ToArray()
            : [];

        // What gives the table the columns it is to have.
        ISqlCommand[] shaping =
        [
            .. AddColumns(objects.OutputTable.Name, added),

            // The table keeps its rows, each of which is given a number, and its merge key stays unique.
            .. referring.Select(each => new DropForeignKeyCommand(each.Table, each.ForeignKey.Name)),
            .. keyed
                ? [new AddIdentityKeyCommand(objects.OutputTable.Name, objects.IdentityColumn!, objects.MergeKeyColumns)]
                : Array.Empty<ISqlCommand>(),
            .. referring.Select(each => new CreateForeignKeyCommand(each.Table, each.ForeignKey.ToForeignKey())),
        ];

        // The incremental query may read a column the table is only now given, so it is looked
        // at with the table as it is to be. That changes the table for a moment, which is not
        // done while a refresh runs.
        var reads = await InspectIncrementalAsync(
            changed,
            inspection,
            shaping.Length > 0 ? [DataRefreshRegistry.ShareLock(), .. shaping] : [],
            context,
            cancellationToken);
        if (changed.IsIncremental)
        {
            await RequireNoCircleAsync(
                id, [.. reads, .. await ReadReferredToAsync(id, context, cancellationToken)], "changed", context, cancellationToken);
        }

        // The procedures are generated from the columns, so they are made again.
        return new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            new CreateOrReplaceViewCommand(objects.InputView),
            .. shaping,
            .. validationViews.Select(view => new CreateOrReplaceViewCommand(view)),

            // The view of the incremental query is made again once the table has its columns, and goes with the incremental SQL.
            .. changed.IsIncremental ? MakeIncremental(objects) : current.IsIncremental ? DropIncremental(id) : [],
            .. DataTransformationRegistry.Change(changed, reads, true, now, context),
            .. await RecordChangeAsync(current, changed, now, context, cancellationToken),
            new CreateOrReplaceProcedureCommand(objects.LoadProcedure),
            .. await RemakeTableProceduresAsync(changed, null, null, null, context, cancellationToken),
        ]);
    }

    /// <summary>
    /// The commands of a change that clears the table, and what it clears, as
    /// <see cref="PlanChangeWithClearingAsync"/> describes.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The change takes away a column that something else reads or refers to, leaves a foreign
    /// key of another transformation without the key it refers to, or a view that AbcDw does
    /// not manage reads the table.
    /// </exception>
    private async Task<(BatchCommand Plan, DataTransformationClearing Clearing)> PlanClearingChangeAsync(
        DataTransformation current,
        DataTransformation changed,
        DataTransformationInternalDefinition objects,
        IReadOnlyList<string> reasons,
        long rows,
        DataTransformationInspection inspection,
        DateTimeOffset now,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var id = changed.Id;
        var table = objects.OutputTable.Name;
        var columns = changed.TableColumns.ToDictionary(column => column.Name);
        var removed = current.TableColumns.Select(column => column.Name).Where(name => !columns.ContainsKey(name)).ToHashSet();
        var refusals = new List<string>();

        // Every view that reads the table goes with it, and comes back once the table is there
        // again: those of its own validations by the procedures, the rest by the change.
        var reads = removed.Count == 0
            ? []
            : await sql.QueryAsync(new GetViewColumnReadsQuery(table), context, cancellationToken);
        var views = new List<SqlView>();
        var reading = await sql.QueryAsync(new GetReadingViewsQuery(table), context, cancellationToken);
        foreach (var view in reading)
        {
            // The view of its own incremental query is made again from the incremental SQL it is
            // to have, which is looked at below with the table as it is to be.
            if (view == DataTransformationInternalDefinition.IncrementalViewOf(id))
            {
                continue;
            }

            string reader;
            if (DataValidationView.Read(view) is { } validation)
            {
                var (subject, _, number) = validation;
                reader = $"validation {number} of transformation '{subject.Id}'";
                if (subject.Id != id)
                {
                    if (await new DataValidationController(sql).GetAsync(subject, number, context, cancellationToken)
                        is not { IsRemoved: false } state)
                    {
                        refusals.Add($"view {Label(view)} reads its table");
                        continue;
                    }

                    views.Add(DataValidationView.Of(
                        state.Validation, await ValuesForAsync([state.Validation.Sql], context, cancellationToken)));
                }
            }
            else if (DataTransformationInternalDefinition.IdOfInputView(view) is { } other
                && await GetAsync(other, context, cancellationToken) is { } readBy
                && ViewsOf(new DataTransformationInternalDefinition(
                        readBy, sql.Dialect, await ValuesOfAsync(readBy, context, cancellationToken)))
                    .FirstOrDefault(each => each.Name == view) is { } theirs)
            {
                reader = $"transformation '{other}'";
                views.Add(theirs);
            }
            else
            {
                refusals.Add($"view {Label(view)} reads its table");
                continue;
            }

            var lost = reads.Where(read => read.View == view && removed.Contains(read.Column)).Select(read => read.Column).ToArray();
            if (lost.Length > 0)
            {
                refusals.Add($"{reader} reads {ColumnWords(lost)}");
            }
        }

        // The foreign keys of other transformations go while the table is made again, and come
        // back to the same key, which it has to still have, with columns that still match.
        var keys = changed.IdentityColumn is { } identity
            ? new IReadOnlyList<SqlColumnName>[] { [identity], changed.MergeKeyColumns }
            : [changed.MergeKeyColumns];
        var referring = await GetReferringAsync(id, context, cancellationToken);
        foreach (var (referrer, foreignKey) in referring)
        {
            var target = foreignKey.Target!;
            var through = $"transformation '{referrer}' refers to {ColumnWords(target.Columns)} of its table " +
                $"(through {Listed(foreignKey.Columns)})";
            if (target.Columns.Any(removed.Contains))
            {
                refusals.Add(through);
            }
            else if (!keys.Any(each => each.ToHashSet().SetEquals(target.Columns)))
            {
                refusals.Add($"{through}, which would no longer be a key of it");
            }
            else
            {
                var theirs = (await GetAsync(referrer, context, cancellationToken))!.TableColumns.ToDictionary(column => column.Name);
                var mismatch = foreignKey.Columns
                    .Select((column, i) => (Column: column, Target: target.Columns[i]))
                    .FirstOrDefault(pair => ReferenceDataController.WhyNotReferring(
                        theirs[pair.Column], columns[pair.Target], canBeResized: false) is not null);
                if (mismatch != default)
                {
                    refusals.Add($"{through}, and {mismatch.Column.Name} could then no longer refer to {mismatch.Target.Name}");
                }
            }
        }

        if (refusals.Count > 0)
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot be changed this way, because {DataTransformationClearing.Joined(refusals)}. " +
                $"Change {(refusals.Count == 1 ? "that" : "those")} first.");
        }

        // Its own indexes and constraints are made again with the table, but for those the
        // new columns leave no room for, which go.
        var indexes = await GetIndexesAsync(id, context, cancellationToken);
        var droppedIndexes = indexes
            .Where(index => !index.KeyColumns.All(sort => columns.TryGetValue(sort.Column, out var column) && WhyNotIndexed(column) is null)
                || !index.IncludedColumns.All(columns.ContainsKey))
            .ToArray();
        var constraints = await GetConstraintsAsync(id, context, cancellationToken);
        var droppedConstraints = new List<DataTransformationConstraint>();
        foreach (var constraint in constraints)
        {
            if (!await FitsAsync(constraint, table, columns, context, cancellationToken))
            {
                droppedConstraints.Add(constraint);
            }
        }

        // The tables whose rows refer to its rows, and those whose rows refer to theirs, are
        // cleared first, each before any it refers to.
        var referrersOf = (await ReadForeignKeysAsync(context, cancellationToken))
            .ToLookup(foreignKey => foreignKey.Constraint.Target!.Table, foreignKey => foreignKey.TransformationId);
        var reached = new List<string>();
        var pending = new Queue<string>([id]);
        while (pending.TryDequeue(out var at))
        {
            foreach (var referrer in referrersOf[DataTransformationInternalDefinition.OutputTableOf(at)].Distinct().Order(StringComparer.Ordinal))
            {
                if (referrer != id && !reached.Contains(referrer))
                {
                    reached.Add(referrer);
                    pending.Enqueue(referrer);
                }
            }
        }

        var cleared = new List<string>();
        var left = reached.ToHashSet(StringComparer.Ordinal);
        while (left.Count > 0)
        {
            var next = left
                .Where(each => !referrersOf[DataTransformationInternalDefinition.OutputTableOf(each)].Any(other => other != each && left.Contains(other)))
                .Order(StringComparer.Ordinal)
                .First();
            cleared.Add(next);
            left.Remove(next);
        }

        var validations = await ReadValidationsAsync(id, context, cancellationToken);
        var made = ObjectsOf(
            changed,
            indexes.Except(droppedIndexes).ToArray(),
            constraints.Except(droppedConstraints).ToArray(),
            validations,
            await ValuesOfAsync(changed, validations, context, cancellationToken));
        var foreignKeys = referring
            .Select(each => (Table: DataTransformationInternalDefinition.OutputTableOf(each.TransformationId), each.ForeignKey))
            .ToArray();

        // The incremental query may read the table, which is to have other columns. So it is
        // looked at in a transaction in which an empty table with those columns stands in its
        // place, with everything that reads the table or refers to it out of the way, and
        // which is then undone. That is not done while a refresh runs.
        var dependencies = await InspectIncrementalAsync(
            changed,
            inspection,
            [
                DataRefreshRegistry.ShareLock(),
                .. foreignKeys.Select(each => new DropForeignKeyCommand(each.Table, each.ForeignKey.Name)),
                .. reading.Select(view => new DropObjectCommand(view, SqlObjectKind.View)),
                new DropObjectCommand(table, SqlObjectKind.Table),
                new CreateTableCommand(objects.OutputTable),
            ],
            context,
            cancellationToken);
        if (changed.IsIncremental)
        {
            await RequireNoCircleAsync(
                id,
                [.. dependencies, .. await ReadReferredToAsync(id, context, cancellationToken)],
                "changed",
                context,
                cancellationToken);
        }

        // The change is an entry, and each index and constraint that goes is one after it.
        var (entries, sequence) = await RecordEntryAsync(changed, DataTransformationChangeKind.Changed, now, context, cancellationToken);
        var dropped = new List<ISqlCommand>();
        var after = sequence;
        foreach (var index in droppedIndexes)
        {
            after++;
            dropped.Add(DataTransformationRegistry.Record(
                DataTransformationChange.Of(changed, after, DataTransformationChangeKind.IndexDropped, now, context)));
            dropped.Add(DataTransformationRegistry.DropIndex(id, index.Name, after));
        }

        foreach (var constraint in droppedConstraints)
        {
            after++;
            dropped.Add(DataTransformationRegistry.Record(
                DataTransformationChange.Of(changed, after, DataTransformationChangeKind.ConstraintDropped, now, context)));
            dropped.Add(DataTransformationRegistry.DropConstraint(id, constraint.Name, after));
        }

        // A table that is cleared holds no row that an earlier value of a variable produced.
        var keepsEarlierValues = await DataRefreshRegistry.KeepsEarlierValuesAsync(sql, context, cancellationToken);
        ISqlCommand[] ForgetEarlierValues(string of) =>
            keepsEarlierValues ? new ISqlCommand[] { DataRefreshRegistry.DeleteEarlierValues(of) } : [];

        var plan = new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            new CreateOrReplaceViewCommand(objects.InputView),
            .. cleared.SelectMany(each => (ISqlCommand[])
            [
                new DeleteRowsCommand(DataTransformationInternalDefinition.OutputTableOf(each)) { AllRows = true },
                DataRefreshRegistry.DeletePublication(each),
                .. ForgetEarlierValues(each),

                // What checking its validations found was found of rows that are gone.
                DataValidationRegistry.DeleteResults(DataValidationSubject.Transformation(each)),
            ]),
            .. foreignKeys.Select(each => new DropForeignKeyCommand(each.Table, each.ForeignKey.Name)),
            .. views.Select(view => new DropObjectCommand(view.Name, SqlObjectKind.View)),

            // The view of its incremental query reads the table, so it goes before the table does.
            .. current.IsIncremental ? DropIncremental(id) : [],
            new CreateOrReplaceProcedureCommand(made.CreateProcedure),
            new CreateOrReplaceProcedureCommand(made.LoadProcedure),
            new CreateOrReplaceProcedureCommand(made.DeleteProcedure),
            new ExecuteProcedureCommand(made.DeleteProcedure.Name),
            new ExecuteProcedureCommand(made.CreateProcedure.Name),
            .. MakeIncremental(made),
            .. foreignKeys.Select(each => new CreateForeignKeyCommand(each.Table, each.ForeignKey.ToForeignKey())),
            .. views.Select(view => new CreateOrReplaceViewCommand(view)),
            .. DataTransformationRegistry.Change(changed, dependencies, true, now, context),
            .. entries,
            .. dropped,
            DataTransformationRegistry.RecordClearing(id, sequence, [id, .. cleared]),
            DataRefreshRegistry.DeletePublication(id),
            .. ForgetEarlierValues(id),
            DataValidationRegistry.DeleteResults(DataValidationSubject.Transformation(id)),
        ]);
        return (plan, new DataTransformationClearing(reasons, rows, cleared, droppedIndexes, droppedConstraints));
    }

    /// <summary>Whether a constraint of a transformation's table can be had by the table with the given columns.</summary>
    private async Task<bool> FitsAsync(
        DataTransformationConstraint constraint,
        SqlObjectName table,
        IReadOnlyDictionary<SqlColumnName, SqlColumn> columns,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        switch (constraint.Kind)
        {
            case DataTransformationConstraintKind.Unique:
                return constraint.Columns.All(name => columns.TryGetValue(name, out var column) && WhyNotIndexed(column) is null);

            case DataTransformationConstraintKind.Check:
                try
                {
                    SqlCheckRules.Check(table, columns.Values.ToArray(), constraint.Condition!);
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }

            default:
                var target = constraint.Target!;
                var targetColumns = target.Kind is DataTransformationDependencyKind.Reference
                    ? (await new ReferenceDataController(sql).GetAsync(target.Id, context, cancellationToken))?.Columns
                    : (await GetAsync(target.Id, context, cancellationToken))?.TableColumns;
                var keyColumns = (targetColumns ?? []).ToDictionary(column => column.Name);
                return constraint.Columns.Select((name, i) => (Name: name, Target: target.Columns[i])).All(pair =>
                    columns.TryGetValue(pair.Name, out var column)
                    && keyColumns.TryGetValue(pair.Target, out var keyColumn)
                    && ReferenceDataController.WhyNotReferring(column, keyColumn, canBeResized: false) is null);
        }
    }

    /// <summary>Columns in words: <c>column 'a'</c>, or <c>columns 'a' and 'b'</c>.</summary>
    private static string ColumnWords(IReadOnlyList<SqlColumnName> names) =>
        (names.Count == 1 ? "column " : "columns ") + DataTransformationClearing.Joined(names.Select(name => $"'{name.Name}'").ToArray());

    private static string Listed(IEnumerable<SqlColumnName> names) => string.Join(", ", names.Select(name => name.Name));

    /// <summary>
    /// Removes a transformation: drops the views of its validations, its table with every row
    /// in it, its three procedures, its input view, and the view and the procedure of its
    /// incremental query when it has one, and removes the record of it, of what
    /// its table held, and of its validations with what checking them found. What its input
    /// reads is left as it is, and so are the runs that refreshed it, which keep saying what
    /// they did.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The transformation is not registered, or another transformation, a validation of
    /// another transformation, a view, or a foreign key still reads its table.
    /// </exception>
    /// <exception cref="SqlBatchException">The database refused a step, or a refresh is running.</exception>
    public async Task RemoveAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanRemoveAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that remove the transformation.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataTransformation.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        if (!await IsRegisteredAsync(id, context, cancellationToken))
        {
            throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        }

        // Its own validations read its table and go with it. They are no reason to keep it.
        var table = DataTransformationInternalDefinition.OutputTableOf(id);
        var validationViews = (await ReadValidationsAsync(id, context, cancellationToken))
            .Select(DataValidationView.NameOf)
            .ToArray();

        // Neither is the view of its own incremental query, which may read the table too.
        var isIncremental = (await GetAsync(id, context, cancellationToken))?.IsIncremental == true;
        var readers = await GetReadersAsync(
            table,
            [.. validationViews, DataTransformationInternalDefinition.IncrementalViewOf(id)],
            context,
            cancellationToken);
        if (readers.Count > 0)
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot be removed because {string.Join(", ", readers)} " +
                $"{(readers.Count == 1 ? "reads" : "read")} its table, {Label(table)}.");
        }

        // Said by who refers to it and through what: nobody has seen the name of a foreign key
        // that a transformation was given. One made by other means is named.
        var references = await sql.QueryAsync(new GetReferencingForeignKeysQuery(table), context, cancellationToken);
        if (references.Count > 0)
        {
            var transformations = await ListAsync(context, cancellationToken);
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot be removed because " +
                string.Join(" and ", references.Select(reference =>
                    reference.Table.Schema == DataTransformationInternalDefinition.OutputSchema
                    && transformations.Any(each => each.Id == reference.Table.Name)
                        ? $"transformation '{reference.Table.Name}' (through " +
                          $"{string.Join(", ", reference.ForeignKey.Columns.Select(column => column.Name))})"
                        : $"foreign key '{reference.ForeignKey.Name}' of {Label(reference.Table)}")) +
                $" {(references.Count == 1 ? "refers" : "refer")} to its table, {Label(table)}. " +
                $"Drop {(references.Count == 1 ? "that foreign key" : "those foreign keys")} first.");
        }

        // The procedure that deletes the table is what deletes it. A transformation that has
        // lost that procedure can still be removed.
        var deleteProcedure = DataTransformationInternalDefinition.DeleteProcedureOf(id);
        ISqlCommand deleteTable =
            await sql.QueryAsync(new ObjectExistsQuery(deleteProcedure, SqlObjectKind.Procedure), context, cancellationToken)
                ? new ExecuteProcedureCommand(deleteProcedure)
                : new DropObjectCommand(table, SqlObjectKind.Table);

        // Nothing is removed while a refresh runs. The views that read the table go before it.
        var keepsEarlierValues = await DataRefreshRegistry.KeepsEarlierValuesAsync(sql, context, cancellationToken);
        return new BatchCommand(
        [
            DataRefreshRegistry.ShareLock(),
            .. validationViews.Select(view => new DropObjectCommand(view, SqlObjectKind.View)),
            .. DataValidationRegistry.Delete(DataValidationSubject.Transformation(id)),
            .. isIncremental ? DropIncremental(id) : [],
            deleteTable,
            new DropObjectCommand(DataTransformationInternalDefinition.CreateProcedureOf(id), SqlObjectKind.Procedure),
            new DropObjectCommand(DataTransformationInternalDefinition.LoadProcedureOf(id), SqlObjectKind.Procedure),
            new DropObjectCommand(deleteProcedure, SqlObjectKind.Procedure),
            new DropObjectCommand(DataTransformationInternalDefinition.InputViewOf(id), SqlObjectKind.View),
            DataRefreshRegistry.DeletePublication(id),
            .. keepsEarlierValues ? [DataRefreshRegistry.DeleteEarlierValues(id)] : Array.Empty<ISqlCommand>(),
            .. DataTransformationRegistry.Delete(id),
        ]);
    }

    // Comparing what is registered with the database

    /// <summary>
    /// Compares a transformation as it is registered with its SQL objects as they are in the
    /// database now, and says in words what no longer agrees. Empty when everything does.
    /// Nothing is changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What is looked at: that the input view is there, can be read, returns the registered
    /// columns, reads what was recorded, and is the view the registered SQL defines; that
    /// each thing it reads is still a dataset, a reference, or the table of a transformation;
    /// that the table is there with the registered columns and key, and with the indexes and
    /// the constraints it was given; and that the three procedures are there and are the ones AbcDw generates. A procedure that is not is made
    /// again when the database is set up, as <see cref="AbcDwDatabase.PlanSetUpAsync"/> describes.
    /// Of a transformation that can be refreshed incrementally, the view of its incremental
    /// query is looked at as its input view is, and the procedure that reads it as the other
    /// three are.
    /// </para>
    /// <para>
    /// The rows of the table are not looked at, and neither are the transformation's
    /// validations: one whose view is gone or no longer works says so when it is checked. To
    /// tell whether the input view is the one the registered SQL defines, that SQL is made into
    /// a view in a transaction that is then undone.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The transformation is not registered.</exception>
    public async Task<IReadOnlyList<string>> GetProblemsAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var transformation = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Transformation '{id}' is not registered.");
        var indexes = await CurrentIndexesAsync(id, context, cancellationToken);
        var constraints = await CurrentConstraintsAsync(id, context, cancellationToken);
        var objects = await ObjectsOfAsync(transformation, indexes, constraints, null, context, cancellationToken);

        var problems = new List<string>();
        await AddViewProblemsAsync(transformation, objects, problems, context, cancellationToken);
        await AddTableProblemsAsync(
            transformation,
            objects,
            indexes,
            constraints,
            problems,
            context,
            cancellationToken);

        (SqlProcedure Procedure, string Does)[] procedures =
        [
            (objects.CreateProcedure, "creates its table"),
            (objects.LoadProcedure, "loads its table"),
            (objects.DeleteProcedure, "deletes its table"),
            .. objects.UpsertProcedure is { } upsert
                ? [(upsert, "adds and changes the rows of its incremental query")]
                : Array.Empty<(SqlProcedure, string)>(),
        ];
        foreach (var (procedure, does) in procedures)
        {
            // Setting the database up makes such a procedure again, so the problem says where that is done.
            if (await GetDifferenceAsync(procedure, context, cancellationToken) is { } difference)
            {
                problems.Add(
                    $"The procedure that {does}, {Label(procedure.Name)}, {difference} " +
                    "Setting up the database on the Administration page makes it again.");
            }
        }

        return problems;
    }

    private async Task AddViewProblemsAsync(
        DataTransformation transformation,
        DataTransformationInternalDefinition objects,
        List<string> problems,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        // The input view first, and then the view of the incremental query, which is looked at
        // the same way. Without the input view nothing more is told.
        (SqlView View, string Its, string ItsSql)[] views =
        [
            (objects.InputView, "input view", "registered SQL"),
            .. objects.IncrementalView is { } incremental
                ? [(incremental, "incremental view", "incremental query")]
                : Array.Empty<(SqlView, string, string)>(),
        ];
        var readNow = new List<(SqlObjectName Relation, string By)>();
        var allRead = true;

        // Said last, after what the views read.
        var redefined = new List<string>();
        foreach (var (view, its, itsSql) in views)
        {
            var name = Label(view.Name);
            if (!await sql.QueryAsync(new ObjectExistsQuery(view.Name, SqlObjectKind.View), context, cancellationToken))
            {
                problems.Add($"Its {its}, {name}, is missing.");
                if (view == objects.InputView)
                {
                    return;
                }

                allRead = false;
                continue;
            }

            // Whom the view belongs to says what it may read.
            if (sql.Dialect.RunsAsRoles
                && view.Owner is { } owner
                && (await sql.QueryAsync(new GetViewQuery(view.Name), context, cancellationToken))?.Owner != owner)
            {
                problems.Add($"Its {its}, {name}, does not belong to role {owner}, so it reads with the rights of another.");
            }

            // What the view returns now. Not every engine stops what a view reads from being
            // dropped or changed, so the view may no longer work at all.
            try
            {
                var returned = await sql.QueryAsync(
                    new GetQueryColumnsQuery($"SELECT * FROM {sql.Dialect.Quote(view.Name)}"), context, cancellationToken);
                if (!returned.Select(column => column.Name).SequenceEqual(transformation.Columns.Select(column => column.Name)))
                {
                    problems.Add($"Its {its}, {name}, no longer returns the registered columns. It returns {Names(returned)}.");
                }
                else
                {
                    problems.AddRange(returned
                        .Zip(transformation.Columns)
                        .Where(pair => pair.First.DataKind != pair.Second.DataKind)
                        .Select(pair =>
                            $"Column '{pair.First.Name.Name}' of its {its} now holds {pair.First.DataKind} values. " +
                            $"It was registered as {pair.Second.DataKind}."));
                }
            }
            catch (Exception unreadable) when (unreadable is InvalidOperationException or NotSupportedException)
            {
                problems.Add($"Its {its}, {name}, can no longer be read. {unreadable.Message}");
            }

            // What the view reads now. The incremental view may read the transformation's own
            // table, which is no part of what was recorded.
            try
            {
                readNow.AddRange((await sql.QueryAsync(new GetViewDependenciesQuery(view.Name), context, cancellationToken))
                    .Where(relation => relation != objects.OutputTable.Name || view == objects.InputView)
                    .Select(relation => (relation, its)));
            }
            catch (NotSupportedException unfollowed)
            {
                problems.Add($"What its {its} reads can no longer be told. {unfollowed.Message}");
                allRead = false;
            }

            // Whether the view is the one the registered SQL defines. An engine can keep a view's
            // definition in words of its own, so what is compared is what the database makes of
            // the registered SQL now with what it holds for the view.
            try
            {
                var (definition, _) = await DescribeAsViewAsync(view.Definition, context, cancellationToken);
                var actual = await sql.QueryAsync(new GetViewQuery(view.Name), context, cancellationToken);
                if (actual is not null && actual.Definition != definition)
                {
                    redefined.Add($"Its {its}, {name}, is not the view its {itsSql} defines. It was changed outside AbcDw.");
                }
            }
            catch (Exception invalid) when (invalid is InvalidOperationException or NotSupportedException)
            {
                redefined.Add($"Its {itsSql} can no longer be made into a view. {invalid.Message}");
            }
        }

        // What the views read now, against what was recorded, which is what both read taken together.
        var recorded = await GetDependenciesAsync(transformation.Id, context, cancellationToken);
        if (allRead)
        {
            problems.AddRange(recorded
                .Where(dependency => readNow.All(read => read.Relation != dependency.Relation))
                .Select(dependency => views.Length == 1
                    ? $"Its input view no longer reads {Label(dependency.Relation)}, which it did when it was registered."
                    : $"Neither its input view nor its incremental view reads {Label(dependency.Relation)} any more, " +
                      "which one of them did when it was registered."));
        }

        problems.AddRange(readNow
            .Where(read => recorded.All(dependency => dependency.Relation != read.Relation))
            .DistinctBy(read => read.Relation)
            .Select(read =>
                $"Its {read.By} now reads {Label(read.Relation)}, which it did not when it was registered."));

        foreach (var dependency in recorded)
        {
            if (!await IsManagedAsync(dependency, context, cancellationToken))
            {
                problems.Add(
                    $"{Label(dependency.Relation)}, which its input reads, is no longer " +
                    dependency.Kind switch
                    {
                        DataTransformationDependencyKind.SourceDataset => "a registered dataset.",
                        DataTransformationDependencyKind.Reference => "a reference.",
                        _ => "the table of a transformation.",
                    });
            }
        }

        problems.AddRange(redefined);
    }

    private async Task AddTableProblemsAsync(
        DataTransformation transformation,
        DataTransformationInternalDefinition objects,
        IReadOnlyList<DataTransformationIndex> indexes,
        IReadOnlyList<DataTransformationConstraint> constraints,
        List<string> problems,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var table = objects.OutputTable;
        var identity = objects.IdentityColumn;
        var name = Label(table.Name);
        SqlTable? actual;
        try
        {
            actual = await sql.QueryAsync(new GetTableQuery(table.Name), context, cancellationToken);
        }
        catch (NotSupportedException unusable)
        {
            problems.Add($"Its table, {name}, has a column that was not registered and cannot be used. {unusable.Message}");
            return;
        }

        if (actual is null)
        {
            problems.Add($"Its table, {name}, is missing.");
            return;
        }

        // The identity key is where it was added: before the other columns in a table that
        // was created with it, and after the ones the table had in one that was given it later.
        var others = identity is null
            ? actual.Columns
            : actual.Columns.Where(column => column.Name != identity.Name).ToArray();
        if (!others.Select(column => column.Name).SequenceEqual(objects.Columns.Select(column => column.Name)))
        {
            problems.Add($"Its table, {name}, no longer has the registered columns. It has {Names(actual.Columns)}.");
        }
        else
        {
            problems.AddRange(others
                .Zip(objects.Columns)
                .Where(pair => KindSizeAndNull(pair.First) != KindSizeAndNull(pair.Second))
                .Select(pair =>
                    $"Column '{pair.First.Name.Name}' of its table is {KindSizeAndNull(pair.First)}. " +
                    $"It was registered as {KindSizeAndNull(pair.Second)}."));
        }

        if (identity is not null)
        {
            var has = actual.Columns.FirstOrDefault(column => column.Name == identity.Name);
            if (has is null)
            {
                problems.Add($"Its table, {name}, has no column '{identity.Name.Name}', which is its registered identity key.");
            }
            else if (!has.IsIdentity || has.DataKind != identity.DataKind)
            {
                problems.Add(
                    $"Column '{identity.Name.Name}' of its table, {name}, is not the identity column it was registered as.");
            }
        }

        if (!actual.KeyColumns.SequenceEqual(table.KeyColumns))
        {
            problems.Add(
                $"The key of its table, {name}, is " +
                (actual.KeyColumns.Count == 0 ? "missing" : string.Join(", ", actual.KeyColumns.Select(key => key.Name))) +
                (identity is null
                    ? $". Its registered merge key columns are {string.Join(", ", table.KeyColumns.Select(key => key.Name))}."
                    : $". Its registered identity key is {identity.Name.Name}."));
        }

        // An index is told by what it is ordered by: nobody who reads this has seen its name.
        foreach (var index in indexes)
        {
            var has = actual.Indexes.FirstOrDefault(each => each.Name == index.Name);
            if (has is null)
            {
                problems.Add($"Its table, {name}, no longer has its index ordered by {index.OrderedBy}.");
            }
            else if (has.IsUnique || !has.KeyColumns.SequenceEqual(index.KeyColumns)
                || !has.IncludedColumns.SequenceEqual(index.IncludedColumns))
            {
                problems.Add($"The index of its table, {name}, that was ordered by {index.OrderedBy} is no longer as it was added.");
            }
        }

        // A constraint is told by what it asks: nobody who reads this has seen its name.
        var inTable = identity is not null || constraints.Count > 0
            ? await sql.QueryAsync(new GetRelationConstraintsQuery(table.Name), context, cancellationToken) ?? []
            : [];
        foreach (var constraint in constraints)
        {
            var has = constraint.Kind switch
            {
                DataTransformationConstraintKind.Unique => inTable.Any(each =>
                    each.Kind is SqlRelationConstraintKind.Unique && each.Name == constraint.Name
                    && each.Columns.SequenceEqual(constraint.Columns.Select(column => column.Name))),
                DataTransformationConstraintKind.ForeignKey => actual.ForeignKeys.Any(each =>
                    each.Name == constraint.Name && each.ReferencedTable == constraint.Target!.Table
                    && each.Columns.SequenceEqual(constraint.Columns)
                    && each.ReferencedColumns.SequenceEqual(constraint.Target.Columns)),
                _ => actual.Checks.Any(check => check.Name == constraint.Name),
            };
            if (!has)
            {
                problems.Add(
                    $"Its table, {name}, no longer has its constraint that {constraint.Describe(transformation.TableColumns)}.");
            }
        }

        // With an identity key the merge key is no longer the table's key, and a load still
        // matches rows on it: it is to be unique by a constraint of its own.
        if (identity is not null)
        {
            var mergeKey = objects.MergeKeyColumns.Select(column => column.Name).ToArray();
            if (!inTable.Any(constraint =>
                    constraint.Kind is SqlRelationConstraintKind.Unique or SqlRelationConstraintKind.PrimaryKey
                    && constraint.Columns.SequenceEqual(mergeKey)))
            {
                problems.Add(
                    $"Its table, {name}, no longer keeps its merge key, {string.Join(", ", mergeKey)}, unique: it has no " +
                    "unique constraint on it.");
            }
        }
    }

    // Helpers

    /// <summary>
    /// The SQL objects of a transformation as it is registered, with the procedure that creates
    /// its table also giving it its constraints and indexes and creating the views of its
    /// validations, and the procedure that deletes it dropping those views first.
    /// </summary>
    /// <param name="transformation">The definition the objects are for.</param>
    /// <param name="indexes">Its indexes, or null for the ones it has.</param>
    /// <param name="constraints">Its constraints, or null for the ones it has.</param>
    /// <param name="validations">Its validations, or null for the ones it has.</param>
    /// <param name="context">Who is asking and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <param name="values">
    /// The values the environment variables are to have in the objects, or null for the ones
    /// they have now.
    /// </param>
    internal async Task<DataTransformationInternalDefinition> ObjectsOfAsync(
        DataTransformation transformation,
        IReadOnlyList<DataTransformationIndex>? indexes,
        IReadOnlyList<DataTransformationConstraint>? constraints,
        IReadOnlyList<DataValidation>? validations,
        SqlContext? context,
        CancellationToken cancellationToken,
        EnvironmentValues? values = null)
    {
        var id = transformation.Id;
        validations ??= await ReadValidationsAsync(id, context, cancellationToken);
        return ObjectsOf(
            transformation,
            indexes ?? await CurrentIndexesAsync(id, context, cancellationToken),
            constraints ?? await CurrentConstraintsAsync(id, context, cancellationToken),
            validations,
            values ?? await ValuesOfAsync(transformation, validations, context, cancellationToken));
    }

    /// <summary>
    /// The values of the environment variables that SQL names with a tag, as the database has
    /// them now. They are read only when some of the SQL names one, so SQL that names none
    /// asks nothing of the database for it.
    /// </summary>
    internal async Task<EnvironmentValues> ValuesForAsync(
        IEnumerable<string?> sqls, SqlContext? context, CancellationToken cancellationToken) =>
        sqls.Any(EnvironmentValues.AreNamedIn)
            ? await EnvironmentValues.ReadAsync(sql, context, cancellationToken)
            : EnvironmentValues.None;

    /// <summary>The values of the environment variables that the SQL of a transformation names, and that of validations.</summary>
    internal Task<EnvironmentValues> ValuesOfAsync(
        DataTransformation transformation,
        IEnumerable<DataValidation>? validations,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        ValuesForAsync(
            [
                transformation.InputSql,
                .. transformation.IncrementalFragments.Select(fragment => fragment.Sql),
                .. (validations ?? []).Select(validation => validation.Sql),
            ],
            context,
            cancellationToken);

    /// <summary>The values of the environment variables that the SQL of a transformation names.</summary>
    internal Task<EnvironmentValues> ValuesOfAsync(
        DataTransformation transformation, SqlContext? context, CancellationToken cancellationToken) =>
        ValuesOfAsync(transformation, null, context, cancellationToken);

    /// <summary>
    /// What names an environment variable in its SQL: each transformation, by its SQL and its
    /// incremental SQL, and each of its validations, in order of the variables, the
    /// transformations, and the validations' numbers. Empty when nothing names one.
    /// </summary>
    /// <remarks>
    /// The registry is asked only for SQL that holds what a tag starts with, so a deployment
    /// in which nothing names a variable asks for three short lists and no more.
    /// </remarks>
    internal async Task<IReadOnlyList<EnvironmentVariableUse>> FindVariableUsesAsync(
        SqlContext? context, CancellationToken cancellationToken)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var uses = new List<EnvironmentVariableUse>();

        // A revision that is no longer the transformation's may name one too, so each is read as it is now.
        var ids = (await ReadAllAsync(
                DataTransformationRegistry.Revisions, DataTransformationRegistry.SqlMayNameAVariable, [], context, cancellationToken))
            .Concat(await ReadAllAsync(
                DataTransformationRegistry.IncrementalFragments,
                DataTransformationRegistry.FragmentMayNameAVariable,
                [],
                context,
                cancellationToken))
            .Select(DataTransformationRegistry.TransformationOf)
            .Distinct();
        foreach (var id in ids)
        {
            if (await GetAsync(id, context, cancellationToken) is { } transformation)
            {
                uses.AddRange(
                    NamesOf([transformation.InputSql, .. transformation.IncrementalFragments.Select(fragment => fragment.Sql)])
                        .Select(name => new EnvironmentVariableUse(name, id, null)));
            }
        }

        var validations = (await ReadAllAsync(
                DataValidationRegistry.Validations,
                [.. DataValidationRegistry.SqlMayNameAVariable, .. DataValidationRegistry.NotRemoved],
                [],
                context,
                cancellationToken))
            .Select(row => DataValidationRegistry.ToState(row, null).Validation);
        foreach (var validation in validations)
        {
            uses.AddRange(
                NamesOf([validation.Sql]).Select(name => new EnvironmentVariableUse(name, validation.Subject.Id, validation.Number)));
        }

        return uses
            .OrderBy(use => use.Variable, StringComparer.Ordinal)
            .ThenBy(use => use.TransformationId, StringComparer.Ordinal)
            .ThenBy(use => use.ValidationNumber ?? 0)
            .ToArray();

        // SQL that was registered before variables could be named may hold braces that are no tag. It names none.
        static IEnumerable<string> NamesOf(IEnumerable<string> sqls)
        {
            try
            {
                return sqls.SelectMany(EnvironmentValues.NamesIn).Distinct().ToArray();
            }
            catch (ArgumentException)
            {
                return [];
            }
        }
    }

    /// <summary>
    /// The commands that bring what names an environment variable up to the value the variable
    /// is given: the views of the transformations and the validations whose SQL names it are
    /// made again with that value, and the procedure that creates a table, which makes the
    /// views of its validations, with them. None when nothing names the variable.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The table of a transformation is left as it is: its rows were loaded with the value the
    /// variable had, and stay until the table is refreshed. That it holds such rows is
    /// recorded, for a table that has been loaded, with the value the variable had, and stays
    /// recorded until the table is loaded whole.
    /// </para>
    /// <para>
    /// What checking a validation found was found with the SQL it had, so it goes with the
    /// view, as it does when the validation's SQL is changed.
    /// </para>
    /// </remarks>
    /// <param name="was">The variable as it is before the change.</param>
    /// <param name="values">The values the variables are to have, with the one that is changed as it is to be.</param>
    /// <param name="now">When the variable is changed.</param>
    /// <param name="context">Who is changing it and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="DatabaseNotSetUpException">
    /// A table that was loaded names the variable, and the database was set up before it kept
    /// which tables hold rows of an earlier value.
    /// </exception>
    internal async Task<IReadOnlyList<ISqlCommand>> PlanFollowVariableAsync(
        EnvironmentVariable was,
        EnvironmentValues values,
        DateTimeOffset now,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var uses = (await FindVariableUsesAsync(context, cancellationToken)).Where(use => use.Variable == was.Name).ToArray();
        if (uses.Length == 0)
        {
            return [];
        }

        // Nothing is made again while a refresh runs.
        var commands = new List<ISqlCommand> { DataRefreshRegistry.ShareLock() };
        foreach (var of in uses.GroupBy(use => use.TransformationId!))
        {
            var id = of.Key;
            if (await GetAsync(id, context, cancellationToken) is not { } transformation)
            {
                continue;
            }

            var validations = await ReadValidationsAsync(id, context, cancellationToken);
            var objects = await ObjectsOfAsync(transformation, null, null, validations, context, cancellationToken, values);
            if (of.Any(use => use.ValidationNumber is null))
            {
                commands.Add(new CreateOrReplaceViewCommand(objects.InputView));
                commands.AddRange(MakeIncremental(objects));
                commands.AddRange(await MarkEarlierValueAsync(id, was, now, context, cancellationToken));
            }

            foreach (var validation in validations.Where(each => of.Any(use => use.ValidationNumber == each.Number)))
            {
                commands.Add(new CreateOrReplaceViewCommand(DataValidationView.Of(validation, values)));
                commands.Add(DataValidationRegistry.DeleteResult(validation.Subject, validation.Number));
            }

            commands.Add(new CreateOrReplaceProcedureCommand(objects.CreateProcedure));
        }

        return commands;
    }

    /// <summary>
    /// The command that records that the table of a transformation holds rows loaded with the
    /// value a variable had, or none: for a table that has never been loaded, and for one that
    /// is recorded already as holding rows of a value the variable had before.
    /// </summary>
    private async Task<IReadOnlyList<ISqlCommand>> MarkEarlierValueAsync(
        string id, EnvironmentVariable was, DateTimeOffset now, SqlContext? context, CancellationToken cancellationToken)
    {
        var published = await ReadAllAsync(
            DataRefreshRegistry.Publications, DataRefreshRegistry.OfTransformation(id), [], context, cancellationToken);
        if (published.Count == 0)
        {
            return [];
        }

        await AbcDwDatabase.RequireTablesAsync(sql, [DataRefreshRegistry.EarlierValues], context, cancellationToken);
        var marked = await ReadAllAsync(
            DataRefreshRegistry.EarlierValues, DataRefreshRegistry.OfTransformation(id), [], context, cancellationToken);
        return marked.Select(DataRefreshRegistry.ToEarlierValue).Any(earlier => earlier.Variable == was.Name)
            ? []
            : [DataRefreshRegistry.MarkEarlierValue(new DataTransformationEarlierValue(id, was.Name, was.Kind, was.Value, now))];
    }

    /// <summary>The views of validations, each with the values of the variables its SQL names.</summary>
    private async Task<SqlView[]> ValidationViewsAsync(
        IReadOnlyList<DataValidation> validations, SqlContext? context, CancellationToken cancellationToken)
    {
        var values = await ValuesForAsync(validations.Select(validation => validation.Sql), context, cancellationToken);
        return validations.Select(validation => DataValidationView.Of(validation, values)).ToArray();
    }

    /// <summary>
    /// The SQL objects of a transformation whose table has the given constraints, indexes, and
    /// validations, as <see cref="ObjectsOfAsync"/> describes.
    /// </summary>
    /// <remarks>
    /// The constraints come first, in the order they were added, then the indexes, then the
    /// views, which read the table as it is then.
    /// </remarks>
    internal DataTransformationInternalDefinition ObjectsOf(
        DataTransformation transformation,
        IReadOnlyList<DataTransformationIndex> indexes,
        IReadOnlyList<DataTransformationConstraint> constraints,
        IReadOnlyList<DataValidation> validations,
        EnvironmentValues values)
    {
        var table = new DataTransformationInternalDefinition(transformation, sql.Dialect, values).OutputTable;
        var views = validations.Select(validation => DataValidationView.Of(validation, values)).ToArray();
        ISqlCommand[] made =
        [
            .. constraints.Select(constraint => CreateCommandOf(table.Name, constraint)),
            .. indexes.Select(index => new CreateIndexCommand(table.Name, index.ToIndex())),
            .. views.Select(view => new CreateOrReplaceViewCommand(view)),
        ];
        return new DataTransformationInternalDefinition(
            transformation,
            sql.Dialect,
            values,
            made.SelectMany(command => sql.ScriptForProcedure(command, table)).ToArray(),
            views.SelectMany(view => sql.ScriptForProcedure(new DropObjectCommand(view.Name, SqlObjectKind.View), table)).ToArray());
    }

    /// <summary>The indexes the table of a transformation has, read without asking first whether the registry is there.</summary>
    private async Task<IReadOnlyList<DataTransformationIndex>> CurrentIndexesAsync(
        string id, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadIndexesAsync(id, context, cancellationToken))
            .Where(index => index.DroppedSequence is null)
            .Select(index => index.Index)
            .ToArray();

    /// <summary>The constraints the table of a transformation has, read without asking first whether the registry is there.</summary>
    private async Task<IReadOnlyList<DataTransformationConstraint>> CurrentConstraintsAsync(
        string id, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadConstraintsAsync(id, context, cancellationToken))
            .Where(constraint => constraint.DroppedSequence is null)
            .Select(constraint => constraint.Constraint)
            .ToArray();

    /// <summary>The command that gives a table a constraint of a transformation.</summary>
    private static ISqlCommand CreateCommandOf(SqlObjectName table, DataTransformationConstraint constraint) => constraint.Kind switch
    {
        DataTransformationConstraintKind.Unique => new CreateUniqueConstraintCommand(table, constraint.Name, constraint.Columns),
        DataTransformationConstraintKind.ForeignKey => new CreateForeignKeyCommand(table, constraint.ToForeignKey()),
        _ => new CreateCheckCommand(table, constraint.Name, constraint.Condition!),
    };

    /// <summary>
    /// The commands that make the procedures that create and delete the table of a
    /// transformation again, for its table with the given constraints, indexes, and validations.
    /// </summary>
    internal async Task<IReadOnlyList<ISqlCommand>> RemakeTableProceduresAsync(
        DataTransformation transformation,
        IReadOnlyList<DataTransformationIndex>? indexes,
        IReadOnlyList<DataTransformationConstraint>? constraints,
        IReadOnlyList<DataValidation>? validations,
        SqlContext? context,
        CancellationToken cancellationToken,
        EnvironmentValues? values = null)
    {
        var objects = await ObjectsOfAsync(
            transformation, indexes, constraints, validations, context, cancellationToken, values);
        return
        [
            new CreateOrReplaceProcedureCommand(objects.CreateProcedure),
            new CreateOrReplaceProcedureCommand(objects.DeleteProcedure),
        ];
    }

    /// <summary>The identity key of a transformation as a column of its table: a whole number the database gives each row.</summary>
    private static SqlColumn IdentityKey(SqlColumnName name) =>
        new() { Name = name, DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = true };

    /// <summary>
    /// What the database makes of a SELECT statement as a view: the view's definition as the
    /// database keeps it, and what the view reads. The view is created under a name of its
    /// own in a transaction that is then undone, so nothing is left of it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The statement cannot be made into a view, or it reads something the database cannot
    /// tell the place of.
    /// </exception>
    private async Task<(string Definition, IReadOnlyList<SqlObjectName> Reads)> DescribeAsViewAsync(
        string inputSql, SqlContext? context, CancellationToken cancellationToken)
    {
        var scratch = new SqlObjectName(DataTransformationInternalDefinition.InputSchema, $"v_inspect_{Guid.NewGuid():N}");
        await using var batch = await sql.BeginBatchAsync(context, cancellationToken: cancellationToken);
        try
        {
            await batch.ExecuteAsync(
                new CreateOrReplaceViewCommand(new SqlView { Name = scratch, Definition = inputSql.Trim() }),
                cancellationToken);
        }
        catch (DbException refused)
        {
            throw new InvalidOperationException($"The SQL cannot be made into a view. {refused.Message}", refused);
        }

        try
        {
            var reads = await batch.QueryAsync(new GetViewDependenciesQuery(scratch), cancellationToken);
            var view = await batch.QueryAsync(new GetViewQuery(scratch), cancellationToken);
            return (view!.Definition, reads);
        }
        catch (NotSupportedException unfollowed)
        {
            throw new InvalidOperationException($"The SQL reads something that cannot be followed. {unfollowed.Message}", unfollowed);
        }
    }

    /// <summary>
    /// Whether what an input reads is something AbcDw manages: a dataset that is registered, a
    /// table of a reference, or the table of a registered transformation.
    /// </summary>
    private async Task<bool> IsManagedAsync(
        DataTransformationDependency dependency, SqlContext? context, CancellationToken cancellationToken) =>
        dependency.Kind switch
        {
            DataTransformationDependencyKind.SourceDataset => (await ReadAllAsync(
                DataSourceRegistry.Datasets,
                DataSourceRegistry.DatasetIs(dependency.SourceId!, dependency.Id),
                [],
                context,
                cancellationToken)).Count > 0,
            DataTransformationDependencyKind.Reference => await sql.QueryAsync(
                new ObjectExistsQuery(dependency.Relation, SqlObjectKind.Table), context, cancellationToken),
            _ => await IsRegisteredAsync(dependency.Id, context, cancellationToken),
        };

    private async Task<bool> IsRegisteredAsync(string id, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadAllAsync(
            DataTransformationRegistry.Transformations,
            DataTransformationRegistry.TransformationIs(id),
            [],
            context,
            cancellationToken)).Count > 0;

    /// <summary>
    /// What reads a table, as it is written in messages: the transformations whose input was
    /// recorded as reading it, the validations whose view reads it now, and the other views
    /// that read it now. A view that is the input of one of those transformations is not
    /// listed again.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="own">The views that go with the table and are not counted as reading it.</param>
    /// <param name="context">Who is asking and why.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <remarks>
    /// Both are asked, because not every engine stops a table from being dropped while a view
    /// reads it, and a view can be gone while the record of what it read is still there.
    /// </remarks>
    private async Task<IReadOnlyList<string>> GetReadersAsync(
        SqlObjectName table, IReadOnlyList<SqlObjectName> own, SqlContext? context, CancellationToken cancellationToken)
    {
        var recorded = await ReadAllAsync(
            DataTransformationRegistry.Dependencies, DataTransformationRegistry.Reading(table), [], context, cancellationToken);
        var transformations = recorded.Select(DataTransformationRegistry.TransformationOf).ToList();

        // A view in the schema of the validations is a validation only when one is registered under its name.
        var registered = new Dictionary<string, IReadOnlyList<DataValidation>>(StringComparer.Ordinal);
        var validations = new List<string>();
        var views = new List<SqlObjectName>();
        foreach (var view in await sql.QueryAsync(new GetReadingViewsQuery(table), context, cancellationToken))
        {
            if (own.Contains(view))
            {
                continue;
            }

            var reader = DataTransformationInternalDefinition.IdOfInputView(view);
            if (reader is not null && await IsRegisteredAsync(reader, context, cancellationToken))
            {
                transformations.Add(reader);
                continue;
            }

            if (DataValidationView.Read(view) is { } named)
            {
                if (!registered.TryGetValue(named.Subject.Id, out var known))
                {
                    known = await ReadValidationsAsync(named.Subject.Id, context, cancellationToken);
                    registered.Add(named.Subject.Id, known);
                }

                if (known.Any(validation => validation.Number == named.Number && validation.Level == named.Level))
                {
                    validations.Add($"validation {named.Number} of {named.Subject.Label}");
                    continue;
                }
            }

            views.Add(view);
        }

        return
        [
            .. transformations.Distinct().Order(StringComparer.Ordinal).Select(reader => $"transformation '{reader}'"),
            .. validations,
            .. views.Select(view => $"view {Label(view)}"),
        ];
    }

    /// <summary>The validations of a transformation that are there, in the order of their numbers, as they are registered.</summary>
    internal async Task<IReadOnlyList<DataValidation>> ReadValidationsAsync(
        string id, SqlContext? context, CancellationToken cancellationToken) =>
        (await ReadAllAsync(
            DataValidationRegistry.Validations,
            [.. DataValidationRegistry.OfSubject(DataValidationSubject.Transformation(id)), .. DataValidationRegistry.NotRemoved],
            DataValidationRegistry.ByNumber,
            context,
            cancellationToken))
        .Select(row => DataValidationRegistry.ToState(row, null).Validation)
        .ToArray();

    /// <summary>
    /// Checks that nothing has a name one of the transformation's objects would have, or the
    /// view of its first validation, so that nothing that is not a transformation's is
    /// replaced or taken over.
    /// </summary>
    private async Task RequireNamesAreFreeAsync(
        string id,
        DataTransformationInternalDefinition objects,
        SqlObjectName validationView,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        SqlObjectName? taken = null;
        foreach (var relation in new[] { objects.InputView.Name, objects.OutputTable.Name, validationView })
        {
            if (await sql.QueryAsync(new GetRelationColumnsQuery(relation), context, cancellationToken) is not null)
            {
                taken ??= relation;
            }
        }

        foreach (var procedure in new[] { objects.CreateProcedure.Name, objects.LoadProcedure.Name, objects.DeleteProcedure.Name })
        {
            if (await sql.QueryAsync(new ObjectExistsQuery(procedure, SqlObjectKind.Procedure), context, cancellationToken))
            {
                taken ??= procedure;
            }
        }

        if (taken is { } existing)
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot be registered because {Label(existing)} already exists and is not " +
                "part of a transformation.");
        }

        if (objects.IncrementalView is not null)
        {
            await RequireIncrementalNamesAreFreeAsync(id, "registered", context, cancellationToken);
        }
    }

    /// <summary>
    /// Checks that nothing has the name of the view of a transformation's incremental query, or
    /// of the procedure that reads it, before a transformation that had neither is given them.
    /// </summary>
    /// <param name="id">The transformation.</param>
    /// <param name="done">What is being done to it, as the refusal says it: <c>registered</c> or <c>changed</c>.</param>
    /// <param name="context">Who is asking and why.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    private async Task RequireIncrementalNamesAreFreeAsync(
        string id, string done, SqlContext? context, CancellationToken cancellationToken)
    {
        var view = DataTransformationInternalDefinition.IncrementalViewOf(id);
        var procedure = DataTransformationInternalDefinition.UpsertProcedureOf(id);
        var taken = await sql.QueryAsync(new GetRelationColumnsQuery(view), context, cancellationToken) is not null ? view
            : await sql.QueryAsync(new ObjectExistsQuery(procedure, SqlObjectKind.Procedure), context, cancellationToken) ? procedure
            : (SqlObjectName?)null;
        if (taken is { } existing)
        {
            throw new InvalidOperationException(
                $"Transformation '{id}' cannot be {done} with incremental SQL because {Label(existing)} already " +
                "exists and is not part of a transformation.");
        }
    }

    /// <summary>
    /// The procedures of a transformation: the ones that create, load, and delete its table,
    /// and last the one that adds and changes rows from its incremental query, when it has one.
    /// </summary>
    private static IEnumerable<SqlProcedure> ProceduresOf(DataTransformationInternalDefinition objects) =>
        objects.UpsertProcedure is { } upsert
            ? [objects.CreateProcedure, objects.LoadProcedure, objects.DeleteProcedure, upsert]
            : [objects.CreateProcedure, objects.LoadProcedure, objects.DeleteProcedure];

    /// <summary>The views that hold the SQL of a transformation: its input view, and the view of its incremental query when it has one.</summary>
    private static IEnumerable<SqlView> ViewsOf(DataTransformationInternalDefinition objects) =>
        objects.IncrementalView is { } incremental ? [objects.InputView, incremental] : [objects.InputView];

    /// <summary>Checks that the columns of a definition are the ones its SQL returns.</summary>
    private static void CheckColumns(DataTransformation transformation, IReadOnlyList<SqlColumn> returned)
    {
        if (!transformation.Columns.Select(column => column.Name).SequenceEqual(returned.Select(column => column.Name)))
        {
            throw new ArgumentException(
                $"The columns of transformation '{transformation.Id}' must be the ones its SQL returns, in the same " +
                $"order: {Names(returned)}.");
        }

        foreach (var (given, actual) in transformation.Columns.Zip(returned))
        {
            if (given.DataKind != actual.DataKind)
            {
                throw new ArgumentException(
                    $"Column '{given.Name.Name}' of transformation '{transformation.Id}' is given as {given.DataKind}, " +
                    $"but its SQL returns {actual.DataKind} values.");
            }
        }
    }

    /// <summary>
    /// The commands that add columns to the table of a transformation. A column is added as
    /// one that can be empty, and one that must have a value is then made so, which the
    /// database takes only for a table without rows.
    /// </summary>
    private static IEnumerable<ISqlCommand> AddColumns(SqlObjectName table, IReadOnlyList<SqlColumn> added)
    {
        if (added.Count > 0)
        {
            yield return new AlterTableCommand(table) { AddColumns = added };
        }

        var required = added.Where(column => !column.IsNullable).ToArray();
        if (required.Length > 0)
        {
            yield return new AlterTableCommand(table)
            {
                ChangeColumns = required.Select(column => new SqlColumnChange(column.Name, column)).ToArray(),
            };
        }
    }

    /// <summary>Text that says something, or null for text that is missing or only spaces.</summary>
    private static string? Given(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>A column's kind and size, and whether every row must have a value in it.</summary>
    private static string KindSizeAndNull(SqlColumn column) =>
        SqlColumnRules.KindAndSize(column) + (column.IsNullable ? "" : ", not null");

    private static string Names(IEnumerable<SqlColumn> columns) =>
        string.Join(", ", columns.Select(column => column.Name.Name));

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";

    /// <summary>
    /// Checks that the database has what transformations need of it: the tables that record
    /// them, what refreshing them did, and their validations, the table that records the
    /// datasets an input can read, and the schemas that hold their objects and the views of
    /// their validations. Setting the database up creates all of it.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">One of them is missing.</exception>
    private async Task RequireRegistryAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        await DataTransformationRegistry.RequireAsync(sql, context, cancellationToken);
        await DataTransformationTagRegistry.RequireAsync(sql, context, cancellationToken);
        await DataRefreshRegistry.RequireAsync(sql, context, cancellationToken);
        await DataValidationRegistry.RequireAsync(sql, context, cancellationToken);
        await AbcDwDatabase.RequireTablesAsync(sql, [DataSourceRegistry.Datasets], context, cancellationToken);
        await AbcDwDatabase.RequireSchemaAsync(
            sql, DataTransformationInternalDefinition.InputSchema, context, cancellationToken);
        await AbcDwDatabase.RequireSchemaAsync(
            sql, DataTransformationInternalDefinition.OutputSchema, context, cancellationToken);
        await AbcDwDatabase.RequireSchemaAsync(sql, DataValidationView.Schema, context, cancellationToken);
    }

    private Task<List<RegistryRow>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        RegistryRow.ReadAllAsync(sql, table, filters, sorts, context, cancellationToken);
}
