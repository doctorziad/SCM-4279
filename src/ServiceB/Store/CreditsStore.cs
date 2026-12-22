using CreditsService.Models;

namespace CreditsService.Services;

public sealed class CreditsStore
{
    public const int DefaultMinQuantity = 1;
    public const int DefaultMinDays = 1;
    public const int DefaultMaxDays = 4;

    public static readonly IReadOnlyDictionary<string, int> DefaultSeedCapacities =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["4279-R1"] = 4299,
            ["4279-R2"] = 4304,
            ["4279-R3"] = 4309
        };

    private readonly object _sync = new();
    private readonly Dictionary<string, int> _seedCapacities;
    private readonly Dictionary<string, int> _reserved = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CreditReservation> _reservations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _releasedTransactionIds = new(StringComparer.OrdinalIgnoreCase);

    public int MinQuantity { get; }
    public int MinDays { get; }
    public int MaxDays { get; }

    public CreditsStore(
        IReadOnlyDictionary<string, int>? seedCapacities = null,
        int minQuantity = DefaultMinQuantity,
        int minDays = DefaultMinDays,
        int maxDays = DefaultMaxDays)
    {
        _seedCapacities = new Dictionary<string, int>(
            seedCapacities is { Count: > 0 } ? seedCapacities : DefaultSeedCapacities,
            StringComparer.OrdinalIgnoreCase);
        MinQuantity = minQuantity;
        MinDays = minDays;
        MaxDays = maxDays;

        ResetInternal();
    }

    /// <summary>Creates the store with the capacities and limits from assignment-config.json.</summary>
    public static CreditsStore FromAssignmentConfig(string? path = null)
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(path ?? Path.Combine(AppContext.BaseDirectory, "assignment-config.json"), optional: false)
            .Build();

        var seeds = config.GetSection("seedResources").GetChildren()
            .ToDictionary(r => r["resourceId"]!, r => r.GetValue<int>("initialCapacity"));
        if (seeds.Count == 0)
        {
            throw new InvalidOperationException("assignment-config.json has no seedResources.");
        }

        var rule = config.GetRequiredSection("businessRule");
        return new CreditsStore(seeds, rule.GetValue<int>("minQuantity"), rule.GetValue<int>("minDays"), rule.GetValue<int>("maxDays"));
    }

    public ResourceState? GetAvailability(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            return null;
        }

        lock (_sync)
        {
            var normalized = resourceId.Trim();
            if (!_seedCapacities.TryGetValue(normalized, out var capacity))
            {
                return null;
            }

            var reserved = _reserved.GetValueOrDefault(normalized, 0);
            return new ResourceState(normalized, capacity, reserved);
        }
    }

    public CreditMutationResult ReserveCredits(string transactionId, string resourceId, int quantity, int days)
    {
        var txId = transactionId?.Trim() ?? string.Empty;
        var resId = resourceId?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(txId))
        {
            return Fail(CreditErrorCode.InvalidArgument, "transaction_id is required.", txId, resId);
        }

        if (string.IsNullOrEmpty(resId))
        {
            return Fail(CreditErrorCode.InvalidArgument, "resource_id is required.", txId, resId);
        }

        var ruleError = ValidateQuantityAndDays(quantity, days);
        if (ruleError is not null)
        {
            return Fail(CreditErrorCode.InvalidArgument, ruleError, txId, resId);
        }

        if (!TryComputeCost(quantity, days, out var cost))
        {
            return Fail(CreditErrorCode.InvalidArgument, "Calculated cost overflows 32-bit integer.", txId, resId);
        }

        lock (_sync)
        {
            if (!_seedCapacities.TryGetValue(resId, out var capacity))
            {
                return Fail(CreditErrorCode.NotFound, $"Resource '{resId}' was not found.", txId, resId);
            }

            if (_reservations.ContainsKey(txId) || _releasedTransactionIds.Contains(txId))
            {
                return Fail(CreditErrorCode.AlreadyExists, $"Transaction '{txId}' already exists.", txId, resId);
            }

            var currentReserved = _reserved.GetValueOrDefault(resId, 0);
            var remaining = capacity - currentReserved;
            if (cost > remaining)
            {
                return new CreditMutationResult(
                    false,
                    CreditErrorCode.ResourceExhausted,
                    $"Insufficient capacity for '{resId}'. Required={cost}, Remaining={remaining}.",
                    txId,
                    resId,
                    0,
                    cost,
                    cost,
                    capacity,
                    remaining);
            }

            _reserved[resId] = currentReserved + cost;
            _reservations[txId] = new CreditReservation(txId, resId, quantity, days, cost);
            var newRemaining = capacity - _reserved[resId];

            return new CreditMutationResult(
                true,
                CreditErrorCode.None,
                "Credits reserved successfully.",
                txId,
                resId,
                0,
                cost,
                cost,
                capacity,
                newRemaining);
        }
    }

    public CreditMutationResult AdjustCredits(string transactionId, string resourceId, int newQuantity, int newDays)
    {
        var txId = transactionId?.Trim() ?? string.Empty;
        var resId = resourceId?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(txId))
        {
            return Fail(CreditErrorCode.InvalidArgument, "transaction_id is required.", txId, resId);
        }

        var ruleError = ValidateQuantityAndDays(newQuantity, newDays);
        if (ruleError is not null)
        {
            return Fail(CreditErrorCode.InvalidArgument, ruleError, txId, resId);
        }

        if (!TryComputeCost(newQuantity, newDays, out var newCost))
        {
            return Fail(CreditErrorCode.InvalidArgument, "Calculated cost overflows 32-bit integer.", txId, resId);
        }

        lock (_sync)
        {
            if (_releasedTransactionIds.Contains(txId))
            {
                return Fail(CreditErrorCode.FailedPrecondition, $"Transaction '{txId}' has already been released.", txId, resId);
            }

            if (!_reservations.TryGetValue(txId, out var existing))
            {
                return Fail(CreditErrorCode.NotFound, $"Active reservation '{txId}' was not found.", txId, resId);
            }

            if (!string.IsNullOrEmpty(resId) && !string.Equals(existing.ResourceId, resId, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(
                    CreditErrorCode.InvalidArgument,
                    $"Transaction '{txId}' belongs to resource '{existing.ResourceId}', not '{resId}'.",
                    txId,
                    resId);
            }

            var targetResource = existing.ResourceId;
            var capacity = _seedCapacities[targetResource];
            var currentReserved = _reserved.GetValueOrDefault(targetResource, 0);
            var remaining = capacity - currentReserved;
            var delta = newCost - existing.Cost;

            if (delta > 0 && delta > remaining)
            {
                return new CreditMutationResult(
                    false,
                    CreditErrorCode.ResourceExhausted,
                    $"Insufficient capacity for '{targetResource}' adjustment. Delta={delta}, Remaining={remaining}.",
                    txId,
                    targetResource,
                    existing.Cost,
                    newCost,
                    delta,
                    capacity,
                    remaining);
            }

            _reserved[targetResource] = currentReserved + delta;
            _reservations[txId] = existing with
            {
                Quantity = newQuantity,
                Days = newDays,
                Cost = newCost
            };
            var newRemaining = capacity - _reserved[targetResource];

            return new CreditMutationResult(
                true,
                CreditErrorCode.None,
                "Credits adjusted successfully.",
                txId,
                targetResource,
                existing.Cost,
                newCost,
                delta,
                capacity,
                newRemaining);
        }
    }

    public CreditMutationResult ReleaseCredits(string transactionId, string resourceId)
    {
        var txId = transactionId?.Trim() ?? string.Empty;
        var resId = resourceId?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(txId))
        {
            return Fail(CreditErrorCode.InvalidArgument, "transaction_id is required.", txId, resId);
        }

        lock (_sync)
        {
            // Duplicate-release protection: reject second release without altering capacity.
            if (_releasedTransactionIds.Contains(txId))
            {
                return Fail(
                    CreditErrorCode.AlreadyExists,
                    $"Transaction '{txId}' was already released; duplicate release rejected.",
                    txId,
                    resId);
            }

            if (!_reservations.TryGetValue(txId, out var existing))
            {
                return Fail(CreditErrorCode.NotFound, $"Active reservation '{txId}' was not found.", txId, resId);
            }

            if (!string.IsNullOrEmpty(resId) && !string.Equals(existing.ResourceId, resId, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(
                    CreditErrorCode.InvalidArgument,
                    $"Transaction '{txId}' belongs to resource '{existing.ResourceId}', not '{resId}'.",
                    txId,
                    resId);
            }

            var targetResource = existing.ResourceId;
            var capacity = _seedCapacities[targetResource];
            var currentReserved = _reserved.GetValueOrDefault(targetResource, 0);
            var updatedReserved = Math.Max(0, currentReserved - existing.Cost);

            _reserved[targetResource] = updatedReserved;
            _reservations.Remove(txId);
            _releasedTransactionIds.Add(txId);

            return new CreditMutationResult(
                true,
                CreditErrorCode.None,
                "Credits released successfully.",
                txId,
                targetResource,
                existing.Cost,
                0,
                -existing.Cost,
                capacity,
                capacity - updatedReserved);
        }
    }

    public IReadOnlyDictionary<string, int> ResetStore()
    {
        lock (_sync)
        {
            ResetInternal();
            return new Dictionary<string, int>(_seedCapacities, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void ResetInternal()
    {
        _reservations.Clear();
        _releasedTransactionIds.Clear();
        _reserved.Clear();
        foreach (var resourceId in _seedCapacities.Keys)
        {
            _reserved[resourceId] = 0;
        }
    }

    private string? ValidateQuantityAndDays(int quantity, int days)
    {
        if (quantity < MinQuantity)
        {
            return $"quantity must be >= {MinQuantity} (received {quantity}).";
        }

        if (days < MinDays || days > MaxDays)
        {
            return $"days must be strictly between {MinDays} and {MaxDays} inclusive (received {days}).";
        }

        return null;
    }

    private static bool TryComputeCost(int quantity, int days, out int cost)
    {
        try
        {
            checked
            {
                cost = quantity * days;
            }
            return true;
        }
        catch (OverflowException)
        {
            cost = 0;
            return false;
        }
    }

    private static CreditMutationResult Fail(CreditErrorCode code, string message, string txId, string resId) =>
        new(false, code, message, txId, resId, 0, 0, 0, 0, 0);
}
