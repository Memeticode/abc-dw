using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Source;

public sealed class DataSourceTests
{
    [Fact]
    public void TheSchemaIsMadeFromTheId()
    {
        var erp = new DataSource { Id = "erp" };

        Assert.Equal("source_erp", erp.Schema);
        Assert.Equal(erp.Schema, DataSource.SchemaOf("erp"));
        Assert.Equal(DataSourceType.ExistingRelations, erp.Type);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ERP")]
    [InlineData("Erp")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("erp-prod")]
    [InlineData("erp.prod")]
    [InlineData("café")]
    [InlineData("erp\n")]
    public void InvalidIdIsRejected(string id)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DataSource.CheckId(id));

        Assert.Contains($"'{id}'", refusal.Message);
        Assert.Contains("lower-case", refusal.Message);
    }

    [Theory]
    [InlineData("erp")]
    [InlineData("_erp")]
    [InlineData("erp_2")]
    [InlineData("e")]
    public void IdOfLowerCaseLettersDigitsAndUnderscoresIsAccepted(string id)
    {
        DataSource.CheckId(id);
    }

    // PostgreSQL cuts a longer name short without saying so, and two sources would then share a schema.
    [Fact]
    public void TheLongestIdGivesASchemaNameOfTheLongestLengthPostgreSqlKeeps()
    {
        var longest = new string('a', DataSource.MaxIdLength);

        DataSource.CheckId(longest);

        Assert.Equal(63, DataSource.SchemaOf(longest).Length);
        Assert.Throws<ArgumentException>(() => DataSource.CheckId(longest + "a"));
    }

    [Theory]
    [InlineData("source_erp", true)]
    [InlineData("SOURCE_erp", true)]
    [InlineData("source_", true)]
    [InlineData("source", false)]
    [InlineData("sources", false)]
    [InlineData("reference", false)]
    [InlineData("data_source_registry", false)]
    public void ASchemaIsTakenForThatOfADataSourceByItsPrefixWhateverItsCapitals(string schema, bool expected)
    {
        Assert.Equal(expected, DataSource.IsSourceSchema(schema));
    }
}
