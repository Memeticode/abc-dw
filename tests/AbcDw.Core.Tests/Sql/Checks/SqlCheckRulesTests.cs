using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Checks;

public sealed class SqlCheckRulesTests
{
    private static readonly SqlObjectName Products = new("warehouse", "products");

    private static readonly SqlColumn[] Columns =
    [
        new() { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 10, IsNullable = false },
        new() { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 8, Scale = 2 },
        new() { Name = new("stock"), DataKind = SqlDataKind.Int32 },
        new() { Name = new("ratio"), DataKind = SqlDataKind.Float64 },
        new() { Name = new("active"), DataKind = SqlDataKind.Boolean },
        new() { Name = new("sold_from"), DataKind = SqlDataKind.Date },
        new() { Name = new("sold_to"), DataKind = SqlDataKind.Date },
        new() { Name = new("notes"), DataKind = SqlDataKind.String },
    ];

    private static SqlCheckCondition Compare(string column, SqlComparison comparison, params string[] values) => new()
    {
        Kind = SqlCheckKind.Compare, Column = new(column), Comparison = comparison, Values = values,
    };

    private static SqlCheckCondition Of(SqlCheckKind kind, string column, params string[] values) => new()
    {
        Kind = kind, Column = new(column), Values = values,
    };

    public static TheoryData<SqlCheckCondition, string> Described => new()
    {
        { Compare("price", SqlComparison.GreaterThanOrEqual, "0"), "price is at least 0" },
        { Compare("price", SqlComparison.GreaterThan, "0"), "price is more than 0" },
        { Compare("price", SqlComparison.LessThanOrEqual, "100"), "price is at most 100" },
        { Compare("price", SqlComparison.LessThan, "100"), "price is less than 100" },
        { Compare("code", SqlComparison.Equal, "A1"), "code is \"A1\"" },
        { Compare("code", SqlComparison.NotEqual, "A1"), "code is not \"A1\"" },
        { Of(SqlCheckKind.Between, "sold_from", "2026-01-01", "2026-12-31"), "sold_from is from 2026-01-01 to 2026-12-31" },
        { Of(SqlCheckKind.OneOf, "code", "a", "b"), "code is one of \"a\", \"b\"" },
        { Of(SqlCheckKind.OneOf, "stock", "1", "2"), "stock is one of 1, 2" },
        { Of(SqlCheckKind.NotBlank, "notes"), "notes is not blank" },
        { new SqlCheckCondition { Kind = SqlCheckKind.MinLength, Column = new("code"), Length = 1 }, "code has at least 1 character" },
        { new SqlCheckCondition { Kind = SqlCheckKind.MinLength, Column = new("code"), Length = 3 }, "code has at least 3 characters" },
        { Of(SqlCheckKind.Like, "code", "A%"), "code matches \"A%\"" },
        {
            new SqlCheckCondition
            {
                Kind = SqlCheckKind.CompareColumns,
                Column = new("sold_to"),
                Comparison = SqlComparison.GreaterThanOrEqual,
                OtherColumn = new("sold_from"),
            },
            "sold_to is at least sold_from"
        },
    };

    [Theory]
    [MemberData(nameof(Described))]
    public void ConditionIsToldInWordsWithTextInQuotes(SqlCheckCondition condition, string words)
    {
        SqlCheckRules.Check(Products, Columns, condition);
        var kind = Columns.Single(column => column.Name == condition.Column).DataKind;

        Assert.Equal(words, SqlCheckRules.Describe(condition, kind));
    }

