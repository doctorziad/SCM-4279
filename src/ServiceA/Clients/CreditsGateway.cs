using CreditsService.Contracts;
using Grpc.Core;

namespace RentalService.Services;

public sealed record GrpcCallOutcome<T>(bool IsSuccess, int HttpStatusCode, string ErrorCode, string Message, T? Value);

public sealed class CreditsGateway
{
    private readonly CreditsManager.CreditsManagerClient _client;
    private readonly TimeSpan _timeout;
    private readonly ILogger<CreditsGateway> _logger;

    public CreditsGateway(
        CreditsManager.CreditsManagerClient client,
        IConfiguration configuration,
        ILogger<CreditsGateway> logger)
    {
        _client = client;
        var timeoutSeconds = configuration.GetValue("CreditsGrpc:TimeoutSeconds", 5);
        _timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 30));
        _logger = logger;
    }

    public async Task<GrpcCallOutcome<AvailabilityResponse>> GetAvailabilityAsync(string resourceId, CancellationToken ct = default)
    {
        try
        {
            var response = await _client.GetAvailabilityAsync(
                new AvailabilityRequest { ResourceId = resourceId },
                deadline: DateTime.UtcNow.Add(_timeout),
                cancellationToken: ct);

            return new GrpcCallOutcome<AvailabilityResponse>(true, 200, "OK", "OK", response);
        }
        catch (RpcException ex)
        {
            return MapRpcException<AvailabilityResponse>("GetAvailability", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected gRPC error in GetAvailability for {ResourceId}", resourceId);
            return new GrpcCallOutcome<AvailabilityResponse>(false, 503, "CreditsServiceUnavailable", "Credits service unavailable.", null);
        }
    }

    public async Task<GrpcCallOutcome<CreditsMutationResponse>> ReserveCreditsAsync(
        string transactionId,
        string resourceId,
        int quantity,
        int days,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _client.ReserveCreditsAsync(
                new ReserveCreditsRequest
                {
                    TransactionId = transactionId,
                    ResourceId = resourceId,
                    Quantity = quantity,
                    Days = days
                },
                deadline: DateTime.UtcNow.Add(_timeout),
                cancellationToken: ct);

            return new GrpcCallOutcome<CreditsMutationResponse>(true, 201, "OK", response.Message, response);
        }
        catch (RpcException ex)
        {
            await UndoIfAnswerWasLostAsync(ex, options => _client.ReleaseCreditsAsync(
                new ReleaseCreditsRequest { TransactionId = transactionId, ResourceId = resourceId }, options));
            return MapRpcException<CreditsMutationResponse>("ReserveCredits", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected gRPC error in ReserveCredits for {TxId}", transactionId);
            return new GrpcCallOutcome<CreditsMutationResponse>(false, 503, "CreditsServiceUnavailable", "Credits service unavailable.", null);
        }
    }

    public async Task<GrpcCallOutcome<CreditsMutationResponse>> AdjustCreditsAsync(
        string transactionId,
        string resourceId,
        int newQuantity,
        int newDays,
        int oldQuantity,
        int oldDays,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _client.AdjustCreditsAsync(
                new AdjustCreditsRequest
                {
                    TransactionId = transactionId,
                    ResourceId = resourceId,
                    NewQuantity = newQuantity,
                    NewDays = newDays
                },
                deadline: DateTime.UtcNow.Add(_timeout),
                cancellationToken: ct);

            return new GrpcCallOutcome<CreditsMutationResponse>(true, 200, "OK", response.Message, response);
        }
        catch (RpcException ex)
        {
            await UndoIfAnswerWasLostAsync(ex, options => _client.AdjustCreditsAsync(
                new AdjustCreditsRequest { TransactionId = transactionId, ResourceId = resourceId, NewQuantity = oldQuantity, NewDays = oldDays }, options));
            return MapRpcException<CreditsMutationResponse>("AdjustCredits", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected gRPC error in AdjustCredits for {TxId}", transactionId);
            return new GrpcCallOutcome<CreditsMutationResponse>(false, 503, "CreditsServiceUnavailable", "Credits service unavailable.", null);
        }
    }

    public async Task<GrpcCallOutcome<CreditsMutationResponse>> ReleaseCreditsAsync(
        string transactionId,
        string resourceId,
        CancellationToken ct = default)
    {
        try
        {
            var response = await _client.ReleaseCreditsAsync(
                new ReleaseCreditsRequest
                {
                    TransactionId = transactionId,
                    ResourceId = resourceId
                },
                deadline: DateTime.UtcNow.Add(_timeout),
                cancellationToken: ct);

            return new GrpcCallOutcome<CreditsMutationResponse>(true, 200, "OK", response.Message, response);
        }
        catch (RpcException ex)
        {
            return MapRpcException<CreditsMutationResponse>("ReleaseCredits", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected gRPC error in ReleaseCredits for {TxId}", transactionId);
            return new GrpcCallOutcome<CreditsMutationResponse>(false, 503, "CreditsServiceUnavailable", "Credits service unavailable.", null);
        }
    }

    public async Task<GrpcCallOutcome<ResetStoreResponse>> ResetStoreAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _client.ResetStoreAsync(
                new ResetStoreRequest(),
                deadline: DateTime.UtcNow.Add(_timeout),
                cancellationToken: ct);

            return new GrpcCallOutcome<ResetStoreResponse>(true, 200, "OK", response.Message, response);
        }
        catch (RpcException ex)
        {
            return MapRpcException<ResetStoreResponse>("ResetStore", ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected gRPC error in ResetStore");
            return new GrpcCallOutcome<ResetStoreResponse>(false, 503, "CreditsServiceUnavailable", "Credits service unavailable.", null);
        }
    }

    /// <summary>
    /// Service B may have changed the credits even though its answer never arrived. The caller gets an error,
    /// so the change is taken back. If B did not apply it, or is still down, the undo call simply fails.
    /// </summary>
    private async Task UndoIfAnswerWasLostAsync(RpcException ex, Func<CallOptions, AsyncUnaryCall<CreditsMutationResponse>> undo)
    {
        if (ex.StatusCode is not (StatusCode.DeadlineExceeded or StatusCode.Unavailable or StatusCode.Cancelled))
        {
            return; // B answered and refused: nothing was changed.
        }

        try
        {
            await undo(new CallOptions(deadline: DateTime.UtcNow.Add(_timeout)));
        }
        catch (RpcException undoError)
        {
            _logger.LogWarning("Undo not applied: {Status}", undoError.StatusCode);
        }
    }

    private GrpcCallOutcome<T> MapRpcException<T>(string operation, RpcException ex)
    {
        var (httpStatus, errorCode) = ex.StatusCode switch
        {
            StatusCode.InvalidArgument => (400, "InvalidArgument"),
            StatusCode.NotFound => (404, "NotFound"),
            StatusCode.AlreadyExists => (409, "Conflict"),
            StatusCode.ResourceExhausted => (409, "InsufficientCapacity"),
            StatusCode.FailedPrecondition => (409, "FailedPrecondition"),
            StatusCode.Unauthenticated => (401, "Unauthenticated"),
            StatusCode.PermissionDenied => (403, "PermissionDenied"),
            StatusCode.Unavailable => (503, "CreditsServiceUnavailable"),
            StatusCode.DeadlineExceeded => (503, "CreditsServiceTimeout"),
            _ => (503, "CreditsServiceError")
        };

        _logger.LogWarning("gRPC {Op} failed with {Status}: {Detail}", operation, ex.StatusCode, ex.Status.Detail);
        return new GrpcCallOutcome<T>(false, httpStatus, errorCode, ex.Status.Detail, default);
    }
}
