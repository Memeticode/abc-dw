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
/// <item><term>GET /agent</term><description>Says whether the agent can be chatted with right now, which model answers a chat that names none, which models a chat can be given, and whether whoever asks may set a chat to auto mode.</description></item>
/// <item><term>GET /agent/chats</term><description>Lists the chats of whoever asks, the one that was last added to first.</description></item>
/// <item><term>POST /agent/chats</term><description>Starts a chat, with no messages: in manual mode and answered by the default model, unless the request says a <c>mode</c>, or a <c>provider</c> and a <c>model</c>.</description></item>
/// <item><term>GET /agent/chats/{id}</term><description>Reads a chat with its messages, and whether an answer is being written in it.</description></item>
/// <item><term>PATCH /agent/chats/{id}</term><description>Gives a chat another title.</description></item>
/// <item><term>PUT /agent/chats/{id}/mode</term><description>Sets a chat to <c>Manual</c> or <c>Auto</c>, from that moment on, also for an answer that is being written.</description></item>
/// <item><term>PUT /agent/chats/{id}/model</term><description>Says which <c>provider</c> and <c>model</c> answer a chat from its next answer on. With neither, the default model does.</description></item>
/// <item><term>DELETE /agent/chats/{id}</term><description>Takes a chat away, with its messages.</description></item>
/// <item><term>POST /agent/chats/{id}/messages</term><description>Adds what the user wrote to a chat and has the agent answer it. Answers 202 at once: the answer is written after.</description></item>
/// <item><term>POST /agent/chats/{id}/answer</term><description>Asks again for an answer of a chat that waits for one, without anything more being written. Answers 202 at once.</description></item>
/// <item><term>POST /agent/chats/{id}/stop</term><description>Stops the answer that is being written in a chat, and answers once what there was of it has been kept.</description></item>
/// <item><term>POST /agent/chats/{id}/proposals/{callId}</term><description>Makes a change the agent proposed, as a request of the user who confirms it with this, and has the agent go on with what came of it. <c>?preview=true</c> shows what the change would do and makes nothing. <c>comment</c> in the body says why, and <c>acceptWarnings</c> that what the preview warned of, such as tables that are cleared, is accepted.</description></item>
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
/// In a chat in manual mode the agent changes nothing by itself. Where it uses a tool that
/// changes something, the chat holds a proposal, and the change is made here, when the chat's
/// user confirms it: by the endpoint the tool stands for, as a request of that user, held to
/// their role and recorded under their name. A proposal is confirmed or dismissed once, and
/// can no longer be once its user has written something else in the chat.
/// </para>
/// <para>
/// A chat is in manual mode unless its user sets it to auto, which they can where the
/// deployment allows it and their role lets them change what the warehouse holds. In a chat
/// in auto mode a change the agent makes with a tool is made at once, by the same endpoint,
/// as the same user, and nothing is put to them first.
/// </para>
/// <para>
/// A chat is answered by the model its user chose for it, among those the deployment allows,
/// and by the deployment's default model where they chose none. A chat whose model is no
/// longer allowed, or cannot be asked, is not answered until it is given another.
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
        agent.MapPut("/chats/{id:guid}/mode", SetModeAsync);
        agent.MapPut("/chats/{id:guid}/model", SetModelAsync);
        agent.MapDelete("/chats/{id:guid}", RemoveChatAsync);
        agent.MapPost("/chats/{id:guid}/messages", SendAsync);
        agent.MapPost("/chats/{id:guid}/answer", AnswerAsync);
        agent.MapPost("/chats/{id:guid}/stop", StopAsync);
        agent.MapGet("/chats/{id:guid}/events", FollowAsync);
        agent.MapPost("/chats/{id:guid}/proposals/{callId}", ConfirmAsync);
        agent.MapPost("/chats/{id:guid}/proposals/{callId}/dismiss", DismissAsync);
    }

    private static async Task<IResult> GetAsync(
        HttpContext http,
        ISqlDbController sql,
        [FromServices] IEnumerable<IAgentProvider> providers,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is not { } offer)
        {
            return Results.Ok(new AgentDto(false, null, null, [], false));
        }

        var usual = offer.Settings.Default!;
        return Results.Ok(new AgentDto(
            true,
            usual.Provider,
            new AgentModelChoiceDto(usual.Provider, usual.Model),
            offer.Models.Select(model => new AgentModelChoiceDto(model.Provider, model.Model)).ToArray(),
            offer.Settings.AllowsAuto && MayChange(http)));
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
        if (await Offer.FindAsync(sql, providers, secrets, cancellationToken) is not { } offer)
        {
            return NotAvailable();
        }

        var model = ChoiceOf(request.Provider, request.Model);
        if (model is not null)
        {
            offer.RequireAllowed(model);
        }

        var mode = request.Mode ?? AgentChatMode.Manual;
        if (mode == AgentChatMode.Auto)
        {
            RequireAuto(offer.Settings, http);
        }

        var chat = await new AgentChatController(sql, clock).StartAsync(UserOf(http), request.Title, model, mode, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/agent/chats/{chat.Id}", AgentChatDto.From(chat, isAnswering: false));
    }

    private static async Task<IResult> SetModeAsync(
        Guid id,
        SetAgentChatModeRequest request,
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

        if (request.Mode is not { } mode)
        {
            return ApiErrors.BadRequest("Say which mode the chat is to be in, as 'mode': Manual or Auto.");
        }

        // Back to manual is always allowed: it takes nothing that the user was not given.
        if (mode == AgentChatMode.Auto)
        {
            RequireAuto(offer.Settings, http);
        }

        var set = await chats.SetModeAsync(id, UserOf(http), mode, cancellationToken);
        return Results.Ok(AgentChatDto.From(set, answers.IsAnswering(id)));
    }

    private static async Task<IResult> SetModelAsync(
        Guid id,
        SetAgentChatModelRequest request,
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

        var model = ChoiceOf(request.Provider, request.Model);
        if (model is not null)
        {
            offer.RequireAllowed(model);
        }

        var set = await chats.SetModelAsync(id, UserOf(http), model, cancellationToken);
        return Results.Ok(AgentChatDto.From(set, answers.IsAnswering(id)));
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
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is not { } chat)
        {
            return NoSuchChat();
        }

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return ApiErrors.BadRequest("A message says something: write what the agent is to answer.");
        }

        // The page the user has open is checked with what they wrote, before anything is held or added.
        var written = AgentMessage.OfUser(
            request.Text, request.Page is { } page ? new AgentOpenPage(page.Address ?? "", page.Title ?? "") : null);
        written.Check();

        // Who answers is settled, and the key read, before anything is added, so that a chat that
        // cannot be answered is left as it was.
        var by = offer.For(chat);
        var key = await offer.GetKeyAsync(by, cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        AgentChatMessage added;
        try
        {
            added = await chats.AddAsync(id, UserOf(http), written, cancellationToken: cancellationToken);
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(UserOf(http), by.Provider, by.Model, key, offer.Settings.MaxRounds);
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
        if (await chats.FindAsync(id, UserOf(http), cancellationToken) is not { } chat)
        {
            return NoSuchChat();
        }

        var by = offer.For(chat);
        var key = await offer.GetKeyAsync(by, cancellationToken);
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

        hold.Start(UserOf(http), by.Provider, by.Model, key, offer.Settings.MaxRounds);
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
                    else if (progress.Name is not null)
                    {
                        await WriteEventAsync(response, "title", new AgentChatTitleDto(progress.Name), format, cancellationToken);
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
        if (await chats.FindAsync(id, userName, cancellationToken) is not { } chat)
        {
            return NoSuchChat();
        }

        var proposal = AgentProposal.Find(await chats.GetMessagesAsync(id, userName, cancellationToken), tools.Catalog, callId);
        if (proposal?.Use.Tool is null)
        {
            return ApiErrors.NotFound("The chat holds no such proposal.");
        }

        proposal.RequireOpen();
        var user = await new UserController(sql).GetAsync(userName, cancellationToken: cancellationToken);
        if (preview == true)
        {
            // What the change would do, as the endpoint itself says it, to whoever is about to confirm it.
            var would = await tools.SendAsync(proposal.Use.Name, proposal.Use.Input, user, preview: true, cancellationToken: cancellationToken);
            return Results.Text(would.Said, would.ContentType ?? "application/json", statusCode: would.Status);
        }

        // Who answers is settled, and the key read, before anything is done, so that the agent can
        // go on once the change is made.
        var by = offer.For(chat);
        var key = await offer.GetKeyAsync(by, cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        AgentChatMessage decided;
        try
        {
            // The change is made as the user's own request. Whatever the endpoint answers, the chat says so.
            var made = await tools.SendAsync(
                proposal.Use.Name,
                proposal.Use.Input,
                user,
                comment: request?.Comment,
                acceptWarnings: request?.AcceptWarnings == true,
                cancellationToken: cancellationToken);
            decided = await chats.AddAsync(
                id,
                userName,
                proposal.Decided(
                    AgentProposalDecision.Confirmed,
                    made.IsDone ? AgentTools.Cut(made.Said.Length == 0 ? "Done." : made.Said) : made.Why,
                    isError: !made.IsDone),
                cancellationToken: CancellationToken.None);
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(userName, by.Provider, by.Model, key, offer.Settings.MaxRounds);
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
        if (await chats.FindAsync(id, userName, cancellationToken) is not { } chat)
        {
            return NoSuchChat();
        }

        var proposal = AgentProposal.Find(await chats.GetMessagesAsync(id, userName, cancellationToken), tools.Catalog, callId);
        if (proposal is null)
        {
            return ApiErrors.NotFound("The chat holds no such proposal.");
        }

        proposal.RequireOpen();
        var by = offer.For(chat);
        var key = await offer.GetKeyAsync(by, cancellationToken);
        if (answers.TryHold(id) is not { } hold)
        {
            throw StillAnswering();
        }

        AgentChatMessage decided;
        try
        {
            decided = await chats.AddAsync(
                id, userName, proposal.Decided(AgentProposalDecision.Dismissed), cancellationToken: CancellationToken.None);
        }
        catch
        {
            hold.Release();
            throw;
        }

        hold.Start(userName, by.Provider, by.Model, key, offer.Settings.MaxRounds);
        return Results.Accepted($"{AbcDwApi.BasePath}/agent/chats/{id}/events", AgentChatMessageDto.From(decided, tools));
    }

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

    /// <summary>Whether whoever asks may change what the warehouse holds, which is what auto mode is for.</summary>
    private static bool MayChange(HttpContext http) => ApiUser.RoleOf(http.User) >= UserRole.Engineer;

    /// <exception cref="InvalidOperationException">The deployment does not allow auto mode, or whoever asks may change nothing.</exception>
    private static void RequireAuto(AgentSettings settings, HttpContext http)
    {
        if (!settings.AllowsAuto)
        {
            throw new InvalidOperationException(
                "This deployment does not allow auto mode. An administrator says whether it does, under Agents on the " +
                "Administration page.");
        }

        if (!MayChange(http))
        {
            throw new InvalidOperationException(
                "Auto mode is for those who may change what the warehouse holds, which takes an engineer.");
        }
    }

    /// <summary>The model a request names, or null when it names none.</summary>
    /// <exception cref="ArgumentException">The request names a provider without a model, or a model without a provider.</exception>
    private static AgentModelChoice? ChoiceOf(AgentProviderKind? provider, string? model)
    {
        if (provider is null && string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        return provider is { } kind && !string.IsNullOrWhiteSpace(model)
            ? new AgentModelChoice(kind, model.Trim())
            : throw new ArgumentException("A model is said with its 'provider' and its 'model', or with neither for the default.");
    }

    /// <summary>What answers a chat: the provider as this host asks it, the model, and the name of the secret that holds the key.</summary>
    private sealed record Answerer(IAgentProvider Provider, string Model, string Secret);

    /// <summary>The agent a deployment offers, with what it takes to ask the providers that answer.</summary>
    /// <param name="Settings">The settings, which say who may answer.</param>
    /// <param name="Hosted">The providers this host can ask.</param>
    /// <param name="Store">The deployment's secrets, which hold the providers' keys.</param>
    /// <param name="Secrets">The names of the secrets there are.</param>
    private sealed record Offer(
        AgentSettings Settings, IReadOnlyList<IAgentProvider> Hosted, SecretStore Store, IReadOnlySet<string> Secrets)
    {
        /// <summary>
        /// The agent that can be chatted with right now, or null when none can: the deployment
        /// offers none, its database does not keep chats yet, this host cannot ask the
        /// provider of the default model, or the secret that holds its key is not there.
        /// </summary>
        public static async Task<Offer?> FindAsync(
            ISqlDbController sql,
            IEnumerable<IAgentProvider> providers,
            SecretStoreSettings secrets,
            CancellationToken cancellationToken)
        {
            if (await new AgentSettingsController(sql).FindOfferedAsync(cancellationToken) is not { Default: { } usual } settings)
            {
                return null;
            }

            var store = new SecretStore(sql, secrets);
            try
            {
                var names = (await store.ListAsync(cancellationToken: cancellationToken)).Select(secret => secret.Name);
                var offer = new Offer(settings, providers.ToArray(), store, names.ToHashSet(StringComparer.Ordinal));
                return offer.Find(usual) is null ? null : offer;
            }
            catch (DatabaseNotSetUpException)
            {
                return null;
            }
        }

        /// <summary>
        /// The models a chat can be given right now, in the order the settings have them:
        /// those the deployment allows whose provider this host can ask and whose key is there.
        /// </summary>
        public IReadOnlyList<AgentModelChoice> Models => Settings.Providers
            .SelectMany(provider => provider.Models.Select(model => new AgentModelChoice(provider.Kind, model)))
            .Where(choice => Find(choice) is not null)
            .ToArray();

        /// <summary>What answers with a model, or null when the model is not allowed, this host cannot ask its provider, or its key is not there.</summary>
        private Answerer? Find(AgentModelChoice choice) =>
            Settings.Allows(choice)
            && Settings.Find(choice.Provider) is { Secret: { } secret }
            && Secrets.Contains(secret)
            && Hosted.FirstOrDefault(provider => provider.Kind == choice.Provider) is { } provider
                ? new Answerer(provider, choice.Model, secret)
                : null;

        /// <exception cref="InvalidOperationException">The deployment does not allow the model.</exception>
        public void RequireAllowed(AgentModelChoice choice)
        {
            if (!Settings.Allows(choice))
            {
                throw new InvalidOperationException(
                    $"'{choice.Model}' of {choice.Provider} is not a model this deployment allows for its agent.");
            }
        }

        /// <summary>What answers a chat: the model its user chose for it, or the deployment's default where they chose none.</summary>
        /// <exception cref="InvalidOperationException">
        /// The chat names a model that is no longer allowed, whose provider this host cannot
        /// ask, or whose key is not there. The message says which, for its user to read.
        /// </exception>
        public Answerer For(AgentChat chat)
        {
            var choice = chat.Model ?? Settings.Default!;
            if (Find(choice) is { } answerer)
            {
                return answerer;
            }

            var why = !Settings.Allows(choice)
                ? "which this deployment no longer allows"
                : Hosted.All(provider => provider.Kind != choice.Provider)
                    ? "whose provider this host has no way to ask"
                    : "and the secret that holds the key of its provider is not there";
            throw new InvalidOperationException(
                $"This chat is answered by the model '{choice.Model}' of {choice.Provider}, {why}. Choose another model for the chat.");
        }

        /// <summary>The key the provider that answers lets the deployment in with.</summary>
        /// <exception cref="InvalidOperationException">The secret cannot be opened.</exception>
        public async Task<SqlSecret> GetKeyAsync(Answerer answerer, CancellationToken cancellationToken) =>
            await Store.GetAsync(answerer.Secret, cancellationToken: cancellationToken);
    }
}
