using AbcDw;
using AbcDw.Host;
using AbcDw.Server;

// The host is the one runnable application: it reads the configuration, connects to the
// deployment's database with the engine the configuration names, and serves the API and the
// front end from the same address.

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddAbcDwApi();
builder.Services.AddSingleton(_ => DatabaseSettings.CreateController(builder.Configuration));

var app = builder.Build();

// A mistake in the configuration stops the host as it starts, not at the first request.
app.Services.GetRequiredService<ISqlDbController>();

// The front end is built into wwwroot. Any path that is not a file or part of the API is a
// page of the front end, which does its own routing.
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapAbcDwApi();
app.MapFallbackToFile("index.html");

app.Run();
