using Serilog;
using TLogin.Server;

// "sso ..." manages the login tokens instead of running the server.
if (args is ["sso", .. var ssoArgs])
{
    var config = Host.CreateApplicationBuilder().Configuration;
    return await SsoCommand.RunAsync(ssoArgs, config.GetSection("Login").Get<LoginServerOptions>()?.Db ?? new());
}

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders(); // Serilog is the sole sink (avoids duplicate console lines)
builder.Services.AddSerilog((services, lc) => lc
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());

builder.Services.Configure<LoginServerOptions>(builder.Configuration.GetSection("Login"));
builder.Services.AddHostedService<LoginWorker>();

var host = builder.Build();
host.Run();
return 0;
