using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Tables;

public sealed class SqlColumnRulesTests
{
    private static readonly SqlObjectName Events = new("warehouse", "events");

    private static SqlColumn Identity(string name, SqlDataKind kind = SqlDataKind.Int64) =>
        new() { Name = new(name), DataKind = kind, IsIdentity = true };

    private static SqlTable Table(params SqlColumn[] columns) => new() { Name = Events, Columns = columns };

    [Theory]
    [InlineData(SqlDataKind.Int16)]
    [InlineData(SqlDataKind.Int32)]
    [InlineData(SqlDataKind.Int64)]
    public void OneIdentityColumnOfWholeNumbersIsAccepted(SqlDataKind kind)
    {
        SqlColumnRules.Check(Table(
            Identity("event_id", kind),
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String }));
    }

    [Fact]
    public void TableWithNoIdentityColumnIsAccepted()
    {
        SqlColumnRules.Check(Table(new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String }));
    }

    [Theory]
    [InlineData(SqlDataKind.String)]
    [InlineData(SqlDataKind.Decimal)]
    [InlineData(SqlDataKind.Uuid)]
    [InlineData(SqlDataKind.DateTimeOffset)]
    public void IdentityColumnThatDoesNotHoldWholeNumbersIsRejected(SqlDataKind kind)
    {
        var error = Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(Identity("event_id", kind))));

        Assert.Contains("event_id", error.Message);
    }

    [Fact]
    public void SecondIdentityColumnIsRejected()
    {
        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(Identity("event_id"), Identity("sequence"))));
    }

    [Fact]
    public void IdentityColumnCannotBeAddedLater()
    {
        SqlColumnRules.CheckAdded(Events, [new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String }]);

        Assert.Throws<ArgumentException>(() => SqlColumnRules.CheckAdded(Events, [Identity("sequence")]));
    }

    [Fact]
    public void RowsCannotGiveAnIdentityColumnAValueAndNeedNotNameIt()
    {
        var table = new SqlTable
        {
            Name = Events,
            Columns =
            [
                new SqlColumn { Name = new("event_id"), DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = true },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("event_id")],
        };
        SqlColumnName[] both = [new("event_id"), new("label")];

        Assert.Single(SqlRowRules.CheckInsert(table, [new("label")], [["first"]]));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckInsert(table, both, [[1L, "first"]]));
        Assert.Throws<ArgumentException>(
            () => SqlRowRules.CheckUpdate(table, [new SqlColumnValue(new("event_id"), 1L)]));

        // The key of a new row is not known beforehand, so rows cannot be matched on it.
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckUpsert(table, [new("label")], [["first"]]));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckUpsert(table, both, [[1L, "first"]]));
    }

    // Sizes of columns

    private static SqlColumn Text(string name, int? maxLength = null) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength };

    private static SqlColumn Number(string name, int? precision = null, int? scale = null) =>
        new() { Name = new(name), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale };

    private static SqlForeignKey ForeignKey(string column, SqlObjectName referencedTable, string referencedColumn) => new()
    {
        Name = $"fk_{column}",
        Columns = [new(column)],
        ReferencedTable = referencedTable,
        ReferencedColumns = [new(referencedColumn)],
    };

    private static int? MaxLengthOf(IReadOnlyList<SqlColumn> columns, string name) =>
        columns.Single(column => column.Name.Name == name).MaxLength;

    [Theory]
    [InlineData(1)]
    [InlineData(450)]
    [InlineData(4000)]
    public void TextColumnCanHaveAMaxLength(int maxLength)
    {
        SqlColumnRules.Check(Table(Text("label", maxLength)));
        SqlColumnRules.CheckAdded(Events, [Text("label", maxLength)]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4001)]
    public void MaxLengthOutOfRangeIsRejected(int maxLength)
    {
        var error = Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(Text("label", maxLength))));

        Assert.Contains("'label'", error.Message);
        Assert.Throws<ArgumentException>(() => SqlColumnRules.CheckAdded(Events, [Text("label", maxLength)]));
    }

    [Theory]
    [InlineData(SqlDataKind.Int32)]
    [InlineData(SqlDataKind.Binary)]
    [InlineData(SqlDataKind.JSON)]
    [InlineData(SqlDataKind.Decimal)]
    public void MaxLengthOnAColumnThatDoesNotHoldTextIsRejected(SqlDataKind kind)
    {
        var column = new SqlColumn { Name = new("c"), DataKind = kind, MaxLength = 10 };

        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(column)));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(10, 2)]
    [InlineData(5, 5)]
    [InlineData(38, 10)]
    [InlineData(38, 38)]
    public void DecimalColumnCanHaveAPrecisionAndAScale(int precision, int scale)
    {
        SqlColumnRules.Check(Table(Number("amount", precision, scale)));
        SqlColumnRules.CheckAdded(Events, [Number("amount", precision, scale)]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(39, 0)]
    [InlineData(10, 11)]
    [InlineData(10, -1)]
    [InlineData(10, null)]
    [InlineData(null, 2)]
    public void PrecisionAndScaleThatAreOutOfRangeOrIncompleteAreRejected(int? precision, int? scale)
    {
        var error = Assert.Throws<ArgumentException>(
            () => SqlColumnRules.Check(Table(Number("amount", precision, scale))));

        Assert.Contains("'amount'", error.Message);
    }

    [Theory]
    [InlineData(SqlDataKind.Int64)]
    [InlineData(SqlDataKind.Float64)]
    [InlineData(SqlDataKind.String)]
    public void PrecisionOnAColumnThatDoesNotHoldDecimalNumbersIsRejected(SqlDataKind kind)
    {
        var column = new SqlColumn { Name = new("c"), DataKind = kind, Precision = 10, Scale = 0 };

        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(column)));
    }

    [Fact]
    public void TextColumnThatIsIndexedCannotBeGivenMoreThanCanBeIndexed()
    {
        var tooLong = Text("code", SqlColumnRules.MaxIndexedLength + 1);
        var index = new SqlIndex { Name = "ix", KeyColumns = [new SqlSort(new("code"))] };
        var carrying = new SqlIndex { Name = "ix", KeyColumns = [new SqlSort(new("id"))], IncludedColumns = [new("code")] };
        var id = new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64 };

        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(
            new SqlTable { Name = Events, Columns = [tooLong], KeyColumns = [new("code")] }));
        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(
            new SqlTable { Name = Events, Columns = [tooLong], Indexes = [index] }));
        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(
            new SqlTable { Name = Events, Columns = [tooLong], ForeignKeys = [ForeignKey("code", Events, "code")] }));

        // The longest that can be indexed passes, as does a longer column that is not part of any key.
        SqlColumnRules.Check(new SqlTable
        {
            Name = Events,
            Columns = [Text("code", SqlColumnRules.MaxIndexedLength)],
            KeyColumns = [new("code")],
        });
        SqlColumnRules.Check(new SqlTable { Name = Events, Columns = [id, tooLong], Indexes = [carrying] });
    }

    [Fact]
    public void IndexedTextColumnWithNoMaxLengthIsGivenTheMostThatCanBeIndexed()
    {
        var table = new SqlTable
        {
            Name = Events,
            Columns = [Text("code"), Text("label"), Text("note"), Text("carried"), Text("short", 3), Number("amount")],
            KeyColumns = [new("code"), new("short")],
            Indexes =
            [
                new SqlIndex { Name = "ix", KeyColumns = [new SqlSort(new("label"))], IncludedColumns = [new("carried")] },
            ],
        };

        var sized = SqlColumnRules.Sized(table, _ => null);

        Assert.Equal(SqlColumnRules.MaxIndexedLength, MaxLengthOf(sized, "code"));
        Assert.Equal(SqlColumnRules.MaxIndexedLength, MaxLengthOf(sized, "label"));
        Assert.Null(MaxLengthOf(sized, "note"));
        Assert.Null(MaxLengthOf(sized, "carried"));
        Assert.Equal(3, MaxLengthOf(sized, "short"));
        // A column that needs no size is passed on as it is.
        Assert.Same(table.Columns[2], sized[2]);
        Assert.Same(table.Columns[4], sized[4]);
        Assert.Same(table.Columns[5], sized[5]);
    }

    [Fact]
    public void TextColumnOfAForeignKeyIsGivenTheMaxLengthOfTheColumnItRefersTo()
    {
        var countries = new SqlTable
        {
            Name = new SqlObjectName("warehouse", "countries"),
            Columns = [Text("code", 3), Text("name")],
            KeyColumns = [new("code")],
        };
        var table = new SqlTable
        {
            Name = Events,
            Columns = [Text("country"), Text("country_name"), Text("elsewhere"), Text("given", 3)],
            ForeignKeys =
            [
                ForeignKey("country", countries.Name, "code"),
                ForeignKey("country_name", countries.Name, "name"),
                ForeignKey("elsewhere", new SqlObjectName("warehouse", "missing"), "code"),
                ForeignKey("given", countries.Name, "name"),
            ],
        };

        var sized = SqlColumnRules.Sized(table, name => name == countries.Name ? countries : null);

        Assert.Equal(3, MaxLengthOf(sized, "country"));
        // A column that is referred to and has no max length of its own holds what can be indexed.
        Assert.Equal(SqlColumnRules.MaxIndexedLength, MaxLengthOf(sized, "country_name"));
        Assert.Equal(SqlColumnRules.MaxIndexedLength, MaxLengthOf(sized, "elsewhere"));
        // A max length that was given is kept; whether it suits the foreign key is checked elsewhere.
        Assert.Equal(3, MaxLengthOf(sized, "given"));
    }

    [Fact]
    public void ForeignKeysInsideOneTableAreFollowedToTheColumnThatHasAMaxLength()
    {
        var table = new SqlTable
        {
            Name = Events,
            Columns = [Text("grandchild"), Text("child"), Text("id", 5), Text("loop_a"), Text("loop_b")],
            KeyColumns = [new("id")],
            ForeignKeys =
            [
                ForeignKey("grandchild", Events, "child"),
                ForeignKey("child", Events, "id"),
                ForeignKey("loop_a", Events, "loop_b"),
                ForeignKey("loop_b", Events, "loop_a"),
            ],
        };

        var sized = SqlColumnRules.Sized(table, _ => null);

        Assert.Equal(5, MaxLengthOf(sized, "child"));
        Assert.Equal(5, MaxLengthOf(sized, "grandchild"));
        // Columns that only refer to each other have nothing to take a size from.
        Assert.Equal(SqlColumnRules.MaxIndexedLength, MaxLengthOf(sized, "loop_a"));
        Assert.Equal(SqlColumnRules.MaxIndexedLength, MaxLengthOf(sized, "loop_b"));
    }

    // Where an identity column starts and how it goes on

    private static SqlColumn Counting(SqlDataKind kind, long? seed, long? increment) => new()
    {
        Name = new("event_id"),
        DataKind = kind,
        IsIdentity = true,
        IdentitySeed = seed,
        IdentityIncrement = increment,
    };

    [Theory]
    [InlineData(SqlDataKind.Int16, -32768L, 32767L)]
    [InlineData(SqlDataKind.Int16, 32767L, -32768L)]
    [InlineData(SqlDataKind.Int32, 1000L, 5L)]
    [InlineData(SqlDataKind.Int32, 0L, 1L)]
    [InlineData(SqlDataKind.Int64, long.MinValue, long.MaxValue)]
    [InlineData(SqlDataKind.Int64, 10L, -3L)]
    public void IdentityColumnCanStartAndGoOnByAnyNumberItsKindHolds(SqlDataKind kind, long seed, long increment)
    {
        SqlColumnRules.Check(Table(Counting(kind, seed, increment)));
    }

    [Fact]
    public void SeedAndIncrementCanEachBeLeftOut()
    {
        SqlColumnRules.Check(Table(Counting(SqlDataKind.Int32, 1000, null)));
        SqlColumnRules.Check(Table(Counting(SqlDataKind.Int32, null, 10)));

        Assert.Equal(1, SqlColumnRules.DefaultIdentitySeed);
        Assert.Equal(1, SqlColumnRules.DefaultIdentityIncrement);
    }

    [Theory]
    [InlineData(SqlDataKind.Int16, 32768L)]
    [InlineData(SqlDataKind.Int16, -32769L)]
    [InlineData(SqlDataKind.Int32, 2147483648L)]
    [InlineData(SqlDataKind.Int32, long.MinValue)]
    public void SeedTheKindCannotHoldIsRejected(SqlDataKind kind, long seed)
    {
        var error = Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(Counting(kind, seed, null))));

        Assert.Contains("identity seed", error.Message);
    }

    [Theory]
    [InlineData(SqlDataKind.Int16, 0L)]
    [InlineData(SqlDataKind.Int64, 0L)]
    [InlineData(SqlDataKind.Int16, 40000L)]
    [InlineData(SqlDataKind.Int16, -32769L)]
    [InlineData(SqlDataKind.Int32, -2147483649L)]
    public void IncrementThatIsZeroOrThatTheKindCannotHoldIsRejected(SqlDataKind kind, long increment)
    {
        var error = Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(Counting(kind, null, increment))));

        Assert.Contains("identity increment", error.Message);
    }

    [Fact]
    public void SeedOrIncrementOnAColumnThatIsNotAnIdentityColumnIsRejected()
    {
        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(
            new SqlColumn { Name = new("number"), DataKind = SqlDataKind.Int64, IdentitySeed = 1 })));
        Assert.Throws<ArgumentException>(() => SqlColumnRules.Check(Table(
            new SqlColumn { Name = new("number"), DataKind = SqlDataKind.Int64, IdentityIncrement = 1 })));
    }

    [Theory]
    [InlineData(SqlDataKind.Int16, short.MinValue, short.MaxValue)]
    [InlineData(SqlDataKind.Int32, int.MinValue, int.MaxValue)]
    [InlineData(SqlDataKind.Int64, long.MinValue, long.MaxValue)]
    public void WholeNumberKindsHaveTheRangeOfTheirNetType(SqlDataKind kind, long min, long max)
    {
        Assert.True(SqlColumnRules.HoldsWholeNumbers(kind));
        Assert.Equal((min, max), SqlColumnRules.WholeNumberRange(kind));
    }

    [Fact]
    public void KindsThatDoNotHoldWholeNumbersHaveNoRange()
    {
        Assert.False(SqlColumnRules.HoldsWholeNumbers(SqlDataKind.Decimal));
        Assert.Throws<ArgumentException>(() => SqlColumnRules.WholeNumberRange(SqlDataKind.Decimal));
    }

    [Fact]
    public void KindAndSizeAreWrittenAsOne()
    {
        Assert.Equal("String(20)", SqlColumnRules.KindAndSize(Text("code", 20)));
        Assert.Equal("String", SqlColumnRules.KindAndSize(Text("notes")));
        Assert.Equal("Decimal(10, 2)", SqlColumnRules.KindAndSize(
            new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 10, Scale = 2 }));
        // A decimal column with no precision and scale is created with these.
        Assert.Equal("Decimal(38, 10)", SqlColumnRules.KindAndSize(
            new SqlColumn { Name = new("rate"), DataKind = SqlDataKind.Decimal }));
        Assert.Equal("Int64", SqlColumnRules.KindAndSize(Identity("event_id")));
    }

    // Comments

    private static SqlColumn Commented(string? comment) =>
        new() { Name = new("code"), DataKind = SqlDataKind.String, Comment = comment };

    [Fact]
    public void CommentOfAnyTextUpToTheLongestIsAccepted()
    {
        SqlColumnRules.CheckColumn(Events, Commented(null));
        SqlColumnRules.CheckColumn(Events, Commented("It's \"the\" code; -- not SQL\nsecond line"));
        SqlColumnRules.CheckColumn(Events, Commented(new string('x', SqlColumnRules.MaxCommentLength)));
    }

    [Fact]
    public void CommentThatSaysNothingIsTooLongOrHoldsANullCharacterIsRejectedInPlainWords()
    {
        var blank = Assert.Throws<ArgumentException>(() => SqlColumnRules.CheckColumn(Events, Commented("  ")));
        var empty = Assert.Throws<ArgumentException>(() => SqlColumnRules.CheckColumn(Events, Commented("")));
        var tooLong = Assert.Throws<ArgumentException>(
            () => SqlColumnRules.CheckColumn(Events, Commented(new string('x', SqlColumnRules.MaxCommentLength + 1))));
        var nul = Assert.Throws<ArgumentException>(() => SqlColumnRules.CheckColumn(Events, Commented("a\0b")));

        Assert.Equal("Column 'code' of warehouse.events has a comment that says nothing. Leave it out instead.", blank.Message);
        Assert.Equal(blank.Message, empty.Message);
        Assert.Equal(
            "Column 'code' of warehouse.events has a comment of 2001 characters. It can have at most 2000.",
            tooLong.Message);
        Assert.Equal(
            "Column 'code' of warehouse.events has a comment that holds a null character, which cannot be kept.",
            nul.Message);
    }

    [Fact]
    public void ACopyOfAColumnWithAnotherLengthKeepsItsComment()
    {
        var sized = SqlColumnRules.Sized(
            new SqlTable { Name = Events, Columns = [Commented("The code")], KeyColumns = [new("code")] },
            _ => null);

        Assert.Equal((SqlColumnRules.MaxIndexedLength, "The code"), (sized[0].MaxLength, sized[0].Comment));
    }
}
