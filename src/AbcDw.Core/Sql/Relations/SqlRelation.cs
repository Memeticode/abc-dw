namespace AbcDw;

/// <summary>Something in the database that rows can be read from.</summary>
/// <param name="Name">The schema and name of the relation.</param>
/// <param name="Kind">What kind of object it is.</param>
public sealed record SqlRelation(SqlObjectName Name, SqlRelationKind Kind);

/// <summary>The kinds of object that rows can be read from.</summary>
public enum SqlRelationKind
{
    /// <summary>A table.</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A view whose rows are stored, and brought up to date on request. PostgreSQL only.</summary>
    MaterializedView,

    /// <summary>A table whose rows are kept by another system and fetched when they are read. PostgreSQL only.</summary>
    ForeignTable,

    /// <summary>Another name for an object, which can be one on another server. SQL Server only.</summary>
    Synonym,
}
