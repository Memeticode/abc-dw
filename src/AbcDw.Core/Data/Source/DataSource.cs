using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A data source: where data that transformations read comes from. Each dataset registered
/// under it is a view in the source's own schema, which is what a transformation names.
/// </summary>
/// <remarks>
/// <see cref="DataSourceController"/> creates and drops data sources, and registers and
/// removes their datasets. What a source and its datasets are is recorded in the
/// <c>data_source_registry</c> schema.
/// </remarks>
public sealed class DataSource
{
    /// <summary>What the name of every data source's schema starts with.</summary>
    public const string SchemaPrefix = "source_";

    /// <summary>
    /// The longest data source ID allowed. PostgreSQL limits names to 63 characters, and the
    /// name of the source's schema adds the 7 of <see cref="SchemaPrefix"/>.
    /// </summary>
    public const int MaxIdLength = 56;

    /// <summary>
    /// What the ID of a data source or of a dataset looks like. It has no capitals, so that it
    /// names the same thing on an engine that tells capitals apart and on one that does not.
    /// </summary>
    internal const string IdPattern = @"^[a-z_][a-z0-9_]*\z";

    /// <summary>
    /// A stable ID, from which the name of the source's schema is made. It must be at most
    /// <see cref="MaxIdLength"/> characters, start with a lower-case letter or underscore, and
    /// contain only lower-case ASCII letters, digits, and underscores.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>How the data of the source is reached.</summary>
    public DataSourceType Type { get; init; } = DataSourceType.ExistingRelations;

    /// <summary>The schema that holds the view of each of the source's datasets.</summary>
    public string Schema => SchemaOf(Id);

    /// <summary>The schema of the data source with the given ID.</summary>
    public static string SchemaOf(string id) => SchemaPrefix + id;

    /// <summary>Whether a schema is one that belongs to a data source, going by its name.</summary>
    public static bool IsSourceSchema(string schema) => schema.StartsWith(SchemaPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks that an ID can name a data source.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="Id"/>.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, IdPattern))
        {
            throw new ArgumentException(
                $"The data source ID '{id}' must be 1 to {MaxIdLength} characters, start with a lower-case letter " +
                "or underscore, and contain only lower-case ASCII letters, digits, and underscores.");
        }
    }
}

/// <summary>The ways the data of a data source is reached.</summary>
public enum DataSourceType
{
    /// <summary>
    /// Tables, views, and other relations that are already in the database and can be read as
    /// they are. Registering one creates a view over it and copies nothing, so how its rows
    /// got there, or where they are fetched from, stays with whoever set that up.
    /// </summary>
    ExistingRelations,
}
