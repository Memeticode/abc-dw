using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// What the controller connects to, and the server's version.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>What SQL Server puts in front of its version, which is the engine's name and so is left out.</summary>
    private const string ProductPrefix = "Microsoft SQL Server ";

    public override SqlConnectionInfo Connection { get; }

    /// <summary>The parts of the settings that say which database it is. The password is not one of them.</summary>
    private static SqlConnectionInfo Describe(SqlConnectionStringBuilder settings) => new(
        Text(settings.DataSource),
        Text(settings.InitialCatalog),
        // With integrated security the server recognizes the account the application runs under.
        settings.IntegratedSecurity ? null : Text(settings.UserID));

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // A member of sysadmin is held to no rule of the server, as a superuser is elsewhere.
    protected override async Task<SqlLogin> GetLoginAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT SUSER_SNAME(), CAST(COALESCE(IS_SRVROLEMEMBER('sysadmin'), 0) AS bit)",
            reader => new SqlLogin(reader.GetString(0), reader.GetBoolean(1)),
            cancellationToken))[0];

    // The first line of @@VERSION, for example "2025 (RTM-CU11) (KB5129223) - 17.0.5065.9 (X64)".
    protected override async Task<string> GetServerVersionAsync(CancellationToken cancellationToken)
    {
        var version = (await ReadAsync("SELECT @@VERSION", reader => reader.GetString(0), cancellationToken))[0];
        var firstLine = version.Split('\n', 2)[0].Trim();
        return firstLine.StartsWith(ProductPrefix, StringComparison.Ordinal)
            ? firstLine[ProductPrefix.Length..]
            : firstLine;
    }
}
