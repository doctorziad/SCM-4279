using CreditsService.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

var configuredPort = Environment.GetEnvironmentVariable("GRPC_PORT")
    ?? builder.Configuration["Grpc:Port"]
    ?? "50051";

// Only bind explicit HTTP/2 endpoint when ASPNETCORE_URLS is not overriding listener setup (e.g. integration tests).
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"))
    && int.TryParse(configuredPort, out var port))
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(port, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http2;
        });
    });
}

// Capacities and business rule limits come from assignment-config.json (one place to change them).
builder.Services.AddSingleton(CreditsStore.FromAssignmentConfig());
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<CreditsGrpcService>();
app.MapGet("/", () => "credits-service-4279 (gRPC HTTP/2). Use a gRPC client to communicate.");

app.Run();

public partial class Program { }
