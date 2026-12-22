using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RentalService.Models;
using RentalService.Services;
using RentalService.WebSockets;

namespace RentalService.Controllers;

[ApiController]
[Route("api/rentals")]
[Authorize]
[Produces("application/json")]
public sealed class RentalsController : ControllerBase
{
    private readonly RentalStore _store;
    private readonly CreditsGateway _creditsGateway;
    private readonly RentalWebSocketHub _wsHub;

    public RentalsController(
        RentalStore store,
        CreditsGateway creditsGateway,
        RentalWebSocketHub wsHub)
    {
        _store = store;
        _creditsGateway = creditsGateway;
        _wsHub = wsHub;
    }

    /// <summary>Create a rental transaction and reserve credits via gRPC (User or Admin).</summary>
    [HttpPost]
    [ProducesResponseType(typeof(RentalRecord), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateRental([FromBody] CreateRentalRequest request, CancellationToken ct)
    {
        var resourceId = request.ResourceId.Trim();
        var txId = string.IsNullOrWhiteSpace(request.TransactionId)
            ? $"TX-4279-{Guid.NewGuid():N}"[..20]
            : request.TransactionId.Trim();

        // Fail-closed: reserve credits in Service B first before mutating local state.
        var reserveOutcome = await _creditsGateway.ReserveCreditsAsync(
            txId,
            resourceId,
            request.Quantity,
            request.Days,
            ct);

        if (!reserveOutcome.IsSuccess || reserveOutcome.Value is null)
        {
            return StatusCode(
                reserveOutcome.HttpStatusCode,
                new ErrorResponse(reserveOutcome.ErrorCode, reserveOutcome.Message, reserveOutcome.HttpStatusCode));
        }

        var now = DateTimeOffset.UtcNow;
        var grpc = reserveOutcome.Value;
        var record = new RentalRecord
        {
            TransactionId = grpc.TransactionId,
            ResourceId = grpc.ResourceId,
            Quantity = request.Quantity,
            Days = request.Days,
            Cost = grpc.NewCost,
            RemainingCapacity = grpc.RemainingCapacity,
            CustomerName = string.IsNullOrWhiteSpace(request.CustomerName) ? null : request.CustomerName.Trim(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        _store.Save(record);

        await _wsHub.BroadcastAsync(new RentalBroadcastEvent(
            record.TransactionId,
            record.ResourceId,
            "created",
            record.RemainingCapacity), ct);

        return CreatedAtAction(nameof(GetRental), new { id = record.TransactionId }, record);
    }

    /// <summary>Retrieve an active rental transaction by ID (User or Admin).</summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(RentalRecord), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public IActionResult GetRental([FromRoute] string id)
    {
        if (!_store.TryGet(id.Trim(), out var record) || record is null)
        {
            return NotFound(new ErrorResponse("NotFound", $"Rental '{id}' was not found.", StatusCodes.Status404NotFound));
        }

        return Ok(record);
    }

    /// <summary>Update an existing rental transaction and apply delta (newCost - oldCost) via gRPC (Admin only).</summary>
    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(RentalUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> UpdateRental(
        [FromRoute] string id,
        [FromBody] UpdateRentalRequest request,
        CancellationToken ct)
    {
        var txId = id.Trim();
        if (!_store.TryGet(txId, out var existing) || existing is null)
        {
            return NotFound(new ErrorResponse("NotFound", $"Rental '{txId}' was not found.", StatusCodes.Status404NotFound));
        }

        // Fail-closed: adjust credits via gRPC first; do not mutate local record on error/rejection.
        var adjustOutcome = await _creditsGateway.AdjustCreditsAsync(
            existing.TransactionId,
            existing.ResourceId,
            request.Quantity,
            request.Days,
            existing.Quantity,
            existing.Days,
            ct);

        if (!adjustOutcome.IsSuccess || adjustOutcome.Value is null)
        {
            return StatusCode(
                adjustOutcome.HttpStatusCode,
                new ErrorResponse(adjustOutcome.ErrorCode, adjustOutcome.Message, adjustOutcome.HttpStatusCode));
        }

        var grpc = adjustOutcome.Value;
        var updated = existing with
        {
            Quantity = request.Quantity,
            Days = request.Days,
            Cost = grpc.NewCost,
            RemainingCapacity = grpc.RemainingCapacity,
            CustomerName = request.CustomerName is null ? existing.CustomerName : request.CustomerName.Trim(),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        _store.Save(updated);

        await _wsHub.BroadcastAsync(new RentalBroadcastEvent(
            updated.TransactionId,
            updated.ResourceId,
            "updated",
            updated.RemainingCapacity), ct);

        var response = new RentalUpdateResponse(
            updated.TransactionId,
            updated.ResourceId,
            updated.Quantity,
            updated.Days,
            grpc.OldCost,
            grpc.NewCost,
            grpc.Delta,
            grpc.RemainingCapacity,
            updated.CustomerName,
            updated.CreatedAtUtc,
            updated.UpdatedAtUtc);

        return Ok(response);
    }

    /// <summary>Cancel a rental transaction and release credits once via gRPC (Admin only).</summary>
    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(RentalDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> DeleteRental([FromRoute] string id, CancellationToken ct)
    {
        var txId = id.Trim();
        string resourceId;

        if (_store.TryGet(txId, out var existing) && existing is not null)
        {
            resourceId = existing.ResourceId;
        }
        else if (_store.WasReleased(txId, out var releasedResourceId) && releasedResourceId is not null)
        {
            // Forward duplicate delete to Service B so duplicate-release protection rejects it with 409.
            resourceId = releasedResourceId;
        }
        else
        {
            return NotFound(new ErrorResponse("NotFound", $"Rental '{txId}' was not found.", StatusCodes.Status404NotFound));
        }

        // Fail-closed: release credits in Service B first; never remove local record on failure.
        var releaseOutcome = await _creditsGateway.ReleaseCreditsAsync(txId, resourceId, ct);
        if (!releaseOutcome.IsSuccess || releaseOutcome.Value is null)
        {
            return StatusCode(
                releaseOutcome.HttpStatusCode,
                new ErrorResponse(releaseOutcome.ErrorCode, releaseOutcome.Message, releaseOutcome.HttpStatusCode));
        }

        _store.TryRemoveAndMarkReleased(txId, resourceId, out _);

        var grpc = releaseOutcome.Value;
        await _wsHub.BroadcastAsync(new RentalBroadcastEvent(
            txId,
            grpc.ResourceId,
            "cancelled",
            grpc.RemainingCapacity), ct);

        return Ok(new RentalDeleteResponse(
            txId,
            grpc.ResourceId,
            grpc.OldCost,
            grpc.RemainingCapacity,
            "cancelled",
            "Rental cancelled and credits released."));
    }
}
