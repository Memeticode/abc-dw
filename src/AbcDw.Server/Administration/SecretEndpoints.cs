using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the deployment's secrets.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/secrets</term><description>Lists the secrets by name, with where each comes from, which connections and sign-in methods sign in with it, and whether it holds the agent's key, and says whether the deployment can keep any. Never a value.</description></item>
/// <item><term>PUT /administration/secrets/{name}</term><description>Keeps a secret under a name, encrypted, in place of the one kept under it, and hands the new value to the connections that sign in with it. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /administration/secrets/{name}</term><description>Stops keeping a secret, which no connection and no sign-in method may still sign in with, and the agent's settings may not name. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /administration/secrets/seal-again</term><description>Encrypts with the current key every secret that an earlier key encrypted, so that the earlier key is no longer needed.</description></item>
/// </list>
/// <para>
/// A secret comes in with a request, is encrypted with a key that is not in the database, and
/// only then written. It is part of no answer, no preview, and no error.
/// </para>
/// </remarks>
internal static class SecretEndpoints
{
    public static void MapSecretEndpoints(this IEndpointRouteBuilder api)
    {
        var secrets = api.MapGroup("/administration/secrets").WithMetadata(ApiAccess.Administration);
        secrets.MapGet("/", ListAsync);
        secrets.MapPut("/{name}", KeepAsync);
        secrets.MapDelete("/{name}", ForgetAsync);
        secrets.MapPost("/seal-again", SealAgainAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, SecretStoreSettings settings, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var store = new SecretStore(sql, settings);
        var secrets = await store.ListAsync(context, cancellationToken);
        var connections = await new DataConnectionController(sql).ListAsync(context, cancellationToken);
        var methods = await SignInMethodsAsync(sql, context, cancellationToken);
        var agent = await AgentSettingsAsync(sql, context, cancellationToken);
        return Results.Ok(new SecretsDto(
            store.CanKeep,
            store.KeyId,
            store.ProvidedDirectory,
            secrets.Select(secret => SecretDto.From(secret, store.KeyId, connections, methods, agent)).ToArray()));
    }

    /// <summary>The settings of the agent, which can name a secret. None in a database that does not keep them yet.</summary>
    private static async Task<AgentSettings> AgentSettingsAsync(
        ISqlDbController sql, SqlContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await new AgentSettingsController(sql).GetAsync(context, cancellationToken);
        }
        catch (DatabaseNotSetUpException)
        {
            return AgentSettings.None;
        }
    }

    /// <summary>The sign-in methods, each of which can name a secret. None in a database that does not keep methods yet.</summary>
    private static async Task<IReadOnlyList<SignInMethod>> SignInMethodsAsync(
        ISqlDbController sql, SqlContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await new SignInMethodController(sql).ListAsync(context, cancellationToken);
        }
        catch (DatabaseNotSetUpException)
        {
            return [];
        }
    }

    private static async Task<IResult> KeepAsync(
        string name,
        KeepSecretRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        SecretStoreSettings settings,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        var store = new SecretStore(sql, settings);
        var connections = new DataConnectionController(sql);
        var value = new SqlSecret(request.Value ?? "");

        // The secret and the connections that sign in with it change together or not at all,
        // so that a connection never signs in with what the secret no longer is.
        var keep = await store.PlanKeepAsync(name, value, request.Description, context, cancellationToken);
        var apply = await connections.PlanApplySecretAsync(name, value, context, cancellationToken);
        var plan = new BatchCommand([.. keep.Commands, .. apply.Commands]);
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sql.ExecuteAsync(plan, context, cancellationToken);
        var kept = (await store.ListAsync(context, cancellationToken)).Single(secret => secret.Name == name);
        return Results.Ok(SecretDto.From(
            kept,
            store.KeyId,
            await connections.ListAsync(context, cancellationToken),
            await SignInMethodsAsync(sql, context, cancellationToken),
            await AgentSettingsAsync(sql, context, cancellationToken)));
    }

    private static async Task<IResult> ForgetAsync(
        string name,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        SecretStoreSettings settings,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var store = new SecretStore(sql, settings);
        SecretRules.CheckName(name);
        if ((await store.ListAsync(context, cancellationToken)).All(secret => secret.Name != name))
        {
            return ApiErrors.NotFound($"There is no secret named '{name}'.");
        }

        var users = (await new DataConnectionController(sql).ListAsync(context, cancellationToken))
            .Where(connection => connection.PasswordSecret == name)
            .Select(connection => $"'{connection.Id}'")
            .ToArray();
        if (users.Length > 0)
        {
            throw new InvalidOperationException(
                $"Secret '{name}' is what {(users.Length == 1 ? "connection" : "connections")} " +
                $"{string.Join(", ", users)} {(users.Length == 1 ? "signs" : "sign")} in with. Give " +
                $"{(users.Length == 1 ? "it" : "them")} another password first.");
        }

        var methods = (await SignInMethodsAsync(sql, context, cancellationToken))
            .Where(method => method.Secret == name)
            .Select(method => $"'{method.Id}'")
            .ToArray();
        if (methods.Length > 0)
        {
            throw new InvalidOperationException(
                $"Secret '{name}' is what sign-in {(methods.Length == 1 ? "method" : "methods")} " +
                $"{string.Join(", ", methods)} {(methods.Length == 1 ? "is" : "are")} let into " +
                $"{(methods.Length == 1 ? "its provider" : "their providers")} with. Give " +
                $"{(methods.Length == 1 ? "it" : "them")} another secret first.");
        }

        if ((await AgentSettingsAsync(sql, context, cancellationToken)).Secrets.Contains(name))
        {
            throw new InvalidOperationException(
                $"Secret '{name}' holds the key a provider of the agent lets the deployment in with. Give that " +
                "provider another secret first, under Agents.");
        }

        var plan = await store.PlanForgetAsync(name, context, cancellationToken);
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sql.ExecuteAsync(plan, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> SealAgainAsync(
        HttpContext http, ISqlDbController sql, SecretStoreSettings settings, CancellationToken cancellationToken) =>
        Results.Ok(new SealAgainDto(
            await new SecretStore(sql, settings).SealAgainAsync(ApiUser.Context(http), cancellationToken)));
}
