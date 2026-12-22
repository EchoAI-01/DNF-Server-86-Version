using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class ItemTransferTests
{
    [Fact]
    public async Task No_attribute_change_keeps_the_original_detached_record()
    {
        var record = new ItemRecord(new ItemSnapshot { ItemId = 123, ItemUid = new(42), Attribute = 5 });
        var lifecycle = TestRequired.Absent<IItemLifecycleDomainService>((method, _) =>
            throw new InvalidOperationException($"Unexpected lifecycle call: {method.Name}"));

        Assert.Same(record, await ItemTransfer.ApplyTransferredAttributeAsync(lifecycle, record, null, default));
    }

    [Fact]
    public async Task Zero_is_a_replacement_attribute_and_preserves_the_rest_of_the_snapshot()
    {
        var snapshot = new ItemSnapshot
        {
            ItemId = 2600001, LegacyKind = 2, Type = ItemTraits.Consumable, IsPile = true, Count = 3,
            Attribute = 0x20, ExpireTime = 1_800_000_000, RemainUseCount = 7, TailUnknown2 = 13,
        };
        var original = new ItemRecord(snapshot);
        var replacement = new ItemRecord(snapshot with { Attribute = 0 });
        var deleted = false;
        var lifecycle = TestRequired.Absent<IItemLifecycleDomainService>((method, args) =>
        {
            if (method.Name == nameof(IItemLifecycleDomainService.DeleteItemAsync))
            {
                Assert.False(deleted);
                Assert.Same(original, args![0]);
                deleted = true;
                return ValueTask.CompletedTask;
            }

            Assert.Equal(nameof(IItemLifecycleDomainService.CreateAsync), method.Name);
            Assert.True(deleted);
            Assert.Equal(replacement.Snapshot, args![0]);
            return ValueTask.FromResult(replacement);
        });

        Assert.Same(replacement, await ItemTransfer.ApplyTransferredAttributeAsync(lifecycle, original, 0, default));
    }
}