    [Fact]
    public void ValuesAreReadForTheirColumnInTheFormAnImportReadsThem()
    {
        Assert.Equal([12.5m], SqlCheckRules.ValuesOf(Products, Columns, Compare("price", SqlComparison.Equal, " 12.5 ")));
        Assert.Equal([3, 7], SqlCheckRules.ValuesOf(Products, Columns, Of(SqlCheckKind.OneOf, "stock", "3", "7")));
        Assert.Equal(
            [new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)],
            SqlCheckRules.ValuesOf(Products, Columns, Of(SqlCheckKind.Between, "sold_from", "2026-01-01", "2026-02-01")));
        Assert.Empty(SqlCheckRules.ValuesOf(Products, Columns, Of(SqlCheckKind.Like, "code", "A%")));
    }

    public static TheoryData<SqlCheckCondition, string> Refused => new()
    {
        { Of(SqlCheckKind.NotBlank, "missing"), "has no column named 'missing'" },
        { Compare("active", SqlComparison.GreaterThan, "true"), "can only say that column 'active' is or is not a value" },
        { Of(SqlCheckKind.Between, "price", "10", "1"), "needs the smaller one first, not \"10\" and then \"1\"" },
        { Of(SqlCheckKind.Between, "price", "1"), "needs two values" },
        { Of(SqlCheckKind.OneOf, "stock", "1", "1"), "lists \"1\" more than once" },
        { Compare("price", SqlComparison.Equal, "12.345"), "price" },
        { Compare("ratio", SqlComparison.Equal, "Infinity"), "not a number every engine can hold" },
        { Of(SqlCheckKind.NotBlank, "price"), "because it holds Decimal values, not text" },
        { Of(SqlCheckKind.NotBlank, "notes", "x"), "does not take values" },
        { new SqlCheckCondition { Kind = SqlCheckKind.MinLength, Column = new("code"), Length = 11 }, "from 1 to 10, the most the column holds" },
        { new SqlCheckCondition { Kind = SqlCheckKind.Like, Column = new("code"), Values = ["A%"], Length = 2 }, "does not take a length" },
        { Of(SqlCheckKind.Like, "code", new string('%', SqlCheckRules.MaxPatternLength + 1)), "1 to 450 characters" },
        { Of(SqlCheckKind.OneOf, "code", Enumerable.Range(0, SqlCheckRules.MaxValues + 1).Select(i => $"{i}").ToArray()), "1 to 100 values" },
        {
            new SqlCheckCondition { Kind = SqlCheckKind.CompareColumns, Column = new("code"), Comparison = SqlComparison.Equal, OtherColumn = new("stock") },
            "Both must hold the same kind of value, or both numbers"
        },
        { Of(SqlCheckKind.Compare, "price", "1"), "needs to say how the values compare" },
        { Of(SqlCheckKind.Between, "price", "1", "2") with { Comparison = SqlComparison.Equal }, "does not take a comparison" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void ConditionThatBreaksARuleIsRefusedSayingWhy(SqlCheckCondition condition, string why)
    {
        var refused = Assert.Throws<ArgumentException>(() => SqlCheckRules.Check(Products, Columns, condition));

        Assert.Contains(why, refused.Message);
    }

    [Fact]
    public void ColumnsOfNumbersOfOtherKindsCanBeCompared()
    {
        SqlCheckRules.Check(
            Products,
            Columns,
            new SqlCheckCondition
            {
                Kind = SqlCheckKind.CompareColumns, Column = new("price"), Comparison = SqlComparison.LessThan, OtherColumn = new("stock"),
            });
    }

    [Fact]
    public void ConditionsAskTheSameWhenEveryPartIsTheSame()
    {
        var one = Of(SqlCheckKind.OneOf, "code", "a", "b");

        Assert.True(one.SameAs(Of(SqlCheckKind.OneOf, "code", "a", "b")));
        Assert.False(one.SameAs(Of(SqlCheckKind.OneOf, "code", "b", "a")));
        Assert.False(one.SameAs(Of(SqlCheckKind.OneOf, "code", "a", "B")));
        Assert.Equal([new SqlColumnName("code")], one.Columns);
    }

    [Fact]
    public void AddingACheckIsDescribedByWhatItAsksAndDroppingOneWithoutItsName()
    {
        Assert.Equal(
            "Create a check on table warehouse.products that price is at least 0",
            SqlCommandDescriptions.Describe(new CreateCheckCommand(Products, "products__ck_1", Compare("price", SqlComparison.GreaterThanOrEqual, "0"))));
        Assert.Equal(
            "Drop a check from table warehouse.products if it exists",
            SqlCommandDescriptions.Describe(new DropCheckCommand(Products, "products__ck_1")));
    }
}
