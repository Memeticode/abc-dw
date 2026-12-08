using System.Text.RegularExpressions;
using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Database;

/// <summary>The schemas AbcDw keeps in its one database.</summary>
public sealed class AbcDwDatabaseTests
{
    private static string[] Names(AbcDwSchemaGroup group) =>
        AbcDwDatabase.OwnSchemas.Where(schema => schema.Group == group).Select(schema => schema.Name).ToArray();

    [Fact]
    public void TheSchemasAreTheOnesTheReadmeGivesEachGroup()
    {
        Assert.Equal(["transform", "warehouse", "reference"], Names(AbcDwSchemaGroup.Warehouse));
        Assert.Equal(["ontology", "mapping", "data_source_registry"], Names(AbcDwSchemaGroup.Catalog));
        Assert.Contains(ReferenceData.Schema, Names(AbcDwSchemaGroup.Warehouse));
    }

    [Fact]
    public void TheWarehouseSchemasAreListedBeforeTheCatalogSchemas()
    {
        var groups = AbcDwDatabase.OwnSchemas.Select(schema => schema.Group).ToArray();

        Assert.Equal(groups.Order(), groups);
    }

    [Fact]
    public void EverySchemaHasANameTheModelAcceptsAndSaysWhatItHolds()
    {
        foreach (var schema in AbcDwDatabase.OwnSchemas)
        {
            Assert.Matches(new Regex(SqlIdentifier.Pattern), schema.Name);
            Assert.False(string.IsNullOrWhiteSpace(schema.Holds), $"Schema '{schema.Name}' does not say what it holds.");
        }
    }

    [Fact]
    public void NoTwoSchemasShareAName()
    {
        var names = AbcDwDatabase.OwnSchemas.Select(schema => schema.Name).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // Each data source gets a schema named source_<id>, and a linked one a second schema named
    // remote_<id>, so none of AbcDw's own may look like either.
    [Fact]
    public void NoSchemaCouldBeTakenForTheSchemaOfADataSource()
    {
        Assert.DoesNotContain(AbcDwDatabase.OwnSchemas, schema => DataSource.IsSourceSchema(schema.Name));
    }

    [Fact]
    public void TheConnectionStringIsNamedAfterTheProduct()
    {
        Assert.Equal("AbcDw", AbcDwDatabase.ConnectionStringName);
    }

    // The tables of its own

    private static int MaxLength(string table, string column) => AbcDwDatabase.OwnTables
        .Single(each => each.Name.Name == table)
        .Columns.Single(each => each.Name.Name == column)
        .MaxLength ?? throw new InvalidOperationException($"Column {table}.{column} has no length.");

    [Fact]
    public void TheTablesOfItsOwnAreThoseOfTheRegistryOfDataSources()
    {
        Assert.Equal(
            [
                "data_source_registry.connection",
                "data_source_registry.data_source",
                "data_source_registry.data_source_database",
                "data_source_registry.dataset",
                "data_source_registry.dataset_column",
            ],
            AbcDwDatabase.OwnTables.Select(table => $"{table.Name.Schema}.{table.Name.Name}"));
    }

    [Fact]
    public void EveryTableIsInASchemaOfItsOwnAndPassesTheRulesOfTheModel()
    {
        foreach (var table in AbcDwDatabase.OwnTables)
        {
            Assert.Contains(AbcDwDatabase.OwnSchemas, schema => schema.Name == table.Name.Schema);
            Assert.NotEmpty(table.KeyColumns);
            SqlColumnRules.Check(table);
            SqlIndexRules.Check(table);
            SqlForeignKeyRules.Check(table);
        }
    }

    // Setting up creates the tables in the order they are listed.
    [Fact]
    public void EveryTableComesAfterTheOnesItsForeignKeysReferTo()
    {
        var created = new HashSet<SqlObjectName>();
        foreach (var table in AbcDwDatabase.OwnTables)
        {
            Assert.All(table.ForeignKeys, foreignKey => Assert.Contains(foreignKey.ReferencedTable, created));
            created.Add(table.Name);
        }
    }

    [Fact]
    public void TheRegistryHasRoomForTheLongestIdsAndNames()
    {
        Assert.Equal(DataSource.MaxIdLength, MaxLength("data_source", "id"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("dataset", "source_id"));
        Assert.Equal(DataSource.MaxIdLength, MaxLength("dataset_column", "source_id"));
        Assert.Equal(SourceDataset.MaxIdLength, MaxLength("dataset", "id"));
        Assert.Equal(SourceDataset.MaxIdLength, MaxLength("dataset_column", "dataset_id"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset", "backing_schema"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset", "backing_name"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset_column", "name"));
        Assert.Equal(SqlIdentifier.MaxLength, MaxLength("dataset_column", "backing_column"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("data_source", "created_by"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("dataset", "created_by"));
        Assert.Equal(DataConnection.MaxIdLength, MaxLength("connection", "id"));
        Assert.Equal(SqlLinkRules.MaxServerLength, MaxLength("connection", "server"));
        Assert.Equal(SqlLinkRules.MaxNameOnServerLength, MaxLength("connection", "database_name"));
        Assert.Equal(SqlLinkRules.MaxNameOnServerLength, MaxLength("connection", "login"));
        Assert.Equal(SqlContext.MaxUserLength, MaxLength("connection", "created_by"));
    }

    // A kind or a type is recorded by its name, which must fit its column.
    [Fact]
    public void TheRegistryHasRoomForTheNameOfEveryDataKindAndSourceType()
    {
        Assert.All(
            Enum.GetNames<SqlDataKind>(), name => Assert.InRange(name.Length, 1, MaxLength("dataset_column", "data_kind")));
        Assert.All(
            Enum.GetNames<DataSourceType>(), name => Assert.InRange(name.Length, 1, MaxLength("data_source", "type")));
        Assert.All(Enum.GetNames<SqlLinkKind>(), name => Assert.InRange(name.Length, 1, MaxLength("connection", "kind")));
    }

    // The database keeps a connection's password with its link. AbcDw's own tables have no place for one.
    [Fact]
    public void NoTableOfItsOwnHasAColumnForAPassword()
    {
        Assert.DoesNotContain(
            AbcDwDatabase.OwnTables.SelectMany(table => table.Columns),
            column => column.Name.Name.Contains("password", StringComparison.OrdinalIgnoreCase)
                || column.Name.Name.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }
}
