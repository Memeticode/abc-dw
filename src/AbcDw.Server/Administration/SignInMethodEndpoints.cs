using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The endpoints for the deployment's sign-in methods: the ways of signing in besides a
/// password. And for whom a password is taken from.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/sign-in-methods</term><description>Lists the methods by ID, with what each says of its provider, the address to give the provider, and how many users sign in with it, and says what that address is for a method of any ID. Never a secret.</description></item>
/// <item><term>POST /administration/sign-in-methods</term><description>Adds a method.</description></item>
/// <item><term>PUT /administration/sign-in-methods/{id}</term><description>Changes a method: its name, whether it is offered, its secret, what it says of its provider, who it lets in, and for how long. One that stops being offered, or lets in others than before, signs out the users who sign in with it.</description></item>
/// <item><term>DELETE /administration/sign-in-methods/{id}</term><description>Takes a method away, which no user may still sign in with.</description></item>
/// <item><term>POST /administration/sign-in-methods/{id}/try</term><description>Asks the method's provider what it says of itself, to see that the address is one and that the provider answers. A directory whose method reads tickets is also asked, as the account that reads them, whether it takes the account and what it has the account registered for. Nobody is signed in.</description></item>
/// <item><term>GET /administration/password-sign-in</term><description>Says whether a password is taken from administrators alone, and which users have a password that is no administrator's.</description></item>
/// <item><term>PUT /administration/password-sign-in</term><description>Says whom a password is taken from: administrators alone, or every user who has one. Kept for administrators alone, everyone else who signed in with a password is signed out.</description></item>
/// </list>
/// <para>
/// Who signs in with a method is said with the users, at <see cref="UserEndpoints"/>.
/// </para>
/// </remarks>
internal static class SignInMethodEndpoints
{
    public static void MapSignInMethodEndpoints(this IEndpointRouteBuilder api)
    {
        var methods = api.MapGroup("/administration/sign-in-methods").WithMetadata(ApiAccess.Administration);
        methods.MapGet("/", ListAsync);
        methods.MapPost("/", AddAsync);
        methods.MapPut("/{id}", ChangeAsync);
        methods.MapDelete("/{id}", RemoveAsync);
        methods.MapPost("/{id}/try", TryAsync);

        var passwords = api.MapGroup("/administration/password-sign-in").WithMetadata(ApiAccess.Administration);
        passwords.MapGet("/", GetPasswordSignInAsync);
        passwords.MapPut("/", SetPasswordSignInAsync);
    }

    private static async Task<IResult> GetPasswordSignInAsync(
        HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken) =>
        Results.Ok(await DescribePasswordSignInAsync(sql, clock, ApiUser.Context(http), cancellationToken));

    private static async Task<IResult> SetPasswordSignInAsync(
        PasswordSignInRequest request, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.AdministratorsOnly is not { } administratorsOnly)
        {
            return ApiErrors.BadRequest("Whether a password is taken from administrators alone was not said.");
        }

