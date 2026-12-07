using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>What a PostgreSQL controller says about where it connects. No database is needed for this.</summary>
public sealed class PostgresConnectionSettingsTests
{
    [Theory]
    [InlineData(
        "Host=db.example.com;Port=6543;Database=abcdw_data;Username=abcdw;Password=not-for-showing",
        "db.example.com:6543", "abcdw_data", "abcdw")]
    // The port PostgreSQL listens on unless told otherwise.
    [InlineData("Host=localhost;Database=abcdw_data;Username=abcdw", "localhost:5432", "abcdw_data", "abcdw")]
    // PostgreSQL connects to the database named after the user when none is named.
    [InlineData("Host=localhost;Username=abcdw", "localhost:5432", "abcdw", "abcdw")]
    // A list of servers carries its own ports, and a folder of sockets has none.
    [InlineData("Host=one:5432,two:5433;Database=d;Username=u", "one:5432,two:5433", "d", "u")]
    [InlineData("Host=/var/run/postgresql;Database=d;Username=u", "/var/run/postgresql", "d", "u")]
    public async Task ConnectionSaysWhereTheSettingsPoint(
        string connectionString, string server, string database, string user)
    {
        await using var controller = new PostgresSqlDbController(connectionString);

        Assert.Equal(new SqlConnectionInfo(server, database, user), controller.Connection);
        Assert.Equal("PostgreSQL", controller.EngineName);
    }

    [Fact]
    public async Task ConnectionSaysNothingOfTheDatabaseAndLoginTheSettingsLeaveOut()
    {
        await using var controller = new PostgresSqlDbController("Host=localhost;Password=not-for-showing");

        Assert.Equal(new SqlConnectionInfo("localhost:5432", null, null), controller.Connection);
    }

    [Fact]
    public void SettingsThatNameNoHostAreRefused()
    {
        Assert.ThrowsAny<ArgumentException>(() => new PostgresSqlDbController("Database=abcdw_data;Username=abcdw"));
    }

    [Fact]
    public async Task ConnectionNeverHoldsThePassword()
    {
        await using var controller = new PostgresSqlDbController(
            "Host=localhost;Database=abcdw_data;Username=abcdw;Password=not-for-showing");

        Assert.DoesNotContain("not-for-showing", controller.Connection.ToString());
    }
}
