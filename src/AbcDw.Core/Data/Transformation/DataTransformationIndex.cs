namespace AbcDw;

/// <summary>
/// An index of a transformation's table: an ordered copy of some of its columns, which makes
/// finding and sorting its rows by them faster.
/// </summary>
/// <param name="Name">
/// The name the index has in the database. AbcDw makes it up, so that no two indexes of a
/// deployment have the same one, and it says nothing of the index. It is what the index is
/// dropped by, and it is not shown to people: an index is told by what it is ordered by.
/// </param>
/// <param name="KeyColumns">
/// The columns the index is ordered by, most significant first, each from the smallest value to
/// the largest or the other way round. They are columns of the table: those the SQL returns,
/// and its identity key when it has one.
/// </param>
/// <param name="IncludedColumns">
/// The columns kept in the index without being part of its order. None for an index that was
/// added through AbcDw so far.
/// </param>
/// <remarks>
/// <para>
/// An index is no part of what produces the rows, so adding one or dropping one makes no
/// revision of the definition. It is an entry in the record of the transformation's changes
/// all the same, as a <see cref="DataTransformationChange"/> of its own kind.
/// </para>
/// <para>
/// An index does not keep rows apart: it is not unique. What keeps the rows of a table apart is
/// its merge key.
/// </para>
/// </remarks>
public sealed record DataTransformationIndex(
    string Name, IReadOnlyList<SqlSort> KeyColumns, IReadOnlyList<SqlColumnName> IncludedColumns)
{
    /// <summary>What a new index is called: a name no other index has, here or in another schema.</summary>
    public static string NewName() => $"ix_{Guid.NewGuid():N}";

    /// <summary>What the index is ordered by, as it is said to people, who are not shown its name.</summary>
    public string OrderedBy => SqlCommandDescriptions.OrderedBy(ToIndex());

    /// <summary>The index as the database is asked to make it.</summary>
    public SqlIndex ToIndex() => new() { Name = Name, KeyColumns = KeyColumns, IncludedColumns = IncludedColumns };
}
