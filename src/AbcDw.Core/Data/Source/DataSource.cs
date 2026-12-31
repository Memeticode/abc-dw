using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A data source: where data that transformations read comes from. Each dataset registered
/// under it is a view in the source's own schema, which is what a transformation names.
/// </summary>
/// <remarks>
/// <para>
/// A source reads this database, or one database on another server through a
/// <see cref="DataConnection"/>, or the files of one directory under the directory of a
/// <see cref="DirectoryConnection"/>. A source of the second kind is a linked source. It has a
/// link of its own to its database, which gets its login from the connection's link, and a
/// second schema that holds one linked table for each of its datasets. A source of the third
/// kind has a second schema too, which holds for each of its datasets the table the rows of
/// its files are copied into.
/// </para>
/// <para>
/// A database on another server is the source of one ID only, whichever connection reaches
/// it. Several sources can read this database, each as a group of its tables and views. A
/// table or view is a dataset once: of its linked source, or of one of the sources that read
/// this database.
/// </para>
/// <para>
/// <see cref="DataSourceController"/> reads data sources and their datasets, whatever they
/// read. <see cref="DatabaseSourceController"/> creates and drops those that read a database,
/// and registers and removes their datasets, and <see cref="FileSourceController"/> makes,
/// loads, and drops those of files. What a source and its datasets are is recorded in the
/// <c>data_source_registry</c> schema.
/// </para>
/// </remarks>
public sealed class DataSource
{
    /// <summary>What the name of every data source's schema starts with.</summary>
    public const string SchemaPrefix = "source_";

    /// <summary>What the name of the schema that holds a linked source's linked tables starts with.</summary>
    public const string LinkedSchemaPrefix = "remote_";

    /// <summary>
    /// What the name of the schema starts with that holds the tables the files of a directory
    /// are copied into.
    /// </summary>
    public const string IngestSchemaPrefix = "ingest_";

    /// <summary>
    /// The longest data source ID allowed. PostgreSQL limits names to 63 characters, and the
    /// names of the source's schemas add the 7 of <see cref="SchemaPrefix"/>, of
    /// <see cref="LinkedSchemaPrefix"/>, or of <see cref="IngestSchemaPrefix"/>.
    /// </summary>
    public const int MaxIdLength = 56;

    /// <summary>
    /// What an ID looks like: of a data source, a connection, a dataset, a transformation, or a
    /// reference. It has no capitals, so that it names the same thing on an engine that tells
    /// capitals apart and on one that does not.
    /// </summary>
    internal const string IdPattern = @"^[a-z_][a-z0-9_]*\z";

    /// <summary>
    /// A stable ID, from which the name of the source's schema is made. It must be at most
    /// <see cref="MaxIdLength"/> characters, start with a lower-case letter or underscore, and
    /// contain only lower-case ASCII letters, digits, and underscores.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The ID of the connection the source is read through, or null when it reads this database.
    /// </summary>
    public string? ConnectionId { get; init; }

    /// <summary>
    /// The database on the connection's server that the source reads, or null when it reads
    /// this database.
    /// </summary>
    public string? Database { get; init; }

    /// <summary>
    /// What the source is and what it holds, in a few sentences of plain text, or null when it
    /// has not been described. It keeps to <see cref="DescriptionRules"/>.
    /// </summary>
    /// <remarks>
    /// It is kept in the registry, with every revision of it, as a
    /// <see cref="DataSourceDescriptionRevision"/> each. A source can be created with one, and
    /// <see cref="DataSourceController.SetDescriptionAsync"/> gives one that exists another.
    /// </remarks>
    public string? Description { get; init; }

    /// <summary>
    /// The ID of the <see cref="DirectoryConnection"/> under whose directory the source's files
    /// are, or null for a source that is no directory.
    /// </summary>
    public string? DirectoryConnectionId { get; init; }

    /// <summary>
    /// The directory that holds the source's files, written from its connection's directory as
    /// the names of the directories on the way with a <c>/</c> between them, such as
    /// <c>exports/2026</c>, or as nothing for the connection's directory itself. Null for a
    /// source that is no directory. <see cref="AllowedDirectories.CheckRelative"/> lists its rules.
    /// </summary>
    public string? Directory { get; init; }

    /// <summary>How the data of the source is reached.</summary>
    public DataSourceType Type =>
        DirectoryConnectionId is not null ? DataSourceType.Directory
        : ConnectionId is null ? DataSourceType.ExistingRelations
        : DataSourceType.LinkedDatabase;

    /// <summary>The schema that holds the view of each of the source's datasets.</summary>
    public string Schema => SchemaOf(Id);

