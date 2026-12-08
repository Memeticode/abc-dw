using System.Text.RegularExpressions;

namespace AbcDw;

// Everything rows can be read from, whatever kind of object it is.
public abstract partial class SqlDbController
{
    /// <summary>
    /// Everything rows can be read from, outside the engine's own schemas, in any order and
    /// whatever its name is.
    /// </summary>
    protected abstract Task<List<SqlRelation>> GetAllRelationsAsync(CancellationToken cancellationToken);

    private async Task<IReadOnlyList<SqlRelation>> GetRelationsAsync(CancellationToken cancellationToken)
    {
        return InOrder(await GetAllRelationsAsync(cancellationToken));
    }

    /// <summary>The relations a command or query could name, in order of schema, then name.</summary>
    private static IReadOnlyList<SqlRelation> InOrder(List<SqlRelation> relations) => relations
        .Where(relation => CanBeNamed(relation.Name.Schema) && CanBeNamed(relation.Name.Name))
        .OrderBy(relation => relation.Name.Schema, StringComparer.Ordinal)
        .ThenBy(relation => relation.Name.Name, StringComparer.Ordinal)
        .ToArray();

    private async Task<IReadOnlyList<SqlRelationColumn>?> GetRelationColumnsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var columns = await GetReadableColumnsAsync(relation, cancellationToken);
        return columns.Count == 0 ? null : columns.Select(column => ToRelationColumn(relation, column)).ToArray();
    }

    private SqlRelationColumn ToRelationColumn(SqlObjectName relation, SqlCatalogColumn column)
    {
        if (!CanBeNamed(column.Name))
        {
            return new SqlRelationColumn(
                column.Name, column.TypeName, null, "Its name has characters that a column name cannot have here.");
        }

        try
        {
            return new SqlRelationColumn(column.Name, column.TypeName, ToColumn(relation, column), null);
        }
        catch (NotSupportedException)
        {
            return new SqlRelationColumn(
                column.Name, column.TypeName, null, $"No data kind represents its type, {column.TypeName}.");
        }
    }

    /// <summary>Whether a name found in the database is one a command or query could name.</summary>
    protected static bool CanBeNamed(string name) =>
        name.Length <= SqlIdentifier.MaxLength && Regex.IsMatch(name, SqlIdentifier.Pattern);
}
