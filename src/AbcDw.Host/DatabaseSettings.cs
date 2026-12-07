using AbcDw.Engine.Postgres;
using AbcDw.Engine.SqlServer;

namespace AbcDw.Host;

/// <summary>Connects to the database that the configuration describes.</summary>
/// <remarks>
/// <para>Two settings are needed:</para>
/// <list type="table">
/// <item><term><c>AbcDw:Engine</c></term><description><c>Postgres</c> or <c>SqlServer</c>.</description></item>
/// <item><term><c>ConnectionStrings:AbcDw</c></term><description>The connection string of the deployment's one database, in the engine's own form.</description></item>
/// </list>
/// </remarks>
internal static class DatabaseSettings
{
    public const string EngineSetting = "AbcDw:Engine";

    /// <summary>Creates the controller for the configured engine and database.</summary>
    /// <exception cref="InvalidOperationException">A setting is missing, or the engine is not one of the two.</exception>
    public static ISqlDbController CreateController(IConfiguration configuration)
    {
        var engine = configuration[EngineSetting];
        var connectionString = configuration.GetConnectionString(AbcDwDatabase.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"The connection string '{AbcDwDatabase.ConnectionStringName}' is not set. It is the connection " +
                "string of the deployment's database.");
        }

        return engine?.Trim().ToLowerInvariant() switch
        {
            "postgres" => new PostgresSqlDbController(connectionString),
            "sqlserver" => new SqlServerSqlDbController(connectionString),
            _ => throw new InvalidOperationException(
                $"The setting '{EngineSetting}' is '{engine}'. It must be 'Postgres' or 'SqlServer'."),
        };
    }
}
