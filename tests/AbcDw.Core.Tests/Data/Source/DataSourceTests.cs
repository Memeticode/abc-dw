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
    [InlineData(" \n ", "says nothing. Leave it out instead.")]
    [InlineData("with a \0 in it", "holds a null character, which cannot be kept.")]
    public void ASourceOrADatasetCannotBeMadeWithADescriptionThatSaysNothingOrCannotBeKept(string description, string said)
    {
        var source = new DataSource { Id = "erp", Description = description };
        var dataset = new SourceDataset
        {
            SourceId = "erp",
            Id = "orders",
            BackingRelation = new("sales", "orders"),
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 }],
            Description = description,
        };

        Assert.Equal($"The description of data source 'erp' {said}", Assert.Throws<ArgumentException>(source.Check).Message);
        Assert.Equal(
            $"The description of dataset 'orders' of data source 'erp' {said}",
            Assert.Throws<ArgumentException>(dataset.Check).Message);
    }

    [Fact]
    public void TheDescriptionASourceOrADatasetHasIsWhatItsLatestRevisionSays()
    {
        var at = DateTimeOffset.UtcNow;
        DataSourceDescriptionRevision Revision(int number, string? said) => new("erp", null, number, said, at, null, null);

        Assert.Null(DataSourceDescriptionRevision.CurrentOf([]));
        Assert.Equal("The tills.", DataSourceDescriptionRevision.CurrentOf([Revision(2, "The tills."), Revision(1, "Tills.")]));
        Assert.Equal("The tills.", DataSourceDescriptionRevision.CurrentOf([Revision(1, "Tills."), Revision(2, "The tills.")]));
        Assert.Null(DataSourceDescriptionRevision.CurrentOf([Revision(1, "Tills."), Revision(2, null)]));
    }

    [Fact]
    public void ALinkedSourceHasALinkAndASecondSchemaMadeFromItsId()
    {
        var erp = new DataSource { Id = "erp", ConnectionId = "pg01", Database = "erp_prod" };

        Assert.Equal(DataSourceType.LinkedDatabase, erp.Type);
        Assert.Equal("source_erp", erp.Schema);
        Assert.Equal("remote_erp", erp.LinkedSchema);
        Assert.Equal("source_erp", erp.Link);
        Assert.Equal(erp.Link, DataSource.LinkOf("erp"));
        Assert.Equal(new SqlObjectName("remote_erp", "orders"), erp.LinkedTableOf("orders"));
        erp.Check();
    }

    // PostgreSQL keeps 63 characters of a name, and a link's name may be no longer either.
    [Fact]
    public void TheLongestIdGivesASecondSchemaAndALinkOfTheLongestLengthKept()
    {
        var longest = new DataSource { Id = new string('a', DataSource.MaxIdLength) };

        Assert.Equal(63, longest.LinkedSchema.Length);
        Assert.Equal(SqlLinkRules.MaxNameLength, longest.Link.Length);
        SqlLinkRules.CheckName(longest.Link);
    }

    [Fact]
    public void ASourceNamesBothItsConnectionAndItsDatabaseOrNeither()
    {
        new DataSource { Id = "erp" }.Check();

        var noDatabase = Assert.Throws<ArgumentException>(() => new DataSource { Id = "erp", ConnectionId = "pg01" }.Check());
        var empty = Assert.Throws<ArgumentException>(
            () => new DataSource { Id = "erp", ConnectionId = "pg01", Database = "" }.Check());
        var noConnection = Assert.Throws<ArgumentException>(() => new DataSource { Id = "erp", Database = "erp_prod" }.Check());

        Assert.Equal("Data source 'erp' does not say which database on connection 'pg01' it reads.", noDatabase.Message);
        Assert.Equal(noDatabase.Message, empty.Message);
        Assert.Equal(
            "Data source 'erp' names the database 'erp_prod' and no connection to reach it through.", noConnection.Message);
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
    [InlineData("remote_erp", true)]
    [InlineData("Remote_erp", true)]
    [InlineData("remote", false)]
    [InlineData("source", false)]
    [InlineData("sources", false)]
    [InlineData("reference", false)]
    [InlineData("data_source_registry", false)]
    public void ASchemaIsTakenForThatOfADataSourceByItsPrefixWhateverItsCapitals(string schema, bool expected)
    {
        Assert.Equal(expected, DataSource.IsSourceSchema(schema));
    }
}
