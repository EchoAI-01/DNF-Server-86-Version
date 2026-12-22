using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Dfo.Server.Networking.Tests.Characterization.CharacterizationSteps;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class QuestClearMapUnlockWireTests
{
    private const int StoryCouponItemId = 10_006_007;
    private const int DriftCaveSpiderDungeonId = 150;
    private const int DriftCaveSpiderEpicQuestId = 1856;
    private static readonly byte[] VacantAcceptedQuestBody = [1, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0, 0];

    [PvfFact]
    public async Task High_level_new_character_using_story_coupon_keeps_cleared_map_state_across_selections_giveup_and_relogin()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var host = await CharacterizationHost.StartAsync(null, ct);
        const string login = "quest-clear-map-unlock";
        var ticket = await host.RegisterAndIssueTicketAsync(login, ct);

        async Task<WireClient> EnterAsync((string MId, string Ticket) entry, bool create, byte? targetLevel = null)
        {
            var client = await host.ConnectAsync("map-unlock", ct);
            await client.LoginAsync(entry.MId, entry.Ticket, ct);
            if (create)
                await client.CreateCharacterAsync("MapUnlock", ct);
            await client.SelectCharacterAsync(ct, 0);
            if (targetLevel is { } level)
            {
                await TestGameplay.RunAsync(host.Services, () => TestUseCase.RunAsync(host.Services, async () =>
                    await host.Services.GetRequiredService<ICharacterDomainService>()
                        .Get(new(client.WireUserId)).SetLevelAsync(level, ct)));
            }
            return client;
        }

        static void AssertSelectionBurst(IReadOnlyList<WireFrame> frames)
        {
            var keys = frames
                .Where(frame => frame.Is(0, 0x0002) || frame.Is(1, 0x000F) || frame.Is(0, 0x0003)
                    || frame.Is(0, 0x001A) || frame.Is(0, 0x0005) || frame.Is(0, 0x001B))
                .Select(frame => (frame.Selector, frame.Type))
                .ToArray();
            var ackIndex = Array.IndexOf(keys, ((byte)1, (ushort)0x000F));
            var permIndex = Array.IndexOf(keys, ((byte)0, (ushort)0x0005));
            var stateIndex = Array.IndexOf(keys, ((byte)0, (ushort)0x001B));
            Assert.True(ackIndex >= 1, $"Missing CMD 0x000F ACK after NOTI 0x0002: {string.Join(',', keys)}");
            Assert.Contains(((byte)0, (ushort)0x0002), keys);
            Assert.Contains(((byte)0, (ushort)0x0003), keys);
            Assert.Contains(((byte)0, (ushort)0x001A), keys);
            Assert.True(permIndex > ackIndex, $"Missing NOTI 0x0005 after ACK: {string.Join(',', keys)}");
            Assert.True(stateIndex > permIndex, $"Missing NOTI 0x001B after NOTI 0x0005: {string.Join(',', keys)}");
        }

        static ushort FirstAcceptableQuest(WireFrame frame)
        {
            Assert.True(frame.Body.Length >= 5, "Expected at least one acceptable quest in NOTI 0x0015.");
            var count = BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.Slice(1, 2));
            Assert.True(count > 0, "Expected non-empty acceptable quest list.");
            return BinaryPrimitives.ReadUInt16LittleEndian(frame.Body.Slice(3, 2));
        }

        // 1. New character (TutorialCompleted=false) raised to Lv.84, then directly uses story coupon 10006007.
        using var first = await EnterAsync(ticket, create: true, targetLevel: 84);
        await first.MoveToSharedAreaAsync(ct);
        var grant = await TestGameplay.RunAsync(host.Services, () => TestUseCase.RunAsync(host.Services, () =>
            host.Services.GetRequiredService<IItemGrantDomainService>().GrantAllPersistentAsync(
                new(first.WireUserId), StoryCouponItemId, 1, ct)));
        var couponSlot = checked((ushort)A21InventoryLayout.ToGameSlot(Assert.Single(grant.Items).Slot).Index);

        var beforeCoupon = first.Frames.Count();
        byte[] useCouponBody = [.. U16(couponSlot), 0, .. U32(0), .. U32(77), .. U32(0), .. U32(0)];
        await first.SendAsync(0x0204, useCouponBody, ct);
        await first.FenceAsync(ct);
        var couponFrames = first.Frames.Skip(beforeCoupon).ToArray();

        var couponOrder = couponFrames
            .Where(frame => frame.Is(1, 0x0204) || frame.Is(0, 0x000E) || frame.Is(0, 0x023F)
                || frame.Is(0, 0x0164) || frame.Is(0, 0x0015))
            .Select(frame => (frame.Selector, frame.Type))
            .ToArray();
        Assert.Equal([
            ((byte)1, (ushort)0x0204),
            ((byte)0, (ushort)0x000E),
            ((byte)0, (ushort)0x023F),
            ((byte)0, (ushort)0x0164),
            ((byte)0, (ushort)0x0015),
        ], couponOrder);

        var couponAccepted = Assert.Single(couponFrames, frame => frame.Is(0, 0x023F));
        Assert.Equal(VacantAcceptedQuestBody, couponAccepted.Body.ToArray());
        var couponVisibility = Assert.Single(couponFrames, frame => frame.Is(0, 0x0164));
        Assert.Equal(30_004, couponVisibility.Body.Length);
        Assert.Equal(1, couponVisibility.Body[4 + DriftCaveSpiderEpicQuestId]);

        // 2. First dungeon selection after coupon: full selection state without deferring or losing cleared quests.
        var beforeFirstSelect = first.Frames.Count();
        await first.SendAsync(0x000F, [0, 0, 0, 0], ct);
        await first.FenceAsync(ct);
        AssertSelectionBurst(first.Frames.Skip(beforeFirstSelect).ToArray());

        // 3. Back to town and second dungeon selection, then directly enter an epic-gated ordinary dungeon (150).
        await first.SendAsync(0x0084, [], ct);
        await first.FenceAsync(ct);
        var beforeSecondSelect = first.Frames.Count();
        await first.SendAsync(0x000F, [0, 0, 0, 0], ct);
        await first.FenceAsync(ct);
        AssertSelectionBurst(first.Frames.Skip(beforeSecondSelect).ToArray());

        var beforeEnter = first.Frames.Count();
        byte[] enterDungeon150 = [.. U32(DriftCaveSpiderDungeonId), 0, 0, 0, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0];
        await first.SendAsync(0x0010, enterDungeon150, ct);
        var entered = await first.ReadUntilAsync(
            frame => frame.Is(0, 0x001D) || frame.Is(1, 0x0010), ct);
        Assert.False(entered.Is(1, 0x0010),
            $"Ordinary dungeon 150 entry was refused immediately after story coupon: {Convert.ToHexString(entered.Body)}");
        await first.FenceAsync(ct);
        Assert.Contains(first.Frames.Skip(beforeEnter), frame => frame.Is(0, 0x001C));
        await first.SendAsync(0x002A, [], ct);
        await first.FenceAsync(ct);

        // 4. Normal quest accept contrast and abandoning the last active quest must never emit count == 0 on 0x023F.
        var offerFrame = Assert.Single(couponFrames, frame => frame.Is(0, 0x0015));
        var questId = FirstAcceptableQuest(offerFrame);
        var beforeAccept = first.Frames.Count();
        await first.SendAsync(0x001F, [.. U16(0x001F), .. U16(questId)], ct);
        await first.FenceAsync(ct);
        var acceptFrames = first.Frames.Skip(beforeAccept).ToArray();
        Assert.Contains(acceptFrames, frame => frame.Is(1, 0x001F) && frame.Body[0] == 1);
        Assert.Contains(acceptFrames, frame => frame.Is(0, 0x0015));
        Assert.DoesNotContain(acceptFrames, frame => frame.Is(0, 0x023F) && frame.Body.Length == 4
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Body) == 0);

        var beforeGiveUp = first.Frames.Count();
        await first.SendAsync(0x0020, [.. U16(0x0020), .. U16(questId)], ct);
        await first.FenceAsync(ct);
        var giveUpFrames = first.Frames.Skip(beforeGiveUp).ToArray();
        Assert.Contains(giveUpFrames, frame => frame.Is(1, 0x0020) && frame.Body[0] == 1);
        var giveUpAccepted = Assert.Single(giveUpFrames, frame => frame.Is(0, 0x023F));
        Assert.Equal(VacantAcceptedQuestBody, giveUpAccepted.Body.ToArray());
        Assert.DoesNotContain(giveUpFrames, frame => frame.Is(0, 0x0164));
        first.Dispose();

        // 5. Relogin preserves the same cleared flags and dungeon selection burst.
        using var relogged = await EnterAsync(await host.IssueTicketAsync(login, ct), create: false);
        var reloginFrames = relogged.Frames.ToArray();
        var loginVisibility = Assert.Single(reloginFrames, frame => frame.Is(0, 0x0164));
        var entryReady = Assert.Single(reloginFrames, frame => frame.Is(0, 0x0016));
        Assert.True(Array.IndexOf(reloginFrames, loginVisibility) < Array.IndexOf(reloginFrames, entryReady));
        Assert.DoesNotContain(reloginFrames.TakeWhile(frame => !frame.Is(0, 0x0016)), frame => frame.Is(0, 0x023F));
        Assert.Equal(30_004, loginVisibility.Body.Length);
        Assert.Equal(1, loginVisibility.Body[4 + DriftCaveSpiderEpicQuestId]);
        Assert.DoesNotContain(relogged.Frames, frame => frame.Is(0, 0x023F) && frame.Body.Length == 4
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Body) == 0);

        await relogged.MoveToSharedAreaAsync(ct);
        var beforeReloginSelect = relogged.Frames.Count();
        await relogged.SendAsync(0x000F, [0, 0, 0, 0], ct);
        await relogged.FenceAsync(ct);
        AssertSelectionBurst(relogged.Frames.Skip(beforeReloginSelect).ToArray());
    }
}
