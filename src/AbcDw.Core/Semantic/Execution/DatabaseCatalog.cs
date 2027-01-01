namespace AbcDw.Semantic;

/// <summary>
/// Reads from the database what binding a query needs to know of the relations the entities
/// are mapped to: which of them a query may read, their columns as they are now, the keys
/// the database holds them to, whether the consumer can read them, and whether a key the
/// database does not hold can be checked as a query is read.
/// </summary>
/// <remarks>
/// <para>
/// A query reads the tables of transformations, the references, and the datasets of data
/// sources, as AbcDw has them registered. A relation a population is mapped to that is none of
/// these is left out of the catalog, and so is one that is not there.
/// </para>
/// <para>
/// A key can be checked where the check and the rows are read as of one moment. That holds
/// for what this database keeps, and for a dataset read through a connection of a kind whose
/// <see cref="SqlLinkKindState.ReadsOneState"/> is true. A dataset read from another server
/// any other way is read anew each time, so its key is not checked and it is not read.
/// </para>
/// <para>
/// It is read anew for each page, from the database as it is then. Nothing is kept from one
/// page to the next.
/// </para>
/// <para>
/// So it asks the database for no more than a page needs. Which of the mapped relations are
/// registered is looked up once for each kind of thing a population is mapped to, and then
/// each of them is asked after three times: for its columns, without their comments, for its
/// keys, without its other constraints, and for whether the consumer can read it. Nothing is
/// asked of a relation no population is mapped to, however many the database holds.
/// </para>
/// </remarks>
internal static class DatabaseCatalog
{
    /// <exception cref="DatabaseNotSetUpException">The tables that record the transformations and datasets are missing.</exception>
    public static async Task<BindingCatalog> ReadAsync(
        ISqlDbController sql, SemanticLayer layer, SqlContext? context, CancellationToken cancellationToken)
    {
        var mapped = layer.PopulationMappings.Select(mapping => mapping.Core.Dataset).Distinct().ToArray();
        if (mapped.Length == 0)
        {
            return new() { Relations = [] };
        }

        var readable = (await new DataTransformationController(sql).GetReadableAsync(mapped, context, cancellationToken))
            .ToDictionary(dependency => dependency.Relation);
        IReadOnlyList<SqlLinkKindState>? linkKinds = null;
        var relations = new List<CatalogRelation>();
        foreach (var relation in mapped)
        {
            if (!readable.TryGetValue(relation, out var dependency)
                || await sql.QueryAsync(new GetRelationColumnsQuery(relation) { WithComments = false }, context, cancellationToken) is not { } columns)
            {
                continue;
            }

            var constraints = await sql.QueryAsync(new GetRelationConstraintsQuery(relation) { KeysOnly = true }, context, cancellationToken) ?? [];
            relations.Add(new()
            {
                Name = relation,
                Kind = dependency.Kind switch
                {
                    DataTransformationDependencyKind.Reference => CatalogRelationKind.Reference,
                    DataTransformationDependencyKind.Transformation => CatalogRelationKind.Transformation,
                    _ => CatalogRelationKind.SourceDataset,
                },

                // A column the model cannot use is left out: a field mapped to it is told as missing.
                Columns = columns
                    .Where(column => column.Column is not null)
                    .Select(column => new CatalogColumn(
                        column.Name, column.Column!.DataKind, column.Column.IsNullable, column.IsFixedWidth, column.ComparesExactly)
                    {
                        Scale = column.Column.DataKind is SqlDataKind.Decimal ? column.Column.Scale : null,
                        Collation = column.Collation,
                    })
                    .ToArray(),
                Keys = constraints
                    .Where(constraint => constraint.IsValidated
                        && constraint.Kind is SqlRelationConstraintKind.PrimaryKey or SqlRelationConstraintKind.Unique)
                    .Select(constraint => constraint.Columns)
                    .ToArray(),
                IsReadable = await sql.QueryAsync(
                    new GetReadRefusalQuery(relation, AbcDwRoles.ConsumerReads), context, cancellationToken) is null,
                CanCheckKeys = dependency.SourceId is not { } source || await ReadsOneStateAsync(source),
            });
        }

        return new() { Relations = relations };

        // Whether what a data source reads is read as of one moment however often a statement reads it.
        async Task<bool> ReadsOneStateAsync(string sourceId)
        {
            if (await new DataSourceController(sql).GetAsync(sourceId, context, cancellationToken) is not { } source)
            {
                return false;
            }

            if (source.ConnectionId is not { } connectionId)
            {
                // The source names relations of this database, which one statement reads as of one moment.
                return true;
            }

            if (await new DataConnectionController(sql).GetAsync(connectionId, context, cancellationToken) is not { } connection)
            {
                return false;
            }

            linkKinds ??= await sql.QueryAsync(new GetLinkKindsQuery(), context, cancellationToken);
            return linkKinds.Any(kind => kind.Kind == connection.Kind && kind.ReadsOneState);
        }
    }
}
