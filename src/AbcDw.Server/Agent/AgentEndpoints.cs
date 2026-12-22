using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace AbcDw.Server;

/// <summary>The endpoints for the chats a user has with the deployment's agent.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /agent</term><description>Says whether the agent can be chatted with right now, and which provider answers.</description></item>
/// <item><term>GET /agent/chats</term><description>Lists the chats of whoever asks, the one that was last added to first.</description></item>
/// <item><term>POST /agent/chats</term><description>Starts a chat, with no messages.</description></item>
/// <item><term>GET /agent/chats/{id}</term><description>Reads a chat with its messages, and whether an answer is being written in it.</description></item>
/// <item><term>PATCH /agent/chats/{id}</term><description>Gives a chat another title.</description></item>
/// <item><term>DELETE /agent/chats/{id}</term><description>Takes a chat away, with its messages.</description></item>
/// <item><term>POST /agent/chats/{id}/messages</term><description>Adds what the user wrote to a chat and has the agent answer it. Answers 202 at once: the answer is written after.</description></item>
/// <item><term>POST /agent/chats/{id}/answer</term><description>Asks again for an answer of a chat that waits for one, without anything more being written. Answers 202 at once.</description></item>
/// <item><term>POST /agent/chats/{id}/stop</term><description>Stops the answer that is being written in a chat, and answers once what there was of it has been kept.</description></item>
/// <item><term>POST /agent/chats/{id}/proposals/{callId}</term><description>Makes a change the agent proposed, as a request of the user who confirms it with this, and has the agent go on with what came of it. <c>?preview=true</c> shows what the change would do and makes nothing. <c>comment</c> in the body says why.</description></item>
/// <item><term>POST /agent/chats/{id}/proposals/{callId}/dismiss</term><description>Dismisses a change the agent proposed, and has the agent go on knowing that.</description></item>
/// <item><term>GET /agent/chats/{id}/events</term><description>Tells the answer that is being written in a chat as it comes, as server-sent events: <c>text</c> for each piece of what the agent is saying, <c>message</c> for each message as it is kept, which is what the agent said or what its tools came to, and last <c>done</c> with the last message as the chat holds it.</description></item>
/// </list>
/// <para>
/// A chat is its user's alone. Every endpoint works on the chats of whoever is signed in, of
/// any role, and a chat of someone else is answered as one that is not there.
/// </para>
/// <para>
/// An answer is written by the host, not by the request that asked for it: it is brought to
/// its end and kept in the chat whether or not anyone is still there, as
/// <see cref="AgentAnswers"/> describes. So asking answers at once, and the events of the chat
/// are how the answer is watched: by the page that asked, by another that has the chat open,
/// or by one that comes back to it.
/// </para>
/// <para>
/// The agent changes nothing by itself. Where it uses a tool that changes something, the chat
/// holds a proposal, and the change is made here, when the chat's user confirms it: by the
/// endpoint the tool stands for, as a request of that user, held to their role and recorded
/// under their name. A proposal is confirmed or dismissed once, and can no longer be once its
/// user has written something else in the chat.
/// </para>
/// <para>
/// While the agent is not available, as <see cref="AgentDto.IsAvailable"/> says, every
/// endpoint but the first answers 409 with the code <c>agent-not-available</c>, and the chats
/// stay kept for when it is again.
/// </para>
/// </remarks>
internal static class AgentEndpoints
{
    /// <summary>The <c>code</c> of the problem that says the agent cannot be chatted with right now.</summary>
    public const string NotAvailableCode = "agent-not-available";

    /// <summary>How long the events of a chat say nothing before they say that they are still there.</summary>
    private static readonly TimeSpan EventsQuiet = TimeSpan.FromSeconds(15);

    public static void MapAgentEndpoints(this IEndpointRouteBuilder api)
    {
        var agent = api.MapGroup("/agent").WithMetadata(ApiAccess.Own);
        agent.MapGet("/", GetAsync);
        agent.MapGet("/chats", ListChatsAsync);
        agent.MapPost("/chats", StartChatAsync);
        agent.MapGet("/chats/{id:guid}", GetChatAsync);
        agent.MapPatch("/chats/{id:guid}", RenameChatAsync);
        agent.MapDelete("/chats/{id:guid}", RemoveChatAsync);
        agent.MapPost("/chats/{id:guid}/messages", SendAsync);
        agent.MapPost("/chats/{id:guid}/answer", AnswerAsync);
        agent.MapPost("/chats/{id:guid}/stop", StopAsync);
        agent.MapGet("/chats/{id:guid}/events", FollowAsync);
        agent.MapPost("/chats/{id:guid}/proposals/{callId}", ConfirmAsync);
        agent.MapPost("/chats/{id:guid}/proposals/{callId}/dismiss", DismissAsync);
    }

