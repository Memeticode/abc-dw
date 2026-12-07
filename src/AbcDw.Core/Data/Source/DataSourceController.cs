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
        return rows.Select(DataSourceRegistry.ToSource).OrderBy(source => source.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Reads a data source, or null when there is none of that ID.</summary>
    public async Task<DataSource?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataSource.CheckId(id);
        await RequireRegistryAsync(context, cancellationToken);
        var rows = await ReadAllAsync(
            DataSourceRegistry.Sources, DataSourceRegistry.SourceIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : DataSourceRegistry.ToSource(rows[0]);
    }

    /// <summary>Records a data source. Its schema is created with its first dataset.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="DataSource.Id"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is a data source of that ID already, or a schema of the name its schema would have.
    /// </exception>
    public async Task CreateAsync(
        DataSource source, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanCreateAsync(source, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that record the data source.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DataSource source, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(source.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Data source '{source.Id}' already exists.");
        }

        // A schema that is there already is someone else's. What it holds would get mixed up
        // with the datasets, and would be in the way when the source is dropped.
        if (await sql.QueryAsync(new SchemaExistsQuery(source.Schema), context, cancellationToken))
        {
            throw new InvalidOperationException(
                $"Data source '{source.Id}' cannot be created because schema {source.Schema}, which would be " +
                "its own, already exists.");
        }

        return new BatchCommand([DataSourceRegistry.Insert(source, context)]);
    }

    /// <summary>Drops a data source and its schema. Its datasets are removed first, one by one.</summary>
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

        return new BatchCommand([new DropSchemaCommand(source.Schema), DataSourceRegistry.DeleteSource(id)]);
    }

    // What can be registered

    /// <summary>
    /// The relations in the database that can be registered as a dataset: everything rows can
    /// be read from, apart from what is in a schema AbcDw keeps for itself.
    /// </summary>
    public async Task<IReadOnlyList<SqlRelation>> GetRegistrableRelationsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var relations = await sql.QueryAsync(new GetRelationsQuery(), context, cancellationToken);
        return relations.Where(relation => !IsKeptByAbcDw(relation.Name.Schema)).ToArray();
    }

    /// <summary>
    /// Reads the columns of a relation that can be registered, with the data kind each would
    /// have in a dataset, or why it cannot be part of one. The answer is null when there is no
    /// such relation.
    /// </summary>
    /// <exception cref="ArgumentException">The relation is in a schema AbcDw keeps for itself.</exception>
    /// <exception cref="InvalidOperationException">The relation is there and cannot be read.</exception>
    public async Task<IReadOnlyList<SqlRelationColumn>?> GetRelationColumnsAsync(
        SqlObjectName relation, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (IsKeptByAbcDw(relation.Schema))
        {
            throw new ArgumentException(
                $"{Label(relation)} is in a schema AbcDw keeps for itself, so it cannot be registered as a dataset.");
        }

        return await sql.QueryAsync(new GetRelationColumnsQuery(relation), context, cancellationToken);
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
        return datasets
            .Select(row => DataSourceRegistry.ToDataset(row, columnsOf[DataSourceRegistry.KeyOf(row)]))
            .OrderBy(dataset => dataset.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>How many datasets each data source has. A data source with none is not in the answer.</summary>
    public async Task<IReadOnlyDictionary<string, int>> CountDatasetsAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireRegistryAsync(context, cancellationToken);
        var datasets = await ReadAllAsync(DataSourceRegistry.Datasets, [], [], context, cancellationToken);
        return datasets
            .GroupBy(row => DataSourceRegistry.KeyOf(row).SourceId)
            .ToDictionary(group => group.Key, group => group.Count());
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
        return DataSourceRegistry.ToDataset(datasets[0], columns);
    }

    /// <summary>
    /// Registers a relation that is already in the database as a dataset: records it, and
    /// creates the view that transformations read. No rows are copied.
    /// </summary>
    /// <param name="sourceId">The ID of the data source the dataset is to belong to.</param>
    /// <param name="id">The ID of the dataset, which is also the name of its view.</param>
    /// <param name="backingRelation">The relation that supplies the rows.</param>
    /// <param name="columns">
    /// The columns the dataset is to have, in order: which column of the relation each reads,
    /// and under which name. Each gets the data kind its column has in the relation.
    /// </param>
    /// <param name="context">Who is registering the dataset and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, no columns are given, two have the same name, the relation is in a
    /// schema AbcDw keeps for itself, or a column is not in the relation or cannot be used.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The data source does not exist, the dataset is registered already, there is no such
    /// relation, or something else has the name the view would have.
    /// </exception>
    public async Task RegisterAsync(
        string sourceId,
        string id,
        SqlObjectName backingRelation,
        IReadOnlyList<SourceDatasetColumnChoice> columns,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanRegisterAsync(sourceId, id, backingRelation, columns, context, cancellationToken),
            context,
            cancellationToken);

    /// <summary>The commands that register the dataset, with the relation as it is now.</summary>
    public async Task<BatchCommand> PlanRegisterAsync(
        string sourceId,
        string id,
        SqlObjectName backingRelation,
        IReadOnlyList<SourceDatasetColumnChoice> columns,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        SourceDataset.CheckId(id);
        var source = await GetAsync(sourceId, context, cancellationToken)
            ?? throw new InvalidOperationException($"Data source '{sourceId}' does not exist.");
        if (await GetDatasetAsync(sourceId, id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Dataset '{id}' of data source '{sourceId}' is already registered.");
        }

        var available = await GetRelationColumnsAsync(backingRelation, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no table or view {Label(backingRelation)} to register.");
        var dataset = new SourceDataset
        {
            SourceId = sourceId,
            Id = id,
            BackingRelation = backingRelation,
            Columns = columns.Select(choice => Registered(choice, backingRelation, available)).ToArray(),
        };
        dataset.Check();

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

        return new BatchCommand(
        [
            .. DataSourceRegistry.Insert(dataset, context),
            new CreateSchemaCommand(source.Schema),
            new CreateOrReplaceViewCommand(new SqlView { Name = dataset.Relation, Definition = ViewDefinition(dataset) }),
        ]);
    }

    /// <summary>
    /// Removes a dataset: drops its view and the record of it. The relation it reads, and
    /// every row in it, is left as it is.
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

        return new BatchCommand(
        [
            new DropObjectCommand(dataset.Relation, SqlObjectKind.View),
            .. DataSourceRegistry.DeleteDataset(sourceId, id),
        ]);
    }

    /// <summary>
    /// Compares a dataset as it was registered with the database as it is now, and says in
    /// words what no longer agrees. Empty when everything does. Nothing is changed.
    /// </summary>
    /// <remarks>
    /// What is looked at: that the dataset's view is there and has the registered columns,
    /// that the relation it reads is there, and that each column it reads is still in that
    /// relation and holds the kind of value that was registered.
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetProblemsAsync(
        SourceDataset dataset, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var problems = new List<string>();
        var backing = Label(dataset.BackingRelation);

        IReadOnlyList<SqlRelationColumn>? available;
        try
        {
            available = await sql.QueryAsync(new GetRelationColumnsQuery(dataset.BackingRelation), context, cancellationToken);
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
            var now = available.FirstOrDefault(each => each.Name == column.BackingColumn.Name);
            if (now is null)
            {
                problems.Add($"{backing} no longer has the column '{column.BackingColumn.Name}'.");
            }
            else if (now.Column is null)
            {
                problems.Add($"Column '{column.BackingColumn.Name}' of {backing} can no longer be used. {now.Unusable}");
            }
            else if (now.Column.DataKind != column.Column.DataKind)
            {
                problems.Add(
                    $"Column '{column.BackingColumn.Name}' of {backing} now holds {now.Column.DataKind} values. " +
                    $"It was registered as {column.Column.DataKind}.");
            }
        }

        var view = await sql.QueryAsync(new GetRelationColumnsQuery(dataset.Relation), context, cancellationToken);
        if (view is null)
        {
            problems.Add($"Its view, {Label(dataset.Relation)}, is missing.");
        }
        else if (!view.Select(column => column.Name).SequenceEqual(dataset.Columns.Select(column => column.Column.Name.Name)))
        {
            problems.Add($"Its view, {Label(dataset.Relation)}, no longer has the columns that were registered.");
        }

        return problems;
    }

    // Helpers

    /// <summary>The column of a dataset that a choice asks for, with the data kind the relation gives it.</summary>
    private static SourceDatasetColumn Registered(
        SourceDatasetColumnChoice choice, SqlObjectName relation, IReadOnlyList<SqlRelationColumn> available)
    {
        var backing = available.FirstOrDefault(column => column.Name == choice.BackingColumn.Name)
            ?? throw new ArgumentException($"{Label(relation)} has no column named '{choice.BackingColumn.Name}'.");
        if (backing.Column is null)
        {
            throw new ArgumentException(
                $"Column '{backing.Name}' of {Label(relation)} cannot be part of a dataset. {backing.Unusable}");
        }

        return new SourceDatasetColumn(
            new SqlColumn
            {
                Name = choice.Name,
                DataKind = backing.Column.DataKind,
                IsNullable = backing.Column.IsNullable,
                MaxLength = backing.Column.MaxLength,
                Precision = backing.Column.Precision,
                Scale = backing.Column.Scale,
            },
            choice.BackingColumn);
    }

    /// <summary>
    /// The SELECT statement of a dataset's view: each column of the relation it reads, under
    /// the name it has in the dataset. Every engine understands it as it is written.
    /// </summary>
    private string ViewDefinition(SourceDataset dataset)
    {
        var dialect = sql.Dialect;
        var columns = dataset.Columns.Select(column =>
            $"{dialect.Quote(column.BackingColumn)} AS {dialect.Quote(column.Column.Name)}");
        return $"SELECT {string.Join(", ", columns)} FROM {dialect.Quote(dataset.BackingRelation)}";
    }

    /// <summary>Whether a schema is one of AbcDw's own, or the schema of a data source.</summary>
    private static bool IsKeptByAbcDw(string schema) =>
        DataSource.IsSourceSchema(schema)
        || AbcDwDatabase.OwnSchemas.Any(own => string.Equals(own.Name, schema, StringComparison.OrdinalIgnoreCase));

    private Task RequireRegistryAsync(SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(
            sql, DataSourceRegistry.Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>
    /// Reads every row of a registry table that meets the filters. A query returns one page,
    /// so the pages are read one after another until there are no more.
    /// </summary>
    private async Task<List<DataSourceRegistry.Row>> ReadAllAsync(
        SqlObjectName table,
        IReadOnlyList<SqlFilter> filters,
        IReadOnlyList<SqlSort> sorts,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var rows = new List<DataSourceRegistry.Row>();
        while (true)
        {
            var page = await sql.QueryAsync(
                new GetRowsQuery(table, GetRowsQuery.MaxLimit, rows.Count) { Filters = filters, Sorts = sorts },
                context,
                cancellationToken);
            rows.AddRange(page.Rows.Select(values => new DataSourceRegistry.Row(page.Columns, values)));
            if (page.Rows.Count == 0 || rows.Count >= page.TotalRowCount)
            {
                return rows;
            }
        }
    }

    private static string Label(SqlObjectName name) => $"{name.Schema}.{name.Name}";
}
