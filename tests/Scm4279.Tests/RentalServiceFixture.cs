extern alias CreditsSvc;
extern alias RentalSvc;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using CoreWCF.Description;
using CreditsSvc::CreditsService.Services;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using RentalSvc::RentalService.Controllers;
using RentalSvc::RentalService.Models;
using RentalSvc::RentalService.Services;
using RentalSvc::RentalService.Soap;
using RentalSvc::RentalService.WebSockets;
using Xunit;

using ProtoCreditsClient = RentalSvc::CreditsService.Contracts.CreditsManager.CreditsManagerClient;

namespace Scm4279.Tests;

public sealed class RentalServiceFixture : IAsyncLifetime
{
    public const string Issuer = "scm-4279-test-issuer";
    public const string Audience = "scm-4279-test-api";

    // Ephemeral random signing key generated per test run (never hardcoded secrets).
    public string SigningKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private WebApplication? _creditsApp;
    private WebApplication? _rentalApp;

    public string CreditsBaseUrl { get; private set; } = string.Empty;
    public string RentalBaseUrl { get; private set; } = string.Empty;
    public string RentalWsUrl => RentalBaseUrl.Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase) + "/ws/rentals";
    public HttpClient Http { get; private set; } = default!;

    public async Task InitializeAsync()
    {
        AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

        _creditsApp = await StartCreditsHostAsync();
        CreditsBaseUrl = GetAddress(_creditsApp);

        _rentalApp = await StartRentalHostAsync(CreditsBaseUrl);
        RentalBaseUrl = GetAddress(_rentalApp);
        Http = new HttpClient { BaseAddress = new Uri(RentalBaseUrl) };
    }

    public async Task DisposeAsync()
    {
        Http.Dispose();
        if (_rentalApp is not null)
        {
            await _rentalApp.StopAsync();
            await _rentalApp.DisposeAsync();
        }
        if (_creditsApp is not null)
        {
            await _creditsApp.StopAsync();
            await _creditsApp.DisposeAsync();
        }
    }

    public string CreateToken(
        string role = "Admin",
        string? issuer = null,
        string? audience = null,
        string? signingKey = null,
        DateTime? expiresUtc = null)
    {
        var keyBytes = Encoding.UTF8.GetBytes(signingKey ?? SigningKey);
        var credentials = new SigningCredentials(new SymmetricSecurityKey(keyBytes), SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var expires = expiresUtc ?? now.AddMinutes(30);
        var notBefore = expires < now ? expires.AddMinutes(-5) : now.AddMinutes(-1);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, $"test-{role.ToLowerInvariant()}"),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new Claim(ClaimTypes.Role, role),
            new Claim("role", role)
        };

        var token = new JwtSecurityToken(
            issuer: issuer ?? Issuer,
            audience: audience ?? Audience,
            claims: claims,
            notBefore: notBefore,
            expires: expires,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public async Task<WebApplication> StartRentalHostAsync(string grpcUrl)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing"
        });

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
            });
        });

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CreditsGrpc:Url"] = grpcUrl,
            ["CreditsGrpc:TimeoutSeconds"] = "2"
        });

        var validationParams = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)),
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(5),
            NameClaimType = JwtRegisteredClaimNames.Sub,
            RoleClaimType = ClaimTypes.Role
        };

        builder.Services.AddSingleton(validationParams);
        builder.Services.AddSingleton<RentalStore>();
        builder.Services.AddSingleton<RentalWebSocketHub>();
        builder.Services.AddScoped<CreditsGateway>();
        builder.Services.AddTransient<RentalAvailabilitySoapService>();

        builder.Services.AddGrpcClient<ProtoCreditsClient>(o =>
        {
            o.Address = new Uri(grpcUrl);
        });

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.TokenValidationParameters = validationParams;
                o.MapInboundClaims = true;
            });

        builder.Services.AddAuthorization();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(RentalsController).Assembly)
            .ConfigureApiBehaviorOptions(options =>
            {
                options.InvalidModelStateResponseFactory = context =>
                {
                    var messages = context.ModelState.Values
                        .SelectMany(v => v.Errors)
                        .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid request body." : e.ErrorMessage);
                    return new BadRequestObjectResult(new ErrorResponse("ValidationError", string.Join(" ", messages), 400));
                };
            });

        builder.Services.AddServiceModelServices();
        builder.Services.AddServiceModelMetadata();
        builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();

        var app = builder.Build();
        app.UseWebSockets();
        app.UseAuthentication();
        app.UseAuthorization();

        app.Map("/ws/rentals", async context =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }

            var auth = context.Request.Headers.Authorization.ToString();
            var token = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? auth["Bearer ".Length..].Trim()
                : context.Request.Query["access_token"].ToString().Trim();

            if (string.IsNullOrWhiteSpace(token))
            {
                context.Response.StatusCode = 401;
                return;
            }

            try
            {
                new JwtSecurityTokenHandler().ValidateToken(token, validationParams, out _);
            }
            catch
            {
                context.Response.StatusCode = 401;
                return;
            }

            var hub = context.RequestServices.GetRequiredService<RentalWebSocketHub>();
            var gateway = context.RequestServices.GetRequiredService<CreditsGateway>();
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            await hub.HandleClientAsync(socket, gateway, context.RequestAborted);
        });

        app.MapControllers();
        ((IApplicationBuilder)app).UseServiceModel(serviceBuilder =>
        {
            serviceBuilder.AddService<RentalAvailabilitySoapService>();
            serviceBuilder.AddServiceEndpoint<RentalAvailabilitySoapService, IRentalAvailabilitySoapService>(
                new BasicHttpBinding(BasicHttpSecurityMode.None),
                "/soap/rental-availability");
            var meta = app.Services.GetRequiredService<ServiceMetadataBehavior>();
            meta.HttpGetEnabled = true;
            meta.HttpsGetEnabled = false;
        });

        await app.StartAsync();
        return app;
    }

    public static async Task<WebApplication> StartCreditsHostAsync(Interceptor? interceptor = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing"
        });

        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
            });
        });

        builder.Services.AddSingleton(_ => CreditsStore.FromAssignmentConfig());
        builder.Services.AddGrpc();
        if (interceptor is not null)
        {
            builder.Services.AddSingleton(interceptor.GetType(), interceptor);
            builder.Services.Configure<Grpc.AspNetCore.Server.GrpcServiceOptions>(o => o.Interceptors.Add(interceptor.GetType()));
        }

        var app = builder.Build();
        app.MapGrpcService<CreditsGrpcService>();
        await app.StartAsync();
        return app;
    }

    public static string GetAddress(WebApplication app)
    {
        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        return addresses?.First() ?? throw new InvalidOperationException("Server address not available.");
    }
}
