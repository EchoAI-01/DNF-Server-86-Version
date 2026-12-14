using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Networking;
using System.Buffers.Binary;
using Dfo.Server.Application.Commands;
using Dfo.Server.Protocol.Game.InventorySort;
using Dfo.Server.Data.Networking;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class InventorySortTests
{
    [Fact]
    public async Task Sorting_compacts_only_selected_band_and_preserves_locked_slots_and_uids()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = new ShopFixture(s => {
                s.AddSingleton<IInventorySortDomainService, InventorySortDomainService>();
                s.AddSingleton<IInventorySortKeySource, Keys>();
                s.AddSingleton<IItemPlacementDefinitionSource, SortPlacements>();
            });
            await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 101) with { Durability = 4 });
            await shop.SeedCore(14, StackableItemCore.Create(1, 3000, 202) with { Durability = 8 });
            await shop.SeedCore(10, StackableItemCore.Create(1, 3000, 303) with { SortLockFlag = 1 });
            var uid = shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=12");
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using (var tx = scope.Begin())
            {
                Assert.True(await shop.Services.GetRequiredService<IInventorySortDomainService>()
                    .SortAsync(shop.Session.CharacterId, BusinessInventorySpace.CarriedEquipment,
                        InventorySortOrder.Default, default));
                await tx.CommitAsync(default);
            }
            Assert.Equal(uid, shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=9"));
            var container = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item)
                .GetContainer(BusinessInventorySpace.CarriedEquipment);
            Assert.Equal((ushort)4, (await container.GetAsync(0, default))!.Snapshot.ToCore().Durability);
            Assert.Equal(303, (await container.GetAsync(1, default))!.Snapshot.ToCore().Value);
            Assert.Equal(202, (await container.GetAsync(2, default))!.Snapshot.ToCore().Value);
            Assert.Null(await container.GetAsync(3, default));
            Assert.Null(await container.GetAsync(5, default));
        });
    }

    [Fact]
    public async Task Same_template_instances_survive_a_permutation_and_a_second_sort_is_idempotent()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = Fixture();
            await shop.SeedCore(9, StackableItemCore.Create(1, 3000, 55));
            await shop.SeedCore(10, StackableItemCore.Create(1, 100310669, 77));
            await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 55));
            var first = shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=9");
            var second = shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=12");
            var high = shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=10");
            for (var i = 0; i < 2; i++)
            {
                await Sort(shop, BusinessInventorySpace.CarriedEquipment, InventorySortOrder.Level);
                Assert.Equal(high, shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=9"));
                Assert.Equal(first, shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=10"));
                Assert.Equal(second, shop.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=11"));
                Assert.Equal(3, shop.Scalar("SELECT COUNT(*) FROM items"));
            }
        });
    }

    [Fact]
    public async Task Piles_keep_separate_counts_and_other_bands_do_not_move()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = Fixture();
            await shop.Seed(125, 1000, 6, 3);
            await shop.Seed(128, 1000, 7, 3);
            await shop.SeedCore(14, StackableItemCore.Create(1, 3000, 1));
            await Sort(shop, BusinessInventorySpace.Material);
            var bag = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item).GetContainer(BusinessInventorySpace.Material);
            Assert.Equal(6, (await bag.GetAsync(0, default))!.Count);
            Assert.Equal(7, (await bag.GetAsync(1, default))!.Count);
            Assert.Equal(1, shop.Scalar("SELECT COUNT(*) FROM item_slots WHERE slot_index=14"));
            Assert.Equal(13, shop.Count(1000));
        });
    }

    [Fact]
    public async Task Aborted_sort_rolls_back_all_positions_and_identities()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = Fixture();
            await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 55));
            var uid = shop.Scalar("SELECT core_uid FROM item_slots WHERE slot_index=12");
            await using (var tx = ((DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>()).Begin())
                Assert.True(await shop.Services.GetRequiredService<IInventorySortDomainService>()
                    .SortAsync(shop.Session.CharacterId, BusinessInventorySpace.CarriedEquipment, InventorySortOrder.Default, default));
            Assert.Equal(uid, shop.Scalar("SELECT core_uid FROM item_slots WHERE slot_index=12"));
            Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM item_slots WHERE slot_index=9"));
            await Sort(shop, BusinessInventorySpace.CarriedEquipment);
            Assert.Equal(uid, shop.Scalar("SELECT core_uid FROM item_slots WHERE slot_index=9"));
        });
    }

    [Fact]
    public async Task Worn_equipment_cannot_be_reordered()
    {
        using var shop = Fixture();
        await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 55), InventoryContainerType.Equipment);
        Assert.False(await shop.Services.GetRequiredService<IInventorySortDomainService>()
            .SortAsync(shop.Session.CharacterId, BusinessInventorySpace.WornEquipment, InventorySortOrder.Default, default));
        Assert.Equal(1, shop.Scalar("SELECT COUNT(*) FROM item_slots WHERE list_type=3 AND slot_index=12"));
    }

    [Fact]
    public async Task Successful_handler_sends_ack_then_full_list_then_locks_with_currency_unchanged()
    {
        using var shop = Fixture();
        await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 55));
        await InventorySortWire.Sort(shop, BusinessInventorySpace.CarriedEquipment);
        Assert.Collection(shop.Sender.Messages,
            message => Assert.Equal(new SortItemResponse(0, true), message),
            message => {
                var bytes = Encode(shop, message);
                Assert.Equal(0x000D, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1, 2)));
                Assert.Equal(100000, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(26, 4)));
                Assert.Equal(9, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(15 + 5 + 3 * 101, 2)));
            },
            message => Assert.Equal(0x00FB, BinaryPrimitives.ReadUInt16LittleEndian(Encode(shop, message).AsSpan(1, 2))));
        Assert.Equal(100000, shop.Gold);
    }

    [Fact]
    public async Task Stale_session_command_cannot_mutate_inventory()
    {
        var trace = new InventorySortProtocolCommandFlowTests.Trace();
        using var shop = InventorySortProtocolCommandFlowTests.CreateFixture(trace);
        var stale = shop.Session;
        await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 55));
        shop.Select(2);
        trace.Stale = stale;
        await InventorySortWire.Sort(shop, BusinessInventorySpace.CarriedEquipment);
        Assert.Equal(new SortItemResponse(0, false, 1), Assert.Single(shop.Sender.Messages));
        Assert.Equal(1, shop.Scalar("SELECT COUNT(*) FROM item_slots WHERE owner_id=1 AND slot_index=12"));
    }

    [Fact]
    public async Task Lock_toggle_survives_reload_and_holds_position_until_unlocked()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = Fixture();
            var core = StackableItemCore.Create(1, 3000, 55) with { Durability = 8, EnchantCardId = 42 };
            await shop.SeedCore(12, core);
            var uid = shop.Scalar("SELECT core_uid FROM item_slots WHERE slot_index=12");
            var sorting = shop.Services.GetRequiredService<IInventorySortDomainService>();
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using (var tx = scope.Begin())
            {
                Assert.True(await sorting.ChangeLockAsync(shop.Session.CharacterId,
                    new(BusinessInventorySpace.CarriedEquipment, 3), InventorySortLockAction.Toggle, default));
                await tx.CommitAsync(default);
            }
            shop.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(shop.Session.CharacterId);
            shop.Select(1); // Recreate the character's container view from persistent state.
            var bag = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item).GetContainer(BusinessInventorySpace.CarriedEquipment);
            Assert.Equal(core with { SortLockFlag = 1 }, (await bag.GetAsync(3, default))!.Snapshot.ToCore());
            await Sort(shop, BusinessInventorySpace.CarriedEquipment);
            Assert.Equal(uid, shop.Scalar("SELECT core_uid FROM item_slots WHERE slot_index=12"));
            await using (var tx = scope.Begin())
            {
                Assert.False(await sorting.ChangeLockAsync(shop.Session.CharacterId,
                    new(BusinessInventorySpace.CarriedEquipment, 3), InventorySortLockAction.Toggle, default));
                await tx.CommitAsync(default);
            }
            await Sort(shop, BusinessInventorySpace.CarriedEquipment);
            Assert.Equal(uid, shop.Scalar("SELECT core_uid FROM item_slots WHERE slot_index=9"));
            Assert.Equal(core, (await bag.GetAsync(0, default))!.Snapshot.ToCore());
        });
    }

    [Fact]
    public async Task Button_toggle_uses_distinct_lock_and_unlock_ack_and_unlock_is_idempotent()
    {
        using var shop = Fixture();
        await shop.SeedCore(28, StackableItemCore.Create(1, 3000, 1));
        foreach (var action in new[] { InventorySortLockAction.Toggle, InventorySortLockAction.Toggle,
            InventorySortLockAction.Unlock, InventorySortLockAction.Unlock })
            await InventorySortWire.Lock(shop, new(InventoryContainerType.Main, 28), action);
        Assert.Equal(4, shop.Sender.Messages.Count);
        for (var i = 0; i < 4; i++)
        {
            var frame = Encode(shop, shop.Sender.Messages[i]);
            Assert.Equal(i == 0 ? 0x02CA : 0x02CB, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1, 2)));
            Assert.Equal(new byte[] { 1, 0, 28, 0 }, frame[15..]);
        }
    }

    [Fact]
    public async Task Invalid_and_empty_lock_targets_do_not_create_items_or_success_ack()
    {
        using var shop = Fixture();
        foreach (var slot in new[] { new GameSlot(InventoryContainerType.Main, 28),
            new GameSlot(InventoryContainerType.Main, 0), new GameSlot(InventoryContainerType.Main, -1),
            new GameSlot(InventoryContainerType.Main, 400), new GameSlot(InventoryContainerType.Equipment, 12) })
            await InventorySortWire.Lock(shop, slot, InventorySortLockAction.Toggle);
        Assert.Empty(shop.Sender.Messages);
        Assert.Equal(0, shop.Scalar("SELECT COUNT(*) FROM item_slots"));
    }

    [Fact]
    public async Task Lock_change_rollback_and_stale_session_leave_flag_clear()
    {
        var trace = new InventorySortProtocolCommandFlowTests.Trace();
        using var shop = InventorySortProtocolCommandFlowTests.CreateFixture(trace);
        await shop.SeedCore(12, StackableItemCore.Create(1, 3000, 55));
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using (var tx = scope.Begin())
                Assert.True(await shop.Services.GetRequiredService<IInventorySortDomainService>().ChangeLockAsync(
                    shop.Session.CharacterId, new(BusinessInventorySpace.CarriedEquipment, 3), InventorySortLockAction.Toggle, default));
        });
        var old = shop.Session;
        shop.Select(2);
        trace.Stale = old;
        await InventorySortWire.Lock(shop, new(InventoryContainerType.Main, 12), InventorySortLockAction.Toggle);
        Assert.Empty(shop.Sender.Messages);
        var bag = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
            .GetStore(old.CharacterId, BusinessInventoryStoreKind.Item).GetContainer(BusinessInventorySpace.CarriedEquipment);
        Assert.Equal((byte)0, (await bag.GetAsync(3, default))!.Snapshot.ToCore().SortLockFlag);
    }

    [Fact]
    public async Task Quest_sort_relocates_legacy_overstack_piles_without_disconnect_preserving_totals_locks_and_idempotence()
    {
        using var shop = Fixture();
        await shop.SeedCore(178, StackableItemCore.Create(4, 4473, 12) with { SortLockFlag = 1 });
        await shop.SeedCore(179, StackableItemCore.Create(4, 4473, 3));
        await shop.SeedCore(180, StackableItemCore.Create(4, 4473, 94));
        await shop.SeedCore(182, StackableItemCore.Create(4, 4183, 17));

        for (var round = 0; round < 2; round++)
        {
            var beforeMessages = shop.Sender.Messages.Count;
            var beforeBatches = shop.Sender.Batches.Count;
            await InventorySortWire.Sort(shop, BusinessInventorySpace.Quest);
            Assert.Empty(shop.Sender.Outbound.Closes);
            var ack = Assert.Single(shop.Sender.Messages.Skip(beforeMessages).OfType<SortItemResponse>());
            Assert.Equal(new SortItemResponse(0, true), ack);
            var batch = Assert.Single(shop.Sender.Batches.Skip(beforeBatches));
            Assert.Equal(new ushort[] { 0x0014, 0x000D, 0x00FB },
                batch.Frames.Select(frame => BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1, 2))));

            var quest = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item)
                .GetContainer(BusinessInventorySpace.Quest);
            var slot0 = await quest.GetAsync(0, default);
            var slot1 = await quest.GetAsync(1, default);
            var slot2 = await quest.GetAsync(2, default);
            var slot3 = await quest.GetAsync(3, default);
            Assert.Equal((4183, 17, (byte)0), (slot0!.ItemId, slot0.Count, slot0.Snapshot.SortLockFlag));
            Assert.Equal((4473, 12, (byte)1), (slot1!.ItemId, slot1.Count, slot1.Snapshot.SortLockFlag));
            Assert.Equal((4473, 3, (byte)0), (slot2!.ItemId, slot2.Count, slot2.Snapshot.SortLockFlag));
            Assert.Equal((4473, 94, (byte)0), (slot3!.ItemId, slot3.Count, slot3.Snapshot.SortLockFlag));
            Assert.Null(await quest.GetAsync(4, default));
            Assert.Null(await quest.GetAsync(5, default));
            Assert.Equal(17, shop.Count(4183));
            Assert.Equal(109, shop.Count(4473));
        }
    }

    [Fact]
    public async Task Other_sortable_spaces_relocate_legacy_overstack_piles_and_preserve_totals()
    {
        using var shop = WarehouseStorageTests.Fixture(s =>
        {
            s.AddSingleton<IInventorySortKeySource, Keys>();
            s.AddSingleton<IItemPlacementDefinitionSource, SortPlacements>();
        });
        shop.Sql("INSERT INTO account_cargo_state(account_id,selection_key,value32) VALUES(1,16,0)");

        await shop.SeedCore(68, StackableItemCore.Create(2, 4201, 19));
        await shop.SeedCore(70, StackableItemCore.Create(2, 4200, 11));
        await shop.SeedCore(124, StackableItemCore.Create(3, 4301, 19));
        await shop.SeedCore(126, StackableItemCore.Create(3, 4300, 11));
        await shop.SeedCore(3, StackableItemCore.Create(3, 4301, 94), InventoryContainerType.PersonalCargo);
        await shop.SeedCore(5, StackableItemCore.Create(3, 4300, 17), InventoryContainerType.PersonalCargo);
        await SeedAccountCargo(shop, 2, StackableItemCore.Create(2, 4201, 94));
        await SeedAccountCargo(shop, 4, StackableItemCore.Create(2, 4200, 17));

        foreach (var space in new[]
        {
            BusinessInventorySpace.Consumable,
            BusinessInventorySpace.Material,
            BusinessInventorySpace.PersonalCargo,
            BusinessInventorySpace.AccountCargo,
        })
        {
            for (var round = 0; round < 2; round++)
            {
                var before = shop.Sender.Messages.Count;
                await InventorySortWire.Sort(shop, space);
                Assert.Empty(shop.Sender.Outbound.Closes);
                Assert.True(Assert.Single(shop.Sender.Messages.Skip(before).OfType<SortItemResponse>()).Success);
            }
        }

        var store = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
            .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item);
        var consumable = store.GetContainer(BusinessInventorySpace.Consumable);
        Assert.Equal((4200, 11), ((await consumable.GetAsync(0, default))!.ItemId, (await consumable.GetAsync(0, default))!.Count));
        Assert.Equal((4201, 19), ((await consumable.GetAsync(1, default))!.ItemId, (await consumable.GetAsync(1, default))!.Count));
        var material = store.GetContainer(BusinessInventorySpace.Material);
        Assert.Equal((4300, 11), ((await material.GetAsync(0, default))!.ItemId, (await material.GetAsync(0, default))!.Count));
        Assert.Equal((4301, 19), ((await material.GetAsync(1, default))!.ItemId, (await material.GetAsync(1, default))!.Count));
        var personal = store.GetContainer(BusinessInventorySpace.PersonalCargo);
        Assert.Equal((4300, 17), ((await personal.GetAsync(0, default))!.ItemId, (await personal.GetAsync(0, default))!.Count));
        Assert.Equal((4301, 94), ((await personal.GetAsync(1, default))!.ItemId, (await personal.GetAsync(1, default))!.Count));
        var account = store.GetContainer(BusinessInventorySpace.AccountCargo);
        Assert.Equal((4200, 17), ((await account.GetAsync(0, default))!.ItemId, (await account.GetAsync(0, default))!.Count));
        Assert.Equal((4201, 94), ((await account.GetAsync(1, default))!.ItemId, (await account.GetAsync(1, default))!.Count));
    }

    [Fact]
    public async Task Stack_limit_enforcement_remains_strict_for_put_add_and_merge_after_legacy_sort()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = Fixture();
            await shop.SeedCore(180, StackableItemCore.Create(4, 4473, 94));
            await shop.SeedCore(182, StackableItemCore.Create(4, 4473, 3));
            await Sort(shop, BusinessInventorySpace.Quest);

            var quest = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item)
                .GetContainer(BusinessInventorySpace.Quest);
            Assert.Equal(94, (await quest.GetAsync(0, default))!.Count);
            Assert.Equal(3, (await quest.GetAsync(1, default))!.Count);

            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            await using (var tx = scope.Begin())
            {
                var lifecycle = shop.Services.GetRequiredService<IItemLifecycleDomainService>();
                var over = await lifecycle.CreateAsync(ItemSnapshot.FromCore(StackableItemCore.Create(4, 4473, 6), true), default);
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => quest.PutAsync(2, over, default).AsTask());
                Assert.Contains("stack limit", ex.Message, StringComparison.OrdinalIgnoreCase);
                await lifecycle.DeleteItemAsync(over, default);
                await tx.CommitAsync(default);
            }

            await using (var tx = scope.Begin())
            {
                var movement = shop.Services.GetRequiredService<IItemMovementDomainService>();
                var merge = await movement.MoveWithinBackingAsync(
                    new(new(BusinessInventorySpace.Quest, 1), quest),
                    new(new(BusinessInventorySpace.Quest, 0), quest),
                    3, default);
                Assert.Equal(new ItemMoveOutcome.Refused(ItemMoveRefusal.MergeExceedsStackLimit), merge);

                var added = await quest.AddAsync(4473, 3, default);
                var joined = Assert.IsType<ItemPlacementOutcome.AddedToPile>(added.Placement);
                Assert.Equal(1, joined.SlotIndex);
                Assert.Equal(2, joined.Added);
                Assert.Equal(5, joined.Total);
                await tx.CommitAsync(default);
            }

            Assert.Equal(94, (await quest.GetAsync(0, default))!.Count);
            Assert.Equal(5, (await quest.GetAsync(1, default))!.Count);
        });
    }

    [Fact]
    public async Task Reorder_rejects_occupied_target_duplicate_slots_unopened_slot_and_cross_space_moves()
    {
        await TestGameplay.RunAsync(async () =>
        {
            using var shop = Fixture();
            await shop.SeedCore(177, StackableItemCore.Create(4, 4473, 94));
            await shop.SeedCore(178, StackableItemCore.Create(4, 4183, 17));
            var scope = (DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>();
            var quest = shop.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Session.CharacterId, BusinessInventoryStoreKind.Item)
                .GetContainer(BusinessInventorySpace.Quest);
            var physical = shop.Services.GetRequiredService<ICharacterContainerDomainService>()
                .GetContainer(shop.Session.CharacterId, InventoryContainerType.Main);

            await using (var tx = scope.Begin())
            {
                var first = (await quest.GetAsync(0, default))!;
                var second = (await quest.GetAsync(1, default))!;
                var open = await quest.OpenSlotCountAsync(default);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    quest.ReorderAsync([new(first, 1)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    quest.ReorderAsync([new(first, 2), new(first, 3)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    quest.ReorderAsync([new(first, 2), new(second, 2)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    quest.ReorderAsync([new(first, open)], default).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    physical.ReorderAsync([new(first, 121)], default).AsTask());
            }

            Assert.Equal(94, (await quest.GetAsync(0, default))!.Count);
            Assert.Equal(17, (await quest.GetAsync(1, default))!.Count);
        });
    }

    private static async Task SeedAccountCargo(ShopFixture shop, int slot, InventoryItemCoreState core)
    {
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            await using var tx = ((DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>()).Begin();
            var session = shop.Services.GetRequiredService<IItemDomainStore>().SessionIn(
                shop.Services.GetRequiredService<IDomainTransactionAccessor>().Current!);
            var id = ContainerId.ForAccountCargo(shop.Session.AccountId);
            var snapshot = ItemSnapshot.FromCore(core, true);
            await session.PutAsync(id, slot, await session.CreateAsync(snapshot, default), default);
            await tx.CommitAsync(default);
        });
    }

    private static byte[] Encode(ShopFixture shop, IServerNetworkMessage message)
    {
        var registration = shop.Services.GetServices<ServerMessageEncoderRegistration>()
            .Single(value => value.MessageType == message.GetType());
        return Assert.Single(((IServerMessageEncoder)shop.Services.GetRequiredService(registration.EncoderType)).Encode(message));
    }

    private static ShopFixture Fixture() => new(s => { s.AddSingleton<IInventorySortKeySource, Keys>(); s.AddSingleton<IItemPlacementDefinitionSource, SortPlacements>(); });
    private static async Task Sort(ShopFixture shop, BusinessInventorySpace space,
        InventorySortOrder order = InventorySortOrder.Default)
    {
        await using var tx = ((DomainTransactionScope)shop.Services.GetRequiredService<IDomainTransactionAccessor>()).Begin();
        Assert.True(await shop.Services.GetRequiredService<IInventorySortDomainService>()
            .SortAsync(shop.Session.CharacterId, space, order, default));
        await tx.CommitAsync(default);
    }

    private sealed class Keys : IInventorySortKeySource
    {
        public ValueTask<InventorySortKeys> GetAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult(new InventorySortKeys(0, itemId == 100310669 ? 80 : 1, 0, ""));
    }
    private sealed class SortPlacements : IItemPlacementDefinitionSource
    {
        public ValueTask<ItemPlacement?> GetAsync(int id, CancellationToken ct) => id switch
        {
            3000 => ValueTask.FromResult<ItemPlacement?>(new(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 47)) { WorldClass = ItemWorldClass.Equipment }),
            4183 or 4473 => ValueTask.FromResult<ItemPlacement?>(new(4, 5, new(BusinessInventorySpace.Quest, 0, 55))),
            4200 or 4201 => ValueTask.FromResult<ItemPlacement?>(new(2, 5, new(BusinessInventorySpace.Consumable, 0, 55))),
            4300 or 4301 => ValueTask.FromResult<ItemPlacement?>(new(3, 5, new(BusinessInventorySpace.Material, 0, 55))),
            _ => new NpcShopTestContent().GetAsync(id, ct),
        };
    }

}
