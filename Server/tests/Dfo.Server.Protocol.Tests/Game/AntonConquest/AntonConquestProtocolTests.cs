using System.Buffers.Binary;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.AntonConquest;
using Dfo.Server.Protocol.Game.SequentialDungeonInfo;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;

namespace Dfo.Server.Protocol.Tests.Game.AntonConquest;

[Trait("Category", "Unit")]
public sealed class AntonConquestProtocolTests
{
    [Fact]
    public void Anton_awakening_reward_noti_encodes_count_and_15_byte_entries()
    {
        var encoder = new AntonAwakeningModeRewardEncoder();

        var emptyFrame = Assert.Single(encoder.Encode(new AntonAwakeningModeRewardMessage([])));
        Assert.Equal((byte)0x00, emptyFrame[0]);
        Assert.Equal((ushort)0x0319, BinaryPrimitives.ReadUInt16LittleEndian(emptyFrame.AsSpan(1, 2)));
        Assert.Equal(new byte[4], emptyFrame[15..]);

        var frame = Assert.Single(encoder.Encode(new AntonAwakeningModeRewardMessage(
        [
            new(UserId: 1001, CardType: 0, Flags: 0, ItemId: 10093974, Quantity: 2),
            new(UserId: 1002, CardType: 2, Flags: 1, ItemId: 10095702, Quantity: 1),
        ])));
        var body = frame.AsSpan(15);
        Assert.Equal(4 + 2 * 15, body.Length);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(body[..4]));

        Assert.Equal((ushort)1001, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4, 2)));
        Assert.Equal((byte)0, body[6]);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7, 4)));
        Assert.Equal(10093974u, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(15, 4)));

        Assert.Equal((ushort)1002, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(19, 2)));
        Assert.Equal((byte)2, body[21]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(22, 4)));
        Assert.Equal(10095702u, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(26, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(30, 4)));
    }

    [Fact]
    public void Exercise_mode_clear_noti_encodes_four_byte_u32()
    {
        var encoder = new ExerciseModeClearEncoder();

        var zero = Assert.Single(encoder.Encode(new ExerciseModeClearMessage(0)));
        Assert.Equal((byte)0x00, zero[0]);
        Assert.Equal((ushort)0x00FF, BinaryPrimitives.ReadUInt16LittleEndian(zero.AsSpan(1, 2)));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, zero[15..]);

        var nonzero = Assert.Single(encoder.Encode(new ExerciseModeClearMessage(12345)));
        Assert.Equal(12345u, BinaryPrimitives.ReadUInt32LittleEndian(nonzero.AsSpan(15)));
    }

    [Fact]
    public async Task Usage_quota_projection_emits_permissions_before_sequential_info_when_present()
    {
        var session = SelectedSessionIdentity.Create(new AccountId(1), new CharacterId(10),
            new NetworkConnectionId("conn-anton"), 1, 1001);
        var sessions = ProtocolAlgorithmFixture.Decorate(
            ProtocolAlgorithmFixture.Default<ISelectedSessionDomainService>(),
            (method, args) =>
            {
                if (method.Name == nameof(ISelectedSessionDomainService.TryGetInWorld)
                    && args[0] is CharacterId cid && cid == session.CharacterId)
                {
                    args[1] = session;
                    return (true, true);
                }
                if (method.Name == nameof(ISelectedSessionDomainService.IsInWorld)
                    && args[0] is SelectedSessionIdentity s && s == session)
                    return (true, true);
                return (false, null);
            });
        var snapshots = new FixedSnapshots(
        [
            new AntonConquestSyncState(28, 0, 0, []),
            new AntonConquestSyncState(41, 2, 0b0011u,
            [
                new CharacterDungeonProgressState(243, 3),
                new CharacterDungeonProgressState(244, 3),
                new CharacterDungeonProgressState(245, 2),
            ]),
        ]);

        var messages = await new UsageQuotaViewChangedHandler(snapshots, sessions).ComposeAsync(
            new NotificationRecipient(session.CharacterId, session.ConnectionId),
            new UsageQuotaViewChanged(session.CharacterId, UsageQuotaFamily.AntonConquest),
            default);

        Assert.Equal(3, messages.Count);
        var normal = Assert.IsType<SequentialDungeonInfoMessage>(messages[0]);
        Assert.Equal(28, normal.SequenceKey);
        Assert.Equal((byte)0, normal.Progress);
        Assert.Equal(0u, normal.ClearedMask);

        var permissions = Assert.IsType<DungeonPermissionStateMessage>(messages[1]);
        Assert.Equal(3, permissions.Dungeons.Count);

        var awakening = Assert.IsType<SequentialDungeonInfoMessage>(messages[2]);
        Assert.Equal(41, awakening.SequenceKey);
        Assert.Equal((byte)2, awakening.Progress);
        Assert.Equal(0b0011u, awakening.ClearedMask);
    }

    private sealed class FixedSnapshots(IReadOnlyList<AntonConquestSyncState> states) : IUsageQuotaSnapshotDomainService
    {
        public ValueTask<UsageQuotaSnapshot> ReadAsync(AccountId account, CharacterId character, UsageQuotaFamily family, CancellationToken ct) =>
            ValueTask.FromResult(new UsageQuotaSnapshot(DateTimeOffset.UnixEpoch, [], null, [], null)
            {
                AntonConquest = states,
            });
    }
}
