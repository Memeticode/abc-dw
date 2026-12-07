namespace AbcDw;

/// <summary>
/// The one database of a deployment, as a whole: the schemas AbcDw keeps in it, whether it
/// answers, which of those schemas it lacks, and creating them.
/// </summary>
/// <remarks>
/// A deployment keeps everything in one database. A change that touches both what describes
/// the data and the data itself, such as registering a dataset, which writes a record and
/// creates a view, is then one transaction, and one backup holds the whole in one state. The
/// schemas fall into the two groups of <see cref="AbcDwSchemaGroup"/>.
/// </remarks>
public sealed class AbcDwDatabase
{
    /// <summary>The name of the database's connection string in the settings.</summary>
    public const string ConnectionStringName = "AbcDw";

    /// <summary>The schemas AbcDw keeps in its database, those of the warehouse first.</summary>
    public static IReadOnlyList<AbcDwSchema> OwnSchemas { get; } =
    [
        new("transform", AbcDwSchemaGroup.Warehouse,
            "Native SQL input views, and the procedures that create, load, and delete their outputs."),
        new("warehouse", AbcDwSchemaGroup.Warehouse, "Persisted transformation outputs and validation functions."),
        new(ReferenceData.Schema, AbcDwSchemaGroup.Warehouse, "Shared, managed reference tables, such as currencies."),
        new("ontology", AbcDwSchemaGroup.Catalog, "Business populations, relations, and rules."),
        new("mapping", AbcDwSchemaGroup.Catalog, "The bindings from those definitions to warehouse data."),
        new("data_source_registry", AbcDwSchemaGroup.Catalog,
            "The data sources that are registered, with their datasets and the columns of each."),
    ];

    private readonly ISqlDbController _sql;

    /// <param name="sql">The controller that reaches the database.</param>
    public AbcDwDatabase(ISqlDbController sql)
        : this(sql, OwnSchemas)
    {
    }

    /// <param name="sql">The controller that reaches the database.</param>
    /// <param name="schemas">The schemas the database is to hold, in the order they are listed.</param>
    public AbcDwDatabase(ISqlDbController sql, IReadOnlyList<AbcDwSchema> schemas)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(schemas);
        _sql = sql;
        Schemas = schemas;
    }

    /// <summary>The schemas the database is to hold.</summary>
    public IReadOnlyList<AbcDwSchema> Schemas { get; }

    /// <summary>
    /// Looks at the database as it is now. A database that does not answer is not an error:
    /// the state says so, with the reason.
    /// </summary>
    public async Task<AbcDwDatabaseState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var version = await _sql.QueryAsync(new GetServerVersionQuery(), cancellationToken: cancellationToken);
            return new AbcDwDatabaseState(version, null, await GetMissingSchemasAsync(cancellationToken));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new AbcDwDatabaseState(null, error.Message, []);
        }
    }

    /// <summary>
    /// Works out the commands that create the schemas the database lacks. The batch is empty
    /// when it lacks none.
    /// </summary>
    public async Task<BatchCommand> PlanSetUpAsync(CancellationToken cancellationToken = default)
    {
        var missing = await GetMissingSchemasAsync(cancellationToken);
        return new BatchCommand(missing.Select(schema => new CreateSchemaCommand(schema.Name)).ToArray());
    }

    /// <summary>Creates the schemas the database lacks. Schemas it already has are left as they are.</summary>
    public async Task SetUpAsync(SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await _sql.ExecuteAsync(await PlanSetUpAsync(cancellationToken), context, cancellationToken);

    private async Task<IReadOnlyList<AbcDwSchema>> GetMissingSchemasAsync(CancellationToken cancellationToken)
    {
        var missing = new List<AbcDwSchema>();
        foreach (var schema in Schemas)
        {
            if (!await _sql.QueryAsync(new SchemaExistsQuery(schema.Name), cancellationToken: cancellationToken))
            {
                missing.Add(schema);
            }
        }

        return missing;
    }
}

/// <summary>A schema AbcDw keeps in its database.</summary>
/// <param name="Name">The schema's name.</param>
/// <param name="Group">Which of the two groups the schema belongs to.</param>
/// <param name="Holds">What the schema holds, in a sentence.</param>
public sealed record AbcDwSchema(string Name, AbcDwSchemaGroup Group, string Holds);

/// <summary>The two groups the schemas of the database fall into.</summary>
public enum AbcDwSchemaGroup
{
    /// <summary>The data of the warehouse, and the views that shape it.</summary>
    Warehouse,

    /// <summary>What describes the data: its business meaning, and where it comes from.</summary>
    Catalog,
}

/// <summary>What the database looks like at the moment it was asked.</summary>
/// <param name="Version">The server's version in its own words, or null when the database did not answer.</param>
/// <param name="Error">
/// Why the database could not be read, in the words of the engine or its driver, or null when it answered.
/// </param>
/// <param name="MissingSchemas">
/// The schemas the database is to hold and does not have. Empty when the database did not
/// answer, because nothing is known about it then.
/// </param>
public sealed record AbcDwDatabaseState(string? Version, string? Error, IReadOnlyList<AbcDwSchema> MissingSchemas)
{
    /// <summary>True when the database answered.</summary>
    public bool Answers => Error is null;
}
