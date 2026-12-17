using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.DomainEvents;

namespace Dfo.Server.Application.Inventory;

/// <remarks>
/// Inventory changes come with nearly every action and only feed progress that may be lost, so they are
/// followed up after the commit rather than kept in the outbox; see <see cref="DomainEventFollowUps"/>.
/// One fact per container per transaction, widened as the transaction changes more of its items, so a
/// subscriber looks at each container once and after the last change to it.
/// </remarks>
internal sealed class InventoryContentsEventDomainService(DomainEventFollowUps followUps,
    IDomainTransactionAccessor transactions) : IInventoryContentsEventDomainService
{
    public ValueTask RecordAsync(ContainerId container, IReadOnlyCollection<int> changedItemIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var transaction = transactions.Current
            ?? throw new InvalidOperationException("Inventory facts require the item's transaction.");
        var batch = transaction.Enlist(this, static () => new Batch());
        if (!batch.Changed.TryGetValue(container, out var ids)) batch.Changed.Add(container, ids = []);
        var before = ids.Count;
        foreach (var id in changedItemIds)
            if (id > 0 && !ids.Contains(id)) ids.Add(id);
        if (ids.Count != before)
            followUps.Follow(new InventoryContentsChanged(container) { ChangedItemIds = [.. ids] }, key: container);
        return ValueTask.CompletedTask;
    }

    private sealed class Batch : ITransactionParticipant
    {
        public Dictionary<ContainerId, List<int>> Changed { get; } = [];
        public bool CommitCanFail => false;
        public ValueTask PrepareAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        public ValueTask CommitAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }
}
