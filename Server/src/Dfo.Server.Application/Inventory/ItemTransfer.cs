using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal static class ItemTransfer
{
    internal static async ValueTask<ItemRecord> ApplyTransferredAttributeAsync(
        IItemLifecycleDomainService lifecycle, ItemRecord record, byte? transferredAttribute, CancellationToken ct)
    {
        if (transferredAttribute is not { } attribute)
            return record;

        // The detached record contains only the transferred portion of the source stack.
        var snapshot = record.Snapshot;
        await lifecycle.DeleteItemAsync(record, ct).ConfigureAwait(false);
        return await lifecycle.CreateAsync(snapshot with { Attribute = attribute }, ct).ConfigureAwait(false);
    }
}
