namespace AbcDw;

/// <summary>
/// Creates, drops, and reads data sources, and registers and removes their datasets. A
/// dataset is a record in the registry and a view in the schema of its data source, managed as one.
/// </summary>
/// <remarks>
/// <para>
/// Every change is one <see cref="BatchCommand"/>: the record and the view are made or
/// removed together, or not at all. The <c>Plan</c> methods return that batch without
/// running it, for use with <see cref="PreviewBatchQuery"/> or as part of a larger batch.
/// </para>
/// <para>
/// Registering a dataset copies no rows and changes nothing about the relation it reads. So
/// how the rows got there, or where they are fetched from, stays with whoever set that up.
/// </para>
/// <para>
/// A linked source reads a database on another server. It has a link of its own, made from
/// its connection's link, and each of its datasets has a linked table that the dataset's view
/// reads. All of that is made and removed in the same batches.
/// </para>
/// <para>
/// A column can have two comments. The source's is the one the database that supplies the
/// rows keeps with the column: it is read there, as it is each time, and never written. The
/// users' own is kept in the registry, with every revision of it, and only that one can be
/// changed here.
/// </para>
/// <para>
/// A source and a dataset can each have a description, which is the users' own and is kept in
/// the registry with every revision of it. A dataset also has the comment the source keeps with
/// the relation behind it, which is read there, as the comments of its columns are, and never written.
/// </para>
/// <para>
/// The registry's own tables are not created here. They are created when the database is set
/// up, and every method fails with <see cref="DatabaseNotSetUpException"/> until then.
/// </para>
/// </remarks>
public sealed class DataSourceController(ISqlDbController sql)
{
    // Data sources

    /// <summary>The data sources, in order of their IDs.</summary>
    /// <remarks>
    /// The order is worked out here and not by the database, because the engines do not agree
    /// on where an underscore or a digit comes among letters.
    /// </remarks>
    public async Task<IReadOnlyList<DataSource>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(DataSourceRegistry.Sources, [], [], context, cancellationToken);
        var databases = await ReadAllAsync(DataSourceRegistry.SourceDatabases, [], [], context, cancellationToken);
        var descriptions = await ReadAllAsync(DataSourceRegistry.SourceDescriptions, [], [], context, cancellationToken);
        var directories = await ReadDirectoriesAsync(rows, [], context, cancellationToken);
        return DataSourceRegistry.ToSources(rows, databases, descriptions, directories)
            .OrderBy(source => source.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// The rows that say which directory each of the sources is that is one. The table that
    /// holds them came later than the others, and is read only when there is such a source.
    /// </summary>
    private async Task<IReadOnlyList<RegistryRow>> ReadDirectoriesAsync(
        IReadOnlyList<RegistryRow> sources,
        IReadOnlyList<SqlFilter> filters,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        sources.Any(DataSourceRegistry.IsDirectory)
            ? await ReadAllAsync(DirectoryRegistry.SourceDirectories, filters, [], context, cancellationToken)
            : [];

    /// <summary>Reads a data source, or null when there is none of that ID.</summary>
    public async Task<DataSource?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataSourceRegistry.Sources, DataSourceRegistry.SourceIs(id), [], context, cancellationToken);
        var databases = await ReadAllAsync(
            DataSourceRegistry.SourceDatabases, DataSourceRegistry.OfSource(id), [], context, cancellationToken);
        var descriptions = await ReadAllAsync(
            DataSourceRegistry.SourceDescriptions, DataSourceRegistry.OfSource(id), [], context, cancellationToken);
        var directories = await ReadDirectoriesAsync(rows, DirectoryRegistry.OfSource(id), context, cancellationToken);
        return DataSourceRegistry.ToSources(rows, databases, descriptions, directories).FirstOrDefault();
    }

