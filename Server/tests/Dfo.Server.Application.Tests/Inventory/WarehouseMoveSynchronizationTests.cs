using System.Buffers.Binary;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.MoveItemSpace;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class WarehouseMoveSynchronizationTests
{
    public static IEnumerable<object[]> SharedMaterials() => AccountMaterialCatalog.Definitions
        .SelectMany(material => new byte[] { 2, 12 }.Select(list => new object[] { list, material.ItemId, material.VirtualSlotIndex }));

    [Theory]
    [MemberData(nameof(SharedMaterials))]
    public async Task Every_shared_material_uses_the_same_container_for_grants_deposit_and_withdrawal(byte list, int itemId, int virtualSlot)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await host.SeedShared(itemId, 7);
        await Send(host, 0, virtualSlot, list, 0, 3);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        Assert.Equal(4, host.SharedCount(itemId));
        AssertSlot(host, 0, virtualSlot, itemId, 4, 0);
        AssertSlot(host, list, 0, itemId, 3, 0);
        await WarehouseStorageTests.InTransaction(host, async () =>
            await host.Services.GetRequiredService<IItemGrantDomainService>().GrantAsync(
                host.Session.CharacterId, host.Services.GetRequiredService<ICharacterContainerDomainService>(), itemId, 2, default));
        await Send(host, list, 0, 0, virtualSlot, 3);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        Assert.Equal(9, host.SharedCount(itemId));
        AssertSlot(host, 0, virtualSlot, itemId, 9, 0);
        AssertSlot(host, list, 0, -1, 0, 0);
        Assert.Equal(0, host.Count(itemId));
    }

    [Theory]
    [MemberData(nameof(SharedMaterials))]
    public async Task Wrong_fixed_slot_and_overflow_refuse_without_losing_either_side(byte list, int itemId, int virtualSlot)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await host.SeedShared(itemId, 7);
        await Send(host, 0, virtualSlot, list, 0, 3);
        await Send(host, list, 0, 0, 354 + (virtualSlot - 354 + 1) % 11, 3);
        Assert.NotNull(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        Assert.Equal(4, host.SharedCount(itemId));
        var cargo = WarehouseStorageTests.Bag(host, list == 2 ? BusinessInventorySpace.PersonalCargo : BusinessInventorySpace.AccountCargo);
        Assert.Equal(3, (await cargo.GetAsync(0, default))!.Count);
        await host.SeedShared(itemId, int.MaxValue - 1);
        await Send(host, list, 0, 0, virtualSlot, 3);
        Assert.NotNull(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        Assert.Equal(int.MaxValue - 1, host.SharedCount(itemId));
        Assert.Equal(3, (await cargo.GetAsync(0, default))!.Count);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(12, false)]
    [InlineData(12, true)]
    public async Task Clicking_a_nonstackable_coupon_into_cargo_chooses_an_empty_slot_and_keeps_each_expiry(
        byte list, bool differentExpiry)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        var first = StackableItemCore.Create(2, 4000, 1) with { ExpireTime = int.MaxValue - 100 };
        var second = first with { ExpireTime = first.ExpireTime + (differentExpiry ? 1 : 0) };
        await host.SeedCore(65, first);
        await Send(host, 0, 65, list, 0);
        await host.SeedCore(65, second);
        await Send(host, 0, 65, list, 0);
        var acknowledgement = host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last();
        Assert.Null(acknowledgement.ErrorCode);
        Assert.Equal(new((InventoryContainerType)list, 1), acknowledgement.DestinationSlot);
        Assert.Null(await WarehouseStorageTests.Bag(host, BusinessInventorySpace.Consumable)
            .GetAsync(0, default));
        Assert.Equal(first, (await WarehouseStorageTests.Bag(host, list == 2
            ? BusinessInventorySpace.PersonalCargo : BusinessInventorySpace.AccountCargo).GetAsync(0, default))!.Snapshot.ToCore());
        AssertSlot(host, 0, 65, -1, 0, 0);
        AssertSlot(host, list, 0, 4000, 1, first.ExpireTime);
        AssertSlot(host, list, 1, 4000, 1, second.ExpireTime);
        await Send(host, 0, 65, list, 0, instance: 4000);
        Assert.NotNull(host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last().ErrorCode);
        AssertSlot(host, 0, 65, -1, 0, 0);
        AssertSlot(host, list, 0, 4000, 1, first.ExpireTime);
        AssertSlot(host, list, 1, 4000, 1, second.ExpireTime);
        await Send(host, list, 0, 0, 65);
        AssertSlot(host, list, 0, -1, 0, 0);
        AssertSlot(host, 0, 65, 4000, 1, first.ExpireTime);
        await Send(host, list, 0, 0, 65, instance: 4000);
        Assert.NotNull(host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last().ErrorCode);
        AssertSlot(host, list, 0, -1, 0, 0);
        AssertSlot(host, 0, 65, 4000, 1, first.ExpireTime);
        await Send(host, list, 1, list, 2);
        AssertSlot(host, list, 1, -1, 0, 0);
        AssertSlot(host, list, 2, 4000, 1, second.ExpireTime);
        await Send(host, 0, 65, list, 0);
        await Send(host, list, 2, list, 0);
        Assert.Equal(MoveItemSpaceResponse.StackLimitReached,
            host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last().ErrorCode);
        AssertSlot(host, list, 0, 4000, 1, first.ExpireTime);
        AssertSlot(host, list, 2, 4000, 1, second.ExpireTime);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task Click_deposit_uses_the_last_open_slot_and_refuses_only_when_all_open_slots_are_full(byte list)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        for (var slot = 0; slot < 7; slot++)
        {
            await host.Seed(65, 4000, 1);
            await Send(host, 0, 65, list, slot);
            Assert.Null(host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last().ErrorCode);
        }
        await host.Seed(65, 4000, 1);
        await Send(host, 0, 65, list, 0);
        var acknowledgement = host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last();
        Assert.Null(acknowledgement.ErrorCode);
        Assert.Equal(new((InventoryContainerType)list, 7), acknowledgement.DestinationSlot);
        AssertSlot(host, list, 7, 4000, 1, 0);
        await host.Seed(65, 4000, 1);
        var before = host.StoredCore(65);
        await Send(host, 0, 65, list, 0);
        Assert.Equal((byte)4, host.Sender.Messages.OfType<MoveItemSpaceResponse>().Last().ErrorCode);
        Assert.Equal(before, host.StoredCore(65));
        Assert.Equal(8, host.Scalar($"SELECT COUNT(*) FROM item_slots WHERE list_type={list}"));
        AssertSlot(host, list, 8, -1, 0, 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task Split_merge_and_occupied_nomination_publish_both_committed_slots(byte list)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await host.Seed(65, 2000, 8);
        await Send(host, 0, 65, list, 0, 3);
        AssertSlot(host, 0, 65, 2000, 5, 0);
        AssertSlot(host, list, 0, 2000, 3, 0);
        await Send(host, 0, 65, list, 0, 2);
        AssertSlot(host, 0, 65, 2000, 3, 0);
        AssertSlot(host, list, 0, 2000, 5, 0);
        await host.Seed(65, 5000, 1);
        await Send(host, 0, 65, list, 0);
        // An occupied nomination is redirected to an empty slot: what was stored stays stored.
        Assert.Equal(new((InventoryContainerType)list, 1),
            Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).DestinationSlot);
        AssertSlot(host, 0, 65, -1, 0, 0);
        AssertSlot(host, list, 0, 2000, 5, 0);
        AssertSlot(host, list, 1, 5000, 1, 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task Deposit_and_withdrawal_join_the_existing_pile_whatever_slot_is_nominated(byte list)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await host.Seed(65, 2000, 3);
        await Send(host, 0, 65, list, 2);
        AssertSlot(host, list, 2, 2000, 3, 0);
        await host.Seed(65, 2000, 4);
        await Send(host, 0, 65, list, 5);
        Assert.Equal(new((InventoryContainerType)list, 2),
            Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).DestinationSlot);
        AssertSlot(host, 0, 65, -1, 0, 0);
        AssertSlot(host, list, 2, 2000, 7, 0);
        AssertSlot(host, list, 5, -1, 0, 0);

        // Past the stack limit (10): the pile fills, the rest opens one new slot.
        await host.Seed(65, 2000, 6);
        await Send(host, 0, 65, list, 2);
        AssertSlot(host, 0, 65, -1, 0, 0);
        AssertSlot(host, list, 2, 2000, 10, 0);
        AssertSlot(host, list, 0, 2000, 3, 0);

        await host.Seed(66, 2000, 2);
        await Send(host, list, 0, 0, 70);
        Assert.Equal(new(InventoryContainerType.Main, 66),
            Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).DestinationSlot);
        AssertSlot(host, 0, 66, 2000, 5, 0);
        AssertSlot(host, 0, 70, -1, 0, 0);
        AssertSlot(host, list, 0, -1, 0, 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task A_deposit_with_no_pile_room_and_no_empty_slot_changes_neither_side(byte list)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        for (var slot = 0; slot < 8; slot++)
        {
            await host.Seed(65, 2000, 10);
            await Send(host, 0, 65, list, slot);
        }
        await host.Seed(65, 2000, 4);
        var before = host.StoredCore(65);
        await Send(host, 0, 65, list, 3);
        Assert.NotNull(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        Assert.Equal(before, host.StoredCore(65));
        Assert.Equal(80, host.Scalar($"SELECT SUM(count) FROM item_slots WHERE list_type={list}"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task Failed_storage_does_not_publish_a_success_or_lose_the_source(byte list)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await host.Seed(65, 4000, 1);
        await Send(host, 0, 65, list, 0);
        await host.Seed(65, 4000, 1);
        var before = host.StoredCore(65);
        host.Sql($"CREATE TRIGGER reject_cargo BEFORE INSERT ON item_slots WHEN NEW.list_type={list} BEGIN SELECT RAISE(ABORT,'forced'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => Send(host, 0, 65, list, 0).AsTask());
        Assert.Empty(host.Sender.Messages);
        Assert.Equal(before, host.StoredCore(65));
        Assert.Equal(1, host.Scalar($"SELECT COUNT(*) FROM item_slots WHERE list_type={list}"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task Cargo_and_bag_equipment_moves_succeed_when_client_duplicates_template_in_destination_iv_and_still_reject_true_replays(
        byte list)
    {
        var logs = new List<string>();
        using var host = WarehouseStorageTests.Fixture(services =>
            services.AddLogging(builder => builder.AddProvider(new CapturingLoggerProvider(logs))));
        host.Sql("INSERT OR REPLACE INTO character_container_state(character_id,list_type,list_param16) VALUES(1,2,40); "
            + "INSERT OR REPLACE INTO account_cargo_state(account_id,selection_key) VALUES(1,40);");
        var equipment = StackableItemCore.Create(1, 3000, 1234) with { Durability = 17 };
        await host.SeedCore(9, equipment);
        var originalUid = host.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=9");

        // Bag -> Cargo, same slot index (9 -> 9): A21 CNInven::SendMoveItemSpace reads dstSlot from the source container,
        // sending srcIV == 3000 and dstIV == 3000 while cargo slot 9 is empty.
        await Send(host, 0, 9, list, 9, count: 1, instance: 3000, destinationInstance: 3000);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, 0, 9, -1, 0, 0);
        AssertSlot(host, list, 9, 3000, 1234, 0);
        Assert.Equal(originalUid, host.Scalar($"SELECT core_uid FROM item_slots WHERE list_type={list} AND slot_index=9"));

        // Verbatim replay of that same frame (now bag[9] is empty and cargo[9] holds 3000) is refused as MoveAlreadyMade.
        logs.Clear();
        await Send(host, 0, 9, list, 9, count: 1, instance: 3000, destinationInstance: 3000);
        Assert.Equal(MoveItemSpaceResponse.Silent,
            Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, 0, 9, -1, 0, 0);
        AssertSlot(host, list, 9, 3000, 1234, 0);
        var depositReplayLog = Assert.Single(logs, line => line.Contains("refused as MoveAlreadyMade", StringComparison.Ordinal));
        Assert.Contains("item 3000", depositReplayLog);
        Assert.Contains("from list 0 slot 9 (iv=3000, observed=empty)", depositReplayLog);
        Assert.Contains($"to list {list} slot 9 (iv=3000, observed=item=3000 count=1 uid={originalUid})", depositReplayLog);

        // Cargo -> Bag, same slot index (9 -> 9): A21 sends srcIV == 3000 and dstIV == 3000 while bag slot 9 is empty.
        await Send(host, list, 9, 0, 9, count: 1, instance: 3000, destinationInstance: 3000);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, list, 9, -1, 0, 0);
        AssertSlot(host, 0, 9, 3000, 1234, 0);
        Assert.Equal(originalUid, host.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=9"));

        // Verbatim replay of the withdrawal is still refused and does not re-deposit the item.
        logs.Clear();
        await Send(host, list, 9, 0, 9, count: 1, instance: 3000, destinationInstance: 3000);
        Assert.Equal(MoveItemSpaceResponse.Silent,
            Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, list, 9, -1, 0, 0);
        AssertSlot(host, 0, 9, 3000, 1234, 0);
        var withdrawReplayLog = Assert.Single(logs, line => line.Contains("refused as MoveAlreadyMade", StringComparison.Ordinal));
        Assert.Contains($"from list {list} slot 9 (iv=3000, observed=empty)", withdrawReplayLog);
        Assert.Contains($"to list 0 slot 9 (iv=3000, observed=item=3000 count=1 uid={originalUid})", withdrawReplayLog);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public async Task Cargo_withdrawal_succeeds_when_another_copy_in_source_container_matches_destination_slot_and_reversed_replay_stays_blocked(
        byte list)
    {
        var logs = new List<string>();
        using var host = WarehouseStorageTests.Fixture(services =>
            services.AddLogging(builder => builder.AddProvider(new CapturingLoggerProvider(logs))));
        host.Sql("INSERT OR REPLACE INTO character_container_state(character_id,list_type,list_param16) VALUES(1,2,40); "
            + "INSERT OR REPLACE INTO account_cargo_state(account_id,selection_key) VALUES(1,40);");
        var firstCopy = StackableItemCore.Create(1, 3000, 1111) with { Durability = 11 };
        var secondCopy = StackableItemCore.Create(1, 3000, 2222) with { Durability = 22 };
        await host.SeedCore(9, firstCopy);
        await host.SeedCore(10, secondCopy);
        var firstUid = host.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=9");
        await Send(host, 0, 9, list, 2, count: 1, instance: 3000);
        await Send(host, 0, 10, list, 10, count: 1, instance: 3000, destinationInstance: 3000);

        // Cargo[2] -> Bag[10] while Cargo[10] also holds item 3000: A21 reads Cargo.GetItem(10) into dstIV == 3000.
        await Send(host, list, 2, 0, 10, count: 1, instance: 3000, destinationInstance: 3000);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, list, 2, -1, 0, 0);
        AssertSlot(host, list, 10, 3000, 2222, 0);
        AssertSlot(host, 0, 10, 3000, 1111, 0);
        Assert.Equal(firstUid, host.Scalar("SELECT core_uid FROM item_slots WHERE list_type=0 AND slot_index=10"));

        // Reversed drag: empty source Cargo[2], occupied destination Bag[10] with srcIV=0, dstIV=3000 moves it back to Cargo[2].
        await Send(host, list, 2, 0, 10, count: 1, instance: 0, destinationInstance: 3000);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, list, 2, 3000, 1111, 0);
        AssertSlot(host, 0, 10, -1, 0, 0);

        // True restatement of that reversed drag (now Cargo[2] holds 3000, Bag[10] empty, srcIV=0, dstIV=3000) is refused.
        logs.Clear();
        await Send(host, list, 2, 0, 10, count: 1, instance: 0, destinationInstance: 3000);
        Assert.Equal(MoveItemSpaceResponse.Silent,
            Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        AssertSlot(host, list, 2, 3000, 1111, 0);
        AssertSlot(host, 0, 10, -1, 0, 0);
        var reversedReplayLog = Assert.Single(logs, line => line.Contains("refused as MoveAlreadyMade", StringComparison.Ordinal));
        Assert.Contains($"from list {list} slot 2 (iv=0, observed=item=3000 count=1 uid={firstUid})", reversedReplayLog);
        Assert.Contains("to list 0 slot 10 (iv=3000, observed=empty)", reversedReplayLog);
    }

    private sealed class CapturingLoggerProvider(List<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(lines);
        public void Dispose() { }
        private sealed class CapturingLogger(List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception));
        }
    }

    private static async ValueTask Send(ShopFixture host, byte from, int source, byte into, int target,
        int count = 0, int instance = 0, int destinationInstance = 0)
    {
        host.Sender.Messages.Clear();
        _ = await MoveWire.Send(host, from, source, into, target, count,
            sourceIdentity: instance, destinationIdentity: destinationInstance);
    }

    private static void AssertSlot(ShopFixture host, byte list, int slot, int item, int count, int expiry)
    {
        var frames = host.Sender.Messages.SelectMany(message =>
        {
            var registration = host.Services.GetServices<ServerMessageEncoderRegistration>()
                .Single(value => value.MessageType == message.GetType());
            return ((IServerMessageEncoder)host.Services.GetRequiredService(registration.EncoderType)).Encode(message);
        }).ToArray();
        Assert.Equal(1, frames[0][0]); // Acknowledge before correcting the client's local move.
        var frame = Assert.Single(frames, f => f[0] == 0 && f[1] == 0x0d && f[15] == list);
        var entries = list == 12 ? 24 : 20;
        var size = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(entries - 2));
        Assert.Equal(entries + size * 101, frame.Length);
        var matching = Enumerable.Range(0, size).Select(i => entries + i * 101)
            .Where(offset => BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(offset)) == slot).ToArray();
        if (item == -1)
        {
            Assert.Empty(matching); // Full snapshots remove slots absent from the committed state.
            return;
        }
        var entry = Assert.Single(matching);
        Assert.Equal(item, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(entry + 2)));
        Assert.Equal(count, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(entry + 6)));
        Assert.Equal(expiry, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(entry + 43)));
    }
}
