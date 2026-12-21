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

var seedSection = builder.Configuration.GetSection("SeedResources").GetChildren();
var seedCapacities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
foreach (var child in seedSection)
{
    if (int.TryParse(child.Value, out var capacity) && capacity > 0)
    {
        seedCapacities[child.Key] = capacity;
    }
}

var minQuantity = builder.Configuration.GetValue("BusinessRule:MinQuantity", CreditsStore.DefaultMinQuantity);
var minDays = builder.Configuration.GetValue("BusinessRule:MinDays", CreditsStore.DefaultMinDays);
var maxDays = builder.Configuration.GetValue("BusinessRule:MaxDays", CreditsStore.DefaultMaxDays);

builder.Services.AddSingleton(_ => new CreditsStore(seedCapacities, minQuantity, minDays, maxDays));
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<CreditsGrpcService>();
app.MapGet("/", () => "credits-service-4279 (gRPC HTTP/2). Use a gRPC client to communicate.");

app.Run();

public partial class Program { }
