using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

var url = GetArg(args, "--url") ?? Environment.GetEnvironmentVariable("WS_URL") ?? "ws://localhost:8080/ws/rentals";
var resourceId = GetArg(args, "--resource") ?? "4279-R1";
var token = GetArg(args, "--token") ?? Environment.GetEnvironmentVariable("JWT_TOKEN");
var maxMessagesText = GetArg(args, "--max-messages");
var timeoutSecondsText = GetArg(args, "--timeout-seconds");

var maxMessages = int.TryParse(maxMessagesText, out var parsedMax) && parsedMax > 0 ? parsedMax : 0;
var timeoutSeconds = int.TryParse(timeoutSecondsText, out var parsedTimeout) && parsedTimeout > 0 ? parsedTimeout : 60;

if (string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("ERROR: Provide a JWT token via --token <jwt> or JWT_TOKEN environment variable.");
    Console.Error.WriteLine("Usage: dotnet run --project clients/WsClient -- --url ws://localhost:8080/ws/rentals --resource 4279-R1 --token <jwt> [--max-messages 2] [--timeout-seconds 30]");
    return 1;
}

using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var socket = new ClientWebSocket();
socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");

Console.WriteLine($"Connecting to {url} ...");
try
{
    await socket.ConnectAsync(new Uri(url), cts.Token);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"WebSocket handshake failed: {ex.Message}");
    return 2;
}

var subscribePayload = JsonSerializer.Serialize(new
{
    action = "subscribe",
    resourceId
});

await socket.SendAsync(
    Encoding.UTF8.GetBytes(subscribePayload),
    WebSocketMessageType.Text,
    endOfMessage: true,
    cts.Token);

Console.WriteLine($"Sent: {subscribePayload}");
Console.WriteLine("Listening for JSON messages (Ctrl+C to exit)...");

var buffer = new byte[4096];
var received = 0;

try
{
    while (socket.State == WebSocketState.Open && !cts.IsCancellationRequested)
    {
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                Console.WriteLine("Server closed connection.");
                return 0;
            }
            stream.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        var text = Encoding.UTF8.GetString(stream.ToArray());
        Console.WriteLine($"[{DateTimeOffset.UtcNow:O}] Received: {text}");
        received++;

        if (maxMessages > 0 && received >= maxMessages)
        {
            break;
        }
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine("Listener stopped (timeout or cancelled).");
}
finally
{
    if (socket.State == WebSocketState.Open)
    {
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client done", CancellationToken.None);
    }
}

return 0;

static string? GetArg(string[] argv, string name)
{
    for (var i = 0; i < argv.Length - 1; i++)
    {
        if (string.Equals(argv[i], name, StringComparison.OrdinalIgnoreCase))
        {
            return argv[i + 1];
        }
    }
    return null;
}
