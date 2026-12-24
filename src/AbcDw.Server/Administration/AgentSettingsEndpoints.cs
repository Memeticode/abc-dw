using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The endpoints that say whether the deployment offers its users an agent and who may answer
/// for it, and that ask a provider once to see that it does.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/agent</term><description>Reads the settings of the agent: whether it is offered, the providers it allows, each with its models and the name of the secret that holds its key, the default model, and how often an answer may use its tools in a row, with who changed them last and when, and the providers this host can ask. Never a key.</description></item>
/// <item><term>PUT /administration/agent</term><description>Gives the agent other settings, all of them at once: what is left out is taken away. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>POST /administration/agent/try</term><description>Asks a provider once, with the provider, the model, and the secret of the request, which need not be the ones that are kept, and answers with what it said. Nothing is kept of it.</description></item>
/// </list>
/// <para>
/// The API knows no provider by itself. The host that runs it says which it can ask, each as
/// an <see cref="IAgentProvider"/>, and the settings allow some of those.
/// </para>
/// <para>
/// Trying asks the provider for a real answer, which the account of the key is charged for,
/// so it is an administrator's to do, as changing the settings is. What is sent is one
/// sentence that is the same every time, and nothing of the deployment.
/// </para>
/// </remarks>
internal static class AgentSettingsEndpoints
{
    /// <summary>What a provider is asked when it is tried.</summary>
    public const string TrialMessage = "Say hello in one short sentence.";

    /// <summary>How long a provider that is tried is waited for.</summary>
    public static readonly TimeSpan TrialTime = TimeSpan.FromSeconds(60);

    public static void MapAgentSettingsEndpoints(this IEndpointRouteBuilder api)
    {
        var agent = api.MapGroup("/administration/agent").WithMetadata(ApiAccess.Administration);
        agent.MapGet("/", GetAsync);
        agent.MapPut("/", SetAsync);
        agent.MapPost("/try", TryAsync);
    }

    private static async Task<IResult> GetAsync(
        HttpContext http,
        ISqlDbController sql,
        [FromServices] IEnumerable<IAgentProvider> providers,
        CancellationToken cancellationToken)
    {
        var revisions = await new AgentSettingsController(sql).GetRevisionsAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(AgentSettingsDto.From(revisions.FirstOrDefault(), providers));
    }

    private static async Task<IResult> SetAsync(
        SetAgentSettingsRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        var agents = new AgentSettingsController(sql);
        var context = ApiUser.Context(http, request.Comment);
        var settings = request.ToSettings();
        settings.Check();
        var kept = await agents.GetAsync(context, cancellationToken);
        var store = new SecretStore(sql, secrets);
        foreach (var provider in settings.Providers)
        {
            ProviderOf(provider.Kind, providers);

            // A secret that has gone missing can stay named by an agent that is not offered, so that
            // an agent whose key is gone can be kept from the users without first being given another.
            if (provider.Secret is { } secret && (settings.IsEnabled || secret != kept.Find(provider.Kind)?.Secret))
            {
                await RequireSecretAsync(store, secret, context, cancellationToken);
            }
        }

        if (preview == true)
        {
            var plan = await agents.PlanSetAsync(settings, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await agents.SetAsync(settings, context, cancellationToken);
        var revisions = await agents.GetRevisionsAsync(context, cancellationToken);
        return Results.Ok(AgentSettingsDto.From(revisions.FirstOrDefault(), providers));
    }

    private static async Task<IResult> TryAsync(
        TryAgentRequest request,
        HttpContext http,
        ISqlDbController sql,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (request.Provider is not { } kind || string.IsNullOrWhiteSpace(request.Model) || string.IsNullOrWhiteSpace(request.Secret))
        {
            return ApiErrors.BadRequest(
                "To try the agent, name its provider, the model that is to answer, and the secret that holds the key.");
        }

        var model = request.Model.Trim();
        var secret = request.Secret.Trim();
        new AgentProviderSetup { Kind = kind, Secret = secret, Models = [model] }.Check();
        var context = ApiUser.Context(http);
        var provider = ProviderOf(kind, providers);
        var store = new SecretStore(sql, secrets);
        await RequireSecretAsync(store, secret, context, cancellationToken);
        var asked = new AgentRequest
        {
            Model = model,
            Key = await store.GetAsync(secret, context, cancellationToken),
            Messages = [AgentMessage.OfUser(TrialMessage)],
        };

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TrialTime);
        try
        {
            AgentAnswered? answer = null;
            await foreach (var said in provider.AnswerAsync(asked, limit.Token))
            {
                answer = said as AgentAnswered ?? answer;
            }

            return answer is null
                ? throw new InvalidOperationException($"{kind} ended its answer without saying what it was.")
                : Results.Ok(AgentTrialDto.From(answer, model));
        }
        catch (AgentProviderException failed)
        {
            // What a provider says of a failure is written for whoever reads it, and never holds the key.
            throw new InvalidOperationException(failed.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{kind} did not answer within {TrialTime.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>The provider of a kind among those the host can ask.</summary>
    /// <exception cref="InvalidOperationException">The host can ask none of that kind.</exception>
    private static IAgentProvider ProviderOf(AgentProviderKind kind, IEnumerable<IAgentProvider> providers) =>
        providers.FirstOrDefault(provider => provider.Kind == kind)
        ?? throw new InvalidOperationException($"This host has no way to ask the provider {kind}.");

    /// <exception cref="InvalidOperationException">The deployment has no secret of that name.</exception>
    private static async Task RequireSecretAsync(
        SecretStore store, string name, SqlContext context, CancellationToken cancellationToken)
    {
        if ((await store.ListAsync(context, cancellationToken)).All(secret => secret.Name != name))
        {
            throw new InvalidOperationException(
                $"There is no secret named '{name}'. The key the provider gave is kept under Secrets first, and " +
                "named here by the name it is kept under.");
        }
    }
}
