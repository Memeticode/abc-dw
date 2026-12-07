using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>What a SQL Server controller says about where it connects. No database is needed for this.</summary>
public sealed class SqlServerConnectionSettingsTests
{
    [Theory]
    [InlineData(
        "Server=db.example.com,1433;Database=abcdw_data;User Id=abcdw;Password=not-for-showing;TrustServerCertificate=True",
        "db.example.com,1433", "abcdw_data", "abcdw")]
    [InlineData(@"Data Source=tcp:host\instance;Initial Catalog=d;User ID=u;Password=p", @"tcp:host\instance", "d", "u")]
    // SQL Server connects to the login's default database when none is named.
    [InlineData("Server=host;User Id=u;Password=p", "host", null, "u")]
    // With integrated security the server recognizes the account the application runs under.
    [InlineData("Server=host;Database=d;Integrated Security=True", "host", "d", null)]
    [InlineData("Server=host;Database=d;Integrated Security=True;User Id=ignored", "host", "d", null)]
    public void ConnectionSaysWhereTheSettingsPoint(
        string connectionString, string server, string? database, string? user)
    {
        var controller = new SqlServerSqlDbController(connectionString);

        Assert.Equal(new SqlConnectionInfo(server, database, user), controller.Connection);
        Assert.Equal("SQL Server", controller.EngineName);
    }

    [Fact]
    public void ConnectionNeverHoldsThePassword()
    {
        var controller = new SqlServerSqlDbController(
            "Server=localhost;Database=abcdw_data;User Id=abcdw;Password=not-for-showing");

        Assert.DoesNotContain("not-for-showing", controller.Connection.ToString());
    }
}
