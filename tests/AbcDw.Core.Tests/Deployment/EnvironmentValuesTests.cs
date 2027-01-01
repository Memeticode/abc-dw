using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>How SQL names an environment variable, and what the tag gives way to.</summary>
public sealed class EnvironmentValuesTests
{
    /// <summary>A dialect that writes a value so that what was asked of it shows.</summary>
    private sealed class MarkingDialect : ISqlDialect
    {
        public string Quote(string identifier) => $"\"{identifier}\"";

        public string Quote(SqlObjectName name) => $"{Quote(name.Schema)}.{Quote(name.Name)}";

        public string Quote(SqlColumnName name) => Quote(name.Name);

        public string ReadAs(SqlColumn column, SqlColumnReading? reading = null) => Quote(column.Name);

        public string Literal(object value) =>
            $"<{value.GetType().Name}:{(value is DateOnly date ? date.ToString("M/d/yyyy", System.Globalization.CultureInfo.InvariantCulture) : value)}>";

        public string ColumnSql(SqlColumn column, bool isKey, bool isIndexed) => throw new NotSupportedException();

        public string LoadSql(SqlObjectName from, SqlTable into) => throw new NotSupportedException();

        public string UpsertSql(SqlObjectName from, SqlTable into) => throw new NotSupportedException();

        public bool IsSystemSchema(string schema) => false;

        public bool IsSameObject(SqlObjectName one, SqlObjectName other) => one == other;

        public bool RunsAsRoles => false;

        public string CurrentTimestamp => throw new NotSupportedException();

        public string ContextUser => throw new NotSupportedException();

        public string ContextComment => throw new NotSupportedException();
    }

    private static EnvironmentVariable Variable(string name, EnvironmentVariableKind kind, string value) =>
        new() { Name = name, Kind = kind, Value = value };

    private static readonly EnvironmentValues Values = new(
        [
            Variable("retention_days", EnvironmentVariableKind.Integer, "365"),
            Variable("landing", EnvironmentVariableKind.Text, "finance/landing"),
            Variable("since", EnvironmentVariableKind.Date, "2026-07-01"),
            Variable("strict", EnvironmentVariableKind.Boolean, "true"),
            Variable("rate", EnvironmentVariableKind.Decimal, "0.21"),
        ],
        new MarkingDialect());

    [Fact]
    public void TagGivesWayToTheValueAsTheEngineWritesAValueOfItsKindWhereverItStands()
    {
        var sql =
            "SELECT {env:landing} AS place, {env:rate}\nFROM orders -- kept for {env:retention_days} days\n" +
            "WHERE at >= {env:since} AND {env:strict} AND days < {env:retention_days}";

        Assert.Equal(
            "SELECT <String:finance/landing> AS place, <Decimal:0.21>\nFROM orders -- kept for <Int64:365> days\n" +
            "WHERE at >= <DateOnly:7/1/2026> AND <Boolean:True> AND days < <Int64:365>",
            Values.Apply(sql));
    }

    [Fact]
    public void SqlWithoutATagIsLeftAsItIsAlsoWhereItHasBraces()
    {
        const string Sql = "SELECT '{\"env\": 1}' AS document, '{environment}' AS word, '{incremental}' AS other";

        Assert.Equal(Sql, Values.Apply(Sql));
        Assert.Equal(Sql, EnvironmentValues.None.Apply(Sql));
        Assert.Empty(EnvironmentValues.NamesIn(Sql));
        Assert.False(EnvironmentValues.AreNamedIn(Sql));
        Assert.False(EnvironmentValues.AreNamedIn(null));
    }

    [Fact]
    public void NamesOfTheVariablesAreReadOnceEachInTheOrderTheyFirstStand()
    {
        const string Sql = "SELECT {env:rate}, {env:landing} FROM orders WHERE rate > {env:rate}";

        Assert.Equal(["rate", "landing"], EnvironmentValues.NamesIn(Sql));
        Assert.True(EnvironmentValues.AreNamedIn(Sql));
    }

    [Theory]
    [InlineData("{ENV:rate}")]
    [InlineData("{env.rate}")]
    [InlineData("{env:Rate}")]
    [InlineData("{env: rate}")]
    [InlineData("{env}")]
    [InlineData("{ env:rate }")]
    [InlineData("{env:2nd}")]
    public void WhatWasMeantToBeATagAndIsNotWrittenAsOneIsRefused(string tag)
    {
        var read = Assert.Throws<ArgumentException>(() => EnvironmentValues.NamesIn($"SELECT {tag}"));
        var applied = Assert.Throws<ArgumentException>(() => Values.Apply($"SELECT {tag}"));

        Assert.StartsWith($"'{tag}' is not a tag that can be read. A tag is written {{env:name}}", read.Message);
        Assert.Equal(read.Message, applied.Message);
    }

    [Fact]
    public void PathTakesTheValueAsPlainTextAndNotAsAnEngineWritesIt()
    {
        Assert.Equal("exports/finance/landing/365", Values.ApplyAsText("exports/{env:landing}/{env:retention_days}", "directory"));
        Assert.Equal("orders_2026-07-01/true/0.21", Values.ApplyAsText("orders_{env:since}/{env:strict}/{env:rate}", "directory"));
        Assert.Equal("exports/2026", Values.ApplyAsText("exports/2026", "directory"));

        var refusal = Assert.Throws<ArgumentException>(() => Values.ApplyAsText("exports/{env:stage}", "directory"));
        Assert.Equal(
            "The directory names the environment variable 'stage', and there is no variable of that name. Variables are " +
            "set under Environment on the Administration page.",
            refusal.Message);
        Assert.Throws<ArgumentException>(() => Values.ApplyAsText("exports/{env stage}", "directory"));
        Assert.Equal("exports/v/v", EnvironmentValues.InPlaceOfTags("exports/{env:landing}/{env stage}", "v"));
    }

    [Fact]
    public void TagThatNamesNoVariableIsRefusedWithTheName()
    {
        var refusal = Assert.Throws<ArgumentException>(() => Values.Apply("SELECT {env:missing}"));
        var none = Assert.Throws<ArgumentException>(() => EnvironmentValues.None.Apply("SELECT {env:rate}"));

        Assert.Equal(
            "The SQL names the environment variable 'missing', and there is no variable of that name. Variables are set " +
            "under Environment on the Administration page.",
            refusal.Message);
        Assert.Contains("'rate'", none.Message);
    }
}