    /// <summary>
    /// Records a data source, with its description as its first revision when it is given
    /// one. Its schema is created with its first dataset. A linked source
    /// also gets its link, to its database on the server of its connection, with the login
    /// and password the connection has. The server is not asked anything, so a source whose
    /// database does not answer is made all the same.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The ID breaks a rule listed on <see cref="DataSource.Id"/>, the description breaks a rule
    /// of <see cref="DescriptionRules"/>, or what the source says of its connection and database
    /// breaks a rule.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// There is a data source of that ID already, or a schema or link of a name that would be
    /// its own, or its connection does not exist, or the database it would read there is a
    /// data source already, through that connection or another to the same server.
    /// </exception>
    public async Task CreateAsync(
        DataSource source, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanCreateAsync(source, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that record the data source.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DataSource source, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        source.Check();
        if (await GetAsync(source.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Data source '{source.Id}' already exists.");
        }

        // A schema that is there already is someone else's. What it holds would get mixed up
        // with the datasets, and would be in the way when the source is dropped.
        string[] schemas = source.Type switch
        {
            DataSourceType.LinkedDatabase => [source.Schema, source.LinkedSchema],
            DataSourceType.Directory => [source.Schema, source.IngestSchema],
            _ => [source.Schema],
        };
        foreach (var schema in schemas)
        {
            if (await sql.QueryAsync(new SchemaExistsQuery(schema), context, cancellationToken))
            {
                throw new InvalidOperationException(
                    $"Data source '{source.Id}' cannot be created because schema {schema}, which would be " +
                    "its own, already exists.");
            }
        }

        ISqlCommand[] described = source.Description is null
            ? []
            : [DataSourceRegistry.Record(new DataSourceDescriptionRevision(
                source.Id, null, 1, source.Description, DateTimeOffset.UtcNow, context?.User, context?.Comment))];
        if (source.Type is DataSourceType.Directory)
        {
            await DirectoryRegistry.RequireAsync(sql, context, cancellationToken);
            if (await DirectoryRegistry.FindConnectionAsync(sql, source.DirectoryConnectionId!, context, cancellationToken) is null)
            {
                throw new InvalidOperationException($"Connection '{source.DirectoryConnectionId}' does not exist.");
            }

            // A directory is a source once, as a database is.
            var others = await ReadAllAsync(
                DirectoryRegistry.SourceDirectories,
                DirectoryRegistry.OnConnection(source.DirectoryConnectionId!),
                [],
                context,
                cancellationToken);
            if (others.Select(DirectoryRegistry.ToSourceDirectory)
                    .FirstOrDefault(other => string.Equals(other.Directory, source.Directory, StringComparison.OrdinalIgnoreCase))
                is { SourceId: { } taken })
            {
                throw new InvalidOperationException(
                    (source.Directory!.Length == 0
                        ? $"The directory of connection '{source.DirectoryConnectionId}' itself"
                        : $"Directory {source.Directory} of connection '{source.DirectoryConnectionId}'") +
                    $" is already registered as data source '{taken}'.");
            }

            return new BatchCommand(
                [.. DataSourceRegistry.Insert(source, context), .. described, DirectoryRegistry.InsertDirectory(source)]);
        }

        if (source.ConnectionId is null)
        {
            return new BatchCommand([.. DataSourceRegistry.Insert(source, context), .. described]);
        }

        var connection = await GetConnectionAsync(source.ConnectionId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{source.ConnectionId}' does not exist.");
        SqlLinkRules.Check(LinkOf(source, connection));

        if ((await ListOnServerAsync(connection, context, cancellationToken))
            .FirstOrDefault(other => other.Database == source.Database) is { } registered)
        {
            throw new InvalidOperationException(
                $"Database {source.Database} on {connection.Server}:{connection.Port} is already registered as data " +
                $"source '{registered.Id}'.");
        }

        // A link that is there already is someone else's, and is not taken over.
        if (await sql.QueryAsync(new GetLinkQuery(source.Link), context, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                $"Data source '{source.Id}' cannot be created because the database already has a link named " +
                $"{source.Link}.");
        }

        return new BatchCommand(
        [
            .. DataSourceRegistry.Insert(source, context),
            .. described,
            new CopyLinkCommand(connection.Link, source.Link, source.Database!),
        ]);
    }

    /// <summary>
    /// Drops a data source and its schema, and the link of a linked source, and removes the
    /// record of it with every revision of its description. Its datasets are removed first,
    /// one by one.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist, it still has datasets, or its schema holds something
    /// that is not one of its datasets.
    /// </exception>
    public async Task DropAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that drop the data source.</summary>
    public async Task<BatchCommand> PlanDropAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{id}' does not exist.");
        var datasets = await ReadAllAsync(
            DataSourceRegistry.Datasets, DataSourceRegistry.OfSource(id), [], context, cancellationToken);
        if (datasets.Count > 0)
        {
            throw new InvalidOperationException(
                $"Data source '{id}' still has {(datasets.Count == 1 ? "1 dataset" : $"{datasets.Count} datasets")}. " +
                "Remove them first.");
        }

        ISqlCommand[] linked = source.Type switch
        {
            DataSourceType.LinkedDatabase => [new DropSchemaCommand(source.LinkedSchema), new DropLinkCommand(source.Link)],
            DataSourceType.Directory => [new DropSchemaCommand(source.IngestSchema), DirectoryRegistry.DeleteDirectory(id)],
            _ => [],
        };
        return new BatchCommand(
            [new DropSchemaCommand(source.Schema), .. linked, .. DataSourceRegistry.DeleteSource(id)]);
    }

    /// <summary>
    /// Reaches the database of a linked source and reports whether it answered, and compares
    /// the source's link with where its connection goes. Nothing is changed. A source that
    /// reads this database has nothing to reach and nothing to compare.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data source does not exist.</exception>
    public async Task<DataSourceState> GetStateAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var source = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{id}' does not exist.");
        if (source.ConnectionId is null)
        {
            return new DataSourceState(null, []);
        }

        var link = await sql.QueryAsync(new GetLinkQuery(source.Link), context, cancellationToken);
        if (link is null)
        {
            return new DataSourceState(
                "The database could not be tried, because the source's link is missing.",
                [$"Its link, {source.Link}, is missing from the database."]);
        }

        var problems = new List<string>();
        if (await GetConnectionAsync(source.ConnectionId, context, cancellationToken) is { } connection
            && LinkOf(source, connection) is var expected
            && link != expected)
        {
            problems.Add(
                $"Its link goes to {DataConnection.Describe(link)}. Its connection, '{connection.Id}', says " +
                $"{DataConnection.Describe(expected)}.");
        }

        var test = await sql.QueryAsync(new TestLinkQuery(source.Link), context, cancellationToken);
        return new DataSourceState(test.Error, problems);
    }

    // What can be registered

    /// <summary>
    /// The relations that can be registered as a dataset of a source: everything rows can be
    /// read from. For a source that reads this database, that is what the database holds
    /// apart from the schemas AbcDw keeps for itself. For a linked source, it is what its
    /// database on the other server holds.
    /// </summary>
    /// <exception cref="InvalidOperationException">The database of a linked source could not be read.</exception>
    public async Task<IReadOnlyList<SqlRelation>> GetRegistrableRelationsAsync(
        DataSource source, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (source.ConnectionId is not null)
        {
            return await sql.QueryAsync(new GetLinkRelationsQuery(source.Link), context, cancellationToken);
        }

        // The datasets of a directory are its files, which FileDatasetController lists.
        if (source.Type is DataSourceType.Directory)
        {
            return [];
        }

        var relations = await sql.QueryAsync(new GetRelationsQuery(), context, cancellationToken);
        return relations.Where(relation => !IsKeptByAbcDw(relation.Name.Schema)).ToArray();
    }

    /// <summary>
    /// Reads the columns of a relation that can be registered under a source, with the data
    /// kind each would have in a dataset, or why it cannot be part of one, and the comment the
    /// database that holds the relation keeps with each. The answer is null when there is no
    /// such relation.
    /// </summary>
    /// <remarks>
    /// They are read where the relation is, as they are now. So this is also how the columns
    /// behind a dataset are read, with their comments, and with those the dataset left out.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The relation is in a schema no source reads from: one AbcDw keeps for itself, in this
    /// database, or one the database it is in keeps for itself, such as its catalog.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The relation is there and cannot be read, or the database of a linked source could not be read.
    /// </exception>
    public async Task<IReadOnlyList<SqlRelationColumn>?> GetRelationColumnsAsync(
        DataSource source, SqlObjectName relation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RefuseKeptSchemaAsync(source, relation, context, cancellationToken);
        if (source.ConnectionId is not null)
        {
            return await sql.QueryAsync(
                new GetLinkRelationColumnsQuery(source.Link, relation), context, cancellationToken);
        }

        return await sql.QueryAsync(new GetRelationColumnsQuery(relation), context, cancellationToken);
    }

    /// <summary>
    /// Reads the constraints of a relation that can be registered under a source, as the
    /// database that holds the relation has them, in order of their names. The answer is null
    /// when there is no such relation, and empty when it has none, as a view never has.
    /// </summary>
    /// <remarks>
    /// They are read where the relation is, each time: from this database, or, for a linked
    /// source, from its database on the other server. Nothing is recorded of them, and a
    /// dataset's view and linked table have none. So this is also how the constraints behind
    /// a dataset are read: by the relation that supplies its rows.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The relation's schema or name cannot be written, or the relation is in a schema no
    /// source reads from: one AbcDw keeps for itself, in this database, or one the database it
    /// is in keeps for itself, such as its catalog.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The database of a linked source could not be read, or this database lacks what reading
    /// constraints on another server needs, with the reason.
    /// </exception>
    public async Task<IReadOnlyList<SqlRelationConstraint>?> GetRelationConstraintsAsync(
        DataSource source, SqlObjectName relation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RefuseKeptSchemaAsync(source, relation, context, cancellationToken);
        if (source.ConnectionId is not null)
        {
            return await sql.QueryAsync(
                new GetLinkRelationConstraintsQuery(source.Link, relation), context, cancellationToken);
        }

        return await sql.QueryAsync(new GetRelationConstraintsQuery(relation), context, cancellationToken);
    }

    /// <summary>
    /// Reads the indexes of a relation that can be registered under a source, as the database
    /// that holds the relation has them, in order of their names. The answer is null when
    /// there is no such relation, and empty when it has none. They are read as
    /// <see cref="GetRelationConstraintsAsync"/> reads constraints, and fail as it does.
    /// </summary>
    public async Task<IReadOnlyList<SqlRelationIndex>?> GetRelationIndexesAsync(
        DataSource source, SqlObjectName relation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RefuseKeptSchemaAsync(source, relation, context, cancellationToken);
        if (source.ConnectionId is not null)
        {
            return await sql.QueryAsync(
                new GetLinkRelationIndexesQuery(source.Link, relation), context, cancellationToken);
        }

        return await sql.QueryAsync(new GetRelationIndexesQuery(relation), context, cancellationToken);
    }

    /// <summary>
    /// Reads what a diagram of a source is drawn from: its datasets with their columns, the
    /// primary keys and foreign keys of the relations behind them, and the relations that
    /// those foreign keys refer to and no dataset reads, with their columns and keys.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The keys are read where the relations are, as they are now: from this database, or, for
    /// a linked source, from its database on the other server, in one question for the
    /// relations behind the datasets and one for those they refer to. The columns of each
    /// relation that no dataset reads are read as <see cref="GetRelationColumnsAsync"/> reads them.
    /// </para>
    /// <para>
    /// When the keys cannot be read, because the other server does not answer or this
    /// database lacks what reading them there needs, the datasets are still there, without
    /// keys, and the reason is told. A relation that is referred to in a schema that cannot
    /// be read, one AbcDw keeps for itself or the database keeps for itself, is left out.
    /// </para>
    /// </remarks>
    public async Task<DataSourceDiagram> GetDiagramAsync(
        DataSource source, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var datasets = await ListDatasetsAsync(source.Id, context, cancellationToken);
        var behind = datasets.Select(dataset => dataset.BackingRelation).Distinct().ToArray();

        IReadOnlyList<SqlRelationKeys> keys;
        try
        {
            keys = await GetRelationKeysAsync(source, behind, context, cancellationToken);
        }
        catch (Exception refused) when (refused is InvalidOperationException or System.Data.Common.DbException)
        {
            return new DataSourceDiagram(datasets, [], [], refused.Message);
        }

        var read = behind.ToHashSet();
        var referred = keys.SelectMany(relation => relation.Keys)
            .Select(key => key.ReferencedRelation)
            .OfType<SqlObjectName>()
            .Where(relation => !read.Contains(relation))
            .Distinct()
            .OrderBy(relation => relation.Schema, StringComparer.Ordinal)
            .ThenBy(relation => relation.Name, StringComparer.Ordinal)
            .ToList();

        var others = new List<DataSourceDiagramRelation>();
        foreach (var relation in referred)
        {
            try
            {
                others.Add(new DataSourceDiagramRelation(
                    relation, await GetRelationColumnsAsync(source, relation, context, cancellationToken)));
            }
            catch (ArgumentException)
            {
                // In a schema that cannot be read, so it is no relation a source could register.
            }
            catch (Exception unread) when (unread is InvalidOperationException or System.Data.Common.DbException)
            {
                others.Add(new DataSourceDiagramRelation(relation, null));
            }
        }

        try
        {
            keys = [.. keys, .. await GetRelationKeysAsync(
                source, others.Select(other => other.Relation).ToArray(), context, cancellationToken)];
        }
        catch (Exception refused) when (refused is InvalidOperationException or System.Data.Common.DbException)
        {
            // Those it refers to are there without keys of their own; what refers to them is not lost.
        }

        return new DataSourceDiagram(
            datasets,
            keys.OrderBy(relation => relation.Relation.Schema, StringComparer.Ordinal)
                .ThenBy(relation => relation.Relation.Name, StringComparer.Ordinal)
                .ToArray(),
            others,
            null);
    }

    /// <summary>The keys of relations of a source, from where they are. None are asked about for no relation.</summary>
    private async Task<IReadOnlyList<SqlRelationKeys>> GetRelationKeysAsync(
        DataSource source, IReadOnlyList<SqlObjectName> relations, SqlContext? context, CancellationToken cancellationToken)
    {
        if (relations.Count == 0)
        {
            return [];
        }

        return source.ConnectionId is not null
            ? await sql.QueryAsync(new GetLinkRelationKeysQuery(source.Link, relations), context, cancellationToken)
            : await sql.QueryAsync(new GetRelationKeysQuery(relations), context, cancellationToken);
    }

    /// <summary>
    /// Reads one page of the rows of a relation that can be registered under a source, as it
    /// is now, without registering it. The answer has the columns that could be part of a
    /// dataset, and is null when there is no such relation. Nothing is kept: for a linked
    /// source the rows are fetched from the other server and no linked table is left.
    /// </summary>
    /// <param name="source">The source the relation would be registered under.</param>
    /// <param name="relation">The relation.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many rows to skip before the first one returned.</param>
    /// <param name="sorts">The order of the rows. When none is given, the first column that can be sorted by.</param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">
    /// The relation is in a schema no source reads from, one AbcDw keeps for itself, in this
    /// database, or one the database it is in keeps for itself, such as its catalog, or a
    /// column to sort by is not one that can be read.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The relation has no column that can be used, or its rows could not be read, with the reason.
    /// </exception>
    public async Task<SqlRowSet?> GetRelationRowsAsync(
        DataSource source,
        SqlObjectName relation,
        int limit,
        int offset = 0,
        IReadOnlyList<SqlSort>? sorts = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        await RefuseKeptSchemaAsync(source, relation, context, cancellationToken);
        if (source.ConnectionId is not null)
        {
            return await sql.QueryAsync(
                new GetLinkRowsQuery(source.Link, relation, limit, offset) { Sorts = sorts ?? [] },
                context,
                cancellationToken);
        }

        var available = await GetRelationColumnsAsync(source, relation, context, cancellationToken);
        if (available is null)
        {
            return null;
        }

        var usable = available.Where(column => column.Column is not null).Select(column => column.Column!).ToArray();
        if (usable.Length == 0)
        {
            throw new InvalidOperationException($"{Label(relation)} has no column that can be read here.");
        }

        foreach (var sort in sorts ?? [])
        {
            if (usable.All(column => column.Name != sort.Column))
            {
                throw new ArgumentException(
                    $"{Label(relation)} has no column named '{sort.Column.Name}' that can be read here.");
            }
        }

        var query = new GetRowsQuery(relation, limit, offset)
        {
            Columns = usable.Select(column => column.Name).ToArray(),
            Sorts = sorts is { Count: > 0 }
                ? sorts
                : usable
                    .Where(SqlRowRules.CanSort)
                    .Take(1)
                    .Select(column => new SqlSort(column.Name))
                    .ToArray(),
        };

        try
        {
            return await sql.QueryAsync(query, context, cancellationToken);
        }
        catch (System.Data.Common.DbException refused)
        {
            throw new InvalidOperationException($"The rows of {Label(relation)} could not be read. {refused.Message}");
        }
    }

    // Datasets

    /// <summary>The datasets of a data source, in order of their IDs. Empty when it has none or does not exist.</summary>
    public async Task<IReadOnlyList<SourceDataset>> ListDatasetsAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        await RequireRegistryAsync(context, cancellationToken);
        var datasets = await ReadAllAsync(
            DataSourceRegistry.Datasets, DataSourceRegistry.OfSource(sourceId), [], context, cancellationToken);
        var columns = await ReadAllAsync(
            DataSourceRegistry.DatasetColumns,
            DataSourceRegistry.OfSource(sourceId),
            DataSourceRegistry.ColumnOrder,
            context,
            cancellationToken);
        var columnsOf = columns.ToLookup(DataSourceRegistry.DatasetOf);
        var descriptionsOf = (await ReadAllAsync(
                DataSourceRegistry.DatasetDescriptions, DataSourceRegistry.OfSource(sourceId), [], context, cancellationToken))
            .ToLookup(DataSourceRegistry.DatasetOf);
        return datasets
            .Select(row => DataSourceRegistry.ToDataset(
                row, columnsOf[DataSourceRegistry.KeyOf(row)], descriptionsOf[DataSourceRegistry.KeyOf(row)]))
            .OrderBy(dataset => dataset.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Every dataset there is, by the data source it belongs to, without its columns: its ID,
    /// the relation it reads, and its description. The datasets of each source are in order of their IDs. A data
    /// source with none has none in the answer.
    /// </summary>
    public async Task<ILookup<string, SourceDatasetName>> ListDatasetNamesAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var datasets = await ReadAllAsync(DataSourceRegistry.Datasets, [], [], context, cancellationToken);
        var descriptionsOf = (await ReadAllAsync(DataSourceRegistry.DatasetDescriptions, [], [], context, cancellationToken))
            .ToLookup(DataSourceRegistry.DatasetOf);
        return datasets
            .Select(row => DataSourceRegistry.ToDatasetName(row, descriptionsOf[DataSourceRegistry.KeyOf(row)]))
            .OrderBy(dataset => dataset.Id, StringComparer.Ordinal)
            .ToLookup(dataset => dataset.SourceId);
    }

    /// <summary>Reads a dataset as it was registered, or null when there is none of that ID.</summary>
    public async Task<SourceDataset?> GetDatasetAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        SourceDataset.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var datasets = await ReadAllAsync(
            DataSourceRegistry.Datasets, DataSourceRegistry.DatasetIs(sourceId, id), [], context, cancellationToken);
        if (datasets.Count == 0)
        {
            return null;
        }

        var columns = await ReadAllAsync(
            DataSourceRegistry.DatasetColumns,
            DataSourceRegistry.ColumnsOf(sourceId, id),
            DataSourceRegistry.ColumnOrder,
            context,
            cancellationToken);
        var descriptions = await ReadAllAsync(
            DataSourceRegistry.DatasetDescriptions, DataSourceRegistry.DescriptionsOf(sourceId, id), [], context, cancellationToken);
        return DataSourceRegistry.ToDataset(datasets[0], columns, descriptions);
    }

