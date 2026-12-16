namespace AbcDw;

// Reading what is at the other end of a link.
public abstract partial class SqlDbController
{
    /// <summary>
    /// Makes or changes a link so that it goes where the given one says, with the password
    /// that the link named <paramref name="from"/> has. It is called inside a transaction,
    /// and the password is copied inside the database.
    /// </summary>
    /// <param name="from">The name of a link that exists, whose password is taken.</param>
    /// <param name="link">The link as it is to be.</param>
    /// <param name="exists">Whether there is a link of that name already, to be changed.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    protected abstract Task DuplicateLinkAsync(string from, SqlLink link, bool exists, CancellationToken cancellationToken);

    /// <summary>
    /// Everything rows can be read from at the other end of a link, outside the other engine's
    /// own schemas, in any order and whatever its name is. It is called inside a transaction,
    /// which it leaves as it found it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached, with the reason.</exception>
    protected abstract Task<List<SqlRelation>> GetAllLinkRelationsAsync(SqlLink link, CancellationToken cancellationToken);

    /// <summary>
    /// The columns of a relation at the other end of a link, in order, each with the comment the
    /// other database keeps with it, whatever kind of relation it is. Empty when there is no
    /// such relation. It is called inside a transaction, which it leaves as it found it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached, with the reason.</exception>
    protected abstract Task<List<SqlCatalogColumn>> GetLinkColumnsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// The comment the database at the other end of a link keeps with a relation itself, not
    /// with one of its columns, whatever kind of relation it is. Null when it has none, or there
    /// is no such relation. It is called inside a transaction, which it leaves as it found it,
    /// with names that passed the rules.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached, with the reason.</exception>
    protected abstract Task<string?> ReadLinkRelationCommentAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// One page of the rows of a relation at the other end of a link, with the columns the
    /// model can use, or null when there is no such relation. It is called inside a
    /// transaction, which it leaves as it found it: whatever it made to read with is undone.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The relation has no column that can be used, or the other server could not be reached
    /// or refused, with the reason.
    /// </exception>
    protected abstract Task<SqlRowSet?> ReadLinkRowsAsync(
        SqlLink link, GetLinkRowsQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The constraints of a relation at the other end of a link, as the other database has
    /// them, in any order. Null when there is no such relation, and empty when it has none.
    /// It is called inside a transaction, which it leaves as it found it, with a relation
    /// whose names passed the rules, and only when the state of the link's kind says that
    /// they can be read.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached or refused, with the reason.</exception>
    protected abstract Task<List<SqlRelationConstraint>?> ReadLinkRelationConstraintsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// The indexes of a relation at the other end of a link that the other database keeps up,
    /// in any order. Null when there is no such relation, and empty when it has none. It is
    /// called as <see cref="ReadLinkRelationConstraintsAsync"/> is.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached or refused, with the reason.</exception>
    protected abstract Task<List<SqlRelationIndex>?> ReadLinkRelationIndexesAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a linked table, as <see cref="CreateLinkedTableCommand"/> describes. It is
    /// called inside a transaction, with names that passed the rules and a link that exists.
    /// </summary>
    protected abstract Task AddLinkedTableAsync(SqlLink link, CreateLinkedTableCommand command, CancellationToken cancellationToken);

    /// <summary>Drops a linked table when it exists.</summary>
    protected abstract Task RemoveLinkedTableAsync(SqlObjectName name, CancellationToken cancellationToken);

    private async Task CopyLinkAsync(CopyLinkCommand command, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(command.From);
        SqlLinkRules.CheckName(command.Name);
        if (command.From == command.Name)
        {
            throw new ArgumentException($"Link {command.Name} cannot be copied onto itself.");
        }

        await InTransactionAsync(
            async () =>
            {
                var origin = await RequireLinkAsync(command.From, cancellationToken);
                var link = origin with { Name = command.Name, Database = command.Database };
                SqlLinkRules.Check(link);
                var exists = await ReadLinkAsync(command.Name, cancellationToken) is not null;
                await DuplicateLinkAsync(command.From, link, exists, cancellationToken);
            },
            cancellationToken);
    }

    private async Task<IReadOnlyList<SqlRelation>> GetLinkRelationsAsync(string name, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(name);
        List<SqlRelation> relations = [];
        await InTransactionAsync(
            async () => relations = await GetAllLinkRelationsAsync(
                await RequireLinkAsync(name, cancellationToken), cancellationToken),
            cancellationToken);
        return InOrder(relations);
    }

    private async Task<IReadOnlyList<SqlRelationColumn>?> GetLinkRelationColumnsAsync(
        GetLinkRelationColumnsQuery query, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(query.Link);
        List<SqlCatalogColumn> columns = [];
        await InTransactionAsync(
            async () => columns = await GetLinkColumnsAsync(
                await RequireLinkAsync(query.Link, cancellationToken), query.Relation, cancellationToken),
            cancellationToken);
        return columns.Count == 0
            ? null
            : columns.Select(column => ToRelationColumn(query.Relation, column, column.Comment)).ToArray();
    }

    private async Task<string?> GetLinkRelationCommentAsync(
        GetLinkRelationCommentQuery query, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(query.Link);
        CheckCanBeNamed(query.Relation);
        string? comment = null;
        await InTransactionAsync(
            async () => comment = await ReadLinkRelationCommentAsync(
                await RequireLinkAsync(query.Link, cancellationToken), query.Relation, cancellationToken),
            cancellationToken);
        return Said(comment);
    }

    /// <summary>
    /// The primary keys and the foreign keys of relations at the other end of a link, as the
    /// other database has them, in any order, each with the relation it belongs to. A relation
    /// that is not there, or has none, has none in the answer. It is called as
    /// <see cref="ReadLinkRelationConstraintsAsync"/> is, with at least one relation and none twice.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached or refused, with the reason.</exception>
    protected abstract Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadLinkRelationKeysAsync(
        SqlLink link, IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken);

    private async Task<IReadOnlyList<SqlRelationKeys>> GetLinkRelationKeysAsync(
        GetLinkRelationKeysQuery query, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(query.Link);
        var asked = OnceEach(query.Relations);
        if (asked.Count == 0)
        {
            return [];
        }

        List<(SqlObjectName Relation, SqlRelationConstraint Key)> keys = [];
        await InTransactionAsync(
            async () => keys = await ReadLinkRelationKeysAsync(
                await RequireDefinitionsAsync(query.Link, cancellationToken), asked, cancellationToken),
            cancellationToken);
        return ByRelation(keys);
    }

    private async Task<IReadOnlyList<SqlRelationConstraint>?> GetLinkRelationConstraintsAsync(
        GetLinkRelationConstraintsQuery query, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(query.Link);
        CheckCanBeNamed(query.Relation);
        List<SqlRelationConstraint>? constraints = null;
        await InTransactionAsync(
            async () => constraints = await ReadLinkRelationConstraintsAsync(
                await RequireDefinitionsAsync(query.Link, cancellationToken), query.Relation, cancellationToken),
            cancellationToken);
        return InOrder(constraints);
    }

    private async Task<IReadOnlyList<SqlRelationIndex>?> GetLinkRelationIndexesAsync(
        GetLinkRelationIndexesQuery query, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(query.Link);
        CheckCanBeNamed(query.Relation);
        List<SqlRelationIndex>? indexes = null;
        await InTransactionAsync(
            async () => indexes = await ReadLinkRelationIndexesAsync(
                await RequireDefinitionsAsync(query.Link, cancellationToken), query.Relation, cancellationToken),
            cancellationToken);
        return InOrder(indexes);
    }

    /// <summary>
    /// The link of that name, once it is sure that the constraints and indexes at its other
    /// end can be read.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// There is no such link, or the database lacks what reading them needs, with the reason.
    /// </exception>
    private async Task<SqlLink> RequireDefinitionsAsync(string name, CancellationToken cancellationToken)
    {
        var link = await RequireLinkAsync(name, cancellationToken);
        var state = await GetLinkKindStateAsync(link.Kind, cancellationToken);
        return state.Definitions == SqlLinkAvailability.Available
            ? link
            : throw new InvalidOperationException(
                $"The constraints and indexes of what is on {SqlLinkRules.Describe(link.Kind)} cannot be read here. " +
                state.DefinitionsReason);
    }

    private async Task<SqlRowSet?> GetLinkRowsAsync(GetLinkRowsQuery query, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(query.Link);
        SqlRowSet? rows = null;
        await InTransactionAsync(
            async () => rows = await ReadLinkRowsAsync(
                await RequireLinkAsync(query.Link, cancellationToken), query, cancellationToken),
            cancellationToken);
        return rows;
    }

    private async Task CreateLinkedTableAsync(CreateLinkedTableCommand command, CancellationToken cancellationToken)
    {
        SqlLinkRules.CheckName(command.Link);
        foreach (var name in new[] { command.Name.Schema, command.Name.Name, command.Relation.Schema, command.Relation.Name }
            .Concat(command.Columns.Select(column => column.Name)))
        {
            CheckCanBeNamed(name);
        }

        if (command.Columns.Count == 0)
        {
            throw new ArgumentException($"Linked table {Label(command.Name)} has no columns.");
        }

        if (command.Columns.Distinct().Count() != command.Columns.Count)
        {
            throw new ArgumentException($"Linked table {Label(command.Name)} lists a column more than once.");
        }

        await InTransactionAsync(
            async () => await AddLinkedTableAsync(
                await RequireLinkAsync(command.Link, cancellationToken), command, cancellationToken),
            cancellationToken);
    }

    private async Task<SqlLink> RequireLinkAsync(string name, CancellationToken cancellationToken) =>
        await ReadLinkAsync(name, cancellationToken)
        ?? throw new InvalidOperationException($"Link {name} does not exist.");
}
