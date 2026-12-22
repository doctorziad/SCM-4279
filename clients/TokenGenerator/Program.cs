using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

var options = ParseArgs(args);

var signingKey = options.Key ?? Environment.GetEnvironmentVariable("JWT_SIGNING_KEY");
if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    Console.Error.WriteLine("ERROR: Provide a signing key >= 32 bytes via --key <secret> or JWT_SIGNING_KEY env var.");
    Console.Error.WriteLine("Usage: dotnet run --project clients/TokenGenerator -- [--role Admin|User|both] [--issuer scm-4279-issuer] [--audience scm-4279-api] [--expires-minutes 60] [--sub user-id] [--raw]");
    return 1;
}

var issuer = options.Issuer ?? Environment.GetEnvironmentVariable("JWT_ISSUER") ?? "scm-4279-issuer";
var audience = options.Audience ?? Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? "scm-4279-api";
var expiresMinutes = options.ExpiresMinutes;
var role = options.Role ?? "both";

if (string.Equals(role, "both", StringComparison.OrdinalIgnoreCase))
{
    var adminToken = CreateToken(signingKey, issuer, audience, options.Subject ?? "scm-4279-admin", "Admin", expiresMinutes);
    var userToken = CreateToken(signingKey, issuer, audience, options.Subject ?? "scm-4279-user", "User", expiresMinutes);

    var output = new
    {
        issuer,
        audience,
        expiresMinutes,
        adminToken,
        userToken
    };

    Console.WriteLine(JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

if (!string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
    && !string.Equals(role, "User", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine($"ERROR: Unsupported role '{role}'. Use Admin, User, or both.");
    return 1;
}

var normalizedRole = string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase) ? "Admin" : "User";
var defaultSub = normalizedRole == "Admin" ? "scm-4279-admin" : "scm-4279-user";
var token = CreateToken(signingKey, issuer, audience, options.Subject ?? defaultSub, normalizedRole, expiresMinutes);

if (options.Raw)
{
    Console.Write(token);
}
else
{
    var output = new
    {
        role = normalizedRole,
        subject = options.Subject ?? defaultSub,
        issuer,
        audience,
        expiresMinutes,
        token
    };
    Console.WriteLine(JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true }));
}

return 0;

static string CreateToken(string signingKey, string issuer, string audience, string subject, string role, int expiresMinutes)
{
    var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
    var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    var now = DateTime.UtcNow;
    var expires = now.AddMinutes(expiresMinutes);
    var notBefore = expires < now ? expires.AddMinutes(-5) : now.AddMinutes(-1);

    var claims = new[]
    {
        new Claim(JwtRegisteredClaimNames.Sub, subject),
        new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        new Claim(ClaimTypes.Role, role),
        new Claim("role", role)
    };

    var token = new JwtSecurityToken(
        issuer: issuer,
        audience: audience,
        claims: claims,
        notBefore: notBefore,
        expires: expires,
        signingCredentials: credentials);

    return new JwtSecurityTokenHandler().WriteToken(token);
}

static CliOptions ParseArgs(string[] argv)
{
    var opts = new CliOptions();
    for (var i = 0; i < argv.Length; i++)
    {
        switch (argv[i].ToLowerInvariant())
        {
            case "--key" when i + 1 < argv.Length:
                opts.Key = argv[++i];
                break;
            case "--issuer" when i + 1 < argv.Length:
                opts.Issuer = argv[++i];
                break;
            case "--audience" when i + 1 < argv.Length:
                opts.Audience = argv[++i];
                break;
            case "--role" when i + 1 < argv.Length:
                opts.Role = argv[++i];
                break;
            case "--sub" when i + 1 < argv.Length:
                opts.Subject = argv[++i];
                break;
            case "--expires-minutes" when i + 1 < argv.Length && int.TryParse(argv[++i], out var mins):
                opts.ExpiresMinutes = mins;
                break;
            case "--raw":
                opts.Raw = true;
                break;
        }
    }

    return opts;
}

sealed class CliOptions
{
    public string? Key { get; set; }
    public string? Issuer { get; set; }
    public string? Audience { get; set; }
    public string? Role { get; set; }
    public string? Subject { get; set; }
    public int ExpiresMinutes { get; set; } = 60;
    public bool Raw { get; set; }
}