    /// <summary>
    /// The schema that holds, for each dataset of a source that is a directory, the table the
    /// rows of its files are copied into. The views in <see cref="Schema"/> read those tables.
    /// </summary>
    public string IngestSchema => IngestSchemaPrefix + Id;

    /// <summary>The table the rows of a dataset's files are copied into, for a source that is a directory.</summary>
    public SqlObjectName IngestTableOf(string datasetId) => new(IngestSchema, datasetId);

    /// <summary>
    /// The schema that holds the linked table of each dataset of a linked source. The views in
    /// <see cref="Schema"/> read those tables.
    /// </summary>
    public string LinkedSchema => LinkedSchemaPrefix + Id;

    /// <summary>The name of the link a linked source reads its database through.</summary>
    public string Link => LinkOf(Id);

    /// <summary>
    /// A relation behind one of the source's datasets, as it is written in messages: with the
    /// database it is in, for a source that reads one on another server.
    /// </summary>
    internal string RelationText(SqlObjectName relation) => ConnectionId is null
        ? $"{relation.Schema}.{relation.Name}"
        : $"{relation.Schema}.{relation.Name} in database {Database}";

    /// <summary>The schema of the data source with the given ID.</summary>
    public static string SchemaOf(string id) => SchemaPrefix + id;

    /// <summary>The name of the link of the linked source with the given ID.</summary>
    public static string LinkOf(string id) => SchemaPrefix + id;

    /// <summary>The linked table through which a dataset of this source is read.</summary>
    public SqlObjectName LinkedTableOf(string datasetId) => new(LinkedSchema, datasetId);

    /// <summary>Whether a schema is one that belongs to a data source, going by its name.</summary>
    public static bool IsSourceSchema(string schema) =>
        schema.StartsWith(SchemaPrefix, StringComparison.OrdinalIgnoreCase)
        || schema.StartsWith(LinkedSchemaPrefix, StringComparison.OrdinalIgnoreCase)
        || schema.StartsWith(IngestSchemaPrefix, StringComparison.OrdinalIgnoreCase);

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

    /// <summary>Checks that the data source can be created.</summary>
    /// <exception cref="ArgumentException">
    /// An ID is not valid, the description breaks a rule of <see cref="DescriptionRules"/>, a
    /// database is named without a connection, or a connection without a database, a directory
    /// is named without its connection, or its connection without a directory, the directory
    /// breaks a rule of <see cref="AllowedDirectories.CheckRelative"/>, or the source is said to
    /// be both a database and a directory.
    /// </exception>
    public void Check()
    {
        CheckId(Id);
        DescriptionRules.Check($"data source '{Id}'", Description);
        if (DirectoryConnectionId is not null)
        {
            DataConnection.CheckId(DirectoryConnectionId);
            if (ConnectionId is not null || Database is not null)
            {
                throw new ArgumentException(
                    $"Data source '{Id}' is said to be a directory and a database both. It is one or the other.");
            }

            AllowedDirectories.CheckRelative(
                Directory ?? throw new ArgumentException(
                    $"Data source '{Id}' does not say which directory of connection '{DirectoryConnectionId}' it reads."));
            return;
        }

        if (Directory is not null)
        {
            throw new ArgumentException(
                $"Data source '{Id}' names the directory '{Directory}' and no connection whose directory it is under.");
        }

        if (ConnectionId is null)
        {
            if (Database is not null)
            {
                throw new ArgumentException(
                    $"Data source '{Id}' names the database '{Database}' and no connection to reach it through.");
            }

            return;
        }

        DataConnection.CheckId(ConnectionId);
        if (string.IsNullOrEmpty(Database))
        {
            throw new ArgumentException(
                $"Data source '{Id}' does not say which database on connection '{ConnectionId}' it reads.");
        }
    }
}

/// <summary>What a data source looks like at the moment it was asked.</summary>
/// <param name="Error">
/// Why the database of a linked source was not reached, or null when it was, and for a source
/// that reads this database.
/// </param>
/// <param name="Problems">
/// What no longer agrees between a linked source as it was recorded and its link in the
/// database, in words. Empty when they agree.
/// </param>
public sealed record DataSourceState(string? Error, IReadOnlyList<string> Problems)
{
    /// <summary>True when the source's database answered.</summary>
    public bool Reached => Error is null;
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

    /// <summary>
    /// The tables and views of one database on another server, read where they are through a
    /// connection. Registering one creates a linked table and a view over it, and copies nothing.
    /// </summary>
    LinkedDatabase,

    /// <summary>
    /// The files of one directory, under the directory of a <see cref="DirectoryConnection"/>.
    /// Registering files as a dataset creates a table and a view over it, and a load copies
    /// the rows of the files into the table, as <see cref="FileSource"/> describes.
    /// </summary>
    Directory,
}
