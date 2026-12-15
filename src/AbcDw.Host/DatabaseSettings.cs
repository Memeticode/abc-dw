using AbcDw.Engine.Postgres;
using AbcDw.Engine.SqlServer;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace AbcDw.Host;

/// <summary>Connects to the database that the configuration describes.</summary>
/// <remarks>
/// <para>Two settings are needed:</para>
/// <list type="table">
/// <item><term><c>AbcDw:Engine</c></term><description><c>Postgres</c> or <c>SqlServer</c>.</description></item>
/// <item><term><c>ConnectionStrings:AbcDw</c></term><description>The connection string of the deployment's one database, in the engine's own form.</description></item>
/// </list>
/// <para>
/// The connection string need not hold the login's password. <c>AbcDw:Database:PasswordSecret</c>
/// names a secret the deployment is given from outside, a file or a variable as
/// <see cref="ProvidedSecrets"/> describes, and its value is the password: so the password is
/// in no settings file, and is given the way a container platform gives secrets.
/// </para>
/// </remarks>
internal static class DatabaseSettings
{
    public const string EngineSetting = "AbcDw:Engine";

    /// <summary>The name of the setting that names the secret the database's password is had from.</summary>
    public const string PasswordSecretSetting = "AbcDw:Database:PasswordSecret";

    /// <summary>Creates the controller for the configured engine and database.</summary>
    /// <param name="configuration">The host's settings.</param>
    /// <param name="provided">The secrets the deployment is given from outside, one of which can be the password.</param>
    /// <exception cref="InvalidOperationException">
    /// A setting is missing, the engine is not one of the two, or the secret the password is to
    /// be had from was not given.
    /// </exception>
    public static ISqlDbController CreateController(IConfiguration configuration, ProvidedSecrets provided)
    {
        var engine = configuration[EngineSetting];
        var connectionString = configuration.GetConnectionString(AbcDwDatabase.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"The connection string '{AbcDwDatabase.ConnectionStringName}' is not set. It is the connection " +
                "string of the deployment's database.");
        }

        // The secret is one the deployment is given, never one it keeps: those are in the
        // database this password opens.
        SqlSecret? password = null;
        if (configuration[PasswordSecretSetting] is { Length: > 0 } secret)
        {
            password = provided.Find(secret) ?? throw new InvalidOperationException(
                $"The setting '{PasswordSecretSetting}' names the secret '{secret}', which the deployment was not " +
                $"given. It is given as the variable {ProvidedSecrets.VariablePrefix}{secret.ToUpperInvariant()}, or as " +
                $"a file of that name in the folder that '{SecretStoreSettings.DirectorySetting}' names.");
        }

        return engine?.Trim().ToLowerInvariant() switch
        {
            "postgres" => new PostgresSqlDbController(password is null
                ? connectionString
                : new NpgsqlConnectionStringBuilder(connectionString) { Password = password.Reveal() }.ConnectionString),
            "sqlserver" => new SqlServerSqlDbController(password is null
                ? connectionString
                : new SqlConnectionStringBuilder(connectionString) { Password = password.Reveal() }.ConnectionString),
            _ => throw new InvalidOperationException(
                $"The setting '{EngineSetting}' is '{engine}'. It must be 'Postgres' or 'SqlServer'."),
        };
    }
}
