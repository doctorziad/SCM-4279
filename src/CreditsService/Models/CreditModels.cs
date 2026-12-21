namespace CreditsService.Models;

public sealed record ResourceState(string ResourceId, int TotalCapacity, int ReservedCredits)
{
    public int RemainingCapacity => TotalCapacity - ReservedCredits;
}

public sealed record CreditReservation(
    string TransactionId,
    string ResourceId,
    int Quantity,
    int Days,
    int Cost);

public enum CreditErrorCode
{
    None,
    InvalidArgument,
    NotFound,
    AlreadyExists,
    ResourceExhausted,
    FailedPrecondition
}

public sealed record CreditMutationResult(
    bool Success,
    CreditErrorCode ErrorCode,
    string Message,
    string TransactionId,
    string ResourceId,
    int OldCost,
    int NewCost,
    int Delta,
    int TotalCapacity,
    int RemainingCapacity);
