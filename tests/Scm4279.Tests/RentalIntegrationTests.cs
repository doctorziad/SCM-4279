extern alias RentalSvc;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RentalSvc::RentalService.Models;
using Xunit;

namespace Scm4279.Tests;

public sealed class RentalIntegrationTests : IClassFixture<RentalServiceFixture>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly RentalServiceFixture _fixture;

    public RentalIntegrationTests(RentalServiceFixture fixture)
    {
        _fixture = fixture;
    }

    private async Task ResetAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/admin/reset");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _fixture.CreateToken("Admin"));
        var res = await _fixture.Http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private HttpRequestMessage Authed(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }
        return req;
    }

    [Fact]
    public async Task CrudLifecycle_AndDuplicateReleaseProtection_WorkEndToEnd()
    {
        await ResetAsync();
        var admin = _fixture.CreateToken("Admin");
        var user = _fixture.CreateToken("User");

        // Create (User allowed): quantity 3 * days 2 = cost 6 -> remaining 4293
        var createRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", user, new
        {
            resourceId = "4279-R1",
            quantity = 3,
            days = 2,
            customerName = "Crew Alpha"
        }));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<RentalRecord>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(6, created!.Cost);
        Assert.Equal(4293, created.RemainingCapacity);

        // Read
        var getRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Get, $"/api/rentals/{created.TransactionId}", user));
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);

        // Update (Admin): quantity 5 * days 3 = cost 15, delta = +9 -> remaining 4284
        var putRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Put, $"/api/rentals/{created.TransactionId}", admin, new
        {
            quantity = 5,
            days = 3,
            customerName = "Crew Alpha Updated"
        }));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var updated = await putRes.Content.ReadFromJsonAsync<RentalUpdateResponse>(JsonOptions);
        Assert.NotNull(updated);
        Assert.Equal(6, updated!.OldCost);
        Assert.Equal(15, updated.NewCost);
        Assert.Equal(9, updated.Delta);
        Assert.Equal(4284, updated.RemainingCapacity);

        // Delete (Admin): releases 15 -> remaining 4299
        var delRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Delete, $"/api/rentals/{created.TransactionId}", admin));
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        var deleted = await delRes.Content.ReadFromJsonAsync<RentalDeleteResponse>(JsonOptions);
        Assert.NotNull(deleted);
        Assert.Equal(15, deleted!.ReleasedCost);
        Assert.Equal(4299, deleted.RemainingCapacity);
        Assert.Equal("cancelled", deleted.EventType);

        // GET after DELETE -> 404
        var getAfterDel = await _fixture.Http.SendAsync(Authed(HttpMethod.Get, $"/api/rentals/{created.TransactionId}", user));
        Assert.Equal(HttpStatusCode.NotFound, getAfterDel.StatusCode);

        // Duplicate DELETE -> 409 Conflict without altering capacity
        var dupDel = await _fixture.Http.SendAsync(Authed(HttpMethod.Delete, $"/api/rentals/{created.TransactionId}", admin));
        Assert.Equal(HttpStatusCode.Conflict, dupDel.StatusCode);

        var soapAfterDup = await CallSoapAvailabilityAsync("4279-R1");
        Assert.Contains("<RemainingCapacity>4299</RemainingCapacity>", soapAfterDup);
    }

    [Theory]
    [InlineData(0, 2, HttpStatusCode.BadRequest)]
    [InlineData(-2, 2, HttpStatusCode.BadRequest)]
    [InlineData(1, 0, HttpStatusCode.BadRequest)]
    [InlineData(1, 5, HttpStatusCode.BadRequest)]
    [InlineData(1, 1, HttpStatusCode.Created)]
    [InlineData(2, 4, HttpStatusCode.Created)]
    public async Task BusinessRuleBoundaries_EnforcedOnCreate(int quantity, int days, HttpStatusCode expected)
    {
        await ResetAsync();
        var user = _fixture.CreateToken("User");

        var res = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", user, new
        {
            resourceId = "4279-R2",
            quantity,
            days
        }));

        Assert.Equal(expected, res.StatusCode);
    }

    [Fact]
    public async Task InsufficientCapacity_Returns409_AndLeavesBothServicesUnchanged()
    {
        await ResetAsync();
        var admin = _fixture.CreateToken("Admin");

        var create = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", admin, new
        {
            resourceId = "4279-R3",
            quantity = 10,
            days = 1
        }));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var record = (await create.Content.ReadFromJsonAsync<RentalRecord>(JsonOptions))!;

        // Too large create -> 409
        var tooBigCreate = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", admin, new
        {
            resourceId = "4279-R3",
            quantity = 2000,
            days = 3
        }));
        Assert.Equal(HttpStatusCode.Conflict, tooBigCreate.StatusCode);

        // Too large update -> 409, existing rental stays cost=10
        var tooBigUpdate = await _fixture.Http.SendAsync(Authed(HttpMethod.Put, $"/api/rentals/{record.TransactionId}", admin, new
        {
            quantity = 2000,
            days = 4
        }));
        Assert.Equal(HttpStatusCode.Conflict, tooBigUpdate.StatusCode);

        var fetched = await (await _fixture.Http.SendAsync(Authed(HttpMethod.Get, $"/api/rentals/{record.TransactionId}", admin)))
            .Content.ReadFromJsonAsync<RentalRecord>(JsonOptions);
        Assert.Equal(10, fetched!.Cost);

        var soap = await CallSoapAvailabilityAsync("4279-R3");
        Assert.Contains("<RemainingCapacity>4299</RemainingCapacity>", soap);
    }

    [Fact]
    public async Task FailClosed_WhenGrpcUnavailable_Returns503()
    {
        // Point to an unused closed port so gRPC calls fail immediately.
        await using var failingApp = await _fixture.StartRentalHostAsync("http://127.0.0.1:1");
        var failingBase = RentalServiceFixture.GetAddress(failingApp);
        using var client = new HttpClient { BaseAddress = new Uri(failingBase) };

        using var req = Authed(HttpMethod.Post, "/api/rentals", _fixture.CreateToken("Admin"), new
        {
            resourceId = "4279-R1",
            quantity = 2,
            days = 2
        });

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
    }

    [Fact]
    public async Task LostGrpcAnswer_Returns503_AndTheCreditsAreGivenBack()
    {
        // Service B applies the change but answers too late, so Service A cannot know what happened.
        var late = new LateAnswerInterceptor();
        await using var credits = await RentalServiceFixture.StartCreditsHostAsync(late);
        await using var rental = await _fixture.StartRentalHostAsync(RentalServiceFixture.GetAddress(credits));
        using var client = new HttpClient { BaseAddress = new Uri(RentalServiceFixture.GetAddress(rental)) };
        var admin = _fixture.CreateToken("Admin");

        late.DelayNext = "ReserveCredits";
        var create = await client.SendAsync(Authed(HttpMethod.Post, "/api/rentals", admin, new { resourceId = "4279-R1", quantity = 3, days = 2 }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, create.StatusCode);

        // All 4299 credits are free again: 1 credit used now leaves exactly 4298.
        var ok = await client.SendAsync(Authed(HttpMethod.Post, "/api/rentals", admin, new { resourceId = "4279-R1", quantity = 1, days = 1 }));
        var rentalRecord = (await ok.Content.ReadFromJsonAsync<RentalRecord>(JsonOptions))!;
        Assert.Equal(4298, rentalRecord.RemainingCapacity);

        late.DelayNext = "AdjustCredits";
        var update = await client.SendAsync(Authed(HttpMethod.Put, $"/api/rentals/{rentalRecord.TransactionId}", admin, new { quantity = 5, days = 4 }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, update.StatusCode);

        // The old reservation (1 credit) is back, so releasing it returns to the full capacity.
        var delete = await client.SendAsync(Authed(HttpMethod.Delete, $"/api/rentals/{rentalRecord.TransactionId}", admin));
        var deleted = (await delete.Content.ReadFromJsonAsync<RentalDeleteResponse>(JsonOptions))!;
        Assert.Equal(1, deleted.ReleasedCost);
        Assert.Equal(4299, deleted.RemainingCapacity);
    }

    [Fact]
    public async Task Soap11_ExposesWsdl_ReflectsMutations_AndReturnsFaultForInvalidResource()
    {
        await ResetAsync();

        var wsdl = await _fixture.Http.GetStringAsync("/soap/rental-availability?wsdl");
        Assert.Contains("wsdl:definitions", wsdl);
        Assert.Contains("GetResourceAvailability", wsdl);

        var initialSoap = await CallSoapAvailabilityAsync("4279-R1");
        Assert.Contains("<RemainingCapacity>4299</RemainingCapacity>", initialSoap);

        // Perform REST mutation -> verify SOAP reflects it
        var createRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", _fixture.CreateToken("User"), new
        {
            resourceId = "4279-R1",
            quantity = 4,
            days = 3
        }));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        var mutatedSoap = await CallSoapAvailabilityAsync("4279-R1");
        Assert.Contains("<ReservedCredits>12</ReservedCredits>", mutatedSoap);
        Assert.Contains("<RemainingCapacity>4287</RemainingCapacity>", mutatedSoap);

        // Invalid resource -> SOAP Fault
        var faultSoap = await CallSoapAvailabilityAsync("4279-DOES-NOT-EXIST", expectFault: true);
        Assert.Contains("Fault", faultSoap);
        Assert.Contains("4279-DOES-NOT-EXIST", faultSoap);
    }

    [Fact]
    public async Task WebSocket_ValidatesJwt_AcksSubscribe_AndBroadcastsToResourceSubscribers()
    {
        await ResetAsync();

        // Missing token rejected on handshake (401)
        using (var noAuthSocket = new ClientWebSocket())
        {
            await Assert.ThrowsAsync<WebSocketException>(async () =>
                await noAuthSocket.ConnectAsync(new Uri(_fixture.RentalWsUrl), CancellationToken.None));
        }

        // Expired token rejected on handshake (401)
        using (var expiredSocket = new ClientWebSocket())
        {
            expiredSocket.Options.SetRequestHeader(
                "Authorization",
                $"Bearer {_fixture.CreateToken("User", expiresUtc: DateTime.UtcNow.AddMinutes(-5))}");
            await Assert.ThrowsAsync<WebSocketException>(async () =>
                await expiredSocket.ConnectAsync(new Uri(_fixture.RentalWsUrl), CancellationToken.None));
        }

        var admin = _fixture.CreateToken("Admin");
        var user = _fixture.CreateToken("User");

        using var r1Socket = new ClientWebSocket();
        r1Socket.Options.SetRequestHeader("Authorization", $"Bearer {user}");
        await r1Socket.ConnectAsync(new Uri(_fixture.RentalWsUrl), CancellationToken.None);

        // Invalid JSON -> JSON error
        await SendTextAsync(r1Socket, "{not-valid-json");
        var errMsg = await ReceiveTextAsync(r1Socket);
        Assert.Contains("\"type\":\"error\"", errMsg);

        // Subscribe to 4279-R1 -> JSON ack
        await SendTextAsync(r1Socket, "{\"action\":\"subscribe\",\"resourceId\":\"4279-R1\"}");
        var ackMsg = await ReceiveTextAsync(r1Socket);
        Assert.Contains("\"type\":\"ack\"", ackMsg);
        Assert.Contains("4279-R1", ackMsg);

        // Create on R1 -> subscriber receives created event
        var createRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", user, new
        {
            resourceId = "4279-R1",
            quantity = 2,
            days = 3
        }));
        var created = (await createRes.Content.ReadFromJsonAsync<RentalRecord>(JsonOptions))!;

        var createdEventJson = await ReceiveTextAsync(r1Socket);
        using (var doc = JsonDocument.Parse(createdEventJson))
        {
            Assert.Equal(created.TransactionId, doc.RootElement.GetProperty("transactionId").GetString());
            Assert.Equal("4279-R1", doc.RootElement.GetProperty("resourceId").GetString());
            Assert.Equal("created", doc.RootElement.GetProperty("eventType").GetString());
            Assert.Equal(4293, doc.RootElement.GetProperty("remainingCapacity").GetInt32());
        }

        // Update on R1 -> subscriber receives updated event
        await _fixture.Http.SendAsync(Authed(HttpMethod.Put, $"/api/rentals/{created.TransactionId}", admin, new
        {
            quantity = 4,
            days = 2
        }));
        var updatedEventJson = await ReceiveTextAsync(r1Socket);
        Assert.Contains("\"eventType\":\"updated\"", updatedEventJson);
        Assert.Contains("\"remainingCapacity\":4291", updatedEventJson);

        // Delete on R1 -> subscriber receives cancelled event
        await _fixture.Http.SendAsync(Authed(HttpMethod.Delete, $"/api/rentals/{created.TransactionId}", admin));
        var cancelledEventJson = await ReceiveTextAsync(r1Socket);
        Assert.Contains("\"eventType\":\"cancelled\"", cancelledEventJson);
        Assert.Contains("\"remainingCapacity\":4299", cancelledEventJson);
    }

    [Fact]
    public async Task Security_JwtValidation_AndRbacEnforcement()
    {
        await ResetAsync();

        // Missing token -> 401
        var noAuth = await _fixture.Http.PostAsJsonAsync("/api/rentals", new { resourceId = "4279-R1", quantity = 1, days = 1 });
        Assert.Equal(HttpStatusCode.Unauthorized, noAuth.StatusCode);

        // Wrong signing key -> 401
        var wrongKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var badSig = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", _fixture.CreateToken(signingKey: wrongKey),
            new { resourceId = "4279-R1", quantity = 1, days = 1 }));
        Assert.Equal(HttpStatusCode.Unauthorized, badSig.StatusCode);

        // Expired token -> 401
        var expired = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals",
            _fixture.CreateToken(expiresUtc: DateTime.UtcNow.AddMinutes(-5)),
            new { resourceId = "4279-R1", quantity = 1, days = 1 }));
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);

        // Wrong issuer -> 401
        var wrongIss = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals",
            _fixture.CreateToken(issuer: "untrusted-issuer"),
            new { resourceId = "4279-R1", quantity = 1, days = 1 }));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongIss.StatusCode);

        // Wrong audience -> 401
        var wrongAud = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals",
            _fixture.CreateToken(audience: "wrong-audience"),
            new { resourceId = "4279-R1", quantity = 1, days = 1 }));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAud.StatusCode);

        // Valid User token creates rental (201) but gets 403 on PUT, DELETE, reset
        var userToken = _fixture.CreateToken("User");
        var createdRes = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/rentals", userToken,
            new { resourceId = "4279-R1", quantity = 1, days = 2 }));
        Assert.Equal(HttpStatusCode.Created, createdRes.StatusCode);
        var created = (await createdRes.Content.ReadFromJsonAsync<RentalRecord>(JsonOptions))!;

        var userPut = await _fixture.Http.SendAsync(Authed(HttpMethod.Put, $"/api/rentals/{created.TransactionId}", userToken,
            new { quantity = 2, days = 2 }));
        Assert.Equal(HttpStatusCode.Forbidden, userPut.StatusCode);

        var userDelete = await _fixture.Http.SendAsync(Authed(HttpMethod.Delete, $"/api/rentals/{created.TransactionId}", userToken));
        Assert.Equal(HttpStatusCode.Forbidden, userDelete.StatusCode);

        var userReset = await _fixture.Http.SendAsync(Authed(HttpMethod.Post, "/api/admin/reset", userToken));
        Assert.Equal(HttpStatusCode.Forbidden, userReset.StatusCode);
    }

    private async Task<string> CallSoapAvailabilityAsync(string resourceId, bool expectFault = false)
    {
        var envelope = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:tns="http://scm-4279.local/soap/rental-availability">
              <soapenv:Header/>
              <soapenv:Body>
                <tns:GetResourceAvailability>
                  <tns:resourceId>{System.Security.SecurityElement.Escape(resourceId)}</tns:resourceId>
                </tns:GetResourceAvailability>
              </soapenv:Body>
            </soapenv:Envelope>
            """;

        using var req = new HttpRequestMessage(HttpMethod.Post, "/soap/rental-availability")
        {
            Content = new StringContent(envelope, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", "\"http://scm-4279.local/soap/rental-availability/IRentalAvailabilitySoapService/GetResourceAvailability\"");

        var res = await _fixture.Http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();

        if (expectFault)
        {
            Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        return body;
    }

    private static Task SendTextAsync(ClientWebSocket socket, string message)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        return socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    private static async Task<string> ReceiveTextAsync(ClientWebSocket socket)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cts.Token);
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
