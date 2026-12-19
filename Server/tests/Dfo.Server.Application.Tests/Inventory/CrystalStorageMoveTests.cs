using System.Buffers.Binary;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.MoveItemSpace;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class CrystalStorageMoveTests
{
    public static IEnumerable<object[]> RepresentativeSharedMaterials() =>
    [
        [(byte)2, 3037, 358, (byte)11],     // Clear Cube -> PersonalCargo -> 0/0
        [(byte)2, 3036, 357, (byte)11],     // Blue Cube -> PersonalCargo -> 0/0
        [(byte)2, 3262, 359, (byte)11],     // Gold Cube -> PersonalCargo -> 0/0
        [(byte)2, 10100115, 360, (byte)3],  // Common Soul -> PersonalCargo -> 0/0
        [(byte)12, 3037, 358, (byte)11],    // Clear Cube -> AccountCargo -> 0/0
    ];

    [Theory]
    [MemberData(nameof(RepresentativeSharedMaterials))]
    public async Task Cargo_drag_to_main_slot_zero_deposits_into_empty_and_existing_shared_slot_and_preserves_total(
        byte cargoList, int itemId, int expectedVirtualSlot, byte itemKind)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await SeedCargoAsync(host, cargoList, slot: 3, itemKind, itemId, count: 500);

        // Empty crystal/soul slot: A21 drag from cargo to crystal/soul UI sends dst=(Main=0, slot=0).
        await Send(host, cargoList, 3, 0, 0, count: 200, instance: itemId);
        var firstAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(firstAck.ErrorCode);
        Assert.Equal(new GameSlot((InventoryContainerType)cargoList, 3), firstAck.SourceSlot);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, expectedVirtualSlot), firstAck.DestinationSlot);
        Assert.Equal(200, firstAck.MoveValue);
        Assert.Equal(200, host.SharedCount(itemId));
        AssertSlotInSnapshot(host, 0, expectedVirtualSlot, itemId, 200);
        AssertSlotInSnapshot(host, cargoList, 3, itemId, 300);

        // Existing stack merge: remaining 300 from cargo[3] (even with A21 #96 duplicated dstIV == itemId).
        await Send(host, cargoList, 3, 0, 0, count: 300, instance: itemId, destinationInstance: itemId);
        var secondAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(secondAck.ErrorCode);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, expectedVirtualSlot), secondAck.DestinationSlot);
        Assert.Equal(300, secondAck.MoveValue);
        Assert.Equal(500, host.SharedCount(itemId));
        AssertSlotInSnapshot(host, 0, expectedVirtualSlot, itemId, 500);
        AssertSlotInSnapshot(host, cargoList, 3, -1, 0);

        // Verbatim replay of the emptied cargo slot to 0/0 is silently refused as MoveAlreadyMade.
        await Send(host, cargoList, 3, 0, 0, count: 300, instance: itemId, destinationInstance: itemId);
        var replayAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Equal(MoveItemSpaceResponse.Silent, replayAck.ErrorCode);
        Assert.Equal(500, host.SharedCount(itemId));
        AssertSlotInSnapshot(host, cargoList, 3, -1, 0);
    }

    [Fact]
    public async Task Cargo_slot_zero_drag_to_main_slot_zero_survives_client_dst_iv_bug_and_conserves_count()
    {
        using var host = WarehouseStorageTests.Fixture();
        await SeedCargoAsync(host, 2, slot: 0, itemKind: 11, itemId: 3037, count: 941);

        // When srcSlot == 0, A21 CNInven::SendMoveItemSpace reads PersonalCargo[0] for both srcIV and dstIV.
        await Send(host, 2, 0, 0, 0, count: 941, instance: 3037, destinationInstance: 3037);
        var ack = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(ack.ErrorCode);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, 358), ack.DestinationSlot);
        Assert.Equal(941, ack.MoveValue);
        Assert.Equal(941, host.SharedCount(3037));
        AssertSlotInSnapshot(host, 2, 0, -1, 0);
        AssertSlotInSnapshot(host, 0, 358, 3037, 941);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 250)]
    [InlineData(12, 1)]
    [InlineData(12, 250)]
    public async Task Cargo_withdrawal_of_shared_material_to_bag_material_slot_routes_to_shared_slot_without_disturbing_bag(
        byte cargoList, int count)
    {
        using var host = WarehouseStorageTests.Fixture();
        host.Sql("INSERT INTO account_cargo_state(account_id,selection_key) VALUES(1,8)");
        await host.SeedShared(3036, 40);
        await host.Seed(148, 2000, 5, 3); // Unrelated item occupying Main/148 must remain untouched.
        await SeedCargoAsync(host, cargoList, slot: 2, itemKind: 11, itemId: 3036, count: count);

        await Send(host, cargoList, 2, 0, 148, count: count, instance: 3036);
        var ack = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(ack.ErrorCode);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, 357), ack.DestinationSlot);
        Assert.Equal(count, ack.MoveValue);
        Assert.Equal(40 + count, host.SharedCount(3036));
        Assert.Equal(5, host.Count(2000));
        Assert.Equal(0, host.Count(3036));
        AssertSlotInSnapshot(host, 0, 357, 3036, 40 + count);
        AssertSlotInSnapshot(host, 0, 148, 2000, 5);
        AssertSlotInSnapshot(host, cargoList, 2, -1, 0);
    }

    [Fact]
    public async Task Reversed_bag_to_cargo_deposit_of_stranded_cube_still_lands_in_cargo()
    {
        using var host = WarehouseStorageTests.Fixture();
        await host.Seed(155, 3037, 100, 11);

        // Reversed frame: empty cargo[1] as source, occupied bag[155] as destination.
        await Send(host, 2, 1, 0, 155, count: 100, instance: 0, destinationInstance: 3037);
        var ack = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(ack.ErrorCode);
        Assert.Null(await WarehouseStorageTests.Bag(host, BusinessInventorySpace.Material).GetAsync(155 - 121, default));
        Assert.Equal(100, (await WarehouseStorageTests.Bag(host, BusinessInventorySpace.PersonalCargo).GetAsync(1, default))!.Count);
        Assert.Equal(0, host.SharedCount(3037));
        AssertSlotInSnapshot(host, 2, 1, 3037, 100);
        AssertSlotInSnapshot(host, 0, 155, -1, 0);
    }

    [Theory]
    [InlineData(358)]
    [InlineData(0)]
    public async Task Bag_material_cube_can_move_directly_to_shared_slot_or_auto_zero_and_refreshes_main_snapshot(
        int targetSlot)
    {
        using var host = WarehouseStorageTests.Fixture();
        await host.SeedShared(3037, 25);
        await host.Seed(155, 3037, 75, 11);

        await Send(host, 0, 155, 0, targetSlot, count: 50, instance: 3037);
        var ack = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(ack.ErrorCode);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, 358), ack.DestinationSlot);
        Assert.Equal(50, ack.MoveValue);
        Assert.Equal(75, host.SharedCount(3037));
        Assert.Equal(25, host.Count(3037));
        AssertSlotInSnapshot(host, 0, 358, 3037, 75);
        AssertSlotInSnapshot(host, 0, 155, 3037, 25);
    }

    [Fact]
    public async Task Non_shared_item_to_main_slot_zero_and_shared_overflow_are_refused_cleanly_without_exception_or_loss()
    {
        using var host = WarehouseStorageTests.Fixture();
        await SeedCargoAsync(host, 2, slot: 0, itemKind: 2, itemId: 2000, count: 5);

        await Send(host, 2, 0, 0, 0, count: 5, instance: 2000);
        var nonSharedAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Equal(MoveItemSpaceResponse.NotMovable, nonSharedAck.ErrorCode);
        AssertSlotInSnapshot(host, 2, 0, 2000, 5);
        Assert.Empty(host.Sender.Outbound.Closes);

        // Overflow past int.MaxValue must refuse atomically without losing either side.
        await host.SeedShared(3037, int.MaxValue - 2);
        await SeedCargoAsync(host, 2, slot: 1, itemKind: 11, itemId: 3037, count: 5);
        await Send(host, 2, 1, 0, 0, count: 5, instance: 3037);
        var overflowAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Equal(MoveItemSpaceResponse.StackLimitReached, overflowAck.ErrorCode);
        Assert.Equal(int.MaxValue - 2, host.SharedCount(3037));
        AssertSlotInSnapshot(host, 2, 1, 3037, 5);
        Assert.Empty(host.Sender.Outbound.Closes);
    }

    [Theory]
    [InlineData(0, 0, 2, 0)]     // Unmapped Main/0 as source
    [InlineData(2, 0, 0, 1)]     // Unmapped Main/1 (revive coin virtual slot)
    [InlineData(2, 0, 0, 352)]   // Reserved Main/352
    [InlineData(2, 0, 0, 365)]   // Past SharedMaterial range
    [InlineData(0, 121, 1, 210)] // Past Avatar range
    [InlineData(0xFF, 0, 0, 121)] // Unknown list
    public async Task Unmapped_wire_slots_return_not_movable_instead_of_throwing_or_disconnecting(
        byte fromList, int fromSlot, byte toList, int toSlot)
    {
        using var host = WarehouseStorageTests.Fixture();
        await host.Seed(121, 3037, 10, 11);
        await SeedCargoAsync(host, 2, slot: 0, itemKind: 11, itemId: 3037, count: 20);

        await Send(host, fromList, fromSlot, toList, toSlot, count: 5, instance: 3037);
        var ack = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Equal(MoveItemSpaceResponse.NotMovable, ack.ErrorCode);
        Assert.Empty(host.Sender.Outbound.Closes);
        Assert.Equal(10, (await WarehouseStorageTests.Bag(host, BusinessInventorySpace.Material).GetAsync(0, default))!.Count);
        Assert.Equal(20, (await WarehouseStorageTests.Bag(host, BusinessInventorySpace.PersonalCargo).GetAsync(0, default))!.Count);
    }

    [PvfFact]
    public async Task Actual_pvf_supports_personal_cargo_drag_to_zero_and_withdrawal_to_shared_for_cubes_and_souls()
    {
        using var host = new ShopFixture(services =>
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(), useArchive: true);
        WarehouseStorageTests.Bind(host);
        await host.SeedShared(3037, 100);
        await host.SeedShared(3036, 50);

        // Move cubes from SharedMaterial -> PersonalCargo, then return Clear Cube via 0/0 and Blue Cube via Main/148.
        await Send(host, 0, 358, 2, 0, count: 60, instance: 3037);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        await Send(host, 0, 357, 2, 1, count: 30, instance: 3036);
        Assert.Null(Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>()).ErrorCode);
        Assert.Equal(40, host.SharedCount(3037));
        Assert.Equal(20, host.SharedCount(3036));

        await Send(host, 2, 0, 0, 0, count: 60, instance: 3037, destinationInstance: 3037);
        var clearAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(clearAck.ErrorCode);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, 358), clearAck.DestinationSlot);
        Assert.Equal(100, host.SharedCount(3037));

        await Send(host, 2, 1, 0, 148, count: 30, instance: 3036);
        var blueAck = Assert.Single(host.Sender.Messages.OfType<MoveItemSpaceResponse>());
        Assert.Null(blueAck.ErrorCode);
        Assert.Equal(new GameSlot(InventoryContainerType.Main, 357), blueAck.DestinationSlot);
        Assert.Equal(50, host.SharedCount(3036));
        Assert.Equal(0, host.Count(3036));
    }

    private static Task SeedCargoAsync(ShopFixture host, byte cargoList, int slot, byte itemKind, int itemId, int count) =>
        WarehouseStorageTests.InTransaction(host, async () =>
        {
            var space = cargoList == 12 ? BusinessInventorySpace.AccountCargo : BusinessInventorySpace.PersonalCargo;
            var bag = WarehouseStorageTests.Bag(host, space);
            var record = await host.Services.GetRequiredService<IItemLifecycleDomainService>().CreateAsync(
                ItemSnapshot.FromCore(StackableItemCore.Create(itemKind, itemId, count), true), default);
            await bag.PutAsync(slot, record, default);
        });

    private static async ValueTask Send(ShopFixture host, byte from, int source, byte into, int target,
        int count = 0, int instance = 0, int destinationInstance = 0)
    {
        host.Sender.Messages.Clear();
        _ = await MoveWire.Send(host, from, source, into, target, count,
            sourceIdentity: instance, destinationIdentity: destinationInstance);
    }

    private static void AssertSlotInSnapshot(ShopFixture host, byte list, int slot, int item, int count)
    {
        var frames = host.Sender.Messages.SelectMany(message =>
        {
            var registration = host.Services.GetServices<ServerMessageEncoderRegistration>()
                .Single(value => value.MessageType == message.GetType());
            return ((IServerMessageEncoder)host.Services.GetRequiredService(registration.EncoderType)).Encode(message);
        }).ToArray();
        Assert.Equal(1, frames[0][0]);
        var frame = Assert.Single(frames, f => f[0] == 0 && f[1] == 0x0d && f[15] == list);
        var entries = list == 12 ? 24 : 20;
        var size = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(entries - 2));
        Assert.Equal(entries + size * 101, frame.Length);
        var matching = Enumerable.Range(0, size).Select(i => entries + i * 101)
            .Where(offset => BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(offset)) == slot).ToArray();
        if (item == -1)
        {
            Assert.Empty(matching);
            return;
        }
        var entry = Assert.Single(matching);
        Assert.Equal(item, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(entry + 2)));
        Assert.Equal(count, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(entry + 6)));
    }
}
