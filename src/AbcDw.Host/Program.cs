using AbcDw;
using AbcDw.Host;
using AbcDw.Server;

// The host is the one runnable application: it reads the configuration, connects to the
// deployment's database with the engine the configuration names, and serves the API and the
// front end from the same address. It also says which providers the agent can be answered by.

var builder = WebApplication.CreateBuilder(args);

// What the deployment is given for its secrets is read before anything else, since the
// password of the database can be one of them. A mistake in it stops the host here, and so
// does having no key to encrypt secrets with, anywhere but in development. So does a mistake
// in what the host is told of how it is reached over HTTPS, of whether it starts the
// refreshes that schedules say are due, or of the limit on the directories it reads data from.
var secrets = SecretSettings.Read(builder.Configuration, builder.Environment);
var https = HttpsSettings.Read(builder.Configuration, builder.Environment);

builder.Services.AddSingleton(secrets);
builder.Services.AddSingleton(RefreshScheduleSettings.Read(builder.Configuration));
builder.Services.AddSingleton(DirectorySettings.Read(builder.Configuration, builder.Environment, secrets));
builder.Services.AddAbcDwHttps(https);
builder.Services.AddAbcDwApi();
builder.Services.AddSingleton(_ => DatabaseSettings.CreateController(builder.Configuration, secrets.Provided));

// The providers the agent can be answered by. Which of them answers, with which model and
// which key, is the deployment's to say on the Administration page, and none is asked before.
var agents = AgentProviderSettings.Read(builder.Configuration);
foreach (var provider in agents.Providers)
{
    builder.Services.AddSingleton(provider);
}

var app = builder.Build();

// A mistake in the configuration stops the host as it starts, not at the first request.
app.Services.GetRequiredService<ISqlDbController>();
if (agents.AreScripted)
{
    app.Logger.LogWarning(
        "This host answers for the agent from the script in the setting '{Setting}', and asks no provider. " +
        "Nothing it says for the agent was said by a model.",
        AgentProviderSettings.ScriptSetting);
}

// Whether a request is answered at all comes first: one from another machine that did not
// come over HTTPS is not. The front end is built into wwwroot. Any path that is not a file or
// part of the API is a page of the front end, which does its own routing.
app.UseAbcDwHttps();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapAbcDwApi();
app.MapFallbackToFile("index.html");

// Which addresses the host listens on is certain only once it listens, whichever settings
// said so. Outside development a host that other machines could reach over plain HTTP, with
// no certificate and no proxy in front of it, stops again at once and says what to set.
await app.StartAsync();
try
{
    https.CheckAddresses(app.Urls);
}
catch
{
    await app.StopAsync();
    throw;
}

await app.WaitForShutdownAsync();
