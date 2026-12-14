using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Application.Tests.Inventory;

[Trait("Category", "Unit")]
public sealed class InventorySortReorderUnitTests
{
    private static readonly CharacterId Character = new(1);

    [Fact]
    public async Task Quest_sort_relocates_legacy_overstack_piles_preserves_locks_totals_and_is_idempotent()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var harness = new Harness();
            await harness.SeedAsync(InventoryContainerType.Main, 178, StackableItemCore.Create(4, 4473, 12) with { SortLockFlag = 1 });
            await harness.SeedAsync(InventoryContainerType.Main, 179, StackableItemCore.Create(4, 4473, 3));
            await harness.SeedAsync(InventoryContainerType.Main, 180, StackableItemCore.Create(4, 4473, 94));
            await harness.SeedAsync(InventoryContainerType.Main, 182, StackableItemCore.Create(4, 4183, 17));

            for (var round = 0; round < 2; round++)
            {
                await using var tx = harness.Scope.Begin();
                Assert.True(await harness.Sorting.SortAsync(Character, BusinessInventorySpace.Quest,
                    InventorySortOrder.Default, default));
                await tx.CommitAsync(default);

                var quest = harness.Business(BusinessInventorySpace.Quest);
                var items = (await quest.GetAllAsync(default)).OrderBy(item => item.SlotIndex).ToArray();
                Assert.Equal(
                    [(0, 4183, 17, (byte)0), (1, 4473, 12, (byte)1), (2, 4473, 3, (byte)0), (3, 4473, 94, (byte)0)],
                    items.Select(item => (item.SlotIndex, item.ItemId, item.Count, item.Snapshot.SortLockFlag)).ToArray());
            }
        });
    }

    [Theory]
    [InlineData(BusinessInventorySpace.Consumable, InventoryContainerType.Main, 68, 70, 4201, 4200, (byte)2)]
    [InlineData(BusinessInventorySpace.Material, InventoryContainerType.Main, 124, 126, 4301, 4300, (byte)3)]
    [InlineData(BusinessInventorySpace.PersonalCargo, InventoryContainerType.PersonalCargo, 3, 5, 4301, 4300, (byte)3)]
    [InlineData(BusinessInventorySpace.AccountCargo, InventoryContainerType.AccountCargo, 2, 4, 4201, 4200, (byte)2)]
    public async Task All_stackable_sortable_spaces_preserve_legacy_overstack_totals(
        BusinessInventorySpace space, InventoryContainerType physicalType, int highSlot, int lowSlot,
        int highId, int lowId, byte kind)
    {
        await TestGameplay.RunAsync(async () =>
        {
            var harness = new Harness();
            await harness.SeedAsync(physicalType, highSlot, StackableItemCore.Create(kind, highId, 94));
            await harness.SeedAsync(physicalType, lowSlot, StackableItemCore.Create(kind, lowId, 17));

            for (var round = 0; round < 2; round++)
            {
                await using var tx = harness.Scope.Begin();
                Assert.True(await harness.Sorting.SortAsync(Character, space, InventorySortOrder.Default, default));
                await tx.CommitAsync(default);
            }

            var container = harness.Business(space);
            var items = (await container.GetAllAsync(default)).OrderBy(item => item.SlotIndex).ToArray();
            Assert.Equal([(0, lowId, 17), (1, highId, 94)],
                items.Select(item => (item.SlotIndex, item.ItemId, item.Count)).ToArray());
        });
    }

    [Fact]
    public async Task Put_still_enforces_template_stack_limit_in_both_business_and_backing_containers()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var harness = new Harness();
            var quest = harness.Business(BusinessInventorySpace.Quest);
            var backing = harness.Physical(InventoryContainerType.Main);

            await using var tx = harness.Scope.Begin();
            var record = await harness.Lifecycle.CreateAsync(ItemSnapshot.FromCore(StackableItemCore.Create(4, 4473, 6), true), default);
            var businessError = await Assert.ThrowsAsync<InvalidOperationException>(() => quest.PutAsync(0, record, default).AsTask());
            Assert.Contains("stack limit", businessError.Message, StringComparison.OrdinalIgnoreCase);

            var backingError = await Assert.ThrowsAsync<InvalidOperationException>(() => backing.PutAsync(177, record, default).AsTask());
            Assert.Contains("cannot occupy", backingError.Message, StringComparison.OrdinalIgnoreCase);

            await harness.Lifecycle.DeleteItemAsync(record, default);
            await tx.CommitAsync(default);
        });
    }

    [Fact]
    public async Task Reorder_rejects_occupied_destination_duplicates_unopened_slots_cross_space_and_stale_reference()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var harness = new Harness();
            await harness.SeedAsync(InventoryContainerType.Main, 177, StackableItemCore.Create(4, 4473, 94));
            await harness.SeedAsync(InventoryContainerType.Main, 178, StackableItemCore.Create(4, 4183, 17));
            var quest = harness.Business(BusinessInventorySpace.Quest);
            var backing = harness.Physical(InventoryContainerType.Main);

            await using (var tx = harness.Scope.Begin())
            {
                var first = (await quest.GetAsync(0, default))!;
                var second = (await quest.GetAsync(1, default))!;
                var open = await quest.OpenSlotCountAsync(default);

                await Assert.ThrowsAsync<InvalidOperationException>(() => quest.ReorderAsync([new(first, 1)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => quest.ReorderAsync([new(first, 2), new(first, 3)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => quest.ReorderAsync([new(first, 2), new(second, 2)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => quest.ReorderAsync([new(first, open)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => backing.ReorderAsync([new(first, 121)], default).AsTask());

                await quest.ReorderAsync([new(first, 2)], default);
                await Assert.ThrowsAsync<InvalidOperationException>(() => quest.ReorderAsync([new(first, 3)], default).AsTask());
            }

            var items = (await quest.GetAllAsync(default)).OrderBy(item => item.SlotIndex).ToArray();
            Assert.Equal([(0, 4473, 94), (1, 4183, 17)],
                items.Select(item => (item.SlotIndex, item.ItemId, item.Count)).ToArray());
        });
    }

    private sealed class Harness
    {
        private readonly RunItemDomainStore store = new();
        private readonly IItemPlacementRuleService placements = new ItemPlacementRuleService(new Placements(), new NoWearables());
        private readonly IItemSlotRuleService slotRules = new ItemSlotRuleService();
        private readonly Dictionary<InventoryContainerType, MemoryItemContainer> containers;
        public DomainTransactionScope Scope { get; } = TestRequired.TransactionScope();
        public IItemLifecycleDomainService Lifecycle { get; }
        public InventorySortDomainService Sorting { get; }

        public Harness()
        {
            Lifecycle = ItemLifecycleDomainService.WithoutLifetimes(store, Scope, placements);
            containers = new()
            {
                [InventoryContainerType.Main] = new(ContainerId.ForCharacter(Character, InventoryContainerType.Main),
                    new(InventoryContainerType.Main, 0), store, Scope, placements, slotRules),
                [InventoryContainerType.PersonalCargo] = new(ContainerId.ForCharacter(Character, InventoryContainerType.PersonalCargo),
                    new(InventoryContainerType.PersonalCargo, 24), store, Scope, placements, slotRules),
                [InventoryContainerType.AccountCargo] = new(ContainerId.ForAccountCargo(new(1)),
                    new(InventoryContainerType.AccountCargo, 16), store, Scope, placements, slotRules),
            };
            Sorting = new(new InventoryProvider(this), new InventorySortRuleService(new SortKeys()),
                NullLogger<InventorySortDomainService>.Instance, new NoConflicts());
        }

        public IItemContainer Physical(InventoryContainerType type) => containers[type];

        public IBusinessItemContainer Business(BusinessInventorySpace space)
        {
            var type = LegacyInventoryStorageCoordinates.ToStorage(new(space, 0)).List;
            return new BusinessItemContainer(space, containers[type], placements, lifecycle: Lifecycle);
        }

        public async ValueTask SeedAsync(InventoryContainerType type, int physicalSlot, InventoryItemCoreState core)
        {
            await using var tx = Scope.Begin();
            var session = store.SessionIn(Scope.Current!);
            var snapshot = ItemSnapshot.FromCore(core, true);
            await session.PutAsync(containers[type].Id, physicalSlot, await session.CreateAsync(snapshot, default), default);
            await tx.CommitAsync(default);
        }

        private sealed class InventoryProvider(Harness owner) : ICharacterBusinessInventoryDomainService
        {
            public IBusinessInventoryStore GetStore(CharacterId characterId, BusinessInventoryStoreKind kind) => new Store(owner, kind);
            public ValueTask<IReadOnlyList<ItemReference>?> FindCarriedItemsAsync(CharacterId characterId, int itemId, CancellationToken ct) =>
                throw new NotSupportedException();
        }

        private sealed class Store(Harness owner, BusinessInventoryStoreKind kind) : IBusinessInventoryStore
        {
            public BusinessInventoryStoreKind Kind => kind;
            public IBusinessItemContainer? FindContainer(BusinessInventorySpace space, bool isDefault = false) => owner.Business(space);
            public IBusinessItemContainer GetContainer(BusinessInventorySpace space, bool isDefault = false) => owner.Business(space);
        }
    }

    private sealed class Placements : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int id, CancellationToken ct) => ValueTask.FromResult<ItemPlacement?>(id switch
        {
            4183 or 4473 => new(4, 5, new(BusinessInventorySpace.Quest, 0, 55)),
            4200 or 4201 => new(2, 5, new(BusinessInventorySpace.Consumable, 0, 55)),
            4300 or 4301 => new(3, 5, new(BusinessInventorySpace.Material, 0, 55)),
            _ => null,
        });
    }

    private sealed class NoWearables : IEquipmentSlotDefinitionSource
    {
        public ValueTask<BusinessSlot?> GetAsync(int itemId, CancellationToken ct) => ValueTask.FromResult<BusinessSlot?>(null);
    }

    private sealed class SortKeys : IInventorySortKeySource
    {
        public ValueTask<InventorySortKeys> GetAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult(new InventorySortKeys(0, 1, 0, string.Empty));
    }

    private sealed class NoConflicts : ICharacterActivityAdmission
    {
        public CharacterActivity? Conflict(ActivityAdmission admission, SelectedSessionIdentity session) => null;
    }
}
