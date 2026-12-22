using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Buffers.Binary;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class CeraShopRestrictionTests
{
    private static CeraShopFixture RestrictedShop(int days = 30, int maxCount = 1)
    {
        var shop = new CeraShopFixture();
        shop.Host.Sql("INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0),(2,0)");
        shop.Content.Products[110001] = shop.Content.Products[110001] with
        { PurchaseRestriction = new(32, days, maxCount), Count = 1 };
        return shop;
    }

    [Fact]
    public async Task Purchase_limit_is_per_character_survives_read_and_expires_at_boundary()
    {
        using var shop = RestrictedShop();
        var entry = CeraShopTestContent.Entry(110001);
        var first = await shop.Buy(entry);
        Assert.NotNull(first.Receipt);
        var now = shop.Host.Clock.GetUtcNow();
        var expectedEnd = checked((int)now.AddDays(30).ToUnixTimeSeconds());
        Assert.Equal(expectedEnd, shop.Host.Scalar("SELECT end_time FROM character_purchase_restrictions WHERE character_id=1 AND restriction_id=32"));
        Assert.Equal(0, shop.Host.Scalar("SELECT remaining_count FROM character_purchase_restrictions WHERE character_id=1 AND restriction_id=32"));
        Assert.Equal(new AccountCompatibilityEntryState(32, expectedEnd, 0), Assert.Single(first.Receipt.PurchaseRestrictions!));
        var service = shop.Host.Services.GetRequiredService<ICeraShopPurchaseRestrictionDomainService>();
        Assert.Equal(first.Receipt.PurchaseRestrictions, (await service.ReadAsync(new(1), now, default)).Entries);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry)).Rejection);
        Assert.Equal(99980, shop.Cera);

        // Verify expiry boundary on character 1 before switching characters.
        shop.Host.Clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry)).Rejection);
        shop.Host.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty((await service.ReadAsync(new(1), shop.Host.Clock.GetUtcNow(), default)).Entries);
        Assert.NotNull((await shop.Buy(entry)).Receipt);
        Assert.Equal(99960, shop.Cera);
        Assert.Equal(1, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));

        // Another character on the same account has an independent per-character quota.
        shop.Host.Select(2);
        Assert.Empty((await service.ReadAsync(new(2), shop.Host.Clock.GetUtcNow(), default)).Entries);
        Assert.NotNull((await shop.Buy(entry)).Receipt);
        Assert.Equal(99940, shop.Cera);
        Assert.Equal(2, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
    }

    [Fact]
    public async Task Multi_count_limit_decrements_remaining_count_per_character_and_supports_cart_of_two()
    {
        using var shop = RestrictedShop(days: 1, maxCount: 2);
        var entry = CeraShopTestContent.Entry(110001);
        var first = await shop.Buy(entry);
        Assert.NotNull(first.Receipt);
        var expectedEnd = checked((int)shop.Host.Clock.GetUtcNow().AddDays(1).ToUnixTimeSeconds());
        Assert.Equal(new AccountCompatibilityEntryState(32, expectedEnd, 1), Assert.Single(first.Receipt.PurchaseRestrictions!));
        Assert.Equal(1, shop.Host.Scalar("SELECT remaining_count FROM character_purchase_restrictions WHERE character_id=1 AND restriction_id=32"));

        // Exceeding remaining count in a single cart is refused without mutating state.
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry, entry)).Rejection);
        Assert.Equal(1, shop.Host.Scalar("SELECT remaining_count FROM character_purchase_restrictions WHERE character_id=1 AND restriction_id=32"));

        shop.Host.Clock.Advance(TimeSpan.FromHours(2));
        var second = await shop.Buy(entry);
        Assert.NotNull(second.Receipt);
        Assert.Equal(new AccountCompatibilityEntryState(32, expectedEnd, 0), Assert.Single(second.Receipt.PurchaseRestrictions!));
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry)).Rejection);

        // Character 2 on the same account can buy both in one cart independently.
        shop.Host.Select(2);
        var both = await shop.Buy(entry, entry);
        Assert.NotNull(both.Receipt);
        Assert.Equal(0, Assert.Single(both.Receipt.PurchaseRestrictions!).Flag);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry)).Rejection);
    }

    [Fact]
    public async Task Duplicate_cart_and_insufficient_funds_do_not_claim_restriction()
    {
        using var shop = RestrictedShop();
        var entry = CeraShopTestContent.Entry(110001);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(entry, entry)).Rejection);
        Assert.Equal(100000, shop.Cera);
        shop.Host.Sql("UPDATE accounts SET cera=0");
        Assert.Equal(CeraShopRejection.InsufficientFunds, (await shop.Buy(entry)).Rejection);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
        Assert.Equal(0, shop.Host.Count(6000));
        shop.Host.Sql("UPDATE accounts SET cera=100000");
        Assert.NotNull((await shop.Buy(entry)).Receipt);
    }

    [Fact]
    public async Task Late_item_write_failure_rolls_back_limit_payment_and_rewards()
    {
        using var shop = RestrictedShop();
        shop.Host.Sql("CREATE TRIGGER fail_reward BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'forced late reward failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => shop.Buy(CeraShopTestContent.Entry(110001)));
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
        Assert.Equal(0, shop.Host.Count(6000));
        shop.Host.Sql("DROP TRIGGER fail_reward");
        Assert.NotNull((await shop.Buy(CeraShopTestContent.Entry(110001))).Receipt);
    }

    [Fact]
    public async Task Full_bag_rejection_does_not_charge_or_claim_limit()
    {
        using var shop = RestrictedShop();
        foreach (var slot in new[] { 65, 66, 3, 4, 5, 6, 7, 8 }) await shop.Host.Seed(slot, 3, 10);
        Assert.Equal(CeraShopRejection.NoRoom, (await shop.Buy(CeraShopTestContent.Entry(110001))).Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
    }

    [Fact]
    public async Task Restriction_notification_contains_all_entries_because_client_replaces_the_list()
    {
        using var shop = RestrictedShop();
        shop.Host.Sql("INSERT INTO character_purchase_restrictions VALUES(1,9,2147439600,0)");
        await shop.Handle(CeraShopTestContent.Input(CeraShopTestContent.Entry(110001)));
        var message = Assert.Single(shop.Host.Sender.Messages, m => m.GetType().Name == "PurchaseRestrictionCompatibilityMessage");
        var frame = shop.Encode(message);
        Assert.Equal((ushort)0x0344, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1, 2)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(15, 4)));
        Assert.Equal(9, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(19, 4)));
        Assert.Equal(32, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(31, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(27, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(39, 4)));
    }

    [Fact]
    public async Task Zero_period_limit_is_permanent_and_other_characters_remain_independent()
    {
        using var shop = RestrictedShop(0);
        Assert.NotNull((await shop.Buy(CeraShopTestContent.Entry(110001))).Receipt);
        shop.Host.Clock.Advance(TimeSpan.FromDays(365));
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(110001))).Rejection);
        var other = await shop.Host.Services.GetRequiredService<ICeraShopPurchaseRestrictionDomainService>().ReadAsync(new(2), shop.Host.Clock.GetUtcNow(), default);
        Assert.Empty(other.Entries);
    }

    [SkippableFact]
    public async Task Light_heart_package_purchase_delivers_fixed_and_selected_rewards_once()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var entry = CeraShopTestContent.Entry(101236) with
        {
            Selections = [new(2682780, 0, 0)],
        };
        var result = await shop.Buy(entry);
        Assert.True(result.Receipt is not null, $"{result.Rejection}: {result.Detail}");
        Assert.Equal(98040, shop.Cera);
        foreach (var (id, count) in new (int, int)[]
        {
            (1,10),(8,50),(2682773,100),(2682767,20),(2660672,50),
            (2682770,20),(2682771,30),(2682776,30),(2682772,2),(2682777,50),(2682774,30),
        })
            Assert.Equal(count, shop.Host.Count(id));
        Assert.Equal(0, shop.Host.Count(2682780));
        Assert.Equal(0, shop.Host.Count(2682775));
        var repeated = await shop.Buy(entry);
        Assert.Null(repeated.Receipt);
        Assert.Equal(98040, shop.Cera);
        Assert.Equal(30, shop.Host.Count(2682774));
    }

    [SkippableFact]
    public async Task Light_heart_second_selection_delivers_only_that_choice()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var result = await shop.Buy(CeraShopTestContent.Entry(101236) with { Selections = [new(2682780, 0, 1)] });
        Assert.True(result.Receipt is not null, $"{result.Rejection}: {result.Detail}");
        Assert.Equal(30, shop.Host.Count(2682775));
        Assert.Equal(0, shop.Host.Count(2682774));
    }

    [SkippableTheory]
    [InlineData(0, 2682768, 2682769, 5, "0000010000FFFF738B010000019BEF280000000000000000000000")]
    [InlineData(1, 2682769, 2682768, 0, "0000010000FFFF738B010000019BEF280000000100000000000000")]
    public async Task Hope_star_package_wire_purchase_charges_delivers_virtual_coins_and_selected_potion(
        ushort choice, int selectedItem, int unselectedItem, int initialCoins, string wireHex)
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        shop.Host.Sql($"UPDATE accounts SET happy_token_cera=180, token_cera=500, cera=10000 WHERE account_id=1; UPDATE characters SET level=40, exp={shop.Host.ExperienceForLevel(40)} WHERE character_id=1;");
        if (initialCoins > 0) await shop.Host.Seed(1, 1, initialCoins, 0);

        await CeraPurchaseWire.SendAsync(shop.Host, Convert.FromHexString(wireHex), 7);

        Assert.Equal(4, shop.Host.Sender.Messages.Count);
        var ack = Assert.IsType<Dfo.Server.Protocol.Game.CeraShopPurchase.CeraShopPurchaseResponse>(shop.Host.Sender.Messages[0]);
        Assert.Equal(101235, ack.ProductId);
        Assert.Equal(0, shop.Host.Scalar("SELECT happy_token_cera FROM accounts WHERE account_id=1"));
        Assert.Equal(0, shop.Host.Scalar("SELECT token_cera FROM accounts WHERE account_id=1"));
        Assert.Equal(9000, shop.Cera);

        var delta = Assert.IsType<Dfo.Server.Protocol.Game.InventoryDeltaMessage>(shop.Host.Sender.Messages[2]);
        Assert.Equal(InventoryContainerType.Main, delta.ContainerType);
        Assert.Equal(10, delta.Items.Count);
        Assert.Equal((1, 1, initialCoins + 10), (delta.Items[0].SlotIndex, delta.Items[0].Core!.ItemId, delta.Items[0].Core!.Value));

        var restrictionFrame = shop.Encode(shop.Host.Sender.Messages[3]);
        Assert.Equal((ushort)0x0344, BinaryPrimitives.ReadUInt16LittleEndian(restrictionFrame.AsSpan(1, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(restrictionFrame.AsSpan(15, 4)));
        Assert.Equal(31, BinaryPrimitives.ReadInt32LittleEndian(restrictionFrame.AsSpan(19, 4)));
        Assert.Equal((int)shop.Host.Clock.GetUtcNow().AddDays(30).ToUnixTimeSeconds(),
            BinaryPrimitives.ReadInt32LittleEndian(restrictionFrame.AsSpan(23, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(restrictionFrame.AsSpan(27, 4)));

        Assert.Equal(initialCoins + 10, shop.Host.Scalar("SELECT count FROM item_slots WHERE owner_id=1 AND list_type=0 AND slot_index=1 AND id=1"));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM item_slots WHERE owner_id=1 AND id=1 AND slot_index<>1"));
        foreach (var (id, count) in new (int, int)[]
        {
            (2681767, 50), (1085, 50), (2682767, 30), (2682770, 15),
            (2682771, 20), (2682772, 2), (2682146, 50), (2682147, 50), (selectedItem, 50),
        })
            Assert.Equal(count, shop.Host.Count(id));
        Assert.Equal(0, shop.Host.Count(2682779));
        Assert.Equal(0, shop.Host.Count(unselectedItem));

        var reloaded = await shop.Host.Services.GetRequiredService<ICharacterInventoryEntryDomainService>()
            .LoadAsync(shop.Host.Session.AccountId, shop.Host.Session.CharacterId, default);
        var mainItems = reloaded.Containers.Single(c => c.ContainerType == InventoryContainerType.Main).Items;
        Assert.Contains(mainItems, i => i.SlotIndex == 1 && i.Core.ItemId == 1 && i.Core.Value == initialCoins + 10);
        Assert.Contains(mainItems, i => i.Core.ItemId == selectedItem && i.Core.Value == 50);

        // Same character cannot re-purchase during the 30-day window; another character on the same account can.
        shop.Host.Sender.Messages.Clear();
        await CeraPurchaseWire.SendAsync(shop.Host, Convert.FromHexString(wireHex), 8);
        var repeatAck = Assert.IsType<Dfo.Server.Protocol.Game.CeraShopPurchase.CeraShopPurchaseResponse>(Assert.Single(shop.Host.Sender.Messages));
        Assert.Null(repeatAck.ProductId);
        Assert.Equal(1, repeatAck.ErrorCode);
        Assert.Equal(9000, shop.Cera);
        Assert.Equal(50, shop.Host.Count(selectedItem));

        shop.Host.Sql($"UPDATE characters SET level=40, exp={shop.Host.ExperienceForLevel(40)} WHERE character_id=2;");
        shop.Host.Select(2);
        shop.Host.Sender.Messages.Clear();
        var otherChoice = choice == 0
            ? "0000010000FFFF738B010000019BEF280000000100000000000000"
            : "0000010000FFFF738B010000019BEF280000000000000000000000";
        await CeraPurchaseWire.SendAsync(shop.Host, Convert.FromHexString(otherChoice), 9);
        Assert.Equal(101235, Assert.IsType<Dfo.Server.Protocol.Game.CeraShopPurchase.CeraShopPurchaseResponse>(shop.Host.Sender.Messages[0]).ProductId);
        Assert.Equal(9000 - 1680, shop.Cera);
    }

    [SkippableFact]
    public async Task Hope_star_package_rejections_and_rollbacks_leave_balances_items_and_restriction_unchanged()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var valid = CeraShopTestContent.Entry(101235) with { Selections = [new(2682779, 0, 0)] };

        // Invalid selection shapes (missing, out of range, wrong group, wrong package id, extra selection).
        foreach (var bad in new System.Collections.Immutable.ImmutableArray<CeraShopSelection>[]
        {
            [], [new(2682779, 0, 2)], [new(2682779, 1, 0)], [new(101235, 0, 0)],
            [new(2682779, 0, 0), new(2682779, 0, 1)],
        })
            Assert.Equal(CeraShopRejection.InvalidChoice, (await shop.Buy(valid with { Selections = bad })).Rejection);

        // Purchase level below 40.
        shop.Host.Sql($"UPDATE characters SET level=39, exp={shop.Host.ExperienceForLevel(39)} WHERE character_id=1;");
        Assert.Equal(CeraShopRejection.PurchaseLevel, (await shop.Buy(valid)).Rejection);
        shop.Host.Sql($"UPDATE characters SET level=40, exp={shop.Host.ExperienceForLevel(40)} WHERE character_id=1;");

        // Gift disallowed.
        var rules = shop.Host.Services.GetRequiredService<ICeraShopRuleService>();
        Assert.Equal(CeraShopRejection.UnsupportedProduct, (await rules.QuoteAsync(
            new(0, 1, 0, [valid]) { GiftRecipientName = "gift3"u8.ToArray() }, 40, shop.Host.Clock.GetUtcNow(), 1, default)).Rejection);

        // Insufficient funds (1679 < 1680).
        shop.Host.Sql("UPDATE accounts SET cera=1679 WHERE account_id=1;");
        Assert.Equal(CeraShopRejection.InsufficientFunds, (await shop.Buy(valid)).Rejection);
        Assert.Equal(1679, shop.Cera);
        shop.Host.Sql("UPDATE accounts SET cera=100000 WHERE account_id=1;");

        // Only 8 free slots across QuickSlot (6) + Consumable (56), needing 9 physical slots.
        var consumableSlots = Enumerable.Range(3, 6).Concat(Enumerable.Range(65, 56)).ToArray();
        foreach (var slot in consumableSlots.Skip(8)) await shop.Host.Seed(slot, 3, 1);
        Assert.Equal(CeraShopRejection.NoRoom, (await shop.Buy(valid)).Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Count(1));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
        shop.Host.Sql("DELETE FROM item_slots WHERE owner_id=1; DELETE FROM items;");

        // Virtual revive coin overflow rolls back wallet, restriction, and all 9 physical items.
        await shop.Host.Seed(1, 1, int.MaxValue - 5, 0);
        await CeraPurchaseWire.SendAsync(shop.Host, CeraShopTestContent.Input(valid), 7);
        var overflowAck = Assert.IsType<Dfo.Server.Protocol.Game.CeraShopPurchase.CeraShopPurchaseResponse>(Assert.Single(shop.Host.Sender.Messages));
        Assert.Null(overflowAck.ProductId);
        Assert.Equal(4, overflowAck.ErrorCode);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(int.MaxValue - 5, shop.Host.Scalar("SELECT count FROM item_slots WHERE owner_id=1 AND list_type=0 AND slot_index=1 AND id=1"));
        Assert.Equal(0, shop.Host.Count(2681767));
        Assert.Equal(0, shop.Host.Count(2682768));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
        shop.Host.Sql("DELETE FROM item_slots WHERE owner_id=1; DELETE FROM items;");

        // Late SQLite write failure rolls back wallet, restriction, and rewards cleanly.
        shop.Host.Sql("CREATE TRIGGER fail_hope_star BEFORE INSERT ON item_slots WHEN NEW.id=2682768 BEGIN SELECT RAISE(ABORT,'forced'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => shop.Buy(valid));
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Count(1));
        Assert.Equal(0, shop.Host.Count(2681767));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions"));
    }
}
