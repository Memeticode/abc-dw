namespace AbcDw.Semantic;

/// <summary>
/// What a query may be read from, as it stood at one moment: the relations a query is let to
/// read, each with its columns, the keys the database holds it to, and whether the role
/// queries run as can read it.
/// </summary>
/// <remarks>
/// <para>
/// The catalog is put together by whoever asks for a query to be bound, from what AbcDw has
/// registered and what the database says of it. Binding reads nothing else: it reaches no
/// database, and takes no name of a table from the query. A relation that is not in the
/// catalog is one a query does not read, whatever schema it is in.
/// </para>
/// <para>
/// It holds descriptions only. No row of any relation is part of it.
/// </para>
/// </remarks>
public sealed class BindingCatalog
{
    /// <summary>The relations a query may be read from.</summary>
    public IReadOnlyList<CatalogRelation> Relations { get; init; } = [];

    /// <summary>The relation with a name, or null when the catalog has none.</summary>
    public CatalogRelation? Find(SqlObjectName name) => Relations.FirstOrDefault(relation => relation.Name == name);
}

/// <summary>One relation a query may be read from.</summary>
public sealed class CatalogRelation
{
    /// <summary>Its schema and name in the database.</summary>
    public required SqlObjectName Name { get; init; }

    /// <summary>What AbcDw has it registered as.</summary>
    public required CatalogRelationKind Kind { get; init; }

    /// <summary>Its columns, as the database has them now.</summary>
    public required IReadOnlyList<CatalogColumn> Columns { get; init; }

    /// <summary>
    /// The sets of columns the database itself holds to one row for each combination of
    /// values, none of them empty: its primary key, and each unique constraint over columns
    /// that cannot be empty. None for a view, which the database holds to nothing.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> Keys { get; init; } = [];

    /// <summary>Whether the role queries run as can read it.</summary>
    public bool IsReadable { get; init; } = true;

    /// <summary>
    /// Whether, where the database holds it to no key, it can be checked for one as a query
    /// is asked, against the same rows the query then reads. False for a relation that
    /// cannot be read twice the same.
    /// </summary>
    public bool CanCheckKeys { get; init; } = true;
}

/// <summary>A column of a relation.</summary>
/// <param name="Name">Its name.</param>
/// <param name="DataKind">The kind of data it holds.</param>
/// <param name="IsNullable">Whether a row can have nothing in it.</param>
/// <param name="IsFixedWidth">
/// Whether it is text of a fixed width, which the database fills with spaces at the end. The
/// spaces are no part of the value: <c>MA</c> in such a column is <c>MA</c>, as it is in a
/// column that keeps what it is given.
/// </param>
/// <param name="ComparesExactly">
/// For text: whether the database itself compares the column character for character. Where
/// it does, a query compares the column as it is.
/// </param>
public sealed record CatalogColumn(
    string Name, SqlDataKind DataKind, bool IsNullable = true, bool IsFixedWidth = false, bool ComparesExactly = false)
{
    /// <summary>
    /// For a decimal: how many of its digits are after the decimal point, where the database
    /// says. A calculation takes a decimal that is known to have ten at most as it stands.
    /// </summary>
    public int? Scale { get; init; }

    /// <summary>
    /// For text: what the database compares and orders the column by, as the engine tells one
    /// such rule from another. Two columns with the same are set against each other as they
    /// stand, beside or in place of the comparison that is exact. Null where that is not known.
    /// </summary>
    public string? Collation { get; init; }
}

/// <summary>What AbcDw has a relation registered as. Only these are read by a query.</summary>
public enum CatalogRelationKind
{
    /// <summary>The view of a dataset of a data source.</summary>
    SourceDataset,

    /// <summary>The table of a reference.</summary>
    Reference,

    /// <summary>The table a transformation publishes.</summary>
    Transformation,
}
