using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using RentalService.Models;
using RentalService.Services;

namespace RentalService.WebSockets;

public sealed class RentalWebSocketHub
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<string, ClientConnection> _clients = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _subscriptions =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ILogger<RentalWebSocketHub> _logger;

    public RentalWebSocketHub(ILogger<RentalWebSocketHub> logger)
    {
        _logger = logger;
    }

    public async Task HandleClientAsync(WebSocket socket, CreditsGateway creditsGateway, CancellationToken ct)
    {
        var clientId = Guid.NewGuid().ToString("N");
        var client = new ClientConnection(clientId, socket);
        _clients[clientId] = client;

        _logger.LogInformation("WebSocket client connected: {ClientId}", clientId);

        var buffer = new byte[4096];
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var messageText = await ReceiveTextMessageAsync(socket, buffer, ct);
                if (messageText is null)
                {
                    break;
                }

                await ProcessCommandAsync(client, messageText, creditsGateway, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutting down.
        }
        catch (WebSocketException ex)
        {
            _logger.LogDebug(ex, "WebSocket connection closed abruptly: {ClientId}", clientId);
        }
        finally
        {
            RemoveClient(clientId);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
                }
                catch
                {
                    // Ignore close handshake errors on disconnect.
                }
            }

            client.Dispose();
            _logger.LogInformation("WebSocket client disconnected: {ClientId}", clientId);
        }
    }

    public async Task BroadcastAsync(RentalBroadcastEvent payload, CancellationToken ct = default)
    {
        if (!_subscriptions.TryGetValue(payload.ResourceId, out var subscribers) || subscribers.IsEmpty)
        {
            return;
        }

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);

        var tasks = new List<Task>();
        foreach (var clientId in subscribers.Keys)
        {
            if (!_clients.TryGetValue(clientId, out var client) || client.Socket.State != WebSocketState.Open)
            {
                subscribers.TryRemove(clientId, out _);
                continue;
            }

            tasks.Add(SendSafeAsync(client, bytes, ct));
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks);
        }
    }

    private async Task ProcessCommandAsync(
        ClientConnection client,
        string rawJson,
        CreditsGateway creditsGateway,
        CancellationToken ct)
    {
        ClientCommand? command;
        try
        {
            command = JsonSerializer.Deserialize<ClientCommand>(rawJson, JsonOptions);
        }
        catch (JsonException)
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                message = "Invalid JSON payload. Expected {\"action\":\"subscribe\",\"resourceId\":\"4279-R1\"}."
            }, ct);
            return;
        }

        if (command is null || string.IsNullOrWhiteSpace(command.Action))
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                message = "Missing required field 'action'."
            }, ct);
            return;
        }

        var action = command.Action.Trim().ToLowerInvariant();
        var resourceId = command.ResourceId?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(resourceId))
        {
            await SendJsonAsync(client, new
            {
                type = "error",
                message = "Missing required field 'resourceId'."
            }, ct);
            return;
        }

        switch (action)
        {
            case "subscribe":
                var availability = await creditsGateway.GetAvailabilityAsync(resourceId, ct);
                if (!availability.IsSuccess || availability.Value is null)
                {
                    await SendJsonAsync(client, new
                    {
                        type = "error",
                        action = "subscribe",
                        resourceId,
                        message = availability.Message
                    }, ct);
                    return;
                }

                var canonicalResourceId = availability.Value.ResourceId;
                var bucket = _subscriptions.GetOrAdd(canonicalResourceId, _ => new ConcurrentDictionary<string, byte>());
                bucket[client.Id] = 0;

                await SendJsonAsync(client, new
                {
                    type = "ack",
                    action = "subscribe",
                    resourceId = canonicalResourceId,
                    remainingCapacity = availability.Value.RemainingCapacity,
                    message = $"Subscribed to updates for '{canonicalResourceId}'."
                }, ct);
                break;

            case "unsubscribe":
                if (_subscriptions.TryGetValue(resourceId, out var existingBucket))
                {
                    existingBucket.TryRemove(client.Id, out _);
                }

                await SendJsonAsync(client, new
                {
                    type = "ack",
                    action = "unsubscribe",
                    resourceId,
                    message = $"Unsubscribed from updates for '{resourceId}'."
                }, ct);
                break;

            default:
                await SendJsonAsync(client, new
                {
                    type = "error",
                    message = $"Unsupported action '{command.Action}'. Allowed actions: subscribe, unsubscribe."
                }, ct);
                break;
        }
    }

    private void RemoveClient(string clientId)
    {
        _clients.TryRemove(clientId, out _);
        foreach (var bucket in _subscriptions.Values)
        {
            bucket.TryRemove(clientId, out _);
        }
    }

    private static async Task<string?> ReceiveTextMessageAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }
    }

    private Task SendJsonAsync(ClientConnection client, object payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        return SendSafeAsync(client, bytes, ct);
    }

    private async Task SendSafeAsync(ClientConnection client, byte[] bytes, CancellationToken ct)
    {
        await client.SendLock.WaitAsync(ct);
        try
        {
            if (client.Socket.State == WebSocketState.Open)
            {
                await client.Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to send WebSocket frame to client {ClientId}", client.Id);
        }
        finally
        {
            client.SendLock.Release();
        }
    }

    private sealed record ClientCommand(string? Action, string? ResourceId);

    private sealed class ClientConnection : IDisposable
    {
        public string Id { get; }
        public WebSocket Socket { get; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public ClientConnection(string id, WebSocket socket)
        {
            Id = id;
            Socket = socket;
        }

        public void Dispose() => SendLock.Dispose();
    }
}
