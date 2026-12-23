using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>
/// Incremental SQL: the tags a transformation's SQL holds, the two queries that come of it,
/// and the rules that hold the tags and the pieces together, as far as they can be told
/// without a database.
/// </summary>
public sealed class DataTransformationIncrementalFragmentTests
{
    private const string Watermark = "AND modified_at >= (SELECT max(modified_at) FROM warehouse.orders)";

    private static DataTransformationIncrementalFragment Fragment(string name, string sql) => new(name, sql);

    /// <summary>A definition of orders with the given SQL and pieces, which passes every other rule.</summary>
    private static DataTransformation Orders(string sql, params DataTransformationIncrementalFragment[] fragments) => new()
    {
        Id = "orders",
        InputSql = sql,
        IncrementalFragments = fragments,
        Columns =
        [
            new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 },
            new SqlColumn { Name = new("modified_at"), DataKind = SqlDataKind.DateTime },
        ],
        MergeKeyColumns = [new("order_id")],
    };

    private static string Refusal(DataTransformation transformation) =>
        Assert.Throws<ArgumentException>(transformation.Check).Message;

    // The tags

    [Fact]
    public void ATagIsWrittenWithOrWithoutAName()
    {
        Assert.Equal("{incremental}", DataTransformationIncrementalFragment.TagOf(""));
        Assert.Equal("{incremental:web}", DataTransformationIncrementalFragment.TagOf("web"));
        Assert.Equal("{incremental}", Fragment("", Watermark).Tag);
        Assert.Equal("{incremental:store_2}", Fragment("store_2", Watermark).Tag);
    }

    [Fact]
    public void TheTagsOfSqlAreFoundInTheOrderTheyFirstStandInItEachOnce()
    {
        var sql = "SELECT 1 FROM a {incremental:web} UNION ALL SELECT 1 FROM b {incremental} UNION ALL SELECT 1 FROM c {incremental:web}";

        Assert.Equal(["web", ""], DataTransformationIncrementalFragment.TagsIn(sql));
        Assert.Empty(DataTransformationIncrementalFragment.TagsIn("SELECT '{\"incremental\": true}' AS setting, '{a,b}' AS list"));
    }

    [Theory]
    [InlineData("{incremental[sales]}")]
    [InlineData("{Incremental}")]
    [InlineData("{INCREMENTAL:web}")]
    [InlineData("{incremental:Web}")]
    [InlineData("{incremental: web}")]
    [InlineData("{ incremental }")]
    [InlineData("{incremental:}")]
    [InlineData("{incremental:web-orders}")]
    [InlineData("{incremental web}")]
    public void WhatWasMeantToBeATagAndIsNotWrittenAsOneIsRefused(string tag)
    {
        var refusal = Assert.Throws<ArgumentException>(
            () => DataTransformationIncrementalFragment.TagsIn($"SELECT 1 AS one FROM a {tag}"));

        Assert.Equal(
            $"'{tag}' is not a tag that can be read. A tag is written {{incremental}}, or {{incremental:name}} with a " +
            "name of up to 40 lower-case letters, digits, and underscores.",
            refusal.Message);
        Assert.Equal(
            $"The SQL of transformation 'orders' cannot be used. {refusal.Message}",
            Refusal(Orders($"SELECT 1 AS one FROM a {tag}")));
    }

    [Fact]
    public void ANameCanBeAsLongAsFortyCharactersAndNoLonger()
    {
        var longest = new string('a', DataTransformationIncrementalFragment.MaxNameLength);

        Assert.Equal(40, DataTransformationIncrementalFragment.MaxNameLength);
        Assert.Equal([longest], DataTransformationIncrementalFragment.TagsIn($"SELECT 1 {{incremental:{longest}}}"));
        Assert.Throws<ArgumentException>(() => DataTransformationIncrementalFragment.TagsIn($"SELECT 1 {{incremental:{longest}a}}"));
    }

    // Words that only look like the tag are left to the database.
    [Theory]
    [InlineData("SELECT incremental FROM a")]
    [InlineData("SELECT '{incrementally}' AS word")]
    [InlineData("SELECT 1 AS one -- {incremental")]
    public void SqlWithoutATagIsItsOwnFullQuery(string sql)
    {
        Assert.Empty(DataTransformationIncrementalFragment.TagsIn(sql));
        Assert.Equal(sql, DataTransformationIncrementalFragment.FullSqlOf(sql));
        Assert.Equal(sql, Orders(sql).FullSql);
        Assert.Null(Orders(sql).IncrementalSql);
        Assert.False(Orders(sql).IsIncremental);
    }

    // The two queries

    [Fact]
    public void TheFullQueryIsTheSqlWithEveryTagLeftOutAndEveryOtherCharacterInItsPlace()
    {
        var sql = "SELECT order_id, modified_at\nFROM sales.orders\nWHERE status <> 'draft' {incremental}\nORDER BY 1";
        var orders = Orders(sql, Fragment("", Watermark));

        // The tag has thirteen characters, and gives way to as many blanks.
        Assert.Equal(
            $"SELECT order_id, modified_at\nFROM sales.orders\nWHERE status <> 'draft' {new string(' ', 13)}\nORDER BY 1",
            orders.FullSql);
        Assert.Equal(sql.Length, orders.FullSql.Length);
        Assert.Equal(sql.IndexOf("ORDER BY", StringComparison.Ordinal), orders.FullSql.IndexOf("ORDER BY", StringComparison.Ordinal));
    }

    [Fact]
    public void TheIncrementalQueryHasThePieceWhereItsTagIsOnLinesOfItsOwn()
    {
        var orders = Orders(
            "SELECT order_id, modified_at FROM sales.orders WHERE status <> 'draft' {incremental} ORDER BY 1",
            Fragment("", $"  {Watermark}\n"));

        Assert.True(orders.IsIncremental);
        Assert.Equal(
            $"SELECT order_id, modified_at FROM sales.orders WHERE status <> 'draft' \n{Watermark}\n ORDER BY 1",
            orders.IncrementalSql);
    }

    // Put in as it stands, a piece that ends in a comment would take what follows the tag with it.
    [Fact]
    public void APieceThatEndsInACommentDoesNotReachWhatFollowsItsTag()
    {
        var orders = Orders(
            "SELECT order_id, modified_at FROM sales.orders WHERE true{incremental} AND status <> 'draft'",
            Fragment("", "AND modified_at >= now() -- only what is new"));

        Assert.Equal(
            "SELECT order_id, modified_at FROM sales.orders WHERE true\nAND modified_at >= now() -- only what is new\n AND status <> 'draft'",
            orders.IncrementalSql);
    }

    [Fact]
    public void EachTagIsReplacedByItsOwnPieceAndATagThatStandsTwiceByTheSamePiece()
    {
        var orders = Orders(
            "SELECT order_id, updated_at AS modified_at FROM web.orders {incremental:web} " +
            "UNION ALL SELECT sale_id, changed_on FROM store.sales {incremental:store} " +
            "UNION ALL SELECT order_id, updated_at FROM web.archive {incremental:web}",
            Fragment("store", "WHERE changed_on >= now()"),
            Fragment("web", "WHERE updated_at >= now()"));

        Assert.Equal(
            "SELECT order_id, updated_at AS modified_at FROM web.orders \nWHERE updated_at >= now()\n " +
            "UNION ALL SELECT sale_id, changed_on FROM store.sales \nWHERE changed_on >= now()\n " +
            "UNION ALL SELECT order_id, updated_at FROM web.archive \nWHERE updated_at >= now()\n",
            orders.IncrementalSql);
        Assert.DoesNotContain("{", orders.FullSql);
        orders.Check();
    }

    [Fact]
    public void ThePiecesAreRecordedInTheOrderOfTheirTagsWithoutTheBlanksAroundThem()
    {
        var sql = "SELECT 1 FROM a {incremental:web} UNION ALL SELECT 1 FROM b {incremental} UNION ALL SELECT 1 FROM c {incremental:store}";

        var ordered = DataTransformationIncrementalFragment.InOrder(
            sql, [Fragment("store", " WHERE c > 1\n"), Fragment("", "WHERE b > 1"), Fragment("web", "\tWHERE a > 1")]);

        Assert.Equal(
            [Fragment("web", "WHERE a > 1"), Fragment("", "WHERE b > 1"), Fragment("store", "WHERE c > 1")],
            ordered);
    }

    // The tags and the pieces go together

    [Fact]
    public void ATagWithItsPiecePasses()
    {
        Orders("SELECT order_id, modified_at FROM sales.orders WHERE true {incremental}", Fragment("", Watermark)).Check();
        Orders("SELECT order_id, modified_at FROM sales.orders").Check();
    }

    [Fact]
    public void ATagWithoutAPieceIsRefused()
    {
        var plain = Refusal(Orders("SELECT order_id, modified_at FROM sales.orders {incremental}"));
        var named = Refusal(Orders(
            "SELECT order_id, modified_at FROM a {incremental:web} UNION ALL SELECT order_id, modified_at FROM b {incremental:store}",
            Fragment("web", "WHERE 1 = 1")));

        Assert.Equal(
            "The SQL of transformation 'orders' has the tag {incremental}, and the transformation has no incremental " +
            "SQL for it. Give the SQL that is to stand there in an incremental refresh, or take the tag out.",
            plain);
        Assert.StartsWith("The SQL of transformation 'orders' has the tag {incremental:store}, ", named);
    }

    [Fact]
    public void APieceWithoutItsTagIsRefused()
    {
        var plain = Refusal(Orders("SELECT order_id, modified_at FROM sales.orders", Fragment("", Watermark)));
        var named = Refusal(Orders(
            "SELECT order_id, modified_at FROM sales.orders WHERE true {incremental}",
            Fragment("", Watermark),
            Fragment("web", Watermark)));

        Assert.Equal(
            "Transformation 'orders' has incremental SQL for the tag {incremental}, which its SQL does not have. " +
            "Put the tag where that SQL belongs, or take the incremental SQL out.",
            plain);
        Assert.StartsWith("Transformation 'orders' has incremental SQL for the tag {incremental:web}, ", named);
    }

    [Theory]
    [InlineData("Web")]
    [InlineData("web orders")]
    [InlineData("web}")]
    [InlineData("a_name_that_is_longer_than_the_forty_characters_a_tag_can_have")]
    public void APieceForATagThatCannotBeWrittenIsRefused(string name)
    {
        var refusal = Refusal(Orders("SELECT order_id, modified_at FROM sales.orders {incremental}", Fragment(name, Watermark)));

        Assert.Equal(
            $"Transformation 'orders' cannot have incremental SQL for a tag named '{name}'. A name has 1 to 40 " +
            "lower-case letters, digits, and underscores, and is left out for the tag {incremental}.",
            refusal);
    }

    [Fact]
    public void TwoPiecesForOneTagAreRefused()
    {
        var refusal = Refusal(Orders(
            "SELECT order_id, modified_at FROM sales.orders {incremental:web}",
            Fragment("web", Watermark),
            Fragment("web", "AND 1 = 1")));

        Assert.Equal("Transformation 'orders' has incremental SQL for the tag {incremental:web} more than once.", refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t")]
    public void AnEmptyPieceIsRefused(string sql)
    {
        var refusal = Refusal(Orders("SELECT order_id, modified_at FROM sales.orders {incremental}", Fragment("", sql)));

        Assert.Equal("The incremental SQL of transformation 'orders' for the tag {incremental} is empty.", refusal);
    }

    // A definition that is still being written has no ID yet, and is told what is wrong all the same.
    [Fact]
    public void WhatIsWrongIsSaidWithoutAnIdForADefinitionThatHasNone()
    {
        string Refused(string sql, params DataTransformationIncrementalFragment[] fragments) =>
            Assert.Throws<ArgumentException>(() => DataTransformationIncrementalFragment.Check(null, sql, fragments)).Message;

        Assert.StartsWith(
            "The SQL of the transformation has the tag {incremental:web}, and the transformation has no incremental SQL for it. ",
            Refused("SELECT 1 AS one {incremental} {incremental:web}", Fragment("", Watermark)));
        Assert.StartsWith(
            "The transformation has incremental SQL for the tag {incremental}, which its SQL does not have. ",
            Refused("SELECT 1 AS one", Fragment("", Watermark)));
        Assert.StartsWith(
            "The SQL of the transformation cannot be used. '{incremental[x]}' is not a tag that can be read. ",
            Refused("SELECT 1 AS one {incremental[x]}"));
        DataTransformationIncrementalFragment.Check("", "SELECT 1 AS one {incremental}", [Fragment("", Watermark)]);
    }

    [Fact]
    public void APieceThatHoldsATagItselfIsRefused()
    {
        var refusal = Refusal(Orders(
            "SELECT order_id, modified_at FROM sales.orders {incremental}",
            Fragment("", "WHERE true {incremental:more}")));

        Assert.Equal(
            "The incremental SQL of transformation 'orders' for the tag {incremental} holds a tag itself, " +
            "'{incremental:more}'. A tag stands in the SQL of the transformation and nowhere else.",
            refusal);
    }
}
