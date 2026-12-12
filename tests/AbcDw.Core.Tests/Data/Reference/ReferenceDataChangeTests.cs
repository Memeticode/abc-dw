using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Reference;

public sealed class ReferenceDataChangeTests
{
    private static readonly ReferenceData Products = new()
    {
        Id = "products",
        Columns =
        [
            new SqlColumn { Name = new("sku"), DataKind = SqlDataKind.String, MaxLength = 8, IsNullable = true },
            new SqlColumn { Name = new("serial"), DataKind = SqlDataKind.Int64, IsIdentity = true, IdentitySeed = 100 },
            new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Comment = "Before tax" },
            new SqlColumn { Name = new("colour"), DataKind = SqlDataKind.String, IsNullable = false },
        ],
        KeyColumns = [new("sku")],
    };

    [Fact]
    public void ColumnsOfAnEntryAreAsTheDatabaseHoldsThem()
    {
        var columns = ReferenceDataChangeColumn.AllOf(Products, _ => null);

        // A key column and an identity column never allow null, and a decimal column has its digits.
        Assert.Equal([false, false, true, false], columns.Select(column => column.Column.IsNullable));
        Assert.Equal([0, null, null, null], columns.Select(column => column.KeyPosition));
        Assert.Equal(
            (SqlColumnRules.DefaultPrecision, SqlColumnRules.DefaultScale),
            (columns[2].Column.Precision, columns[2].Column.Scale));
        Assert.Equal("Before tax", columns[2].Column.Comment);

        // An identity column's seed is not kept.
        Assert.True(columns[1].Column.IsIdentity);
        Assert.Null(columns[1].Column.IdentitySeed);
    }

    [Fact]
    public void ColumnAddedToAReferenceThatIsThereAllowsNullWhateverItSays()
    {
        var columns = ReferenceDataChangeColumn.AllOf(
            Products, name => name.Name == "colour" ? null : name, new HashSet<SqlColumnName> { new("colour") });

        Assert.True(columns[3].Column.IsNullable);
        Assert.Null(columns[3].PreviousName);
        Assert.Equal(new SqlColumnName("sku"), columns[0].PreviousName);
    }

    [Fact]
    public void ColumnsAreTheSameWhenEverythingButTheNamesTheyHadBeforeIs()
    {
        var first = ReferenceDataChangeColumn.AllOf(Products, _ => null);
        var again = ReferenceDataChangeColumn.AllOf(Products, name => name);
        var commented = ReferenceDataChangeColumn.AllOf(
            new ReferenceData
            {
                Id = Products.Id,
                Columns =
                [
                    .. Products.Columns.Take(3),
                    new SqlColumn { Name = new("colour"), DataKind = SqlDataKind.String, IsNullable = false, Comment = "Paint" },
                ],
                KeyColumns = Products.KeyColumns,
            },
            name => name);

        Assert.True(ReferenceDataChange.SameColumns(first, again));
        Assert.False(ReferenceDataChange.SameColumns(first, commented));
        Assert.False(ReferenceDataChange.SameColumns(first, first.Take(3).ToArray()));
    }

    [Fact]
    public void ReferenceFromBeforeItsDefinitionWasKeptIsOneEntryWithNoTimeAndNobody()
    {
        var existing = ReferenceDataChange.Unrecorded(Products);

        Assert.Equal((1, ReferenceDataChangeKind.Existing), (existing.Sequence, existing.Kind));
        Assert.Equal((null, null, null, null), (existing.ChangedAt, existing.ChangedBy, existing.Comment, existing.Detail));
        Assert.All(existing.Columns, column => Assert.Null(column.PreviousName));
    }

    [Fact]
    public void IndexesAndForeignKeysAreToldByTheirColumnsAndNeverByTheirNames()
    {
        var index = new SqlIndex
        {
            Name = "products__ix_3",
            KeyColumns = [new SqlSort(new("colour")), new SqlSort(new("price"), Descending: true)],
            IsUnique = true,
        };
        var foreignKey = new SqlForeignKey
        {
            Name = "products__fk_1",
            Columns = [new("maker"), new("country")],
            ReferencedTable = ReferenceData.TableOf("makers"),
            ReferencedColumns = [new("code"), new("country")],
        };
        var elsewhere = new SqlForeignKey
        {
            Name = "fk_other",
            Columns = [new("shelf")],
            ReferencedTable = new SqlObjectName("warehouse", "shelves"),
            ReferencedColumns = [new("id")],
        };

        Assert.Equal("unique, ordered by colour, price descending", ReferenceDataChange.Describe(index));
        Assert.Equal(
            "ordered by colour",
            ReferenceDataChange.Describe(new SqlIndex { Name = "x", KeyColumns = [new SqlSort(new("colour"))] }));
        Assert.Equal("maker, country to reference 'makers' (code, country)", ReferenceDataChange.Describe(foreignKey));
        Assert.Equal("shelf to table warehouse.shelves (id)", ReferenceDataChange.Describe(elsewhere));
    }
}
