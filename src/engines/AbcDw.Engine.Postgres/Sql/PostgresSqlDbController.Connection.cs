using Npgsql;

namespace AbcDw.Engine.Postgres;

// What the controller connects to, and the server's version.
public sealed partial class PostgresSqlDbController
{
    public override SqlConnectionInfo Connection { get; }

    /// <summary>The parts of the settings that say which database it is. The password is not one of them.</summary>
    private static SqlConnectionInfo Describe(NpgsqlConnectionStringBuilder settings)
    {
        // Settings that name no host are refused before this is asked, when the data source is created.
        var host = settings.Host!.Trim();
        var user = Text(settings.Username);
        return new SqlConnectionInfo(
            // A host that is a list of servers, or a folder of sockets, already says all there is to say.
            host.Contains(',') || host.StartsWith('/') ? host : $"{host}:{settings.Port}",
            // PostgreSQL connects to the database named after the user when none is named.
            Text(settings.Database) ?? user,
            user);
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    protected override async Task<SqlLogin> GetLoginAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT current_user::text, rolsuper FROM pg_roles WHERE rolname = current_user",
            reader => new SqlLogin(reader.GetString(0), reader.GetBoolean(1)),
            cancellationToken))[0];

    // For example "17.5 (Debian 17.5-1.pgdg120+1)".
    protected override async Task<string> GetServerVersionAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT current_setting('server_version')", reader => reader.GetString(0), cancellationToken))[0];
}