    /// <summary>
    /// Registers a relation as a dataset: records it, and creates the view that
    /// transformations read. No rows are copied. Under a source that reads this database the
    /// relation is one that is already in it, and the view reads it as it is. Under a linked
    /// source the relation is in the source's database on the other server: a linked table
    /// is created for it, with the types the columns have there, and the view reads that.
    /// </summary>
    /// <param name="sourceId">The ID of the data source the dataset is to belong to.</param>
    /// <param name="id">The ID of the dataset, which is also the name of its view.</param>
    /// <param name="backingRelation">The relation that supplies the rows.</param>
    /// <param name="columns">
    /// The columns of the relation that the dataset is to have, in order. Each keeps the name
    /// it has in the relation and gets the data kind it has there.
    /// </param>
    /// <param name="description">
    /// What the dataset holds and what it is for, which becomes the first revision of its
    /// description, or null to register it without one.
    /// </param>
    /// <param name="readings">
    /// How the dataset is to read each column that it is not to read as what the relation keeps
    /// it as, by the column's name: one of the readings the relation's column offers. A column
    /// gets the data kind its reading gives. Null when every column is read as it is.
    /// </param>
    /// <param name="context">Who is registering the dataset and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, the description breaks a rule of <see cref="DescriptionRules"/>, no
    /// columns are given, one is given twice, the relation is in a schema AbcDw keeps for
    /// itself, a column is not in the relation or cannot be used, or a reading is of a column
    /// that is not among the columns given or that cannot be read that way.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist, the dataset is registered already, there is no such
    /// relation, the relation is a dataset already, something else has the name the view or the linked table would have, or the
    /// database of a linked source could not be read.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The login of a linked source's connection may not read the relation.
    /// </exception>
    public async Task RegisterAsync(
        string sourceId,
        string id,
        SqlObjectName backingRelation,
        IReadOnlyList<SqlColumnName> columns,
        string? description = null,
        IReadOnlyDictionary<SqlColumnName, SqlColumnReading>? readings = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanRegisterAsync(sourceId, id, backingRelation, columns, description, readings, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The commands that register the dataset, with the relation as it is now.</summary>
    public async Task<BatchCommand> PlanRegisterAsync(
        string sourceId,
        string id,
        SqlObjectName backingRelation,
        IReadOnlyList<SqlColumnName> columns,
        string? description = null,
        IReadOnlyDictionary<SqlColumnName, SqlColumnReading>? readings = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        SourceDataset.CheckId(id);
        readings ??= new Dictionary<SqlColumnName, SqlColumnReading>();
        var source = await GetAsync(sourceId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{sourceId}' does not exist.");
        if (source.Type is DataSourceType.Directory)
        {
            throw new InvalidOperationException(
                $"Data source '{sourceId}' is a directory, whose datasets are files. A table or view is registered " +
                "under a data source that reads a database.");
        }

        if (await GetDatasetAsync(sourceId, id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Dataset '{id}' of data source '{sourceId}' is already registered.");
        }

        var available = await GetRelationColumnsAsync(source, backingRelation, context, cancellationToken)
            ?? throw new InvalidOperationException(
                $"There is no table or view {Backing(source, backingRelation)} to register.");
        if (await FindDatasetOfAsync(source, backingRelation, context, cancellationToken) is { } registered)
        {
            throw new InvalidOperationException(
                $"{Backing(source, backingRelation)} is already registered as dataset '{registered.Id}' of data " +
                $"source '{registered.SourceId}'.");
        }

        var dataset = new SourceDataset
        {
            SourceId = sourceId,
            Id = id,
            BackingRelation = backingRelation,
            Columns = columns
                .Select(column => Registered(
                    column,
                    Backing(source, backingRelation),
                    available,
                    readings.TryGetValue(column, out var reading) ? reading : null))
                .ToArray(),
            Readings = readings,
            Description = description,
        };
        dataset.Check();
        ISqlCommand[] described = description is null
            ? []
            : [DataSourceRegistry.Record(new DataSourceDescriptionRevision(
                sourceId, id, 1, description, DateTimeOffset.UtcNow, context?.User, context?.Comment))];

        // The view is made in place of whatever has its name, so a name that is taken is refused.
        foreach (var kind in new[] { SqlObjectKind.Table, SqlObjectKind.View })
        {
            if (await sql.QueryAsync(new ObjectExistsQuery(dataset.Relation, kind), context, cancellationToken))
            {
                throw new InvalidOperationException(
                    $"Dataset '{id}' of data source '{sourceId}' cannot be registered because " +
                    $"{Label(dataset.Relation)} already exists and is not a dataset.");
            }
        }

        // A consumer reads the views of a data source, and so does SQL that users write, as
        // the engineer's role. Neither is given the schema that holds a source's linked tables:
        // those are read through the views.
        ISqlCommand[] readable = sql.Dialect.RunsAsRoles
            ? [new GrantSchemaCommand(source.Schema, AbcDwRoles.Consumer, SqlSchemaAccess.Read)]
            : [];
        await AbcDwRoles.RequireAsync(sql, context, cancellationToken);

        if (source.ConnectionId is null)
        {
            return new BatchCommand(
            [
                .. DataSourceRegistry.Insert(dataset, context),
                .. described,
                new CreateSchemaCommand(source.Schema),
                .. readable,
                new CreateOrReplaceViewCommand(
                    new SqlView { Name = dataset.Relation, Definition = ViewDefinition(dataset, backingRelation) }),
            ]);
        }

        var linkedTable = source.LinkedTableOf(id);
        if (await sql.QueryAsync(new GetRelationColumnsQuery(linkedTable), context, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                $"Dataset '{id}' of data source '{sourceId}' cannot be registered because " +
                $"{Label(linkedTable)} already exists and is not a dataset's linked table.");
        }

        return new BatchCommand(
        [
            .. DataSourceRegistry.Insert(dataset, context),
            .. described,
            new CreateSchemaCommand(source.Schema),
            .. readable,
            new CreateSchemaCommand(source.LinkedSchema),
            new CreateLinkedTableCommand(
                linkedTable,
                source.Link,
                backingRelation,
                dataset.Columns.Select(column => column.Name).ToArray()),
            new CreateOrReplaceViewCommand(
                new SqlView { Name = dataset.Relation, Definition = ViewDefinition(dataset, linkedTable) }),
        ]);
    }

    /// <summary>
    /// The ID a dataset gets when its relation is registered without one being chosen: the
    /// relation's name in lower case.
    /// </summary>
    /// <exception cref="ArgumentException">The name in lower case cannot be the ID of a dataset.</exception>
    public static string DefaultDatasetId(SqlObjectName relation)
    {
        var id = relation.Name.ToLowerInvariant();
        try
        {
            SourceDataset.CheckId(id);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException(
                $"{Label(relation)} cannot be registered with an ID made from its name. Register it on its own, " +
                "with an ID you choose.");
        }

        return id;
    }

    /// <summary>
    /// Registers several relations of one source at once, each as <see cref="RegisterAsync"/>
    /// does, with the ID <see cref="DefaultDatasetId"/> gives it and every column of it that
    /// can be part of a dataset. All of them are registered, or none.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// No relation is given, one is given twice, two would get the same ID, or one has no ID
    /// of its own or no column that can be used.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist, or one of the relations cannot be registered, for a
    /// reason <see cref="RegisterAsync"/> lists.
    /// </exception>
    public async Task RegisterManyAsync(
        string sourceId,
        IReadOnlyList<SqlObjectName> relations,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanRegisterManyAsync(sourceId, relations, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that register the relations, each as it is now.</summary>
    public async Task<BatchCommand> PlanRegisterManyAsync(
        string sourceId,
        IReadOnlyList<SqlObjectName> relations,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var source = await GetAsync(sourceId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{sourceId}' does not exist.");
        if (relations.Count == 0)
        {
            throw new ArgumentException("No table or view was given to register.");
        }

        var ids = new Dictionary<string, SqlObjectName>();
        foreach (var relation in relations)
        {
            var id = DefaultDatasetId(relation);
            if (ids.TryGetValue(id, out var other))
            {
                throw new ArgumentException(other == relation
                    ? $"{Label(relation)} is given more than once."
                    : $"{Label(other)} and {Label(relation)} would both get the ID '{id}'. Register one of them " +
                      "on its own, with an ID you choose.");
            }

            ids.Add(id, relation);
        }

        var commands = new List<ISqlCommand>();
        foreach (var (id, relation) in ids)
        {
            var available = await GetRelationColumnsAsync(source, relation, context, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"There is no table or view {Backing(source, relation)} to register.");
            var columns = available
                .Where(column => column.Column is not null)
                .Select(column => column.Column!.Name)
                .ToArray();
            if (columns.Length == 0)
            {
                throw new ArgumentException($"{Backing(source, relation)} has no column that can be part of a dataset.");
            }

            commands.AddRange(
                (await PlanRegisterAsync(sourceId, id, relation, columns, null, null, context, cancellationToken)).Commands);
        }

        return new BatchCommand(commands);
    }

    /// <summary>
    /// Removes a dataset: drops its view, its linked table when it has one, and the record of
    /// it, with every revision of its description and of the comments users gave its columns. The relation it reads,
    /// and every row in it, is left as it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">The dataset is not registered, or a view still reads it.</exception>
    public async Task RemoveAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanRemoveAsync(sourceId, id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that remove the dataset.</summary>
    public async Task<BatchCommand> PlanRemoveAsync(
        string sourceId, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var dataset = await GetDatasetAsync(sourceId, id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Dataset '{id}' of data source '{sourceId}' is not registered.");

        // Not every engine stops a view from being dropped while another view reads it.
        var readers = await sql.QueryAsync(new GetReadingViewsQuery(dataset.Relation), context, cancellationToken);
        if (readers.Count > 0)
        {
            throw new InvalidOperationException(
                $"Dataset '{id}' of data source '{sourceId}' cannot be removed because " +
                $"{(readers.Count == 1 ? "view" : "views")} {string.Join(", ", readers.Select(Label))} " +
                $"{(readers.Count == 1 ? "reads" : "read")} it.");
        }

        var source = await GetAsync(sourceId, context, cancellationToken);
        ISqlCommand[] linked = source?.Type switch
        {
            DataSourceType.LinkedDatabase => [new DropLinkedTableCommand(source.LinkedTableOf(id))],

            // The table the rows of its files were copied into goes with it, and what is recorded of its loads.
            DataSourceType.Directory =>
            [
                new DropObjectCommand(source.IngestTableOf(id), SqlObjectKind.Table),
                .. DirectoryRegistry.DeleteDataset(sourceId, id),
            ],
            _ => [],
        };
        return new BatchCommand(
        [
            new DropObjectCommand(dataset.Relation, SqlObjectKind.View),
            .. linked,
            .. DataSourceRegistry.DeleteDataset(sourceId, id),
        ]);
    }

    /// <summary>
    /// Reads one page of a dataset's rows through its view, with the columns that were
    /// registered. The rows of a dataset of a linked source are fetched from the other server
    /// as they are read.
    /// </summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="limit">The most rows to return, from 1 to <see cref="GetRowsQuery.MaxLimit"/>.</param>
    /// <param name="offset">How many rows to skip before the first one returned.</param>
    /// <param name="sorts">
    /// The order of the rows. A view has no order of its own, so when none is given the rows
    /// are ordered by the first of the dataset's columns that can be sorted by, which is
    /// usually what identifies a row. Rows that are equal in what they are sorted by can
    /// change places between one page and the next.
    /// </param>
    /// <param name="filters">
    /// What a row has to meet to be among the rows, every one of them. With none, all rows
    /// are. The total the answer gives is of the rows that meet them.
    /// </param>
    /// <param name="context">Who is reading and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">
    /// A column to sort or filter by is not in the dataset, cannot be sorted by, or cannot be
    /// compared the way a filter asks, or a filter lacks the value it needs.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The dataset's view is gone or no longer has the registered columns, or the rows could
    /// not be read, with the reason the database gave.
    /// </exception>
    public async Task<SqlRowSet> GetRowsAsync(
        SourceDataset dataset,
        int limit,
        int offset = 0,
        IReadOnlyList<SqlSort>? sorts = null,
        IReadOnlyList<SqlFilter>? filters = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var label = $"dataset '{dataset.Id}' of data source '{dataset.SourceId}'";
        var columns = dataset.Columns;
        SqlColumn Registered(SqlColumnName name) =>
            columns.FirstOrDefault(column => column.Name == name)
            ?? throw new ArgumentException($"D{label[1..]} has no column named '{name.Name}'.");
        foreach (var sort in sorts ?? [])
        {
            SqlRowRules.CheckSort(Registered(sort.Column));
        }

        // A filter that cannot be applied is the request's fault and is said so here, before
        // the database is asked and what goes wrong there is taken for the dataset's.
        foreach (var filter in filters ?? [])
        {
            SqlRowRules.CheckFilter(filter, Registered(filter.Column));
        }

        var query = new GetRowsQuery(dataset.Relation, limit, offset)
        {
            Columns = columns.Select(column => column.Name).ToArray(),
            Filters = filters ?? [],
            Sorts = sorts is { Count: > 0 }
                ? sorts
                : columns
                    .Where(SqlRowRules.CanSort)
                    .Take(1)
                    .Select(column => new SqlSort(column.Name))
                    .ToArray(),
        };

        try
        {
            return await sql.QueryAsync(query, context, cancellationToken);
        }
        catch (Exception unreadable) when (unreadable is ArgumentException or System.Data.Common.DbException)
        {
            // The view is not as it was registered, or what it reads from refused.
            throw new InvalidOperationException($"The rows of {label} could not be read. {unreadable.Message}");
        }
    }

    /// <summary>
    /// Compares a dataset as it was registered with the database as it is now, and says in
    /// words what no longer agrees. Empty when everything does. Nothing is changed.
    /// </summary>
    /// <remarks>
    /// What is looked at: that the dataset's view is there and has the registered columns,
    /// that the relation it reads is there, and that each column it reads is still in that
    /// relation and holds the kind of value that was registered. For a dataset of a linked
    /// source the relation is looked at on the other server, and the dataset's linked table
    /// is looked at as well. When the other server cannot be read, that is the one thing said.
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetProblemsAsync(
        SourceDataset dataset, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var problems = new List<string>();
        var source = await GetAsync(dataset.SourceId, context, cancellationToken);
        if (source is null)
        {
            return [$"Its data source, '{dataset.SourceId}', no longer exists."];
        }

        var backing = Backing(source, dataset.BackingRelation);

        IReadOnlyList<SqlRelationColumn>? available;
        try
        {
            available = source.ConnectionId is null
                ? await sql.QueryAsync(new GetRelationColumnsQuery(dataset.BackingRelation), context, cancellationToken)
                : await sql.QueryAsync(
                    new GetLinkRelationColumnsQuery(source.Link, dataset.BackingRelation), context, cancellationToken);
        }
        catch (InvalidOperationException unreadable)
        {
            return [unreadable.Message];
        }

        if (available is null)
        {
            return [$"{backing}, which it reads, no longer exists."];
        }

        foreach (var column in dataset.Columns)
        {
            var now = available.FirstOrDefault(each => each.Name == column.Name.Name);
            if (now is null)
            {
                problems.Add($"{backing} no longer has the column '{column.Name.Name}'.");
            }
            else if (now.Column is null)
            {
                problems.Add($"Column '{column.Name.Name}' of {backing} can no longer be used. {now.Unusable}");
            }
            else if (dataset.Readings.TryGetValue(column.Name, out var reading))
            {
                // The relation keeps the column as what it was, and offers the reading still.
                if (now.Readings?.Contains(reading) != true)
                {
                    problems.Add(
                        $"Column '{column.Name.Name}' of {backing} can no longer be read " +
                        $"{SqlColumnReadings.Words(reading)}. It now holds {now.Column.DataKind} values.");
                }
            }
            else if (now.Column.DataKind != column.DataKind)
            {
                problems.Add(
                    $"Column '{column.Name.Name}' of {backing} now holds {now.Column.DataKind} values. " +
                    $"It was registered as {column.DataKind}.");
            }
        }

        if (source.ConnectionId is not null)
        {
            var linkedTable = source.LinkedTableOf(dataset.Id);
            var linked = await sql.QueryAsync(new GetRelationColumnsQuery(linkedTable), context, cancellationToken);
            if (linked is null)
            {
                problems.Add($"Its linked table, {Label(linkedTable)}, is missing.");
            }
            else if (dataset.Columns.Any(column => linked.All(each => each.Name != column.Name.Name)))
            {
                problems.Add($"Its linked table, {Label(linkedTable)}, no longer has the columns that were registered.");
            }
        }

        var view = await sql.QueryAsync(new GetRelationColumnsQuery(dataset.Relation), context, cancellationToken);
        if (view is null)
        {
            problems.Add($"Its view, {Label(dataset.Relation)}, is missing.");
        }
        else if (!view.Select(column => column.Name).SequenceEqual(dataset.Columns.Select(column => column.Name.Name)))
        {
            problems.Add($"Its view, {Label(dataset.Relation)}, no longer has the columns that were registered.");
        }

        return problems;
    }

    /// <summary>
    /// Says why SQL that users write cannot read a dataset, when it cannot, or null when it
    /// can. Nothing of the dataset is read, and nothing is changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The SQL of a transformation or a validation runs as the engineer's role of
    /// <see cref="AbcDwRoles"/>, and not as the login AbcDw connects with, which reads the
    /// dataset when its rows are looked at. So a dataset can be registered and looked at, and
    /// refused to the SQL that is to use it: on an engine that asks whoever reads a view about
    /// what the view reads, when the table behind the dataset belongs to someone else than the
    /// dataset's view does and was not given to the role, or is in another database.
    /// </para>
    /// <para>
    /// Null as well where there is nothing to ask: on an engine without such roles, in a
    /// database that lacks them, which says so itself, and for a dataset whose view is
    /// missing, which <see cref="GetProblemsAsync"/> says.
    /// </para>
    /// </remarks>
    public async Task<string?> GetReadRefusalAsync(
        SourceDataset dataset, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (!sql.Dialect.RunsAsRoles
            || !await sql.QueryAsync(new RunAsRoutineExistsQuery(AbcDwRoles.UserSql), context, cancellationToken)
            || !await sql.QueryAsync(new ObjectExistsQuery(dataset.Relation, SqlObjectKind.View), context, cancellationToken))
        {
            return null;
        }

        return await sql.QueryAsync(new GetReadRefusalQuery(dataset.Relation, AbcDwRoles.UserSql), context, cancellationToken);
    }

    // Comments on the columns of a dataset

    /// <summary>
    /// Reads every revision of the comments users gave the columns of a dataset, the latest
    /// first. Those made at the same moment come in order of their columns, and then the later
    /// revision first. Empty when no column was given one, or there is no such dataset.
    /// </summary>
    /// <remarks>
    /// These are the users' own comments. The comment the database that supplies the rows
    /// keeps with a column is the source's, and is read with the columns of the relation,
    /// as <see cref="GetRelationColumnsAsync"/> reads them.
    /// <see cref="SourceDatasetColumnComment.CurrentOf"/> tells the comment each column has now.
    /// </remarks>
    public async Task<IReadOnlyList<SourceDatasetColumnComment>> GetColumnCommentsAsync(
        string sourceId, string datasetId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        SourceDataset.CheckId(datasetId);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataSourceRegistry.ColumnComments, DataSourceRegistry.CommentsOf(sourceId, datasetId), [], context, cancellationToken);

        // The order is worked out here and not by the database, because the engines do not
        // agree on where an underscore or a digit comes among letters.
        return rows
            .Select(DataSourceRegistry.ToColumnComment)
            .OrderByDescending(revision => revision.ChangedAt)
            .ThenBy(revision => revision.Column.Name, StringComparer.Ordinal)
            .ThenByDescending(revision => revision.Revision)
            .ToArray();
    }

    /// <summary>
    /// Gives a column of a dataset a comment of the users' own, in place of the one it had, or
    /// takes it away. Each time is kept as a revision of the column's comment, with who made it,
    /// when, and why, as <see cref="GetColumnCommentsAsync"/> reads them. Giving a column the
    /// comment it has already changes nothing and records nothing.
    /// </summary>
    /// <remarks>
    /// The comment the source keeps with the column, in the database that supplies the rows, is
    /// not touched: AbcDw reads it there and never writes it.
    /// </remarks>
    /// <param name="sourceId">The ID of the data source the dataset belongs to.</param>
    /// <param name="datasetId">The ID of the dataset.</param>
    /// <param name="column">One of the dataset's columns.</param>
    /// <param name="text">
    /// What the column holds, in the users' words, at most <see cref="SqlColumnRules.MaxCommentLength"/>
    /// characters. Null, or text that says nothing, takes the comment away.
    /// </param>
    /// <param name="context">Who gives the comment and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The dataset has no such column, or the comment is too long or holds a null character.
    /// </exception>
    /// <exception cref="InvalidOperationException">The dataset is not registered.</exception>
    public async Task SetColumnCommentAsync(
        string sourceId,
        string datasetId,
        SqlColumnName column,
        string? text,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanSetColumnCommentAsync(sourceId, datasetId, column, text, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The commands that give the column the comment, or none when it has that comment already.</summary>
    public async Task<BatchCommand> PlanSetColumnCommentAsync(
        string sourceId,
        string datasetId,
        SqlColumnName column,
        string? text,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var dataset = await GetDatasetAsync(sourceId, datasetId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Dataset '{datasetId}' of data source '{sourceId}' is not registered.");
        var label = $"dataset '{datasetId}' of data source '{sourceId}'";
        if (dataset.Columns.All(registered => registered.Name != column))
        {
            throw new ArgumentException($"D{label[1..]} has no column named '{column.Name}'.");
        }

        // A comment that says nothing is none, as it is for a comment the database keeps.
        text = string.IsNullOrWhiteSpace(text) ? null : text;
        SqlColumnRules.CheckComment($"Column '{column.Name}' of {label}", text);

        var revisions = await ReadAllAsync(
            DataSourceRegistry.ColumnComments,
            DataSourceRegistry.CommentsOf(sourceId, datasetId, column),
            [],
            context,
            cancellationToken);
        var latest = revisions.Select(DataSourceRegistry.ToColumnComment).MaxBy(revision => revision.Revision);
        if (latest?.Text == text)
        {
            return new BatchCommand([]);
        }

        return new BatchCommand(
        [
            DataSourceRegistry.Record(new SourceDatasetColumnComment(
                sourceId,
                datasetId,
                column,
                (latest?.Revision ?? 0) + 1,
                text,
                DateTimeOffset.UtcNow,
                context?.User,
                context?.Comment)),
        ]);
    }

    // Descriptions

    /// <summary>
    /// Reads every revision of the description of a data source, the latest first. Empty when
    /// it was never described, or there is no such source.
    /// </summary>
    /// <remarks>
    /// <see cref="DataSourceDescriptionRevision.CurrentOf"/> tells the description it has now,
    /// which <see cref="GetAsync"/> gives as well.
    /// </remarks>
    public async Task<IReadOnlyList<DataSourceDescriptionRevision>> GetDescriptionsAsync(
        string sourceId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataSourceRegistry.SourceDescriptions, DataSourceRegistry.OfSource(sourceId), [], context, cancellationToken);
        return rows.Select(DataSourceRegistry.ToSourceDescription).OrderByDescending(revision => revision.Revision).ToArray();
    }

    /// <summary>
    /// Reads every revision of the description of a dataset, the latest first. Empty when it
    /// was never described, or there is no such dataset.
    /// </summary>
    /// <remarks>
    /// These are the users' own words. The comment the database that supplies the rows may keep
    /// with the relation behind the dataset is the source's, and is read where the rows are, as
    /// <see cref="GetRelationCommentAsync"/> reads it.
    /// </remarks>
    public async Task<IReadOnlyList<DataSourceDescriptionRevision>> GetDatasetDescriptionsAsync(
        string sourceId, string datasetId, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(sourceId);
        SourceDataset.CheckId(datasetId);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataSourceRegistry.DatasetDescriptions,
            DataSourceRegistry.DescriptionsOf(sourceId, datasetId),
            [],
            context,
            cancellationToken);
        return rows.Select(DataSourceRegistry.ToDatasetDescription).OrderByDescending(revision => revision.Revision).ToArray();
    }

    /// <summary>
    /// Gives a data source a description in place of the one it has, or takes it away. Each
    /// time is kept as a revision, with who made it, when, and why, as
    /// <see cref="GetDescriptionsAsync"/> reads them. Giving a source the description it has
    /// already changes nothing and records nothing.
    /// </summary>
    /// <param name="sourceId">The ID of the data source.</param>
    /// <param name="description">
    /// What the source is and what it holds, in plain text, or null to take its description
    /// away. Text that is empty or only spaces counts as none.
    /// </param>
    /// <param name="context">Who changes it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, or the description breaks a rule of <see cref="DescriptionRules"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The data source does not exist.</exception>
    /// <exception cref="SqlBatchException">Another change to the description was recorded since it was read.</exception>
    public async Task SetDescriptionAsync(
        string sourceId, string? description, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanSetDescriptionAsync(sourceId, description, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that give the data source the description, or none when it has it already.</summary>
    public async Task<BatchCommand> PlanSetDescriptionAsync(
        string sourceId, string? description, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        description = string.IsNullOrWhiteSpace(description) ? null : description;
        DataSource.CheckId(sourceId);
        DescriptionRules.Check($"data source '{sourceId}'", description);
        if (await GetAsync(sourceId, context, cancellationToken) is null)
        {
            throw new InvalidOperationException($"Data source '{sourceId}' does not exist.");
        }

        var revisions = await GetDescriptionsAsync(sourceId, context, cancellationToken);
        return NextRevision(sourceId, null, revisions, description, context);
    }

    /// <summary>
    /// Gives a dataset a description in place of the one it has, or takes it away, as
    /// <see cref="SetDescriptionAsync"/> does for a data source. The comment the source keeps
    /// with the relation behind the dataset is not touched: AbcDw reads it there and never
    /// writes it.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, or the description breaks a rule of <see cref="DescriptionRules"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The dataset is not registered.</exception>
    /// <exception cref="SqlBatchException">Another change to the description was recorded since it was read.</exception>
    public async Task SetDatasetDescriptionAsync(
        string sourceId,
        string datasetId,
        string? description,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanSetDatasetDescriptionAsync(sourceId, datasetId, description, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The commands that give the dataset the description, or none when it has it already.</summary>
    public async Task<BatchCommand> PlanSetDatasetDescriptionAsync(
        string sourceId,
        string datasetId,
        string? description,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        description = string.IsNullOrWhiteSpace(description) ? null : description;
        DataSource.CheckId(sourceId);
        SourceDataset.CheckId(datasetId);
        DescriptionRules.Check($"dataset '{datasetId}' of data source '{sourceId}'", description);
        if (await GetDatasetAsync(sourceId, datasetId, context, cancellationToken) is null)
        {
            throw new InvalidOperationException($"Dataset '{datasetId}' of data source '{sourceId}' is not registered.");
        }

        var revisions = await GetDatasetDescriptionsAsync(sourceId, datasetId, context, cancellationToken);
        return NextRevision(sourceId, datasetId, revisions, description, context);
    }

    /// <summary>
    /// Reads the comment that the database that holds a relation a source can read keeps with
    /// the relation itself, as it is now: the source's own word on a table or view behind a
    /// dataset. Null when it has none, or there is no such relation.
    /// </summary>
    /// <remarks>
    /// It is read where the relation is, each time, as its columns are, and AbcDw never writes
    /// it. The description users give a dataset is kept apart from it, in the registry.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The relation is in a schema no source reads from: one AbcDw keeps for itself, in this
    /// database, or one the database it is in keeps for itself, such as its catalog.
    /// </exception>
    /// <exception cref="InvalidOperationException">The database of a linked source could not be read.</exception>
    public async Task<string?> GetRelationCommentAsync(
        DataSource source, SqlObjectName relation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RefuseKeptSchemaAsync(source, relation, context, cancellationToken);
        if (source.ConnectionId is not null)
        {
            return await sql.QueryAsync(new GetLinkRelationCommentQuery(source.Link, relation), context, cancellationToken);
        }

        return await sql.QueryAsync(new GetRelationCommentQuery(relation), context, cancellationToken);
    }

    /// <summary>
    /// The batch that records the description as the next revision after those there are, or
    /// an empty one when it is what the latest of them says already.
    /// </summary>
    private static BatchCommand NextRevision(
        string sourceId,
        string? datasetId,
        IReadOnlyList<DataSourceDescriptionRevision> revisions,
        string? description,
        SqlContext? context)
    {
        if (DataSourceDescriptionRevision.CurrentOf(revisions) == description)
        {
            return new BatchCommand([]);
        }

        var latest = revisions.Count == 0 ? 0 : revisions.Max(revision => revision.Revision);
        return new BatchCommand(
        [
            DataSourceRegistry.Record(new DataSourceDescriptionRevision(
                sourceId, datasetId, latest + 1, description, DateTimeOffset.UtcNow, context?.User, context?.Comment)),
        ]);
    }

    // Helpers

    /// <summary>
    /// The linked sources that read a database on the server a connection goes to, through
    /// that connection or another, in order of their IDs. The connections that are recorded
    /// are what is looked at, so the one given can be as it is to be.
    /// </summary>
    internal async Task<IReadOnlyList<DataSource>> ListOnServerAsync(
        DataConnection connection, SqlContext? context, CancellationToken cancellationToken)
    {
        var sources = await ListAsync(context, cancellationToken);
        var there = (await ReadAllAsync(DataSourceRegistry.Connections, [], [], context, cancellationToken))
            .Select(DataSourceRegistry.ToConnection)
            .Where(connection.IsToSameServerAs)
            .Select(each => each.Id)
            .ToHashSet();
        return sources.Where(source => source.ConnectionId is not null && there.Contains(source.ConnectionId)).ToArray();
    }

    /// <summary>
    /// The dataset that reads a relation a source could register, or null when none does. For
    /// a source that reads this database it can be a dataset of any source that does.
    /// </summary>
    private async Task<SourceDatasetName?> FindDatasetOfAsync(
        DataSource source, SqlObjectName relation, SqlContext? context, CancellationToken cancellationToken)
    {
        var datasets = await ListDatasetNamesAsync(context, cancellationToken);
        var sources = source.ConnectionId is null
            ? (await ListAsync(context, cancellationToken)).Where(each => each.ConnectionId is null).Select(each => each.Id)
            : [source.Id];

        // The relations of a linked source are told apart as its own server does it.
        return sources.SelectMany(id => datasets[id]).FirstOrDefault(dataset => source.ConnectionId is null
            ? sql.Dialect.IsSameObject(dataset.BackingRelation, relation)
            : dataset.BackingRelation == relation);
    }

    /// <summary>
    /// The column of a relation that a dataset is to have, as it is registered: under the
    /// name it has in the relation, with the data kind and the size the relation gives it, or
    /// with the kind the way it is to be read gives it.
    /// </summary>
    private static SqlColumn Registered(
        SqlColumnName name, string relation, IReadOnlyList<SqlRelationColumn> available, SqlColumnReading? reading)
    {
        var backing = available.FirstOrDefault(column => column.Name == name.Name)
            ?? throw new ArgumentException($"{relation} has no column named '{name.Name}'.");
        if (backing.Column is null)
        {
            throw new ArgumentException(
                $"Column '{backing.Name}' of {relation} cannot be part of a dataset. {backing.Unusable}");
        }

        if (reading is { } way && backing.Readings?.Contains(way) != true)
        {
            throw new ArgumentException(
                $"Column '{backing.Name}' of {relation} cannot be read {SqlColumnReadings.Words(way)}. " +
                (backing.Readings is null
                    ? "It is read as what it is and in no other way."
                    : $"It can be read {string.Join(" or ", backing.Readings.Select(SqlColumnReadings.Words))}."));
        }

        return new SqlColumn
        {
            Name = name,
            DataKind = reading is { } given ? SqlColumnReadings.KindOf(given) : backing.Column.DataKind,
            IsNullable = backing.Column.IsNullable,
            MaxLength = backing.Column.MaxLength,
            Precision = backing.Column.Precision,
            Scale = backing.Column.Scale,
        };
    }

    /// <summary>
    /// The SELECT statement of a dataset's view: the columns of the dataset, read from the
    /// relation under the names they have there, each as a value of its data kind.
    /// </summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="from">
    /// The relation in this database that the view reads: the backing relation itself, or the
    /// linked table that stands for it.
    /// </param>
    private string ViewDefinition(SourceDataset dataset, SqlObjectName from)
    {
        var dialect = sql.Dialect;
        var columns = dataset.Columns.Select(column => dialect.ReadAs(
            column, dataset.Readings.TryGetValue(column.Name, out var reading) ? reading : null));
        return $"SELECT {string.Join(", ", columns)} FROM {dialect.Quote(from)}";
    }

    /// <summary>The link a linked source is to have: its connection's, to the source's own database.</summary>
    private static SqlLink LinkOf(DataSource source, DataConnection connection) =>
        connection.ToLink() with { Name = source.Link, Database = source.Database! };

    /// <summary>A relation that a dataset of the source reads, as it is written in messages.</summary>
    private static string Backing(DataSource source, SqlObjectName relation) => source.ConnectionId is null
        ? Label(relation)
        : $"{Label(relation)} in database {source.Database}";

    private async Task<DataConnection?> GetConnectionAsync(
        string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await ReadAllAsync(
            DataSourceRegistry.Connections, DataSourceRegistry.ConnectionIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : DataSourceRegistry.ToConnection(rows[0]);
    }

    /// <summary>
    /// Refuses a relation that a source is pointed at and that is in a schema no source reads
    /// from: one AbcDw keeps for itself, in this database, or one the database it is in keeps
    /// for itself, such as its catalog, in this database or on another server.
    /// </summary>
    /// <remarks>
    /// The catalog of a database describes the server: its logins, what each session is
    /// running, and the passwords the database keeps for its links. A list of what a source
    /// can register never has it, and here a relation that is named outright is held to the same.
    /// </remarks>
    /// <exception cref="ArgumentException">The relation is in such a schema.</exception>
    private async Task RefuseKeptSchemaAsync(
        DataSource source, SqlObjectName relation, SqlContext? context, CancellationToken cancellationToken)
    {
        // What a directory has behind its datasets are the tables its files are copied into, and nothing else.
        if (source.Type is DataSourceType.Directory)
        {
            if (!string.Equals(relation.Schema, source.IngestSchema, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"{Label(relation)} is not a table that files of data source '{source.Id}' are copied into, so it " +
                    "cannot be read as one of its relations.");
            }

            return;
        }

        bool isTheDatabasesOwn;
        if (source.ConnectionId is null)
        {
            if (IsKeptByAbcDw(relation.Schema))
            {
                throw new ArgumentException(
                    $"{Label(relation)} is in a schema AbcDw keeps for itself, so it cannot be registered as a dataset.");
            }

            isTheDatabasesOwn = sql.Dialect.IsSystemSchema(relation.Schema);
        }
        else
        {
            var connection = await GetConnectionAsync(source.ConnectionId, context, cancellationToken);
            isTheDatabasesOwn = connection is not null && SqlLinkRules.IsSystemSchema(connection.Kind, relation.Schema);
        }

        if (isTheDatabasesOwn)
        {
            throw new ArgumentException(
                $"{Label(relation)} is in a schema the database keeps for itself, so it cannot be read or " +
                "registered as a dataset.");
        }
    }

    /// <summary>Whether a schema is one of AbcDw's own, or the schema of a data source.</summary>
    private static bool IsKeptByAbcDw(string schema) =>
        DataSource.IsSourceSchema(schema)
        || AbcDwDatabase.OwnSchemas.Any(own => string.Equals(own.Name, schema, StringComparison.OrdinalIgnoreCase));

    private Task RequireRegistryAsync(SqlContext? context, CancellationToken cancellationToken) =>
        DataSourceRegistry.RequireAsync(sql, context, cancellationToken);

    private Task<List<RegistryRow>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken) =>
        RegistryRow.ReadAllAsync(sql, table, filters, sorts, context, cancellationToken);

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";
}
