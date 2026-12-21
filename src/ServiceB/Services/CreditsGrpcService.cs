using CreditsService.Contracts;
using CreditsService.Models;
using Grpc.Core;

namespace CreditsService.Services;

public sealed class CreditsGrpcService : CreditsManager.CreditsManagerBase
{
    private readonly CreditsStore _store;
    private readonly ILogger<CreditsGrpcService> _logger;

    public CreditsGrpcService(CreditsStore store, ILogger<CreditsGrpcService> logger)
    {
        _store = store;
        _logger = logger;
    }

    public override Task<AvailabilityResponse> GetAvailability(AvailabilityRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.ResourceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "resource_id is required."));
        }

        var state = _store.GetAvailability(request.ResourceId);
        if (state is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, $"Resource '{request.ResourceId}' was not found."));
        }

        return Task.FromResult(new AvailabilityResponse
        {
            ResourceId = state.ResourceId,
            TotalCapacity = state.TotalCapacity,
            ReservedCredits = state.ReservedCredits,
            RemainingCapacity = state.RemainingCapacity,
            Available = state.RemainingCapacity > 0
        });
    }

    public override Task<CreditsMutationResponse> ReserveCredits(ReserveCreditsRequest request, ServerCallContext context)
    {
        var result = _store.ReserveCredits(request.TransactionId, request.ResourceId, request.Quantity, request.Days);
        if (!result.Success)
        {
            _logger.LogWarning("ReserveCredits rejected for tx={TxId} resource={ResourceId}: {Code} {Msg}",
                request.TransactionId, request.ResourceId, result.ErrorCode, result.Message);
            throw ToRpcException(result);
        }

        _logger.LogInformation("ReserveCredits succeeded tx={TxId} resource={ResourceId} cost={Cost} remaining={Remaining}",
            result.TransactionId, result.ResourceId, result.NewCost, result.RemainingCapacity);

        return Task.FromResult(ToProto(result));
    }

    public override Task<CreditsMutationResponse> AdjustCredits(AdjustCreditsRequest request, ServerCallContext context)
    {
        var result = _store.AdjustCredits(request.TransactionId, request.ResourceId, request.NewQuantity, request.NewDays);
        if (!result.Success)
        {
            _logger.LogWarning("AdjustCredits rejected for tx={TxId} resource={ResourceId}: {Code} {Msg}",
                request.TransactionId, request.ResourceId, result.ErrorCode, result.Message);
            throw ToRpcException(result);
        }

        _logger.LogInformation("AdjustCredits succeeded tx={TxId} resource={ResourceId} delta={Delta} remaining={Remaining}",
            result.TransactionId, result.ResourceId, result.Delta, result.RemainingCapacity);

        return Task.FromResult(ToProto(result));
    }

    public override Task<CreditsMutationResponse> ReleaseCredits(ReleaseCreditsRequest request, ServerCallContext context)
    {
        var result = _store.ReleaseCredits(request.TransactionId, request.ResourceId);
        if (!result.Success)
        {
            _logger.LogWarning("ReleaseCredits rejected for tx={TxId} resource={ResourceId}: {Code} {Msg}",
                request.TransactionId, request.ResourceId, result.ErrorCode, result.Message);
            throw ToRpcException(result);
        }

        _logger.LogInformation("ReleaseCredits succeeded tx={TxId} resource={ResourceId} released={Released} remaining={Remaining}",
            result.TransactionId, result.ResourceId, -result.Delta, result.RemainingCapacity);

        return Task.FromResult(ToProto(result));
    }

    public override Task<ResetStoreResponse> ResetStore(ResetStoreRequest request, ServerCallContext context)
    {
        var capacities = _store.ResetStore();
        _logger.LogInformation("Credits store reset to seed capacities ({Count} resources).", capacities.Count);

        var response = new ResetStoreResponse
        {
            Success = true,
            Message = "Credits store reset to seed capacities."
        };

        foreach (var (resourceId, capacity) in capacities.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            response.Resources.Add(new ResourceSeedSummary
            {
                ResourceId = resourceId,
                Capacity = capacity
            });
        }

        return Task.FromResult(response);
    }

    private static CreditsMutationResponse ToProto(CreditMutationResult result) =>
        new()
        {
            Success = result.Success,
            TransactionId = result.TransactionId,
            ResourceId = result.ResourceId,
            OldCost = result.OldCost,
            NewCost = result.NewCost,
            Delta = result.Delta,
            TotalCapacity = result.TotalCapacity,
            RemainingCapacity = result.RemainingCapacity,
            Message = result.Message
        };

    private static RpcException ToRpcException(CreditMutationResult result)
    {
        var statusCode = result.ErrorCode switch
        {
            CreditErrorCode.InvalidArgument => StatusCode.InvalidArgument,
            CreditErrorCode.NotFound => StatusCode.NotFound,
            CreditErrorCode.AlreadyExists => StatusCode.AlreadyExists,
            CreditErrorCode.ResourceExhausted => StatusCode.ResourceExhausted,
            CreditErrorCode.FailedPrecondition => StatusCode.FailedPrecondition,
            _ => StatusCode.Internal
        };

        return new RpcException(new Status(statusCode, result.Message));
    }
}
