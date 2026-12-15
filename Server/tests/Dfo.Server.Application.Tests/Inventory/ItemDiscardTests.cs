using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.DeleteItem;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ItemDiscardTests
{
    [Fact]
    public async Task Discarding_the_last_required_item_reopens_the_carried_quest_objective()
    {
        using var bag = new ShopFixture(services =>
        {
            services.RemoveAll<IQuestContentRuleService>();
            services.AddSingleton<IQuestContentRuleService>(new HeldItemQuestRules());
        });
        bag.Sql("INSERT INTO character_active_quests(character_id,slot,quest_id,trigger_value) "
            + "VALUES(1,0,2001,0)");
        await bag.Seed(65, 5000, 1);

        await Discard(bag, 65, 5000, 1);

        Assert.Equal(0, bag.Count(5000));
        Assert.Equal(1, bag.Scalar(
            "SELECT trigger_value FROM character_active_quests WHERE character_id=1 AND quest_id=2001"));
    }

    [Fact]
    public async Task Equipment_is_removed_before_one_success_ack_and_context_does_not_change_the_decision()
    {
        using var bag = new ShopFixture();
        await bag.SeedCore(9, StackableItemCore.Create(1, 3000, 27312));
        bag.Sender.BeforeSend = () => Assert.Equal(0, bag.Count(3000));

        await Discard(bag, 9, 3000, 1, safeModeSkipIndex: 1);

        var response = Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages));
        Assert.Equal((9, 1, true),
            (response.Slot.Index, response.AppliedCount, response.Success));
    }

    [Fact]
    public async Task Part_of_an_interchangeable_pile_is_removed_authoritatively()
    {
        using var bag = new ShopFixture();
        await bag.Seed(65, 5000, 10);
        bag.Sender.BeforeSend = () => Assert.Equal(7, bag.Count(5000));

        await Discard(bag, 65, 5000, 3);

        var response = Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages));
        Assert.Equal(3, response.AppliedCount);
        Assert.True(response.Success);
        Assert.Equal(7, bag.Count(5000));
    }

    [Theory]
    [InlineData(0, 5000, 1)]
    [InlineData(1, 6000, 1)]
    [InlineData(1, 5000, 11)]
    public async Task Unsupported_operation_item_disagreement_or_excess_count_cannot_change_the_slot(
        ushort operationType, int itemId, int count)
    {
        using var bag = new ShopFixture();
        await bag.Seed(65, 5000, 10);

        await Discard(bag, 65, itemId, count, operationType);

        Assert.Equal(10, bag.Count(5000));
        var response = Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages));
        Assert.False(response.Success);
        Assert.Equal(DeleteItemResponse.CannotDelete, response.ErrorCode);
    }

    [Fact]
    public async Task A_locked_piece_is_not_discarded()
    {
        using var bag = new ShopFixture();
        await bag.SeedCore(9, StackableItemCore.Create(1, 3000, 27312) with { EquipmentLockId = 1 });

        await Discard(bag, 9, 3000, 1);

        Assert.Equal(1, bag.Count(3000));
        Assert.False(Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages)).Success);
    }

    [Fact]
    public async Task A_storage_failure_rolls_back_the_deletion_and_publishes_nothing()
    {
        using var bag = new ShopFixture();
        await bag.SeedCore(9, StackableItemCore.Create(1, 3000, 27312));
        bag.Sql("CREATE TRIGGER refuse_discard BEFORE DELETE ON item_slots "
            + "BEGIN SELECT RAISE(ABORT,'test discard failure'); END;");

        await Assert.ThrowsAsync<SqliteException>(() => Discard(bag, 9, 3000, 1).AsTask());

        Assert.Equal(1, bag.Count(3000));
        Assert.Empty(bag.Sender.Messages);
    }

    [Fact]
    public async Task A_command_for_an_old_selected_character_cannot_delete_from_its_slot()
    {
        using var bag = new ShopFixture();
        await bag.Seed(65, 5000, 10);
        var old = bag.Session;
        bag.Select(2);

        var result = await TestGameplay.RunAsync(bag.Services, async () =>
        {
            await using var tx = bag.Services.GetRequiredService<Dfo.Server.Application.Transactions.DomainTransactionScope>().Begin();
            var value = await bag.Services.GetRequiredService<Dfo.Server.Abstractions.Inventory.IItemDiscardDomainService>().DiscardAsync(
                old, new BusinessSlot(BusinessInventorySpace.Consumable, 0), 1, 1, 5000, 1,
                bag.Clock.GetUtcNow(), default);
            await tx.CommitAsync(default);
            return value;
        });

        Assert.Equal(ItemDiscardRejection.NoSession, result.Rejection);
        Assert.Equal(10, bag.Scalar(
            "SELECT count FROM item_slots WHERE owner_id=1 AND list_type=0 AND slot_index=65"));
        Assert.Empty(bag.Sender.Messages);
    }

    [Fact]
    public async Task Trade_delete_equipment_refusal_keeps_item_and_stays_consistent_across_relogin()
    {
        const int yulongjueTradeDelete = 2747723;
        using var bag = new ShopFixture(services =>
        {
            services.AddSingleton<IItemPlacementDefinitionSource>(new EquipmentPlacements(yulongjueTradeDelete));
            services.AddSingleton<IMailItemDefinitionSource>(new MapAttachTypes(new Dictionary<int, MailItemAttachType>
            {
                [yulongjueTradeDelete] = MailItemAttachType.TradeDelete,
            }));
        });
        var seeded = StackableItemCore.Create(1, yulongjueTradeDelete, 1) with
        {
            Durability = 35,
            AmplifyType = 3,
            AmplifyValue = 6,
        };
        await bag.SeedCore(64, seeded);
        var uidBefore = bag.Scalar("SELECT core_uid FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=64");

        await Discard(bag, 64, yulongjueTradeDelete, 1);

        var response = Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages));
        Assert.False(response.Success);
        Assert.Equal(DeleteItemResponse.CannotDelete, response.ErrorCode);
        Assert.Equal(1, bag.Count(yulongjueTradeDelete));
        Assert.Equal(uidBefore, bag.Scalar("SELECT core_uid FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=64"));

        // Re-select character (teardown containers, re-enter session, read fresh SQLite entry projection).
        var mainItems = await ReloginAndReadMainItemsAsync(bag);
        var slotItem = Assert.Single(mainItems, item => item.SlotIndex == 64);
        Assert.Equal(yulongjueTradeDelete, slotItem.Core.ItemId);
        Assert.Equal(uidBefore, slotItem.Identity!.Value.Value);
        Assert.Equal(3, slotItem.Core.AmplifyType);
        Assert.Equal(6, slotItem.Core.AmplifyValue);
    }

    [Fact]
    public async Task Legal_equipment_discard_persists_removal_across_relogin()
    {
        const int yulongjueSealing = 101000016;
        using var bag = new ShopFixture(services =>
        {
            services.AddSingleton<IItemPlacementDefinitionSource>(new EquipmentPlacements(yulongjueSealing));
            services.AddSingleton<IMailItemDefinitionSource>(new MapAttachTypes(new Dictionary<int, MailItemAttachType>
            {
                [yulongjueSealing] = MailItemAttachType.Sealing,
            }));
        });
        await bag.SeedCore(64, StackableItemCore.Create(1, yulongjueSealing, 1) with { Durability = 45, SealFlag = 1 });

        await Discard(bag, 64, yulongjueSealing, 1);

        var response = Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages));
        Assert.True(response.Success);
        Assert.Equal(1, response.AppliedCount);
        Assert.Equal(0, bag.Count(yulongjueSealing));
        Assert.Equal(0, bag.Scalar("SELECT COUNT(*) FROM items"));

        // Re-select character and confirm item stays absent in SQLite entry projection.
        var mainItems = await ReloginAndReadMainItemsAsync(bag);
        Assert.DoesNotContain(mainItems, item => item.SlotIndex == 64 || item.Core.ItemId == yulongjueSealing);
    }

    [SkippableTheory]
    [InlineData(2747723, false)]    // 御龙决 (chn_newmoon_101000031.equ): [rarity] 3, [attach type] [trade delete]
    [InlineData(401000039, false)]  // [幸运星]御龙决: [rarity] 3, [attach type] [trade delete]
    [InlineData(101000016, true)]   // 御龙决 (normal drop): [rarity] 3, [attach type] [sealing]
    [InlineData(101000565, true)]   // [活动]御龙决: [rarity] 3, [attach type] [trade]
    public async Task Real_pvf_yulongjue_variants_enforce_trade_delete_and_preserve_relogin_inventory(
        int itemId, bool canDiscard)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var bag = new ShopFixture(services =>
        {
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
        }, useArchive: true);
        await bag.SeedCore(64, StackableItemCore.Create(1, itemId, 1) with
        {
            Durability = 35,
            AmplifyType = 3,
            AmplifyValue = 6,
        });
        var uidBefore = bag.Scalar("SELECT core_uid FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=64");

        await Discard(bag, 64, itemId, 1);

        var response = Assert.IsType<DeleteItemResponse>(Assert.Single(bag.Sender.Messages));
        Assert.Equal(canDiscard, response.Success);
        if (!canDiscard)
            Assert.Equal(DeleteItemResponse.CannotDelete, response.ErrorCode);
        Assert.Equal(canDiscard ? 0 : 1, bag.Count(itemId));

        var mainItems = await ReloginAndReadMainItemsAsync(bag);
        if (canDiscard)
        {
            Assert.DoesNotContain(mainItems, item => item.SlotIndex == 64 || item.Core.ItemId == itemId);
        }
        else
        {
            var preserved = Assert.Single(mainItems, item => item.SlotIndex == 64);
            Assert.Equal(itemId, preserved.Core.ItemId);
            Assert.Equal(uidBefore, preserved.Identity!.Value.Value);
            Assert.Equal(3, preserved.Core.AmplifyType);
            Assert.Equal(6, preserved.Core.AmplifyValue);
        }
    }

    private static async Task<IReadOnlyList<InventoryItemState>> ReloginAndReadMainItemsAsync(ShopFixture bag)
    {
        var characterId = bag.Session.CharacterId;
        TestGameplay.Run(bag.Services, () =>
            bag.Services.GetRequiredService<ICharacterContainerDomainService>().Clear(characterId));
        bag.Select(2);
        bag.Select(characterId.Value);
        var reloaded = await bag.Services.GetRequiredService<ICharacterInventoryEntryDomainService>()
            .ReadCurrentAsync(bag.Session.AccountId, bag.Session.CharacterId, default);
        return reloaded.Containers.Single(c => c.ContainerType == InventoryContainerType.Main).Items;
    }

    private static async ValueTask Discard(ShopFixture bag, ushort slot, int itemId, int count,
        ushort operationType = 1, byte safeModeSkipIndex = 0) =>
        _ = await DeleteWire.Send(bag, slot, itemId, count, operationType, safe: safeModeSkipIndex);

    private sealed class EquipmentPlacements(params int[] equipmentIds) : IItemPlacementDefinitionSource
    {
        private readonly HashSet<int> ids = [.. equipmentIds];

        public ValueTask<ItemPlacement?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ItemPlacement?>(ids.Contains(itemId)
                ? new(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 55)) { ItemId = itemId, WorldClass = ItemWorldClass.Equipment }
                : new(2, 10, new(BusinessInventorySpace.Consumable, 0, 1)) { ItemId = itemId });
    }

    private sealed class MapAttachTypes(IReadOnlyDictionary<int, MailItemAttachType> map) : IMailItemDefinitionSource
    {
        public ValueTask<MailItemDefinition?> GetAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(map.TryGetValue(itemId, out var attach)
                ? new MailItemDefinition(attach, attach.ToString(), null)
                : null);
    }

    private sealed class HeldItemQuestRules : IQuestContentRuleService
    {
        private static readonly QuestDefinition Quest = new(
            2001, "hold an item", null, null, null, null, null, null, [], "seeking", "",
            null, null, null, null, null, null, null, [], [], [], [],
            SeekingItems: [new SeekingItemRequirement(5000, 1)]);

        public ValueTask<IReadOnlyList<QuestDefinition>> AllAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<QuestDefinition>>([Quest]);

        public ValueTask<QuestDefinition?> FindAsync(int questId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<QuestDefinition?>(questId == Quest.QuestId ? Quest : null);

        public ValueTask<IReadOnlyList<TrainingQuestAvailability>> TrainingAvailabilityAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<TrainingQuestAvailability>>([]);

        public QuestParameters Parameters() => throw new NotSupportedException();
    }
}
