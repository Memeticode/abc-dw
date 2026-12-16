namespace AbcDw.Engine.SqlServer;

// Links to other servers. SQL Server reaches another server through a linked server. None of
// the kinds of link the model knows so far can be made that way, so every kind says that it
// is not available, and the model asks for nothing more.
public sealed partial class SqlServerSqlDbController
{
    protected override Task<SqlLinkKindState> GetLinkKindStateAsync(SqlLinkKind kind, CancellationToken cancellationToken)
    {
        var reason = $"A database on SQL Server cannot make a link to {SqlLinkRules.Describe(kind)}.";
        return Task.FromResult(new SqlLinkKindState(
            kind, SqlLinkAvailability.NotAvailable, reason, SqlLinkAvailability.NotAvailable, reason));
    }

    protected override Task<SqlLink?> ReadLinkAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult<SqlLink?>(null);

    protected override Task<bool> TryRemoveLinkAsync(string name, CancellationToken cancellationToken) =>
        Task.FromResult(true);

    // The model makes, changes, and tries a link only of a kind that is available, and only
    // one it has read back, so these are never reached while no kind is available.

    protected override Task InstallLinkKindAsync(SqlLinkKindState state, CancellationToken cancellationToken) =>
        throw NoLinks(state.Kind);

    protected override Task AddLinkAsync(SqlLink link, SqlSecret password, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task ChangeLinkAsync(SqlLink link, SqlSecret? password, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<SqlLinkTest> ReachThroughLinkAsync(SqlLink link, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task DuplicateLinkAsync(string from, SqlLink link, bool exists, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<List<SqlRelation>> GetAllLinkRelationsAsync(SqlLink link, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<List<SqlCatalogColumn>> GetLinkColumnsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<string?> ReadLinkRelationCommentAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<SqlRowSet?> ReadLinkRowsAsync(
        SqlLink link, GetLinkRowsQuery query, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<List<SqlRelationConstraint>?> ReadLinkRelationConstraintsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadLinkRelationKeysAsync(
        SqlLink link, IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task<List<SqlRelationIndex>?> ReadLinkRelationIndexesAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    protected override Task AddLinkedTableAsync(
        SqlLink link, CreateLinkedTableCommand command, CancellationToken cancellationToken) =>
        throw NoLinks(link.Kind);

    // A linked table reads through a link, so there is none to drop.
    protected override Task RemoveLinkedTableAsync(SqlObjectName name, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    private static NotSupportedException NoLinks(SqlLinkKind kind) =>
        new($"A database on SQL Server cannot make a link to {SqlLinkRules.Describe(kind)}.");
}
