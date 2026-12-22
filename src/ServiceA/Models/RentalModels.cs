using System.ComponentModel.DataAnnotations;

namespace RentalService.Models;

public sealed record RentalRecord
{
    public required string TransactionId { get; init; }
    public required string ResourceId { get; init; }
    public required int Quantity { get; init; }
    public required int Days { get; init; }
    public required int Cost { get; init; }
    public required int RemainingCapacity { get; init; }
    public string? CustomerName { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

public sealed class CreateRentalRequest
{
    /// <summary>Optional idempotency/client transaction ID. Generated automatically if omitted.</summary>
    [StringLength(64)]
    public string? TransactionId { get; set; }

    [Required(ErrorMessage = "resourceId is required.")]
    [StringLength(32, MinimumLength = 1)]
    public string ResourceId { get; set; } = string.Empty;

    [Range(1, int.MaxValue, ErrorMessage = "quantity must be >= 1.")]
    public int Quantity { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "days must be >= 1.")] // the upper limit is in assignment-config.json, checked by Service B
    public int Days { get; set; }

    [StringLength(100)]
    public string? CustomerName { get; set; }
}

public sealed class UpdateRentalRequest
{
    [Range(1, int.MaxValue, ErrorMessage = "quantity must be >= 1.")]
    public int Quantity { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "days must be >= 1.")] // the upper limit is in assignment-config.json, checked by Service B
    public int Days { get; set; }

    [StringLength(100)]
    public string? CustomerName { get; set; }
}

public sealed record RentalUpdateResponse(
    string TransactionId,
    string ResourceId,
    int Quantity,
    int Days,
    int OldCost,
    int NewCost,
    int Delta,
    int RemainingCapacity,
    string? CustomerName,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record RentalDeleteResponse(
    string TransactionId,
    string ResourceId,
    int ReleasedCost,
    int RemainingCapacity,
    string EventType,
    string Message);

public sealed record ResetResponse(
    bool Success,
    string Message,
    IReadOnlyDictionary<string, int> Resources);

public sealed record ErrorResponse(
    string Error,
    string Message,
    int StatusCode);

public sealed record RentalBroadcastEvent(
    string TransactionId,
    string ResourceId,
    string EventType,
    int RemainingCapacity);
