using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Reference;

public sealed class ReferenceDataTests
{
    private static ReferenceData Countries(
        string id = "countries", string[]? columns = null, string[]? keyColumns = null) => new()
    {
        Id = id,
        Columns = (columns ?? ["code", "label"])
            .Select(name => new SqlColumn { Name = new(name), DataKind = SqlDataKind.String })
            .ToArray(),
        KeyColumns = (keyColumns ?? ["code"]).Select(name => new SqlColumnName(name)).ToArray(),
    };

    [Theory]
    [InlineData(" \n ", "says nothing. Leave it out instead.")]
    [InlineData("with a \0 in it", "holds a null character, which cannot be kept.")]
    public void AReferenceCannotBeCreatedWithADescriptionThatSaysNothingOrCannotBeKept(string description, string said)
    {
        var countries = new ReferenceData
        {
            Id = "countries",
            Description = description,
            Columns = [new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String }],
            KeyColumns = [new("code")],
        };

        var refusal = Assert.Throws<ArgumentException>(countries.Check);

        Assert.Equal($"The description of reference 'countries' {said}", refusal.Message);
    }

    [Fact]
    public void ADescriptionIsAtMostAsLongAsTheCommentOfATableCanBe()
    {
        DescriptionRules.Check("reference 'countries'", null);
        DescriptionRules.Check("reference 'countries'", new string('x', DescriptionRules.MaxLength));

        var refusal = Assert.Throws<ArgumentException>(
            () => DescriptionRules.Check("reference 'countries'", new string('x', DescriptionRules.MaxLength + 1)));

        Assert.Equal(2000, DescriptionRules.MaxLength);
        Assert.Equal(SqlColumnRules.MaxCommentLength, DescriptionRules.MaxLength);
        Assert.Equal("The description of reference 'countries' has 2001 characters. The most allowed is 2000.", refusal.Message);
    }

    [Fact]
    public void AReferenceCanListWhatItIsToBeCreatedWith()
    {
        var cities = new ReferenceData
        {
            Id = "cities",
            Columns =
            [
                new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String, MaxLength = 80 },
                new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String, MaxLength = 2 },
                new SqlColumn { Name = new("people"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("name")],

            // The names say nothing: each is named when the reference is created.
            Indexes = [new SqlIndex { Name = "", KeyColumns = [new SqlSort(new("country"))], IsUnique = true }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "",
                    Columns = [new("country")],
                    ReferencedTable = ReferenceData.TableOf("countries"),
                    ReferencedColumns = [],
                },
            ],
            Checks =
            [
                new ReferenceDataCheck(
                    new SqlCheck("", [], ""),
                    new SqlCheckCondition
                    {
                        Kind = SqlCheckKind.Compare,
                        Column = new("people"),
                        Comparison = SqlComparison.GreaterThanOrEqual,
                        Values = ["0"],
                    }),
            ],
        };

        cities.Check();
    }

    [Fact]
    public void AnIndexAReferenceIsCreatedWithKeepsNoColumnsBeyondItsOrder()
    {
        var countries = new ReferenceData
        {
            Id = "countries",
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 2 },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 80 },
            ],
            KeyColumns = [new("code")],
            Indexes =
            [
                new SqlIndex { Name = "", KeyColumns = [new SqlSort(new("label"))], IncludedColumns = [new("code")] },
            ],
        };

        var refusal = Assert.Throws<ArgumentException>(countries.Check);

        Assert.Equal(
            "Reference 'countries' cannot be created with an index that keeps columns beyond the ones it is ordered " +
            "by (code). An index of a reference is what it is ordered by and whether it is unique.",
            refusal.Message);
    }

    [Fact]
    public void ACheckAReferenceIsCreatedWithIsGivenByItsCondition()
    {
        var products = new ReferenceData
        {
            Id = "products",
            Columns = [new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal }],
            KeyColumns = [new("price")],
            Checks = [new ReferenceDataCheck(new SqlCheck("ck_price", [new("price")], "price >= 0"), null)],
        };

        var refusal = Assert.Throws<ArgumentException>(products.Check);

        Assert.Equal(
            "Reference 'products' cannot be created with a check that is given as SQL. A check is given by its " +
            "condition: the column it is about and what it asks of the column.",
            refusal.Message);
    }

    [Theory]
    [InlineData("Index", "unique, ordered by code", "Index: unique, ordered by code")]
    [InlineData("Check", "status is one of 'a\nb', 'c'", "Check: status is one of 'a b', 'c'")]
    [InlineData("Check", "note is 'two\r\nlines'", "Check: note is 'two lines'")]
    public void WhatAReferenceWasCreatedWithIsOneLineForEach(string kind, string words, string line)
    {
        Assert.Equal(line, ReferenceDataChange.CreatedWith(kind, words));
    }

    [Theory]
    [InlineData(SqlDataKind.Int32, null, null)]
    [InlineData(SqlDataKind.Date, null, null)]
    [InlineData(SqlDataKind.Uuid, null, null)]
    [InlineData(SqlDataKind.String, 1, null)]
    [InlineData(SqlDataKind.String, 450, null)]
    [InlineData(SqlDataKind.String, 451, "it holds up to 451 characters, and a column an index is ordered by can hold at most 450.")]
    [InlineData(SqlDataKind.String, null, "it holds text of any length. Give the column a max length of at most 450 first.")]
    [InlineData(SqlDataKind.JSON, null, "it holds JSON values, which have no order.")]
    [InlineData(SqlDataKind.Binary, null, "it holds binary values, which can be of any length.")]
    public void AColumnSaysWhyAnIndexCannotBeOrderedByIt(SqlDataKind kind, int? maxLength, string? reason)
    {
        var column = new SqlColumn { Name = new("value"), DataKind = kind, MaxLength = maxLength };

        Assert.Equal(reason, ReferenceDataController.WhyNotIndexed(column));
    }

    [Theory]
    [InlineData(
        "warehouse", SqlForeignKeyAction.NoAction,
        "Reference 'cities' cannot be created with a foreign key to table warehouse.countries, which is not the " +
        "table of a reference. A foreign key refers to the key of another reference.")]
    [InlineData(
        "reference", SqlForeignKeyAction.Cascade,
        "Reference 'cities' cannot be created with a foreign key that removes its rows along with the row they " +
        "refer to. A foreign key of a reference keeps a row that others refer to from being removed.")]
    public void AForeignKeyAReferenceIsCreatedWithIsOneAReferenceCanHave(
        string schema, SqlForeignKeyAction onDelete, string message)
    {
        var cities = new ReferenceData
        {
            Id = "cities",
            Columns =
            [
                new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("name")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_country",
                    Columns = [new("country")],
                    ReferencedTable = new SqlObjectName(schema, "countries"),
                    ReferencedColumns = [new("code")],
                    OnDelete = onDelete,
                },
            ],
        };

        var refusal = Assert.Throws<ArgumentException>(cities.Check);

        Assert.Equal(message, refusal.Message);
    }

    [Fact]
    public void AForeignKeyToTheAuditTableOfAReferenceIsNotOneToAReference()
    {
        var cities = new ReferenceData
        {
            Id = "cities",
            Columns = [new SqlColumn { Name = new("name"), DataKind = SqlDataKind.String }],
            KeyColumns = [new("name")],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "",
                    Columns = [new("name")],
                    ReferencedTable = ReferenceData.AuditTableOf("countries"),
                    ReferencedColumns = [],
                },
            ],
        };

        var refusal = Assert.Throws<ArgumentException>(cities.Check);

        Assert.Contains("to table reference.countries__audit, which is not the table of a reference", refusal.Message);
    }

    [Theory]
    [InlineData(SqlDataKind.Int32, null, SqlDataKind.Int32, null, null)]
    [InlineData(SqlDataKind.Uuid, null, SqlDataKind.Uuid, null, null)]
    [InlineData(SqlDataKind.String, 10, SqlDataKind.String, 10, null)]
    [InlineData(SqlDataKind.String, null, SqlDataKind.String, null, null)]
    [InlineData(
        SqlDataKind.Int32, null, SqlDataKind.Int64, null,
        "it holds Int32 values and 'code' holds Int64 values. Both must hold the same kind of value.")]
    [InlineData(
        SqlDataKind.String, null, SqlDataKind.String, 10,
        "it holds text of any length and 'code' holds at most 10 characters. Give the column a max length of 10 first.")]
    [InlineData(
        SqlDataKind.String, 20, SqlDataKind.String, 10,
        "it holds at most 20 characters and 'code' holds at most 10. Both must hold text of the same length.")]
    [InlineData(
        SqlDataKind.String, 450, SqlDataKind.String, null,
        "it holds at most 450 characters and 'code' holds text of any length. Both must hold text of the same length.")]
    [InlineData(SqlDataKind.Binary, null, SqlDataKind.Binary, null, "it holds binary values, which can be of any length.")]
    [InlineData(SqlDataKind.JSON, null, SqlDataKind.JSON, null, "it holds JSON values, which cannot be compared.")]
    public void AColumnSaysWhyItCannotReferToAKeyColumn(
        SqlDataKind kind, int? maxLength, SqlDataKind keyKind, int? keyMaxLength, string? reason)
    {
        // Whether either allows null makes no difference.
        var column = new SqlColumn { Name = new("country"), DataKind = kind, MaxLength = maxLength };
        var keyColumn = new SqlColumn { Name = new("code"), DataKind = keyKind, MaxLength = keyMaxLength, IsNullable = false };

        Assert.Equal(reason, ReferenceDataController.WhyNotReferring(column, keyColumn));
    }

    [Fact]
    public void ADecimalColumnRefersToOneOfTheSamePrecisionAndScaleWhichAreTheUsualOnesWhenNoneAreSaid()
    {
        SqlColumn Amount(int? precision, int? scale) =>
            new() { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale };

        Assert.Null(ReferenceDataController.WhyNotReferring(Amount(10, 2), Amount(10, 2)));
        Assert.Null(ReferenceDataController.WhyNotReferring(
            Amount(null, null), Amount(SqlColumnRules.DefaultPrecision, SqlColumnRules.DefaultScale)));
        Assert.Equal(
            "it holds numbers with 10 digits, 2 of them after the decimal point, and 'amount' holds numbers with " +
            "12 digits, 2 of them after the decimal point. Both must have the same precision and scale.",
            ReferenceDataController.WhyNotReferring(Amount(10, 2), Amount(12, 2)));
    }

    [Fact]
    public void NamesAreMadeFromTheId()
    {
        var countries = Countries();

        countries.Check();

        Assert.Equal(new SqlObjectName("reference", "countries"), countries.Table);
        Assert.Equal(new SqlObjectName("reference", "countries__audit"), countries.AuditTable);
        Assert.Equal(countries.Table, ReferenceData.TableOf("countries"));
        Assert.Equal(countries.AuditTable, ReferenceData.AuditTableOf("countries"));
    }

    [Fact]
    public void ATableIsTheTableOfAReferenceOnlyInTheReferenceSchemaAndNotAsAnAuditTable()
    {
        Assert.Equal("countries", ReferenceData.ReferenceOf(ReferenceData.TableOf("countries")));
        Assert.Null(ReferenceData.ReferenceOf(ReferenceData.AuditTableOf("countries")));
        Assert.Null(ReferenceData.ReferenceOf(new SqlObjectName("warehouse", "countries")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("countries__audit")]
    [InlineData("a__b")]
    [InlineData("a_reference_id_that_is_one_character_long")]
    [InlineData("countries\n")]
    [InlineData("Countries")]
    [InlineData("ref_Currency_fk")]
    [InlineData("COUNTRIES")]
    public void InvalidIdIsRejected(string id)
    {
        Assert.Throws<ArgumentException>(() => Countries(id).Check());
        Assert.Throws<ArgumentException>(() => ReferenceData.CheckId(id));
    }

    [Fact]
    public void AnIdWithACapitalIsRefusedInWordsThatSayWhatItCanHold()
    {
        var refused = Assert.Throws<ArgumentException>(() => ReferenceData.CheckId("ref_Currency"));

        Assert.Equal(
            "The reference ID 'ref_Currency' must be 1 to 40 characters, start with a lower-case letter or " +
            "underscore, and contain only lower-case ASCII letters, digits, and underscores.",
            refused.Message);
    }

    [Theory]
    [InlineData("countries")]
    [InlineData("_countries")]
    [InlineData("ref_currency_fk")]
    [InlineData("iso_3166_1")]
    public void AnIdOfLowerCaseLettersDigitsAndSingleUnderscoresIsAccepted(string id)
    {
        ReferenceData.CheckId(id);
        Countries(id).Check();
    }

    [Fact]
    public void LongestIdIsAccepted()
    {
        var id = new string('a', ReferenceData.MaxIdLength);

        Countries(id).Check();
    }

    [Fact]
    public void ReferenceNeedsColumnsAndAKeyMadeOfThem()
    {
        Assert.Throws<ArgumentException>(() => Countries(columns: [], keyColumns: []).Check());
        Assert.Throws<ArgumentException>(() => Countries(keyColumns: []).Check());
        Assert.Throws<ArgumentException>(() => Countries(keyColumns: ["missing"]).Check());
        Assert.Throws<ArgumentException>(() => Countries(keyColumns: ["code", "code"]).Check());
        Assert.Throws<ArgumentException>(() => Countries(columns: ["code", "label", "label"]).Check());
    }

    [Theory]
    [InlineData("__audit_event")]
    [InlineData("__audit_anything")]
    [InlineData("__AUDIT_event_at")]
    public void ColumnNameKeptForTheAuditTableIsRejected(string column)
    {
        Assert.Throws<ArgumentException>(() => Countries(columns: ["code", column]).Check());
    }

    [Fact]
    public void ColumnNameThatOnlyLooksLikeAnAuditNameIsAccepted()
    {
        Countries(columns: ["code", "audit_event", "_audit_event"]).Check();
    }

    // Identity columns and sizes

    private static ReferenceData With(params SqlColumn[] columns) => new()
    {
        Id = "countries",
        Columns = columns,
        KeyColumns = [columns[0].Name],
    };

    [Fact]
    public void KeyCanBeAnIdentityColumnAndColumnsCanHaveSizes()
    {
        With(
            new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsIdentity = true },
            new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 3 },
            new SqlColumn { Name = new("rate"), DataKind = SqlDataKind.Decimal, Precision = 6, Scale = 2 }).Check();
    }

    [Fact]
    public void ColumnThatBreaksARuleOfTheTableIsRejected()
    {
        var id = new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsIdentity = true };

        // An identity column of text, a second identity column, sizes that do not suit the
        // kind of value, and a text key too long to index.
        Assert.Throws<ArgumentException>(
            () => With(new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsIdentity = true }).Check());
        Assert.Throws<ArgumentException>(
            () => With(id, new SqlColumn { Name = new("other"), DataKind = SqlDataKind.Int32, IsIdentity = true }).Check());
        Assert.Throws<ArgumentException>(
            () => With(id, new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32, MaxLength = 10 }).Check());
        Assert.Throws<ArgumentException>(
            () => With(id, new SqlColumn { Name = new("rate"), DataKind = SqlDataKind.Decimal, Precision = 6 }).Check());
        Assert.Throws<ArgumentException>(
            () => With(new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 451 }).Check());
    }

    [Theory]
    [InlineData(SqlDataKind.Geography)]
    [InlineData(SqlDataKind.Geometry)]
    public void AReferenceDoesNotHoldShapesYet(SqlDataKind kind)
    {
        var places = new ReferenceData
        {
            Id = "places",
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 10 },
                new SqlColumn { Name = new("place"), DataKind = kind },
            ],
            KeyColumns = [new("code")],
        };

        var refusal = Assert.Throws<ArgumentException>(places.Check);

        Assert.Equal(
            $"Column 'place' of reference 'places' cannot hold {kind} values. A reference does not hold shapes yet.",
            refusal.Message);
    }
}
