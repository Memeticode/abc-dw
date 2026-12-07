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

    // Each data source gets a schema named source_<id>, so none of AbcDw's own may look like one.
    [Fact]
    public void NoSchemaCouldBeTakenForTheSchemaOfADataSource()
    {
        Assert.DoesNotContain(
            AbcDwDatabase.OwnSchemas, schema => schema.Name.StartsWith("source_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheConnectionStringIsNamedAfterTheProduct()
    {
        Assert.Equal("AbcDw", AbcDwDatabase.ConnectionStringName);
    }
}
