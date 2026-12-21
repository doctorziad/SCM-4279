using System.Collections.Concurrent;
using RentalService.Models;

namespace RentalService.Services;

public sealed class RentalStore
{
    private readonly ConcurrentDictionary<string, RentalRecord> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _releasedResourceByTx = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGet(string transactionId, out RentalRecord? record) =>
        _active.TryGetValue(transactionId, out record);

    public bool WasReleased(string transactionId, out string? resourceId) =>
        _releasedResourceByTx.TryGetValue(transactionId, out resourceId);

    public void Save(RentalRecord record) =>
        _active[record.TransactionId] = record;

    public bool TryRemoveAndMarkReleased(string transactionId, string resourceId, out RentalRecord? removed)
    {
        if (_active.TryRemove(transactionId, out removed))
        {
            _releasedResourceByTx[transactionId] = resourceId;
            return true;
        }

        return false;
    }

    public void Clear()
    {
        _active.Clear();
        _releasedResourceByTx.Clear();
    }
}