        var context = ApiUser.Context(http);
        await new PasswordSignIn(sql, clock).LimitToAdministratorsAsync(administratorsOnly, context, cancellationToken);
        return Results.Ok(await DescribePasswordSignInAsync(sql, clock, context, cancellationToken));
    }

    private static async Task<PasswordSignInDto> DescribePasswordSignInAsync(
        ISqlDbController sql, TimeProvider clock, SqlContext context, CancellationToken cancellationToken)
    {
        var passwords = new PasswordSignIn(sql, clock);
        var withPassword = (await passwords.ListAsync(context, cancellationToken)).Select(password => password.UserName).ToHashSet();
        return new PasswordSignInDto(
            await passwords.AreForAdministratorsOnlyAsync(cancellationToken),
            (await new UserController(sql).ListAsync(context, cancellationToken))
                .Where(user => user.Role != UserRole.Administrator && withPassword.Contains(user.Name))
                .Select(user => user.Name)
                .ToArray());
    }

    private static async Task<IResult> ListAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var methods = await new SignInMethodController(sql).ListAsync(context, cancellationToken);
        var users = (await new ProviderSignIn(sql).ListAsync(context, cancellationToken))
            .GroupBy(identity => identity.MethodId)
            .ToDictionary(group => group.Key, group => group.Count());
        return Results.Ok(new SignInMethodsDto(
            ProviderSignInEndpoints.CallbackUrlOf(http, "{id}"),
            ProviderSignInEndpoints.ServiceNameOf(http),
            methods
                .Select(method => SignInMethodDto.From(
                    method, ProviderSignInEndpoints.CallbackUrlOf(http, method.Id), users.GetValueOrDefault(method.Id)))
                .ToArray()));
    }

    private static async Task<IResult> AddAsync(
        SignInMethodRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var methods = new SignInMethodController(sql);
        var method = request.ToMethod(request.Id ?? "");
        await methods.AddAsync(method, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/administration/sign-in-methods/{method.Id}",
            await DescribeAsync(method.Id, http, sql, context, cancellationToken));
    }

    private static async Task<IResult> ChangeAsync(
        string id, SignInMethodRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var methods = new SignInMethodController(sql);
        if (await methods.FindAsync(id, context, cancellationToken) is null)
        {
            return NoSuchMethod(id);
        }

        await methods.ChangeAsync(request.ToMethod(id), context, cancellationToken);
        return Results.Ok(await DescribeAsync(id, http, sql, context, cancellationToken));
    }

    private static async Task<IResult> RemoveAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var methods = new SignInMethodController(sql);
        if (await methods.FindAsync(id, context, cancellationToken) is null)
        {
            return NoSuchMethod(id);
        }

        await methods.RemoveAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> TryAsync(
        string id,
        HttpContext http,
        ISqlDbController sql,
        OpenIdConnectProvider provider,
        ActiveDirectoryProvider directory,
        SecretStoreSettings secrets,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new SignInMethodController(sql).FindAsync(id, context, cancellationToken) is not { } method)
        {
            return NoSuchMethod(id);
        }

        if (method.ActiveDirectory is { } where)
        {
            try
            {
                // The password of the account that reads tickets, when the method has one and the deployment has its secret.
                var store = new SecretStore(sql, secrets);
                var passwordIsMissing = method.Secret is not null
                    && (await store.ListAsync(context, cancellationToken)).All(secret => secret.Name != method.Secret);
                var servicePassword = method.Secret is null || passwordIsMissing
                    ? null
                    : await store.GetAsync(method.Secret, cancellationToken: cancellationToken);
                var answered = await directory.AskAsync(where, servicePassword, cancellationToken);
                var serviceName = ProviderSignInEndpoints.ServiceNameOf(http);
                return Results.Ok(new SignInMethodTrialDto(
                    null,
                    null,
                    null,
                    passwordIsMissing,
                    new DirectoryTrialDto(
                        answered.Domain,
                        answered.DomainController,
                        answered.WhyNotTrusted is null,
                        answered.WhyNotTrusted,
                        answered.Certificate.Subject,
                        answered.Certificate.Issuer,
                        answered.Certificate.ExpiresAt,
                        answered.Certificate.Sha256,
                        answered.Certificate.Pem,
                        answered.Service is { } service
                            ? new ServiceAccountTrialDto(
                                service.Account,
                                service.IsTaken,
                                service.Services,
                                serviceName,
                                service.Services.Contains(serviceName, StringComparer.OrdinalIgnoreCase),
                                service.TakesAes)
                            : null)));
            }
            catch (ProviderException unanswered)
            {
                throw new InvalidOperationException($"The directory at {where.Server} did not answer as one. {unanswered.Message}");
            }
        }

        if (method.OpenIdConnect is not { } settings)
        {
            throw new InvalidOperationException($"Sign-in method '{id}' is of the kind {method.Kind}, which has no provider to ask.");
        }

        try
        {
            var said = await provider.AskAsync(settings, cancellationToken);
            var secretIsMissing = method.Secret is not null
                && (await new SecretStore(sql, secrets).ListAsync(context, cancellationToken)).All(secret => secret.Name != method.Secret);
            return Results.Ok(new SignInMethodTrialDto(said.Issuer, said.AuthorizationEndpoint, said.TokenEndpoint, secretIsMissing));
        }
        catch (ProviderException unanswered)
        {
            // Whoever sets a method up is told why, which whoever signs in is not.
            throw new InvalidOperationException($"The provider at {settings.Authority} did not answer as one. {unanswered.Message}");
        }
    }

    private static async Task<SignInMethodDto> DescribeAsync(
        string id, HttpContext http, ISqlDbController sql, SqlContext context, CancellationToken cancellationToken)
    {
        var method = await new SignInMethodController(sql).GetAsync(id, context, cancellationToken);
        var users = (await new ProviderSignIn(sql).ListAsync(context, cancellationToken)).Count(identity => identity.MethodId == id);
        return SignInMethodDto.From(method, ProviderSignInEndpoints.CallbackUrlOf(http, id), users);
    }

    private static IResult NoSuchMethod(string id) => ApiErrors.NotFound($"There is no sign-in method '{id}'.");
}
