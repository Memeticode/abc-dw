using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Tables;

public sealed class SqlColumnChangeRulesTests
{
    private static readonly SqlObjectName Products = new("warehouse", "products");
    private static readonly SqlObjectName Suppliers = new("warehouse", "suppliers");
    private static readonly SqlObjectName Orders = new("warehouse", "orders");
    private static readonly SqlObjectName View = new("transform", "v_products");

    /// <summary>
    /// A products table as it reads back from a database: keyed on <c>sku</c>, with an index
    /// on <c>label</c> that includes <c>shelf</c>, and a foreign key from <c>supplier</c>.
    /// </summary>
    private static readonly SqlTable Table = new()
    {
        Name = Products,
        Columns =
        [
            new SqlColumn { Name = new("sku"), DataKind = SqlDataKind.String, MaxLength = 8, IsNullable = false },
            new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 40 },
            new SqlColumn { Name = new("shelf"), DataKind = SqlDataKind.Int32 },
            new SqlColumn { Name = new("supplier"), DataKind = SqlDataKind.String, MaxLength = 6 },
            new SqlColumn { Name = new("notes"), DataKind = SqlDataKind.String },
            new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal, Precision = 8, Scale = 2 },
            new SqlColumn { Name = new("rate"), DataKind = SqlDataKind.Decimal, Precision = 38, Scale = 10 },
            new SqlColumn { Name = new("stock"), DataKind = SqlDataKind.Int32, IsNullable = false },
            new SqlColumn { Name = new("listed_on"), DataKind = SqlDataKind.Date },
            new SqlColumn { Name = new("weight"), DataKind = SqlDataKind.Float32 },
            new SqlColumn
            {
                Name = new("serial"),
                DataKind = SqlDataKind.Int64,
                IsNullable = false,
                IsIdentity = true,
                IdentitySeed = 100,
                IdentityIncrement = 5,
            },
        ],
        KeyColumns = [new("sku")],
        Indexes =
        [
            new SqlIndex { Name = "ix_label", KeyColumns = [new SqlSort(new("label"))], IncludedColumns = [new("shelf")] },
        ],
        ForeignKeys =
        [
            new SqlForeignKey
            {
                Name = "fk_supplier",
                Columns = [new("supplier")],
                ReferencedTable = Suppliers,
                ReferencedColumns = [new("code")],
            },
        ],
    };

    private static SqlColumn Column(string name) => Table.Columns.Single(column => column.Name.Name == name);

    private static SqlColumn As(
        string name,
        SqlDataKind? kind = null,
        int? maxLength = null,
        (int Precision, int Scale)? digits = null,
        bool? allowsNull = null,
        string? renamedTo = null)
    {
        var current = Column(name);
        return new SqlColumn
        {
            Name = new(renamedTo ?? name),
            DataKind = kind ?? current.DataKind,
            IsNullable = allowsNull ?? current.IsNullable,
            IsIdentity = current.IsIdentity,
            MaxLength = maxLength,
            Precision = digits?.Precision,
            Scale = digits?.Scale,
        };
    }

    /// <summary>The column as it is, for a change that is to say only one thing differently.</summary>
    private static SqlColumn Same(string name, bool? allowsNull = null, string? renamedTo = null)
    {
        var current = Column(name);
        return new SqlColumn
        {
            Name = new(renamedTo ?? name),
            DataKind = current.DataKind,
            IsNullable = allowsNull ?? current.IsNullable,
            IsIdentity = current.IsIdentity,
            MaxLength = current.MaxLength,
            Precision = current.Precision,
            Scale = current.Scale,
        };
    }

    private static void Check(
        string column,
        SqlColumn to,
        IReadOnlyList<SqlForeignKeyReference>? referencing = null,
        IReadOnlyList<SqlObjectName>? readers = null,
        bool clear = false) =>
        SqlColumnChangeRules.Check(
            Table,
            new SqlColumnChange(new(column), to) { ClearConflictingValues = clear },
            referencing ?? [],
            readers ?? []);

    private static InvalidOperationException Refused(
        string column,
        SqlColumn to,
        IReadOnlyList<SqlForeignKeyReference>? referencing = null,
        IReadOnlyList<SqlObjectName>? readers = null) =>
        Assert.Throws<InvalidOperationException>(() => Check(column, to, referencing, readers));

    // Kinds

    [Theory]
    [InlineData(SqlDataKind.Int16, new[] { SqlDataKind.Int32, SqlDataKind.Int64, SqlDataKind.Decimal, SqlDataKind.String })]
    [InlineData(SqlDataKind.Int32, new[] { SqlDataKind.Int16, SqlDataKind.Int64, SqlDataKind.Decimal, SqlDataKind.String })]
    [InlineData(SqlDataKind.Int64, new[] { SqlDataKind.Int16, SqlDataKind.Int32, SqlDataKind.Decimal, SqlDataKind.String })]
    [InlineData(SqlDataKind.Float32, new[] { SqlDataKind.Float64 })]
    [InlineData(SqlDataKind.Date, new[] { SqlDataKind.DateTime })]
    [InlineData(SqlDataKind.String, new SqlDataKind[0])]
    [InlineData(SqlDataKind.Decimal, new SqlDataKind[0])]
    [InlineData(SqlDataKind.Float64, new SqlDataKind[0])]
    [InlineData(SqlDataKind.DateTime, new SqlDataKind[0])]
    [InlineData(SqlDataKind.Boolean, new SqlDataKind[0])]
    [InlineData(SqlDataKind.JSON, new SqlDataKind[0])]
    public void AKindCanBecomeOnlyTheKindsEveryEngineConvertsToTheSameWay(SqlDataKind kind, SqlDataKind[] expected)
    {
        Assert.Equal(expected, SqlColumnChangeRules.KindsFrom(kind));
    }

    [Fact]
    public void ColumnCanBecomeAKindItsKindCanBecome()
    {
        Check("stock", As("stock", SqlDataKind.Int64));
        Check("stock", As("stock", SqlDataKind.Int16));
        Check("stock", As("stock", SqlDataKind.Decimal, digits: (12, 2)));
        Check("stock", As("stock", SqlDataKind.String, maxLength: 12));
        Check("listed_on", As("listed_on", SqlDataKind.DateTime));
        Check("weight", As("weight", SqlDataKind.Float64));
    }

    [Fact]
    public void ColumnCannotBecomeAnyOtherKindAndTheRefusalSaysWhichItCan()
    {
        var whole = Refused("stock", As("stock", SqlDataKind.Boolean));
        var text = Refused("notes", As("notes", SqlDataKind.Int32));
        var back = Refused("price", As("price", SqlDataKind.Int32));

        Assert.Equal(
            "Column 'stock' of warehouse.products cannot change from Int32 to Boolean. " +
            "A column of Int32 values can become Int16, Int64, Decimal, or String.",
            whole.Message);
        Assert.Equal(
            "Column 'notes' of warehouse.products cannot change from String to Int32. " +
            "A column of String values cannot become another kind.",
            text.Message);
        Assert.Contains("cannot become another kind", back.Message);
    }

    // What changes

    [Fact]
    public void ChangeThatAsksForWhatTheColumnAlreadyIsChangesNeitherKindNorSize()
    {
        Assert.False(SqlColumnChangeRules.ChangesKindOrSize(Column("sku"), Same("sku")));
        Assert.False(SqlColumnChangeRules.ChangesKindOrSize(Column("notes"), Same("notes", renamedTo: "remarks")));
        Assert.False(SqlColumnChangeRules.ChangesKindOrSize(Column("stock"), Same("stock", allowsNull: true)));

        // A decimal column that is not given a precision and scale gets the ones a new column gets.
        Assert.False(SqlColumnChangeRules.ChangesKindOrSize(Column("rate"), As("rate")));
        Assert.False(SqlColumnChangeRules.ChangesKindOrSize(Column("rate"), As("rate", digits: (38, 10))));
    }

    [Fact]
    public void AnotherKindOrSizeIsAChangeOfKindOrSize()
    {
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("sku"), As("sku", maxLength: 12)));
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("sku"), As("sku")));
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("notes"), As("notes", maxLength: 100)));
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("price"), As("price", digits: (10, 2))));
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("price"), As("price", digits: (8, 3))));
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("price"), As("price")));
        Assert.True(SqlColumnChangeRules.ChangesKindOrSize(Column("stock"), As("stock", SqlDataKind.Int64)));
    }

    [Fact]
    public void KeyColumnAndIdentityColumnNeverAllowNullWhateverTheChangeSays()
    {
        Assert.False(SqlColumnChangeRules.AllowsNull(Table, new SqlColumnChange(new("sku"), Same("sku", allowsNull: true))));
        Assert.False(SqlColumnChangeRules.AllowsNull(Table, new SqlColumnChange(new("serial"), Same("serial", allowsNull: true))));
        Assert.True(SqlColumnChangeRules.AllowsNull(Table, new SqlColumnChange(new("stock"), Same("stock", allowsNull: true))));
        Assert.False(SqlColumnChangeRules.AllowsNull(Table, new SqlColumnChange(new("notes"), Same("notes", allowsNull: false))));
    }

    // A plain column

    [Fact]
    public void ColumnThatNothingUsesCanChangeItsNameSizeAndWhetherItAllowsNull()
    {
        Check("notes", Same("notes", renamedTo: "remarks"));
        Check("notes", As("notes", maxLength: 200));
        Check("notes", Same("notes", allowsNull: false));
        Check("stock", Same("stock", allowsNull: true));
        Check("price", As("price", digits: (6, 1)));
        Check("price", As("price"));
        Check("notes", As("notes", maxLength: 20, allowsNull: false, renamedTo: "remarks"));
    }

    [Fact]
    public void ColumnThatTheTableDoesNotHaveCannotBeChanged()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SqlColumnChangeRules.Check(
            Table,
            new SqlColumnChange(new("colour"), new SqlColumn { Name = new("colour"), DataKind = SqlDataKind.String }),
            [],
            []));

        Assert.Contains("colour", error.Message);
    }

    [Fact]
    public void WhatTheColumnBecomesMustBeAColumnThatCouldBeCreated()
    {
        Assert.Throws<ArgumentException>(() => Check("notes", As("notes", maxLength: 4001)));
        Assert.Throws<ArgumentException>(() => Check("price", As("price", digits: (39, 2))));
        Assert.Throws<ArgumentException>(() => Check("stock", As("stock", maxLength: 5)));
    }

    [Fact]
    public void ConflictingValuesCanOnlyBeClearedFromAColumnThatAllowsNull()
    {
        Check("notes", As("notes", maxLength: 20), clear: true);

        Assert.Throws<ArgumentException>(() => Check("notes", As("notes", maxLength: 20, allowsNull: false), clear: true));
        Assert.Throws<ArgumentException>(() => Check("stock", As("stock", SqlDataKind.Int16), clear: true));
    }

    // Identity columns

    [Fact]
    public void IdentityColumnCanOnlyBeRenamed()
    {
        Check("serial", Same("serial", renamedTo: "number"));
        Check("serial", new SqlColumn
        {
            Name = new("serial"),
            DataKind = SqlDataKind.Int64,
            IsIdentity = true,
            IdentitySeed = 100,
            IdentityIncrement = 5,
        });

        var kind = Refused("serial", As("serial", SqlDataKind.Int32));
        Refused("serial", new SqlColumn { Name = new("serial"), DataKind = SqlDataKind.Int64, IsIdentity = true, IdentitySeed = 1 });
        Refused("serial", new SqlColumn { Name = new("serial"), DataKind = SqlDataKind.Int64, IsIdentity = true, IdentityIncrement = 1 });
        Assert.Equal(
            "Column 'serial' of warehouse.products is an identity column, so it can only be renamed. " +
            "Its kind, seed, and increment stay as they are.",
            kind.Message);
    }

    [Fact]
    public void ColumnCannotBecomeOrStopBeingAnIdentityColumn()
    {
        var becomes = Refused("stock", new SqlColumn { Name = new("stock"), DataKind = SqlDataKind.Int32, IsIdentity = true });
        var stops = Refused("serial", new SqlColumn { Name = new("serial"), DataKind = SqlDataKind.Int64 });

        Assert.Contains("cannot become an identity column", becomes.Message);
        Assert.Contains("cannot stop being one", stops.Message);
    }

    // Columns that something uses

    [Fact]
    public void ColumnThatAViewReadsCanOnlyChangeWhetherItAllowsNull()
    {
        SqlObjectName[] readers = [View];

        Check("notes", Same("notes", allowsNull: false), readers: readers);

        var renamed = Refused("notes", Same("notes", renamedTo: "remarks"), readers: readers);
        var resized = Refused("notes", As("notes", maxLength: 200), readers: readers);
        Refused("stock", As("stock", SqlDataKind.Int64), readers: readers);
        Assert.Equal(
            "Column 'notes' of warehouse.products cannot be renamed because view transform.v_products reads it.",
            renamed.Message);
        Assert.Equal(
            "Column 'notes' of warehouse.products cannot change its kind or size because view transform.v_products reads it.",
            resized.Message);
    }

    [Fact]
    public void RefusalNamesEveryViewThatReadsTheColumn()
    {
        var error = Refused(
            "notes", Same("notes", renamedTo: "remarks"), readers: [View, new SqlObjectName("transform", "v_stock")]);

        Assert.EndsWith("because views transform.v_products, transform.v_stock read it.", error.Message);
    }

    [Fact]
    public void ColumnOfAForeignKeyCannotChangeItsKindOrSizeButCanBeRenamedAndStopAllowingNull()
    {
        Check("supplier", Same("supplier", renamedTo: "vendor"));
        Check("supplier", Same("supplier", allowsNull: false));

        var error = Refused("supplier", As("supplier", maxLength: 10));
        Assert.Equal(
            "Column 'supplier' of warehouse.products cannot change its kind or size because it is part of a " +
            "foreign key that refers to warehouse.suppliers.",
            error.Message);
    }

    [Fact]
    public void ColumnThatAForeignKeyRefersToCannotChangeItsKindOrSize()
    {
        SqlForeignKeyReference[] referencing =
        [
            new(Orders, new SqlForeignKey
            {
                Name = "fk_product",
                Columns = [new("product")],
                ReferencedTable = Products,
                ReferencedColumns = [new("sku")],
            }),
        ];

        Check("sku", Same("sku", renamedTo: "code"), referencing);
        Check("notes", As("notes", maxLength: 50), referencing);

        var error = Refused("sku", As("sku", maxLength: 12), referencing);
        Assert.Equal(
            "Column 'sku' of warehouse.products cannot change its kind or size because a foreign key of " +
            "warehouse.orders refers to it.",
            error.Message);
    }

    [Fact]
    public void KeyColumnCanOnlyBeRenamedOrGivenALargerMaxLength()
    {
        Check("sku", Same("sku", renamedTo: "code"));
        Check("sku", As("sku", maxLength: 12));
        Check("sku", As("sku", maxLength: SqlColumnRules.MaxIndexedLength));

        var shorter = Refused("sku", As("sku", maxLength: 4));
        Refused("sku", As("sku"));
        Assert.Equal(
            "Column 'sku' of warehouse.products is part of the table's key, so it can only be renamed or given a larger max length.",
            shorter.Message);

        // A key column never allows null, so saying that it does asks for nothing.
        Check("sku", Same("sku", allowsNull: true));
    }

    [Fact]
    public void IndexedColumnCanOnlyBeRenamedOrGivenALargerMaxLength()
    {
        Check("label", Same("label", renamedTo: "name"));
        Check("label", As("label", maxLength: 80));
        Check("shelf", Same("shelf", renamedTo: "bay"));

        var shorter = Refused("label", As("label", maxLength: 20));
        Refused("label", Same("label", allowsNull: false));
        var included = Refused("shelf", As("shelf", SqlDataKind.Int64));
        Refused("shelf", Same("shelf", allowsNull: false));
        // The index is told by what it is ordered by, also for a column it only carries along.
        Assert.Equal(
            "Column 'label' of warehouse.products is part of the index ordered by label, so it can only be renamed or given a larger max length.",
            shorter.Message);
        Assert.Equal(
            "Column 'shelf' of warehouse.products is part of the index ordered by label, so it can only be renamed.",
            included.Message);
    }

    [Fact]
    public void TextColumnOfAKeyOrAnIndexKeyCannotBeGivenMoreThanCanBeIndexed()
    {
        Assert.Throws<ArgumentException>(() => Check("sku", As("sku", maxLength: SqlColumnRules.MaxIndexedLength + 1)));
        Assert.Throws<ArgumentException>(() => Check("label", As("label", maxLength: 500)));
    }

    // Comments

    [Theory]
    [InlineData("sku")]
    [InlineData("label")]
    [InlineData("supplier")]
    [InlineData("serial")]
    public void CommentCanChangeOnAColumnThatCouldChangeNothingElse(string column)
    {
        var to = Same(column);
        var commented = new SqlColumn
        {
            Name = to.Name,
            DataKind = to.DataKind,
            IsNullable = to.IsNullable,
            IsIdentity = to.IsIdentity,
            MaxLength = to.MaxLength,
            Precision = to.Precision,
            Scale = to.Scale,
            Comment = "What it is for",
        };

        Check(column, commented, readers: [View]);
        Assert.False(SqlColumnChangeRules.ChangesKindOrSize(Column(column), commented));
    }

    [Fact]
    public void ChangeIsDescribedWithTheCommentTheColumnIsToHaveCutShortWhenItIsLong()
    {
        SqlColumn Commented(string comment) => new() { Name = new("label"), DataKind = SqlDataKind.String, Comment = comment };
        string Describe(string comment) => SqlCommandDescriptions.Describe(new AlterTableCommand(Products)
        {
            ChangeColumns = [new SqlColumnChange(new("label"), Commented(comment))],
        });

        Assert.Equal(
            "Alter table warehouse.products: change label to String, with the comment \"What the shelf says\"",
            Describe("What the shelf says"));
        Assert.EndsWith($", with the comment \"{new string('x', 57)}...\"", Describe(new string('x', 61)));

        // A character that takes two is not cut in half.
        Assert.EndsWith($", with the comment \"{new string('x', 56)}...\"", Describe(new string('x', 56) + "😀😀😀"));
    }

    [Fact]
    public void ColumnThatACheckReadsCanOnlyChangeWhetherItAllowsNullAndItsComment()
    {
        var table = new SqlTable
        {
            Name = Products,
            Columns = Table.Columns,
            KeyColumns = Table.KeyColumns,
            Checks = [new SqlCheck("ck_price", [new("price")], "(price >= 0)")],
        };
        void Change(SqlColumn to) => SqlColumnChangeRules.Check(table, new SqlColumnChange(new("price"), to), [], []);
        SqlColumn Price(string name = "price", int precision = 8, bool isNullable = true, string? comment = null) => new()
        {
            Name = new(name), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = 2, IsNullable = isNullable, Comment = comment,
        };

        Change(Price(isNullable: false, comment: "What it costs"));

        var renamed = Assert.Throws<InvalidOperationException>(() => Change(Price("cost")));
        Assert.Equal(
            "Column 'price' of warehouse.products cannot be renamed because the check (price >= 0) reads it. " +
            "Drop the check first.",
            renamed.Message);
        var resized = Assert.Throws<InvalidOperationException>(() => Change(Price(precision: 10)));
        Assert.Contains("cannot change its kind or size because the check (price >= 0) reads it", resized.Message);
    }
}
