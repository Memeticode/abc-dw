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

    /// <summary>
    /// The comments the database keeps with the columns of a table or view, by the name of the
    /// column, whatever kind of relation it is. A column without one is left out, and so is
    /// every column of a relation that has no columns of its own, such as a SQL Server synonym.
    /// Empty when there is no such relation.
    /// </summary>
    protected abstract Task<Dictionary<string, string>> ReadColumnCommentsAsync(
        SqlObjectName relation, CancellationToken cancellationToken);

    private async Task<IReadOnlyList<SqlRelationColumn>?> GetRelationColumnsAsync(
        SqlObjectName relation, bool withComments, CancellationToken cancellationToken)
    {
        var columns = await GetReadableColumnsAsync(relation, cancellationToken);
        if (columns.Count == 0)
        {
            return null;
        }

        // The comments are asked of the database apart from the columns, so they are left unasked where nobody reads them.
        var comments = withComments ? await ReadColumnCommentsAsync(relation, cancellationToken) : new Dictionary<string, string>();
        return columns
            .Select(column => ToRelationColumn(relation, column, comments.GetValueOrDefault(column.Name)))
            .ToArray();
    }

    /// <summary>
    /// The comment the database keeps with a table or view itself, not with one of its columns,
    /// whatever kind of relation it is. Null when it has none, or there is no such relation. It
    /// is called with names that passed the rules.
    /// </summary>
    protected abstract Task<string?> ReadRelationCommentAsync(SqlObjectName relation, CancellationToken cancellationToken);

    private async Task<string?> GetRelationCommentAsync(SqlObjectName relation, CancellationToken cancellationToken)
    {
        CheckCanBeNamed(relation);
        return Said(await ReadRelationCommentAsync(relation, cancellationToken));
    }

    /// <summary>A comment as it is reported: none when it says nothing, which another tool could have left.</summary>
    private static string? Said(string? comment) => string.IsNullOrWhiteSpace(comment) ? null : comment;

    /// <summary>
    /// Whether a type, by the engine's name for it, is text of a fixed width, which the
    /// database fills with spaces at the end. By default none is.
    /// </summary>
    protected virtual bool IsFixedWidthText(string typeName) => false;

    /// <summary>A column of a relation as the system catalog describes it, with the comment it was found to have.</summary>
    private SqlRelationColumn ToRelationColumn(SqlObjectName relation, SqlCatalogColumn column, string? comment)
    {
        comment = Said(comment);
        var shown = column.ShownTypeName ?? column.TypeName;
        if (!CanBeNamed(column.Name))
        {
            return new SqlRelationColumn(
                column.Name, shown, null, "Its name has characters that a column name cannot have here.", comment);
        }

        try
        {
            // The comment is the relation column's, whatever kind of relation it is, so the
            // column itself is described without it.
            return new SqlRelationColumn(
                column.Name,
                shown,
                ToColumn(relation, column with { Comment = null }),
                null,
                comment,
                column.Readings is { Count: > 0 } readings ? readings : null)
            {
                IsFixedWidth = IsFixedWidthText(column.TypeName),
                ComparesExactly = column.ComparesExactly,
                Collation = column.Collation,
            };
        }
        catch (NotSupportedException)
        {
            return new SqlRelationColumn(
                column.Name, shown, null, column.WhyUnusable ?? $"No data kind represents its type, {shown}.", comment);
        }
    }

    /// <summary>
    /// The constraints of a relation as the system catalog has them, in any order: every
    /// primary key, unique, foreign key, and check constraint, and what else the engine has of
    /// the kind. Null when there is no such relation, and empty when it has none.
    /// </summary>
    protected abstract Task<List<SqlRelationConstraint>?> ReadRelationConstraintsAsync(
        SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// The indexes of a relation that the database keeps up, as the system catalog has them,
    /// in any order. Null when there is no such relation, and empty when it has none.
    /// </summary>
    protected abstract Task<List<SqlRelationIndex>?> ReadRelationIndexesAsync(
        SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// The primary keys and the foreign keys of the relations, as the system catalog has them,
    /// in any order, each with the relation it belongs to. A relation that is not there, or
    /// has none, has none in the answer. It is called with at least one relation, none of them
    /// twice, each of whose names passed the rules.
    /// </summary>
    protected abstract Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadRelationKeysAsync(
        IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken);

    private async Task<IReadOnlyList<SqlRelationKeys>> GetRelationKeysAsync(
        IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken)
    {
        var asked = OnceEach(relations);
        return asked.Count == 0 ? [] : ByRelation(await ReadRelationKeysAsync(asked, cancellationToken));
    }

    /// <summary>The relations, each once, in the order they first come, once their names have passed the rules.</summary>
    private static IReadOnlyList<SqlObjectName> OnceEach(IReadOnlyList<SqlObjectName> relations)
    {
        foreach (var relation in relations)
        {
            CheckCanBeNamed(relation);
        }

        return relations.Distinct().ToArray();
    }

    /// <summary>Keys put together by the relation they belong to, the relations and the keys of each in order of their names.</summary>
    private static IReadOnlyList<SqlRelationKeys> ByRelation(List<(SqlObjectName Relation, SqlRelationConstraint Key)> keys) =>
        keys.GroupBy(each => each.Relation)
            .OrderBy(relation => relation.Key.Schema, StringComparer.Ordinal)
            .ThenBy(relation => relation.Key.Name, StringComparer.Ordinal)
            .Select(relation => new SqlRelationKeys(
                relation.Key, InOrder(relation.Select(each => each.Key).ToList())!))
            .ToArray();

    private async Task<IReadOnlyList<SqlRelationConstraint>?> GetRelationConstraintsAsync(
        SqlObjectName relation, bool keysOnly, CancellationToken cancellationToken)
    {
        CheckCanBeNamed(relation);
        return InOrder(keysOnly
            ? await ReadRelationKeyConstraintsAsync(relation, cancellationToken)
            : await ReadRelationConstraintsAsync(relation, cancellationToken));
    }

    /// <summary>
    /// The primary key and the unique constraints of a relation as the system catalog has
    /// them, in any order. Null when there is no such relation, and empty when it has none.
    /// By default they are picked from all its constraints, which suits an engine that reads
    /// every kind in one go. An engine that asks for each kind apart reads these alone.
    /// </summary>
    protected virtual async Task<List<SqlRelationConstraint>?> ReadRelationKeyConstraintsAsync(
        SqlObjectName relation, CancellationToken cancellationToken) =>
        (await ReadRelationConstraintsAsync(relation, cancellationToken))
            ?.Where(constraint => constraint.Kind is SqlRelationConstraintKind.PrimaryKey or SqlRelationConstraintKind.Unique)
            .ToList();

    private async Task<IReadOnlyList<SqlRelationIndex>?> GetRelationIndexesAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        CheckCanBeNamed(relation);
        return InOrder(await ReadRelationIndexesAsync(relation, cancellationToken));
    }

    // The order is worked out here and not by the database, because the engines do not agree
    // on where an underscore or a digit comes among letters.

    private static IReadOnlyList<SqlRelationConstraint>? InOrder(List<SqlRelationConstraint>? constraints) =>
        constraints?.OrderBy(constraint => constraint.Name, StringComparer.Ordinal).ToArray();

    private static IReadOnlyList<SqlRelationIndex>? InOrder(List<SqlRelationIndex>? indexes) =>
        indexes?.OrderBy(index => index.Name, StringComparer.Ordinal).ToArray();

    /// <summary>Whether a name found in the database is one a command or query could name.</summary>
    protected static bool CanBeNamed(string name) =>
        name.Length <= SqlIdentifier.MaxLength && Regex.IsMatch(name, SqlIdentifier.Pattern);

    /// <summary>Checks that a name is one a command or query could name.</summary>
    /// <exception cref="ArgumentException">The name breaks the rules for identifiers.</exception>
    protected static void CheckCanBeNamed(string name)
    {
        if (!CanBeNamed(name))
        {
            throw new ArgumentException(
                $"The name '{name}' must be 1 to {SqlIdentifier.MaxLength} characters, start with a letter or " +
                "underscore, and contain only ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>Checks that the schema and the name of a relation are ones a command or query could name.</summary>
    /// <exception cref="ArgumentException">One of them breaks the rules for identifiers.</exception>
    protected static void CheckCanBeNamed(SqlObjectName relation)
    {
        CheckCanBeNamed(relation.Schema);
        CheckCanBeNamed(relation.Name);
    }
}
