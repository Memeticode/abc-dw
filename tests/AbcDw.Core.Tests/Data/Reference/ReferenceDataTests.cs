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

    [Theory]
    [InlineData("")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("countries__audit")]
    [InlineData("a__b")]
    [InlineData("a_reference_id_that_is_one_character_long")]
    [InlineData("countries\n")]
    public void InvalidIdIsRejected(string id)
    {
        Assert.Throws<ArgumentException>(() => Countries(id).Check());
        Assert.Throws<ArgumentException>(() => ReferenceData.CheckId(id));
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
}
