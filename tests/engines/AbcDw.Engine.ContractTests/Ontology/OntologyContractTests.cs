using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What the contract tests of the ontology share: a database of their own in which every test
/// starts with an ontology that holds nothing, and ways to write a definition in a line.
/// </summary>
/// <remarks>
/// A database has one ontology, whose changes are counted and whose IDs are given once. In the
/// database every class shares, the tests of one class would stand in the way of those of
/// another, so each class has a database of its own, as
/// <see cref="SqlEngineFixture.GetOwnDatabaseAsync"/> describes, and empties the ontology
/// before each of its tests.
/// </remarks>
public abstract class OntologyContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IAsyncLifetime
{
    protected static readonly SqlContext Ada = new() { User = "ada", Comment = "Agreed with sales" };

    protected static readonly SqlContext Ben = new() { User = "ben" };

    /// <summary>The tables of the ontology, each before the ones its rows refer to, which is the order to empty them in.</summary>
    private static readonly string[] TablesToEmpty =
    [
        "object_tag", "object_domain", "rule_reference", "rule", "relation", "population_parent", "population",
        "object_revision", "object", "domain", "state",
    ];

    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    protected OntologyController Ontology => new(Controller);

    public async ValueTask InitializeAsync()
    {
        _database = await Engine.GetOwnDatabaseAsync(GetType().Name);
        await _database.ExecuteAsync(new BatchCommand(
            TablesToEmpty.Select(table => (ISqlCommand)new DeleteRowsCommand(Table(table)) { AllRows = true }).ToArray()));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    protected static SqlObjectName Table(string name) => new("ontology", name);

    protected static OntologyPopulationDefinition Population(
        string id,
        string[]? subsetOf = null,
        OntologyMembershipKind membership = OntologyMembershipKind.Constrained,
        string? name = null,
        string? documentation = null,
        string[]? domains = null,
        string[]? tags = null,
        string? singularName = null) => new()
    {
        Id = id,
        Name = name ?? id,
        SingularName = singularName ?? id,
        Documentation = documentation,
        SubsetOf = subsetOf ?? [],
        Membership = membership,
        Domains = domains ?? [],
        Tags = tags ?? [],
    };

    protected static OntologyRelationDefinition Relation(
        string source,
        string predicate,
        string target,
        string? name = null,
        string? documentation = null,
        string[]? domains = null,
        string[]? tags = null) => new()
    {
        Id = OntologyId.OfRelation(source, predicate, target),
        Name = name ?? predicate,
        Documentation = documentation,
        Domains = domains ?? [],
        Tags = tags ?? [],
    };

    protected static OntologyRuleDefinition Rule(
        string id,
        string subject,
        string[]? references = null,
        string statement = "It must hold.",
        string? name = null,
        string? documentation = null,
        string[]? domains = null,
        string[]? tags = null) => new()
    {
        Id = id,
        Name = name ?? id,
        Documentation = documentation,
        Subject = subject,
        Statement = statement,
        References = references ?? [],
        Domains = domains ?? [],
        Tags = tags ?? [],
    };

    protected static OntologyDomain Domain(string id, string? name = null, string? description = null) =>
        new() { Id = id, Name = name ?? id, Description = description };

    /// <summary>Registers definitions one after another, in the order given.</summary>
    protected async Task RegisterAsync(params OntologyObjectDefinition[] definitions)
    {
        foreach (var definition in definitions)
        {
            await Ontology.RegisterAsync(definition);
        }
    }

    /// <summary>
    /// Parties and what they do, each definition after the ones it names. A customer is a
    /// party, an employee is a person, who is a party, and an employee who buys is both.
    /// Customers place sales orders, which contain products, and employees manage employees.
    /// Three rules: one about customers, one about placing an order, and one about sales
    /// orders that refers to the second.
    /// </summary>
    protected static OntologyObjectDefinition[] Sales =>
    [
        Population("party"),
        Population("person", ["party"]),
        Population("organization", ["party"]),
        Population("customer", ["party"], OntologyMembershipKind.Exact),
        Population("employee", ["person"]),
        Population("employee-customer", ["employee", "customer"]),
        Population("sales-order"),
        Population("product"),
        Relation("customer", "places", "sales-order"),
        Relation("sales-order", "contains", "product"),
        Relation("employee", "manages", "employee"),
        Rule("customer-has-placed-order", "customer", ["sales-order", "customer--places--sales-order"]),
        Rule("sales-order-requires-customer", "customer--places--sales-order", ["customer", "sales-order"]),
        Rule("large-order-needs-approval", "sales-order", ["employee", "sales-order-requires-customer"]),
    ];

    /// <summary>The message a refusal of the ontology as it is now has.</summary>
    protected static async Task<string> RefusalAsync(Func<Task> change) =>
        (await Assert.ThrowsAsync<InvalidOperationException>(change)).Message;

    /// <summary>
    /// A controller that does what another does, and that lets a test do something of its own
    /// just before a query or a batch is run, which is how a test makes a change at a moment
    /// that otherwise only chance would pick.
    /// </summary>
    protected sealed class Interrupted(ISqlDbController inner) : ISqlDbController
    {
        /// <summary>Run before each query, with the query.</summary>
        public Func<object, Task> BeforeQuery { get; set; } = _ => Task.CompletedTask;

        /// <summary>Run before each command, with the command.</summary>
        public Func<ISqlCommand, Task> BeforeExecute { get; set; } = _ => Task.CompletedTask;

        public string EngineName => inner.EngineName;

        public SqlConnectionInfo Connection => inner.Connection;

        public ISqlDialect Dialect => inner.Dialect;

        public async Task ExecuteAsync(
            ISqlCommand command, SqlContext? context = null, CancellationToken cancellationToken = default)
        {
            await BeforeExecute(command);
            await inner.ExecuteAsync(command, context, cancellationToken);
        }

        public async Task<TResult> QueryAsync<TResult>(
            ISqlQuery<TResult> query, SqlContext? context = null, CancellationToken cancellationToken = default)
        {
            await BeforeQuery(query);
            return await inner.QueryAsync(query, context, cancellationToken);
        }

        public Task<ISqlBatch> BeginBatchAsync(
            SqlContext? context = null, TimeSpan? statementTimeout = null, CancellationToken cancellationToken = default) =>
            inner.BeginBatchAsync(context, statementTimeout, cancellationToken);

        public Task<ISqlLock?> TryLockAsync(string name, CancellationToken cancellationToken = default) =>
            inner.TryLockAsync(name, cancellationToken);
    }
}