    private static async Task<IResult> GetAsync(
        ISqlDbController sql,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        var offer = await Offer.FindAsync(sql, providers, secrets, cancellationToken);
        return Results.Ok(new AgentDto(offer is not null, offer?.Provider.Kind));
    }

    private static async Task<IResult> ListChatsAsync(
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        var chats = await new AgentChatController(sql, clock).ListAsync(UserOf(http), cancellationToken);
        return Results.Ok(chats.Select(chat => AgentChatDto.From(chat, answers.IsAnswering(chat.Id))));
    }

    private static async Task<IResult> StartChatAsync(
        StartAgentChatRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        var chat = await new AgentChatController(sql, clock).StartAsync(UserOf(http), request.Title, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/agent/chats/{chat.Id}", AgentChatDto.From(chat, isAnswering: false));
    }

    private static async Task<IResult> GetChatAsync(
        Guid id,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        AgentTools tools,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        var chats = new AgentChatController(sql, clock);
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is not { } chat)
        {
            return NoSuchChat();
        }

        // Whether it is being answered is asked before its messages are read, so that an answer
        // which ends in between is among them, and is not said to be neither written nor there.
        var isAnswering = answers.IsAnswering(id);
        var messages = await chats.GetMessagesAsync(id, UserOf(http), cancellationToken);
        return Results.Ok(AgentChatDetailDto.From(chat, messages, isAnswering, tools));
    }

    private static async Task<IResult> RenameChatAsync(
        Guid id,
        RenameAgentChatRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        var chats = new AgentChatController(sql, clock);
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is null)
        {
            return NoSuchChat();
        }

