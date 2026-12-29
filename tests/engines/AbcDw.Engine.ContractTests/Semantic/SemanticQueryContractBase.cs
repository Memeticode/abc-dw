using System.Text.Json;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What the contract tests of queries of the semantic layer share: a database of their own
/// that is set up, how a page is asked and a row is opened, and how the statement of a page
/// is set against the one that is kept.
/// </summary>
/// <remarks>
/// A database keeps one semantic layer, and a query is read as the consumer, through what
/// setting a database up makes. So the tests of one class share a database and the layer in
/// it, and a class that defines other things than another has a database of its own.
/// </remarks>
public abstract class SemanticQueryContractBase(SqlEngineFixture engine) : SqlContractTests(engine), IAsyncLifetime
{
    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    protected SemanticController Semantic => new(Controller);

    /// <summary>The name the database of the class is kept under, which no other class of tests uses.</summary>
    protected abstract string Database { get; }

    public virtual async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(Database);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The text of a fixture the tests of the core keep, which the engines are asked the same queries as.</summary>
    protected static string Fixture(string name)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return File.ReadAllText(
                    Path.Combine(folder.FullName, "tests", "AbcDw.Core.Tests", "Semantic", "Query", "Fixtures", name));
            }
        }

        throw new InvalidOperationException("No folder above the one the tests run in holds AbcDw.slnx.");
    }

    protected static SemanticQuery Query(string json)
    {
        var query = SemanticQueryDocument.ReadQuery(json, out var errors);
        Assert.Empty(errors);
        return query!;
    }

    /// <summary>The mapping of a population, named by its plural ID, to a dataset and the column of each field.</summary>
    protected static PopulationMapping Mapped(string population, SqlObjectName dataset, params (string Field, string Column)[] fields) => new()
    {
        Population = population,
        Core = new() { Dataset = dataset, Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
    };

    protected Task InsertAsync(SqlObjectName table, string[] columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    protected Task<QueryPage> PageAsync(
        string json, QueryContext? context = null, string? node = null, int limit = 100, long offset = 0, params QueryRowKey[] ancestors) =>
        Semantic.ExecuteAsync(
            Query(json),
            context,
            new QueryPageRequest
            {
                Node = node ?? JsonDocument.Parse(json).RootElement.GetProperty("root").GetProperty("id").GetString()!,
                Ancestors = ancestors,
                Limit = limit,
                Offset = offset,
            });

    /// <summary>What every row of a page shows for one output, in the order of the rows.</summary>
    protected static object?[] Of(QueryPage page, string output) => page.Rows.Select(row => row.Values[output]).ToArray();

    /// <summary>What every row of a page shows for some outputs, in the order of the rows.</summary>
    protected static object?[][] Shown(QueryPage page, params string[] outputs) =>
        page.Rows.Select(row => outputs.Select(output => row.Values[output]).ToArray()).ToArray();

    protected static QueryCondition Condition(string id, string entity, Expression condition) => new(id, entity, condition);

    /// <summary>The row of a page that shows a value, as a row to open: its node and what tells it apart.</summary>
    protected static QueryRowKey Row(QueryPage page, string value, string? output = null) => new(
        page.Node, page.Rows.Single(row => Equals(row.Values[output ?? "label"], value)).Identity);

    /// <summary>A row to open that no page gave: a node and one value that is said to tell a row of it apart.</summary>
    protected static QueryRowKey Row(string node, string component, object? value) =>
        new(node, new Dictionary<string, object?> { [component] = value });

    protected static QueryRowKey RowAt(QueryPage page, int at) => new(page.Node, page.Rows[at].Identity);

    protected Task<QueryPage> OpenAsync(
        string json, string node, QueryRowKey[] under, QueryContext? context = null, string? version = null, int limit = 100, long offset = 0) =>
        Semantic.ExecuteAsync(Query(json), context, new() { Node = node, Ancestors = under, Version = version, Limit = limit, Offset = offset });

    /// <summary>
    /// The statement of a page as the engine writes it, with the kinds of its values in a
    /// first line, and the names a test gave its relations put back to plain ones.
    /// </summary>
    protected async Task<string> StatementAsync(
        (string Given, string Plain)[] names, string json, QueryContext? context, string? node, params QueryRowKey[] ancestors)
    {
        var statement = await Semantic.GetStatementAsync(
            Query(json),
            context,
            new() { Node = node ?? JsonDocument.Parse(json).RootElement.GetProperty("root").GetProperty("id").GetString()!, Ancestors = ancestors });
        Assert.NotNull(statement);
        var text = $"-- values: {string.Join(", ", statement.Parameters.Select((kind, at) => $"p{at} {kind}"))}\n{statement.Sql}".Replace("\r\n", "\n");
        return names.Aggregate(text, (written, name) => written.Replace(name.Given, name.Plain));
    }

    /// <summary>
    /// Sets a statement against the one kept for this engine in the Statements folder beside
    /// this file, so that what an engine is asked is read where it is reviewed, and a change
    /// to it is seen.
    /// </summary>
    protected void AssertStatement(string name, string actual)
    {
        var engine = Controller.EngineName.Replace(" ", "").ToLowerInvariant();
        var file = $"{name}.{engine}.sql";
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                var kept = Path.Combine(folder.FullName, "tests", "engines", "AbcDw.Engine.ContractTests", "Semantic", "Statements", file);
                var expected = File.Exists(kept) ? File.ReadAllText(kept).Replace("\r\n", "\n").TrimEnd('\n') : "";
                if (expected != actual)
                {
                    // What was written is left beside the tests that ran, to be read and, where it is right, kept.
                    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, file), actual + "\n");
                }

                Assert.Equal(expected, actual);
                return;
            }
        }

        Assert.Fail("No folder above the one the tests run in holds AbcDw.slnx.");
    }
}
