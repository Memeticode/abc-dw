namespace AbcDw;

/// <summary>
/// Reads data sources and their datasets, whatever a source reads: the sources and datasets
/// there are, the rows of a dataset, whether a dataset is still as it was registered, and the
/// descriptions and column comments users give them, which it also changes.
/// </summary>
/// <remarks>
/// <para>
/// A data source is of one of two kinds, and what only one kind has is with the controller of
/// that kind. <see cref="DatabaseSourceController"/> creates and drops the sources that read a
/// database, and registers and removes their datasets. <see cref="FileSourceController"/>
/// makes, loads, and drops the sources of files. What both do the same way when a source is
/// made or loses a dataset is here, for the two of them to use.
/// </para>
/// <para>
/// Every change is one <see cref="BatchCommand"/>. The <c>Plan</c> methods return that batch
/// without running it, for use with <see cref="PreviewBatchQuery"/> or as part of a larger batch.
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
            ? await ReadAllAsync(FileSourceRegistry.SourceDirectories, filters, [], context, cancellationToken)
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
        var directories = await ReadDirectoriesAsync(rows, FileSourceRegistry.OfSource(id), context, cancellationToken);
        return DataSourceRegistry.ToSources(rows, databases, descriptions, directories).FirstOrDefault();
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

        var backing = source.RelationText(dataset.BackingRelation);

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
    /// as <see cref="DatabaseSourceController.GetRelationColumnsAsync"/> reads them.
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
    /// <see cref="DatabaseSourceController.GetRelationCommentAsync"/> reads it.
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

    // What the two kinds of data source share when one is made or loses a dataset

    /// <summary>
    /// The commands that record a data source of any kind, with its description as its first
    /// revision when it is given one. Whoever makes the source adds what its kind needs.
    /// </summary>
    /// <param name="source">The data source.</param>
    /// <param name="ownSchemas">The schemas that are to be the source's own, none of which can be there already.</param>
    /// <param name="context">Who is making it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">The source breaks a rule of <see cref="DataSource.Check"/>.</exception>
    /// <exception cref="InvalidOperationException">There is a data source of that ID already, or one of the schemas.</exception>
    internal async Task<IReadOnlyList<ISqlCommand>> PlanRecordAsync(
        DataSource source, IReadOnlyList<string> ownSchemas, SqlContext? context, CancellationToken cancellationToken)
    {
        source.Check();
        if (await GetAsync(source.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Data source '{source.Id}' already exists.");
        }

        // A schema that is there already is someone else's. What it holds would get mixed up
        // with the datasets, and would be in the way when the source is dropped.
        foreach (var schema in ownSchemas)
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
        return [.. DataSourceRegistry.Insert(source, context), .. described];
    }

    /// <summary>
    /// The commands that remove a dataset of a data source of any kind: its view and the record
    /// of it, with every revision of its description and of the comments users gave its
    /// columns, and between the two what the kind of its source has for it.
    /// </summary>
    /// <param name="source">The data source.</param>
    /// <param name="id">The ID of the dataset.</param>
    /// <param name="ofItsKind">What goes with a dataset of a source of this kind, such as its linked table.</param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="InvalidOperationException">The dataset is not registered, or a view still reads it.</exception>
    internal async Task<IReadOnlyList<ISqlCommand>> PlanRemoveDatasetAsync(
        DataSource source,
        string id,
        IReadOnlyList<ISqlCommand> ofItsKind,
        SqlContext? context,
        CancellationToken cancellationToken)
    {
        var sourceId = source.Id;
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

        return
        [
            new DropObjectCommand(dataset.Relation, SqlObjectKind.View),
            .. ofItsKind,
            .. DataSourceRegistry.DeleteDataset(sourceId, id),
        ];
    }

    // Helpers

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