        var renamed = await chats.RenameAsync(id, UserOf(http), request.Title, cancellationToken);
        return Results.Ok(AgentChatDto.From(renamed, answers.IsAnswering(id)));
    }

    private static async Task<IResult> RemoveChatAsync(
        Guid id,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        var chats = new AgentChatController(sql, clock);
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is null)
        {
            return NoSuchChat();
        }

        // Held as for an answer while it goes, so that none is asked for in a chat that is going.
        if (answers.TryHold(id) is not { } hold)
        {
            throw new InvalidOperationException(
                "The agent is writing an answer in this chat. Stop the answer, or wait for it, before the chat is deleted.");
        }

        try
        {
            await chats.RemoveAsync(id, UserOf(http), cancellationToken);
        }
        finally
        {
            hold.Release();
        }

        return Results.NoContent();
    }

    private static async Task<IResult> SendAsync(
        Guid id,
        SendAgentMessageRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        AgentTools tools,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is not { } offer)
        {
            return NotAvailable();
        }

        var chats = new AgentChatController(sql, clock);
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is null)
        {
            return NoSuchChat();
        }

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return ApiErrors.BadRequest("A message says something: write what the agent is to answer.");
        }

        // The key is read before anything is added, so that a key that cannot be had leaves the chat as it was.
        var key = await offer.GetKeyAsync(cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        AgentChatMessage added;
        try
        {
            added = await chats.AddAsync(id, UserOf(http), AgentMessage.OfUser(request.Text), cancellationToken: cancellationToken);
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(UserOf(http), offer.Provider, offer.Settings.Model!, key);
        return Results.Accepted($"{AbcDwApi.BasePath}/agent/chats/{id}/events", AgentChatMessageDto.From(added, tools));
    }

    private static async Task<IResult> AnswerAsync(
        Guid id,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is not { } offer)
        {
            return NotAvailable();
        }

        var chats = new AgentChatController(sql, clock);
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is null)
        {
            return NoSuchChat();
        }

        var key = await offer.GetKeyAsync(cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        try
        {
            if (!AgentChatAnswerer.AwaitsAnswer(await chats.GetMessagesAsync(id, UserOf(http), cancellationToken)))
            {
                throw new InvalidOperationException(
                    "The chat does not wait for an answer: it is empty, or the agent answered what was written last.");
            }
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(UserOf(http), offer.Provider, offer.Settings.Model!, key);
        return Results.Accepted($"{AbcDwApi.BasePath}/agent/chats/{id}/events");
    }

    private static async Task<IResult> StopAsync(
        Guid id,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        if (await new AgentChatController(sql, clock).FindAsync(id, UserOf(http), cancellationToken) is null)
        {
            return NoSuchChat();
        }

        await answers.StopAsync(id);
        return Results.NoContent();
    }

    private static async Task<IResult> FollowAsync(
        Guid id,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        AgentTools tools,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is null)
        {
            return NotAvailable();
        }

        if (await new AgentChatController(sql, clock).FindAsync(id, UserOf(http), cancellationToken) is null)
        {
            return NoSuchChat();
        }

        var told = answers.Follow(id);
        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-store";

        // A proxy in front of the host is told not to hold the events back until it has many.
        response.Headers["X-Accel-Buffering"] = "no";
        var format = json.Value.SerializerOptions;
        try
        {
            if (told is null)
            {
                // No answer is being written: whoever asks reads the chat for what it holds.
                await WriteEventAsync(response, "done", new AgentAnswerEndDto(null, null), format, cancellationToken);
                return Results.Empty;
            }

            Task<bool>? waiting = null;
            while (true)
            {
                // One wait for more at a time: it is kept while the quiet runs out, not begun again.
                waiting ??= told.WaitToReadAsync(cancellationToken).AsTask();
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var first = await Task.WhenAny(waiting, Task.Delay(EventsQuiet, clock, quiet.Token));
                await quiet.CancelAsync();
                if (first != waiting)
                {
                    // A line that is no event, so that whatever carries the events does not take silence for an end.
                    cancellationToken.ThrowIfCancellationRequested();
                    await response.WriteAsync(": still writing\n\n", cancellationToken);
                    await response.Body.FlushAsync(cancellationToken);
                    continue;
                }

                var more = await waiting;
                waiting = null;
                if (!more)
                {
                    return Results.Empty;
                }

                while (told.TryRead(out var progress))
                {
                    var kept = progress.Kept is null ? null : AgentChatMessageDto.From(progress.Kept, tools);
                    if (progress.IsEnd)
                    {
                        await WriteEventAsync(response, "done", new AgentAnswerEndDto(kept, progress.Failure), format, cancellationToken);
                        return Results.Empty;
                    }

                    if (kept is not null)
                    {
                        await WriteEventAsync(response, "message", kept, format, cancellationToken);
                    }
                    else
                    {
                        await WriteEventAsync(response, "text", new AgentAnswerTextDto(progress.Text!), format, cancellationToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Whoever followed has gone. The answer is written on without them.
            return Results.Empty;
        }
    }

    private static async Task<IResult> ConfirmAsync(
        Guid id,
        string callId,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        AgentTools tools,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is not { } offer)
        {
            return NotAvailable();
        }

        // The body is optional: a change is confirmed with a reason or without one.
        ConfirmAgentProposalRequest? request = null;
        if (http.Request.HasJsonContentType())
        {
            try
            {
                request = await http.Request.ReadFromJsonAsync<ConfirmAgentProposalRequest>(cancellationToken);
            }
            catch (JsonException)
            {
                // No body at all, which is a confirmation without a reason.
            }
        }
        var chats = new AgentChatController(sql, clock);
        var userName = UserOf(http);
        if (await chats.FindAsync(id, userName, cancellationToken) is null)
        {
            return NoSuchChat();
        }

        var proposal = AgentProposal.Of(await chats.GetMessagesAsync(id, userName, cancellationToken), tools.Catalog)
            .FirstOrDefault(each => each.CallId == callId);
        if (proposal?.Use.Tool is null)
        {
            return ApiErrors.NotFound("The chat holds no such proposal.");
        }

        if (proposal.State != AgentProposalState.Open)
        {
            throw new InvalidOperationException(WhyNotOpen(proposal.State));
        }

        var user = await new UserController(sql).GetAsync(userName, cancellationToken: cancellationToken);
        if (preview == true)
        {
            // What the change would do, as the endpoint itself says it, to whoever is about to confirm it.
            var would = await tools.SendAsync(proposal.Use.Name, proposal.Use.Input, user, preview: true, cancellationToken: cancellationToken);
            return Results.Text(would.Said, would.ContentType ?? "application/json", statusCode: would.Status);
        }

        // The key is read before anything is done, so that the agent can go on once the change is made.
        var key = await offer.GetKeyAsync(cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        AgentChatMessage decided;
        try
        {
            // The change is made as the user's own request. Whatever the endpoint answers, the chat says so.
            var made = await tools.SendAsync(
                proposal.Use.Name, proposal.Use.Input, user, comment: request?.Comment, cancellationToken: cancellationToken);
            decided = await chats.AddAsync(
                id,
                userName,
                new AgentMessage
                {
                    Role = AgentMessageRole.User,
                    Parts =
                    [
                        new AgentProposalOutcome(
                            callId,
                            proposal.Use.Name,
                            AgentProposalDecision.Confirmed,
                            made.IsDone ? AgentTools.Cut(made.Said.Length == 0 ? "Done." : made.Said) : made.Why,
                            IsError: !made.IsDone),
                    ],
                },
                cancellationToken: CancellationToken.None);
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(userName, offer.Provider, offer.Settings.Model!, key);
        return Results.Accepted($"{AbcDwApi.BasePath}/agent/chats/{id}/events", AgentChatMessageDto.From(decided, tools));
    }

    private static async Task<IResult> DismissAsync(
        Guid id,
        string callId,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        AgentAnswers answers,
        AgentTools tools,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is not { } offer)
        {
            return NotAvailable();
        }

        var chats = new AgentChatController(sql, clock);
        var userName = UserOf(http);
        if (await chats.FindAsync(id, userName, cancellationToken) is null)
        {
            return NoSuchChat();
        }

        var proposal = AgentProposal.Of(await chats.GetMessagesAsync(id, userName, cancellationToken), tools.Catalog)
            .FirstOrDefault(each => each.CallId == callId);
        if (proposal is null)
        {
            return ApiErrors.NotFound("The chat holds no such proposal.");
        }

        if (proposal.State != AgentProposalState.Open)
        {
            throw new InvalidOperationException(WhyNotOpen(proposal.State));
        }

        var key = await offer.GetKeyAsync(cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        AgentChatMessage decided;
        try
        {
            decided = await chats.AddAsync(
                id,
                userName,
                new AgentMessage
                {
                    Role = AgentMessageRole.User,
                    Parts = [new AgentProposalOutcome(callId, proposal.Use.Name, AgentProposalDecision.Dismissed)],
                },
                cancellationToken: CancellationToken.None);
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(userName, offer.Provider, offer.Settings.Model!, key);
        return Results.Accepted($"{AbcDwApi.BasePath}/agent/chats/{id}/events", AgentChatMessageDto.From(decided, tools));
    }

    private static string WhyNotOpen(AgentProposalState state) => state switch
    {
        AgentProposalState.Made => "This change was confirmed already, and made.",
        AgentProposalState.Refused => "This change was confirmed already, and the deployment refused to make it. Ask the agent to propose it again.",
        AgentProposalState.Dismissed => "This proposal was dismissed. Ask the agent to propose the change again.",
        _ => "This proposal has lapsed, since something else was written in the chat after it. Ask the agent to propose the change again.",
    };

    private static async Task WriteEventAsync<T>(
        HttpResponse response, string name, T data, JsonSerializerOptions format, CancellationToken cancellationToken)
    {
        // JSON has no line break in it, so the data of an event is one line.
        await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(data, format)}\n\n", cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>The user who is signed in. Every endpoint here asks for one.</summary>
    private static string UserOf(HttpContext http) =>
        ApiUser.NameOf(http.User) ?? throw new InvalidOperationException("Nobody is signed in.");

    private static IResult NoSuchChat() => ApiErrors.NotFound("You have no such chat.");

    private static InvalidOperationException StillAnswering() =>
        new("The agent is writing an answer in this chat. Wait for it, or stop it, before asking again.");

    private static IResult NotAvailable() => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The agent is not available",
        detail: "This deployment's agent cannot be chatted with at the moment. An administrator says whether it is offered, under Agents on the Administration page.",
        extensions: new Dictionary<string, object?> { ["code"] = NotAvailableCode });

    /// <summary>The agent a deployment offers, with what it takes to ask its provider.</summary>
    /// <param name="Settings">The settings, which name a provider, a model, and a secret.</param>
    /// <param name="Provider">The provider the settings name, as this host asks it.</param>
    /// <param name="Store">The deployment's secrets, which hold the provider's key.</param>
    private sealed record Offer(AgentSettings Settings, IAgentProvider Provider, SecretStore Store)
    {
        /// <summary>
        /// The agent that can be chatted with right now, or null when none can: the deployment
        /// offers none, its database does not keep chats yet, this host cannot ask the
        /// provider, or the secret that holds the key is not there.
        /// </summary>
        public static async Task<Offer?> FindAsync(
            ISqlDbController sql,
            IEnumerable<IAgentProvider> providers,
            SecretStoreSettings secrets,
            CancellationToken cancellationToken)
        {
            if (await new AgentSettingsController(sql).FindOfferedAsync(cancellationToken) is not { } settings
                || providers.FirstOrDefault(provider => provider.Kind == settings.Provider) is not { } provider)
            {
                return null;
            }

            var store = new SecretStore(sql, secrets);
            try
            {
                return (await store.ListAsync(cancellationToken: cancellationToken)).Any(secret => secret.Name == settings.Secret)
                    ? new Offer(settings, provider, store)
                    : null;
            }
            catch (DatabaseNotSetUpException)
            {
                return null;
            }
        }

        /// <summary>The key the provider lets the deployment in with.</summary>
        /// <exception cref="InvalidOperationException">The secret cannot be opened.</exception>
        public async Task<SqlSecret> GetKeyAsync(CancellationToken cancellationToken) =>
            await Store.GetAsync(Settings.Secret!, cancellationToken: cancellationToken);
    }
}
