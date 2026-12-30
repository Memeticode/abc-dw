using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// The tools the agent has in a deployment: each an endpoint of the API under a name, with
/// what it does and what it takes, and run by asking that endpoint as the user whose chat it is.
/// </summary>
/// <remarks>
/// <para>
/// A tool is an endpoint and nothing beside it. It is run inside the host, by the endpoint
/// itself, as a request of the user: under their name and with their role. So the agent reads
/// and does for a user exactly what the API lets that user read and do, by the same code that
/// would hold them to it had they asked themselves, and what it does is recorded under their
/// name as their own requests are.
/// </para>
/// <para>
/// Which role a tool takes is not said here. It is read from the endpoint, so that what is
/// listed to a user and what the endpoint lets them do cannot come apart.
/// </para>
/// <para>
/// A tool that reads is run when the agent uses it. A tool that changes something is looked
/// over first, by the endpoint's own preview where it has one, so that a change that cannot
/// be made is told to the agent at once. What follows is the chat's to say, by its mode. In
/// manual mode the use is answered as a proposal, and the change is made when the user
/// confirms it, by the same endpoint, as their own request. In auto mode the change is made
/// then and there, by the same endpoint, as the same user, with what its preview warned of
/// accepted, and the agent is told that it was made.
/// </para>
/// <para>
/// Whether a tool changes something is told by the method of its endpoint: a GET reads, and
/// anything else changes, unless the tool says that its endpoint changes nothing. That is so
/// for the endpoints that are no GET only because they carry SQL to look at or to try, which
/// the deployment holds to one statement that reads, run in a transaction that is undone.
/// Such a tool is run when the agent uses it, for a user of the role its endpoint asks.
/// </para>
/// </remarks>
internal sealed class AgentTools(
    EndpointDataSource endpoints, IServiceScopeFactory scopes, ISqlDbController sql, ILogger<AgentTools> log)
{
    /// <summary>
    /// The most a tool's answer is, in characters, as the agent is given it. What is longer is
    /// cut there, and the agent is told so that it can ask for less.
    /// </summary>
    public const int MaxResultLength = 40_000;

    /// <summary>What the agent is told, with every proposal, of what a proposal is.</summary>
    private const string ProposalNote =
        "Nothing has been changed. The change was put to the person as a proposal, and is made only if they confirm " +
        "it. Say briefly what you proposed and end your answer: you will be told what they decided.";

    /// <summary>What the agent is told, with every change that was made in auto mode, of what that is.</summary>
    private const string MadeNote =
        "This change was made, at once and under the person's name, because the chat is in auto mode. Nothing was put " +
        "to the person first. Go on with what they asked, and say in your answer what you changed.";

    /// <summary>How the reason of a change the agent made in auto mode begins, where the deployment keeps a reason.</summary>
    public const string AutoReason = "Agent, auto mode";

    /// <summary>The areas the tools fall into, in the order they are listed.</summary>
    private static readonly AgentToolArea[] Areas =
    [
        ReferenceAgentTools.Area, DataSourceAgentTools.Area, DirectoryAgentTools.Area, TransformationAgentTools.Area,
        ValidationAgentTools.Area,
        SemanticAgentTools.Area, ReportAgentTools.Area,
    ];

    /// <summary>The tools, each bound to its endpoint, in the order they are listed.</summary>
    private static readonly AgentToolBinding[] Bindings =
    [
        .. ReferenceAgentTools.Tools, .. DataSourceAgentTools.Tools, .. DirectoryAgentTools.Tools, .. TransformationAgentTools.Tools,
        .. ValidationAgentTools.Tools,
        .. SemanticAgentTools.Tools, .. ReportAgentTools.Tools,
    ];

    private readonly Lazy<Bound> _bound = new(() => Bind(endpoints));

    /// <summary>The tools there are, for the agent to list and to use.</summary>
    public AgentToolCatalog Catalog => _bound.Value.Catalog;

    /// <summary>The tools of a chat of a user: what there is, and what runs it as them, by the mode the chat is in.</summary>
    public AgentChatTools For(string userName, Guid chatId) => new(Catalog, new Runner(this, userName, chatId));

    /// <summary>How a tool is bound to the API, or null for a name that is no tool's.</summary>
    public AgentToolBinding? Find(string name) =>
        _bound.Value.Tools.TryGetValue(name, out var bound) ? bound.Binding : null;

    /// <summary>
    /// Sends a tool's endpoint the request the tool stands for, inside the host, as a user,
    /// and answers with what the endpoint said: its status and its words.
    /// </summary>
    /// <param name="tool">The name of the tool.</param>
    /// <param name="input">What the tool is given, as a JSON object.</param>
    /// <param name="user">The user as whom the endpoint is asked.</param>
    /// <param name="preview">Whether the endpoint is asked what the change would do, and not to make it.</param>
    /// <param name="comment">Why the change is made, in the words of whoever confirmed it, or null.</param>
    /// <param name="acceptWarnings">
    /// Whether whoever confirmed the change accepted what its preview warned of, such as that
    /// tables are cleared. It is passed on where the endpoint asks to be told so.
    /// </param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <exception cref="ArgumentException">The input is not what the tool takes, or the endpoint could not read the request.</exception>
    /// <exception cref="InvalidOperationException">There is no such tool, or the user's role may not use it.</exception>
    public async Task<AgentToolAnswer> SendAsync(
        string tool,
        string input,
        User user,
        bool preview = false,
        string? comment = null,
        bool acceptWarnings = false,
        CancellationToken cancellationToken = default)
    {
        if (!_bound.Value.Tools.TryGetValue(tool, out var bound))
        {
            throw new InvalidOperationException($"There is no tool '{tool}'.");
        }

        var (binding, endpoint) = bound;
        var needed = RoleOf(endpoint, binding.Method);
        if (user.Role < needed)
        {
            throw new InvalidOperationException($"The tool '{tool}' takes the role {needed}, and the person's role is {user.Role}.");
        }

        JsonObject given;
        try
        {
            given = JsonNode.Parse(input) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            throw new ArgumentException($"The input of the tool '{tool}' is a JSON object.");
        }

        if (binding.MaxLimit is { } most
            && given["limit"] is JsonValue limit
            && limit.TryGetValue<double>(out var asked)
            && (asked > most || asked < 1))
        {
            throw new ArgumentException($"'limit' is from 1 to {most}. To read more, read the next page with 'offset'.");
        }

        // What the route names is taken from the input for it. Everything else is the body of a
        // request that has one, under the name the body has for it, and the query of one that has none.
        var route = new RouteValueDictionary();
        var path = new StringBuilder(AbcDwApi.BasePath);
        foreach (var segment in binding.Route.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path.Append('/');
            if (segment.StartsWith('{'))
            {
                var name = segment.Trim('{', '}').Split(':')[0];
                var value = TextOf(given[name], name) ?? throw new ArgumentException($"The tool '{tool}' needs '{name}'.");
                route[name] = value;
                path.Append(Uri.EscapeDataString(value));
            }
            else
            {
                path.Append(segment);
            }
        }

        var query = QueryString.Empty;
        JsonObject? body = binding.HasBody ? [] : null;
        foreach (var (name, value) in given)
        {
            if (route.ContainsKey(name))
            {
                continue;
            }

            if (body is not null && !binding.InQuery.Contains(name))
            {
                body[binding.InBodyAs.GetValueOrDefault(name, name)] = value?.DeepClone();
                continue;
            }

            foreach (var each in value is JsonArray many ? many.ToArray() : [value])
            {
                if (TextOf(each, name) is { } text)
                {
                    query = query.Add(name, text);
                }
            }
        }

        if (preview)
        {
            query = query.Add("preview", "true");
        }

        if (!preview && !string.IsNullOrWhiteSpace(comment))
        {
            if (body is not null && binding.CommentIn == AgentToolComment.Body)
            {
                body["comment"] = comment;
            }
            else if (binding.CommentIn == AgentToolComment.Query)
            {
                query = query.Add("comment", comment);
            }
        }

        if (!preview && acceptWarnings && body is not null && binding.WarningsAcceptedAs is { } accepted)
        {
            body[accepted] = true;
        }

        await using var scope = scopes.CreateAsyncScope();
        using var answer = new MemoryStream();
        var http = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = ApiUser.PrincipalOf(user.Name, user.Role),
            RequestAborted = cancellationToken,
        };
        http.Request.Method = binding.Method;
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("localhost");
        http.Request.Path = path.ToString();
        http.Request.QueryString = query;
        http.Request.RouteValues = route;
        http.Request.Headers[ApiAccess.RequestHeader] = "agent";
        if (body is not null)
        {
            var sent = Encoding.UTF8.GetBytes(body.ToJsonString());
            http.Request.Body = new MemoryStream(sent);
            http.Request.ContentType = "application/json";
            http.Request.ContentLength = sent.Length;
            http.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        }

        http.Response.Body = answer;
        http.SetEndpoint(endpoint);

        await endpoint.RequestDelegate!(http);
        await http.Response.BodyWriter.FlushAsync(cancellationToken);
        return new AgentToolAnswer(http.Response.StatusCode, Encoding.UTF8.GetString(answer.ToArray()), http.Response.ContentType);
    }

    /// <summary>Says that a request made inside the host has a body, which a request from outside says by how it is sent.</summary>
    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    /// <summary>The endpoints the tools are bound to, read once, when the tools are first asked for: by then every endpoint is mapped.</summary>
    private sealed record Bound(AgentToolCatalog Catalog, IReadOnlyDictionary<string, (AgentToolBinding Binding, RouteEndpoint Endpoint)> Tools);

    private static Bound Bind(EndpointDataSource endpoints)
    {
        var mapped = endpoints.Endpoints.OfType<RouteEndpoint>().ToArray();
        var tools = new Dictionary<string, (AgentToolBinding, RouteEndpoint)>();
        var entries = new List<AgentToolEntry>();
        foreach (var binding in Bindings)
        {
            var path = AbcDwApi.BasePath + binding.Route;
            var endpoint = mapped.FirstOrDefault(each =>
                    string.Equals(each.RoutePattern.RawText?.TrimEnd('/'), path.TrimEnd('/'), StringComparison.Ordinal)
                    && each.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(binding.Method) == true)
                ?? throw new InvalidOperationException(
                    $"The agent's tool '{binding.Name}' is bound to {binding.Method} {path}, which is no endpoint of the API.");
            tools.Add(binding.Name, (binding, endpoint));
            entries.Add(new AgentToolEntry
            {
                Name = binding.Name,
                Area = binding.Area,
                Summary = binding.Summary,
                Details = binding.Details,
                InputSchema = binding.InputSchema,
                Role = RoleOf(endpoint, binding.Method),
                Changes = binding.Changes,
            });
        }

        return new Bound(new AgentToolCatalog(Areas, entries), tools);
    }

    /// <summary>The role an endpoint asks of whoever sends it a request of a method.</summary>
    private static UserRole RoleOf(Endpoint endpoint, string method)
    {
        var access = endpoint.Metadata.GetMetadata<ApiAccess>() ?? ApiAccess.Data;
        return HttpMethods.IsGet(method) ? access.Read : access.Change;
    }

    /// <summary>A value of the input as it is written in an address. Null for no value.</summary>
    private static string? TextOf(JsonNode? value, string name) => value switch
    {
        null => null,
        JsonValue one when one.TryGetValue<string>(out var text) => text,
        JsonValue one when one.TryGetValue<bool>(out var flag) => flag ? "true" : "false",
        JsonValue one when one.TryGetValue<long>(out var whole) => whole.ToString(CultureInfo.InvariantCulture),
        JsonValue one when one.TryGetValue<double>(out var number) => number.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"'{name}' is a text, a number, or a list of them."),
    };

    /// <summary>What is given of an answer where it is long: its beginning, and that it was cut.</summary>
    public static string Cut(string said) => said.Length <= MaxResultLength
        ? said
        : said[..MaxResultLength] +
          $"\n[The answer was longer than {MaxResultLength:N0} characters and is cut off here. Ask for less at a time: fewer rows, or a filter.]";

    /// <summary>
    /// Runs tools for the agent in one chat of a user: a tool that reads is asked, and one
    /// that changes is proposed or made, by the mode the chat is in at that moment.
    /// </summary>
    private sealed class Runner(AgentTools tools, string userName, Guid chatId) : IAgentToolRunner
    {
        public async Task<AgentToolOutcome> RunAsync(
            AgentToolEntry tool, string input, string? why, CancellationToken cancellationToken = default)
        {
            if (tools.Find(tool.Name) is not { } binding)
            {
                return Refused($"There is no tool '{tool.Name}'.");
            }

            // Who the user is, and what they may do, is asked each time: a role that was taken
            // from them, or their being kept out, holds from the next call on, also in an
            // answer that is being written.
            var user = await new UserController(tools._sql).FindAsync(userName, cancellationToken: cancellationToken);
            if (user is not { IsEnabled: true })
            {
                return Refused("The person whose chat this is may no longer sign in, so nothing is read or done for them.");
            }

            try
            {
                if (!binding.Changes)
                {
                    var read = await tools.SendAsync(tool.Name, input, user, cancellationToken: cancellationToken);
                    return read.IsDone ? new AgentToolOutcome(Cut(read.Said.Length == 0 ? "Done." : read.Said)) : Refused(read.Why);
                }

                // The mode is asked with every change: a chat that was set back to manual while an
                // answer is written has its next change proposed, and not made.
                var mode = await new AgentChatController(tools._sql).GetModeAsync(chatId, userName, cancellationToken);
                return mode == AgentChatMode.Auto
                    ? await MakeAsync(binding, input, why, user, cancellationToken)
                    : await ProposeAsync(binding, input, user, cancellationToken);
            }
            catch (BadHttpRequestException unreadable)
            {
                // What the endpoint could not read of the request, such as an ID that is none.
                return Refused(unreadable.InnerException is { } cause ? $"{unreadable.Message} {cause.Message}" : unreadable.Message);
            }
            catch (Exception wrong) when (wrong is ArgumentException or InvalidOperationException)
            {
                return Refused(wrong.Message);
            }
            catch (Exception failed) when (failed is not OperationCanceledException)
            {
                tools._log.LogError(failed, "The agent's tool {Tool} failed for {User}.", tool.Name, userName);
                return Refused("The deployment failed to answer this call. The host's log says why.");
            }
        }

        /// <summary>
        /// Answers the use of a tool that changes something in a chat in manual mode: nothing
        /// is changed. Where the endpoint can say what the change would do, it is asked, so
        /// that a change that cannot be made is told to the agent at once and never put to
        /// the user.
        /// </summary>
        private async Task<AgentToolOutcome> ProposeAsync(
            AgentToolBinding binding, string input, User user, CancellationToken cancellationToken)
        {
            var proposal = new JsonObject { ["proposed"] = true };
            if (await LookOverAsync(binding, input, user, proposal, "wouldDo", cancellationToken) is { } refusal)
            {
                return refusal;
            }

            proposal["note"] = ProposalNote;
            return new AgentToolOutcome(proposal.ToJsonString()) { IsProposal = true };
        }

        /// <summary>
        /// Answers the use of a tool that changes something in a chat in auto mode: the change
        /// is made, as the user, by the endpoint the tool stands for. It is looked over first
        /// as a proposal is, so that the agent is told the same of a change that cannot be
        /// made, and what the preview warned of is accepted, since nobody is asked.
        /// </summary>
        private async Task<AgentToolOutcome> MakeAsync(
            AgentToolBinding binding, string input, string? why, User user, CancellationToken cancellationToken)
        {
            var change = new JsonObject { ["made"] = true };
            if (await LookOverAsync(binding, input, user, change, "did", cancellationToken) is { } refusal)
            {
                return refusal;
            }

            var made = await tools.SendAsync(
                binding.Name, input, user, comment: ReasonOf(why), acceptWarnings: true, cancellationToken: cancellationToken);
            if (!made.IsDone)
            {
                return Refused(made.Why);
            }

            tools._log.LogInformation("The agent made the change {Tool} for {User} in auto mode.", binding.Name, userName);
            change["answered"] = Cut(made.Said.Length == 0 ? "Done." : made.Said);
            change["note"] = MadeNote;
            return new AgentToolOutcome(change.ToJsonString()) { IsChange = true };
        }

        /// <summary>
        /// Asks the endpoint what a change would do, where it can say, and writes that into
        /// what the agent is answered. Answers with a refusal for a change that cannot be
        /// made, and with nothing for one that can.
        /// </summary>
        /// <param name="said">What the agent is answered, which is added to.</param>
        /// <param name="stepsAs">The name under which the steps of the change are written.</param>
        private async Task<AgentToolOutcome?> LookOverAsync(
            AgentToolBinding binding, string input, User user, JsonObject said, string stepsAs, CancellationToken cancellationToken)
        {
            if (binding.Preview == AgentToolPreview.None)
            {
                return null;
            }

            var previewed = await tools.SendAsync(binding.Name, input, user, preview: true, cancellationToken: cancellationToken);
            if (!previewed.IsDone)
            {
                return Refused(previewed.Why);
            }

            var would = JsonNode.Parse(previewed.Said) as JsonObject ?? [];
            if (binding.Preview == AgentToolPreview.Plan)
            {
                if (would["wouldSucceed"]?.GetValue<bool>() != true)
                {
                    return Refused($"This change cannot be made. {would["failureReason"]?.GetValue<string>()}");
                }

                said[stepsAs] = new JsonArray(
                    (would["steps"] as JsonArray ?? []).Select(step => (JsonNode?)step?["description"]?.GetValue<string>()).ToArray());
                if (would["warnings"] is JsonArray { Count: > 0 } warnings)
                {
                    said["warnings"] = warnings.DeepClone();
                }

                return null;
            }

            if (would["problems"] is JsonArray { Count: > 0 } problems)
            {
                return Refused($"This import cannot be made. What keeps it from being made: {problems.ToJsonString()}");
            }

            foreach (var count in new[] { "rows", "added", "changed", "unchanged", "removed" })
            {
                said[count] = would[count]?.DeepClone();
            }

            return null;
        }

        /// <summary>
        /// Why a change that the agent made in auto mode is made, as the history keeps it: that
        /// the agent made it, and what the agent said of why, as far as a reason has room for.
        /// </summary>
        private static string ReasonOf(string? why)
        {
            var said = string.Join(' ', (why ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var reason = said.Length == 0 ? $"{AutoReason}." : $"{AutoReason}: {said}";
            return reason.Length <= SqlContext.MaxCommentLength ? reason : reason[..SqlContext.MaxCommentLength];
        }

        private static AgentToolOutcome Refused(string why) => new(why, IsError: true);
    }

    private readonly ISqlDbController _sql = sql;
    private readonly ILogger<AgentTools> _log = log;
}

/// <summary>What an endpoint answered a request that a tool stands for.</summary>
/// <param name="Status">The status of the answer.</param>
/// <param name="Said">What it said, as text, which is JSON unless it is empty.</param>
/// <param name="ContentType">The kind of content it said that is, or null when it said none.</param>
internal sealed record AgentToolAnswer(int Status, string Said, string? ContentType)
{
    /// <summary>Whether the endpoint did what it was asked.</summary>
    public bool IsDone => Status is >= 200 and < 300;

    /// <summary>
    /// What an answer that refuses says of why: the words of its problem, when it is one,
    /// and under them each thing the problem lists as wrong, with where it is, which is what
    /// says what to put right.
    /// </summary>
    public string Why
    {
        get
        {
            try
            {
                if (JsonNode.Parse(Said) is JsonObject problem
                    && (problem["detail"] ?? problem["title"]) is JsonValue why
                    && why.TryGetValue<string>(out var words))
                {
                    static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
                    var listed = new[] { "errors", "diagnostics" }
                        .SelectMany(name => problem[name] as JsonArray ?? [])
                        .OfType<JsonObject>()
                        .Select(each => (Path: Text(each["path"]), Message: Text(each["message"])))
                        .Where(each => each.Message is not null)
                        .Select(each => each.Path is null ? $"\n- {each.Message}" : $"\n- {each.Path}: {each.Message}");
                    return AgentTools.Cut(words + string.Concat(listed));
                }
            }
            catch (JsonException)
            {
                // No problem document: what was said is what there is.
            }

            return Said.Length > 0 ? AgentTools.Cut(Said) : $"The deployment refused the call ({Status}).";
        }
    }
}

/// <summary>A tool of the agent as it is bound to the API: an endpoint under a name, with what it does and what it takes.</summary>
/// <remarks>
/// What the tool takes is one JSON object. A property that the route names, such as <c>id</c>,
/// fills its place in the address. Every other property is the body of a request that has
/// one, under its own name unless <see cref="AgentToolBinding.InBodyAs"/> gives it another,
/// and is sent in the query of one that has none, a list as the same name several times.
/// </remarks>
/// <param name="Name">What the tool is called.</param>
/// <param name="Area">The area it is in, by its name.</param>
/// <param name="Method">The method of the endpoint, such as <c>GET</c>.</param>
/// <param name="Route">The route of the endpoint under the API, as it is mapped, such as <c>/references/{id}/rows</c>.</param>
/// <param name="Summary">What it does, in a line.</param>
/// <param name="InputSchema">What it takes, as a JSON Schema of an object.</param>
internal sealed record AgentToolBinding(string Name, string Area, string Method, string Route, string Summary, string InputSchema)
{
    /// <summary>What more there is to know to use the tool well, or null.</summary>
    public string? Details { get; init; }

    /// <summary>The most rows the tool reads in one call, for a tool that reads a page of rows with <c>limit</c>. Null for any other.</summary>
    public int? MaxLimit { get; init; }

    /// <summary>
    /// Whether the tool changes something: its endpoint is asked with any method but GET, and
    /// is not said to change nothing. Such a tool is proposed, and not run for the agent.
    /// </summary>
    public bool Changes => !HttpMethods.IsGet(Method) && !ChangesNothing;

    /// <summary>
    /// Whether the endpoint changes nothing although it is no GET: it is one only because the
    /// request carries SQL, to be looked at or tried. Such a tool is run when the agent uses
    /// it, and takes the role the endpoint asks of whoever changes something.
    /// </summary>
    public bool ChangesNothing { get; init; }

    /// <summary>The properties of the input that are sent in the query although the request has a body, such as how many rows to read.</summary>
    public IReadOnlySet<string> InQuery { get; init; } = new HashSet<string>();

    /// <summary>
    /// The property of the body by which the endpoint is told that what its preview warned of
    /// is accepted, such as that tables are cleared. It is not the agent's to set: it is set
    /// when whoever confirms the change accepted the warnings they were shown. Null for an
    /// endpoint that asks no such thing.
    /// </summary>
    public string? WarningsAcceptedAs { get; init; }

    /// <summary>Whether the request the tool stands for has a body.</summary>
    public bool HasBody => HttpMethods.IsPost(Method) || HttpMethods.IsPut(Method) || HttpMethods.IsPatch(Method);

    /// <summary>What the endpoint answers when it is asked with <c>?preview=true</c> what a change would do.</summary>
    public AgentToolPreview Preview { get; init; }

    /// <summary>Where the endpoint reads why a change is made, which whoever confirms it can say.</summary>
    public AgentToolComment CommentIn { get; init; }

    /// <summary>Whether the endpoint keeps why a change is made. Where it does not, whoever confirms the change is not asked.</summary>
    public bool KeepsWhy => CommentIn != AgentToolComment.None;

    /// <summary>
    /// What the body of the request calls a property of the input, by the name the input has
    /// for it, where the two differ. That is where the address and the body each hold
    /// something of the same name: a dataset is registered under <c>/data-sources/{id}</c>,
    /// with the ID of the dataset as the <c>id</c> of the body.
    /// </summary>
    public IReadOnlyDictionary<string, string> InBodyAs { get; init; } = new Dictionary<string, string>();
}

/// <summary>What an endpoint that changes something says when it is asked what the change would do.</summary>
public enum AgentToolPreview
{
    /// <summary>It cannot be asked: the change is seen for what it is, and made or not.</summary>
    None,

    /// <summary>The steps the change is made of, whether they would succeed, and what it would cost beyond what was asked: a <see cref="PreviewDto"/>.</summary>
    Plan,

    /// <summary>How many rows an import would add, change, and remove, or what keeps it from being made: an <see cref="ImportRowsResultDto"/>.</summary>
    Import,
}

/// <summary>Where an endpoint that changes something reads why the change is made.</summary>
internal enum AgentToolComment
{
    /// <summary>Nowhere: it keeps no reason.</summary>
    None,

    /// <summary>In the body of the request, as <c>comment</c>.</summary>
    Body,

    /// <summary>In the query of the request, as <c>comment</c>.</summary>
    Query,
}
