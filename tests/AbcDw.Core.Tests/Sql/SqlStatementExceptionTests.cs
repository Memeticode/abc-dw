using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql;

public sealed class SqlStatementExceptionTests
{
    private static string? Faulty(SqlStatementException refusal, string sql) =>
        refusal.Position is { } position ? sql.Substring(position, refusal.Length!.Value) : null;

    [Theory]
    [InlineData("SELECT nope FROM t", 7, "nope")]
    [InlineData("SELECT 1 FROM warehouse.missing x", 14, "warehouse.missing")]
    [InlineData("SELECT 1 FROM \"my schema\".\"t\" x", 14, "\"my schema\".\"t\"")]
    [InlineData("SELECT 1 +* 2", 10, "*")]
    [InlineData("SELECT a.", 8, ".")]
    [InlineData("SELECT 1 FROM", 13, "M")]
    [InlineData("SELECT 1 FROM", 99, "M")]
    public void ThePlaceOfACharacterIsTheWordThatStandsThere(string sql, int position, string word)
    {
        Assert.Equal(word, Faulty(SqlStatementException.At("no", sql, position), sql));
    }

    [Fact]
    public void ThereIsNoPlaceInNoStatementOrBeforeItsStart()
    {
        Assert.Null(SqlStatementException.At("no", "", 0).Position);
        Assert.Null(SqlStatementException.At("no", "SELECT 1", -3).Position);
    }

    [Fact]
    public void ANameTheDatabaseQuotesIsThePlaceWhenItStandsOnceInTheLine()
    {
        var sql = "SELECT nope,\n  b, nope2,\n  nope\nFROM t";

        // Once in its line, though again elsewhere, and not as part of a longer name.
        Assert.Equal((18, 5), Place(SqlStatementException.Near("no", sql, 2, "Invalid column name 'NOPE2'.")));
        Assert.Equal((7, 4), Place(SqlStatementException.Near("no", sql, 1, "Invalid column name 'nope'.")));
        Assert.Equal("nope", Faulty(SqlStatementException.Near("no", sql, 3, "Invalid column name 'nope'."), sql));
    }

    [Fact]
    public void WithoutSuchANameThePlaceIsTheLineWithoutItsBlanks()
    {
        var sql = "SELECT a,\n  a + a  \nFROM t";

        // Named twice in the line, named nowhere, and no name at all.
        Assert.Equal("a + a", Faulty(SqlStatementException.Near("no", sql, 2, "Something about 'a'."), sql));
        Assert.Equal("a + a", Faulty(SqlStatementException.Near("no", sql, 2, "Something about 'z'."), sql));
        Assert.Equal("FROM t", Faulty(SqlStatementException.Near("no", sql, 3, "Something."), sql));
    }

    [Fact]
    public void WithoutALineANameIsThePlaceWhenItStandsOnceInTheStatement()
    {
        var sql = "SELECT a FROM dbo.missing m JOIN t ON t.a = m.a";

        Assert.Equal("dbo.missing", Faulty(SqlStatementException.Near("no", sql, null, "Invalid object name 'dbo.missing'."), sql));
        Assert.Null(SqlStatementException.Near("no", sql, null, "Something about 'a'.").Position);
        Assert.Null(SqlStatementException.Near("no", sql, null, "Something.").Position);
    }

    [Fact]
    public void ALineTheStatementLacksOrAnEmptyOneGivesNoPlace()
    {
        Assert.Null(SqlStatementException.Near("no", "SELECT 1", 4, "Something.").Position);
        Assert.Null(SqlStatementException.Near("no", "SELECT 1", 0, "Something.").Position);
        Assert.Null(SqlStatementException.Near("no", "SELECT 1\n\nFROM t", 2, "Something.").Position);
    }

    [Fact]
    public void ANameThatIsKnownIsThePlaceWhereTheFirstSpellingFoundStandsFirst()
    {
        var sql = "SELECT a FROM [landed].[orders] o JOIN landed.orders_old x ON 1 = 1 JOIN landed.orders y ON 1 = 1";
        string[] spellings = ["landed.orders", "[landed].[orders]", "orders"];

        // Not the start of a longer name, and the plain spelling before the bracketed one that stands earlier.
        var plain = SqlStatementException.Naming("no", sql, spellings);
        Assert.Equal(sql.LastIndexOf("landed.orders", StringComparison.Ordinal), plain.Position);
        Assert.Equal("[landed].[orders]", Faulty(SqlStatementException.Naming("no", sql, spellings[1..]), sql));
        Assert.Null(SqlStatementException.Naming("no", sql, ["nothing", ""]).Position);
    }

    private static (int, int) Place(SqlStatementException refusal) => (refusal.Position!.Value, refusal.Length!.Value);
}
