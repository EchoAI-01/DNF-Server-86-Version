using System.Buffers.Binary;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.Creatures;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Protocol.Tests.Game.Creatures;

[Trait("Category", "Unit")]
public sealed class SealCreatureProtocolTests
{
    private static readonly SelectedSessionIdentity Owner = SelectedSessionIdentity.Create(
        new AccountId(4), new CharacterId(2), new NetworkConnectionId("seal"), 1, 10011);

    [Fact]
    public void Seal_codec_decodes_22_byte_request_and_encodes_a21_cmd_03dc_envelope()
    {
        var raw = new byte[22];
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(14), 3);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(16), 63143);
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(20), 65);

        var decoded = Assert.IsType<SealCreatureRequest>(
            new SealCreatureMessageDecoder().Decode(GameMessageMetadata.Empty, raw));
        Assert.True(decoded.IsValid);
        Assert.Equal((short)3, decoded.PetWireSlot);
        Assert.Equal(63143, decoded.ExpectedCreatureItemId);
        Assert.Equal((short)65, decoded.ToolWireSlot);

        var malformed = Assert.IsType<SealCreatureRequest>(
            new SealCreatureMessageDecoder().Decode(GameMessageMetadata.Empty, [1, 2, 3]));
        Assert.False(malformed.IsValid);
        Assert.Equal(new byte[] { 1, 2, 3 }, malformed.RawBody);

        var encoder = new SealCreatureResponseEncoder();
        var frame = Assert.Single(encoder.Encode(new SealCreatureResponse(
            Accepted: true, Result: 0, CapsuleWireSlot: 66, PetWireSlot: 3, ToolWireSlot: 65, RemainingTools: 2)));
        Assert.Equal((byte)0x01, frame[0]); // CMD family (distinct from NOTI 0x03DC)
        Assert.Equal((ushort)0x03DC, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1, 2)));
        Assert.Equal(15, frame.Length - 15); // 15B header + 15B body (1B accepted + 14B payload)
        Assert.Equal((byte)1, frame[15]);
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(16, 4)));
        Assert.Equal((short)66, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(20, 2)));
        Assert.Equal((short)3, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(22, 2)));
        Assert.Equal((short)65, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(24, 2)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(26, 4)));

        var failed = Assert.Single(encoder.Encode(new SealCreatureResponse(Accepted: false, ErrorCode: 1)));
        Assert.Equal(new byte[] { 0, 1 }, failed[15..]);
    }

    [Fact]
    public void Cera_purchase_group_history_noti_0044_encodes_clear_flag_count_and_group_ids()
    {
        var message = new CeraPurchaseGroupHistoryMessage(Clear: true, [70052, 70099]);
        var body = message.EncodeBody();
        Assert.Equal((ushort)0x0044, message.Type);
        Assert.Equal(11, body.Length);
        Assert.Equal((byte)1, body[0]);
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2)));
        Assert.Equal(70052u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3, 4)));
        Assert.Equal(70099u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7, 4)));
    }

    [Fact]
    public async Task Seal_handler_projects_ack_main_inventory_pet_clear_and_creature_list()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var capsule = ItemSnapshot.FromCore(
                StackableItemCore.Create(2, 10002395, 1) with { Attribute = 0x20 }, isPile: true);
            var remainingTool = ItemSnapshot.FromCore(
                StackableItemCore.Create(2, 2683241, 2), isPile: true);
            var receipt = new CreatureSealReceipt(
                Owner,
                new(BusinessInventorySpace.Consumable, 0),
                new(BusinessInventorySpace.CreatureInventory, 2),
                new(BusinessInventorySpace.Consumable, 1),
                ToolItemId: 2683241,
                RemainingTools: 2,
                CreatureItemId: 63143,
                CapsuleItemId: 10002395,
                ToolAfter: remainingTool,
                CapsuleAfter: capsule,
                Pets: [],
                PreparedAt: DateTimeOffset.UnixEpoch);

            var domain = new FakeSealing(new(CreatureSealRejection.None, receipt));
            var sender = new Sender();
            var handler = Create(domain, sender);

            await handler.HandleAsync(Context(), BuildRequest(petSlot: 2, creatureId: 63143, toolSlot: 65), default);

            Assert.Equal(1, domain.Calls);
            Assert.Equal(new BusinessSlot(BusinessInventorySpace.Consumable, 0), domain.ToolSlot);
            Assert.Equal(new BusinessSlot(BusinessInventorySpace.CreatureInventory, 2), domain.CreatureSlot);
            Assert.Equal(63143, domain.ExpectedCreatureId);

            Assert.Collection(sender.Messages,
                msg =>
                {
                    var ack = Assert.IsType<SealCreatureResponse>(msg);
                    Assert.True(ack.Accepted);
                    Assert.Equal(0, ack.Result);
                    Assert.Equal((short)66, ack.CapsuleWireSlot);
                    Assert.Equal((short)2, ack.PetWireSlot);
                    Assert.Equal((short)65, ack.ToolWireSlot);
                    Assert.Equal(2, ack.RemainingTools);
                },
                msg =>
                {
                    var body = Assert.IsType<InventoryDeltaMessage>(msg).EncodeBody();
                    Assert.Equal((byte)InventoryContainerType.Main, body[0]);
                    Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2)));
                },
                msg =>
                {
                    var body = Assert.IsType<InventoryDeltaMessage>(msg).EncodeBody();
                    Assert.Equal((byte)InventoryContainerType.Pet, body[0]);
                    Assert.Equal((short)2, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(3, 2)));
                    Assert.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(5, 4)));
                },
                msg => Assert.Empty(Assert.IsType<CreatureListMessage>(msg).Pets));
        });
    }

    [Fact]
    public async Task Seal_handler_handles_last_tool_replaced_by_capsule_in_same_slot_without_clearing_it()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var capsule = ItemSnapshot.FromCore(
                StackableItemCore.Create(2, 10002395, 1) with { Attribute = 0x20 }, isPile: true);
            var receipt = new CreatureSealReceipt(
                Owner,
                new(BusinessInventorySpace.Consumable, 0),
                new(BusinessInventorySpace.CreatureInventory, 0),
                new(BusinessInventorySpace.Consumable, 0),
                ToolItemId: 2683241,
                RemainingTools: 0,
                CreatureItemId: 63143,
                CapsuleItemId: 10002395,
                ToolAfter: null,
                CapsuleAfter: capsule,
                Pets: [],
                PreparedAt: DateTimeOffset.UnixEpoch);

            var domain = new FakeSealing(new(CreatureSealRejection.None, receipt));
            var sender = new Sender();
            await Create(domain, sender).HandleAsync(Context(), BuildRequest(petSlot: 0, creatureId: 63143, toolSlot: 65), default);

            Assert.Collection(sender.Messages,
                msg =>
                {
                    var ack = Assert.IsType<SealCreatureResponse>(msg);
                    Assert.Equal((short)65, ack.CapsuleWireSlot);
                    Assert.Equal((short)65, ack.ToolWireSlot);
                    Assert.Equal(0, ack.RemainingTools);
                },
                msg =>
                {
                    var body = Assert.IsType<InventoryDeltaMessage>(msg).EncodeBody();
                    Assert.Equal((byte)InventoryContainerType.Main, body[0]);
                    Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2)));
                    Assert.Equal((short)65, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(3, 2)));
                    Assert.Equal(10002395, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(5, 4)));
                },
                msg => Assert.Equal((byte)InventoryContainerType.Pet, Assert.IsType<InventoryDeltaMessage>(msg).EncodeBody()[0]),
                msg => Assert.IsType<CreatureListMessage>(msg));
        });
    }

    [Theory]
    [InlineData(CreatureSealRejection.NoSpace, true, 0x3E8, 0)]
    [InlineData(CreatureSealRejection.Locked, true, 0x3E9, 0)]
    [InlineData(CreatureSealRejection.EquippedCreature, true, 0x13, 0)]
    [InlineData(CreatureSealRejection.UnsupportedCreature, true, 0x13, 0)]
    [InlineData(CreatureSealRejection.InvalidRequest, false, 0, 1)]
    public async Task Seal_handler_maps_rejections_to_a21_result_codes(
        CreatureSealRejection rejection, bool accepted, int result, byte errorCode)
    {
        await TestGameplay.RunAsync(async () =>
        {
            var domain = new FakeSealing(new(rejection));
            var sender = new Sender();
            await Create(domain, sender).HandleAsync(Context(), BuildRequest(petSlot: 0, creatureId: 63143, toolSlot: 65), default);

            var reply = Assert.IsType<SealCreatureResponse>(Assert.Single(sender.Messages));
            Assert.Equal(accepted, reply.Accepted);
            Assert.Equal(result, reply.Result);
            Assert.Equal(errorCode, reply.ErrorCode);
        });
    }

    private static SealCreatureRequest BuildRequest(short petSlot, int creatureId, short toolSlot)
    {
        var raw = new byte[22];
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(14), petSlot);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(16), creatureId);
        BinaryPrimitives.WriteInt16LittleEndian(raw.AsSpan(20), toolSlot);
        return CreaturePayloadCodec.DecodeSealRequest(raw);
    }

    private static SealCreatureHandler Create(FakeSealing domain, Sender sender) =>
        new(new WholeDriver(new(new Sessions(), domain, new Units(), new Outbox(sender),
            NullLogger<GameSealCreatureCommandHandler>.Instance)));

    private static NetworkDispatchContext Context() =>
        new(new NetworkConnectionContext(Owner.ConnectionId, NetworkEndpointKind.Game, 10011));

    private sealed class FakeSealing(CreatureSealOutcome outcome) : ICreatureSealDomainService
    {
        public int Calls { get; private set; }
        public BusinessSlot ToolSlot { get; private set; }
        public BusinessSlot CreatureSlot { get; private set; }
        public int ExpectedCreatureId { get; private set; }

        public ValueTask<CreatureSealOutcome> SealAsync(
            SelectedSessionIdentity session, BusinessSlot toolSlot, BusinessSlot creatureSlot,
            int expectedCreatureItemId, CancellationToken cancellationToken)
        {
            Calls++;
            ToolSlot = toolSlot;
            CreatureSlot = creatureSlot;
            ExpectedCreatureId = expectedCreatureItemId;
            return ValueTask.FromResult(outcome);
        }
    }

    private sealed class WholeDriver(GameSealCreatureCommandHandler handler) : ICommandBus
    {
        public ValueTask<TInternal> SendInternalAsync<TInternal>(ICommand<TInternal> command, InternalCommandOrigin origin, CancellationToken ct = default) where TInternal : notnull =>
            ValueTask.FromException<TInternal>(new NotSupportedException());

        public async ValueTask<T> SendAsync<T>(ICommand<T> command, CancellationToken ct = default) where T : notnull =>
            (T)(object)await handler.HandleAsync(
                new(Guid.NewGuid(), typeof(GameSealCreatureCommand), typeof(GameSealCreatureCommandHandler)),
                Assert.IsType<GameSealCreatureCommand>(command), ct);
    }

    private sealed class Units : ICommandWorkUnits
    {
        public ValueTask<T> WriteAsync<T>(CommandExecutionContext c, CommandWorkUnitDeclaration d, Func<CommandWorkUnit, CancellationToken, ValueTask<T>> action, CancellationToken ct = default) where T : notnull =>
            throw new NotSupportedException();
        public async ValueTask<CommandWriteResult<T>> WriteResultAsync<T>(CommandExecutionContext c, CommandWorkUnitDeclaration d, Func<CommandWorkUnit, CancellationToken, ValueTask<T>> action, CancellationToken ct = default) where T : notnull
        {
            var tx = TestRequired.Absent<IDomainTransaction>((method, _) =>
                method.Name == nameof(IDomainTransaction.RequireRollback) ? null : throw new NotSupportedException(method.Name));
            var request = new CommandRequestContext.TrustedInternal(
                new InternalCommandOrigin(GameplayCallSource.Timer, default, "SealCreature"));
            var unit = new CommandWorkUnit(tx, request);
            return new CommandWriteResult<T>.Returned(await action(unit, ct));
        }
        public ValueTask<T> ReadOnlyAsync<T>(CommandExecutionContext c, CommandWorkUnitDeclaration d, Func<CancellationToken, ValueTask<T>> action, CancellationToken ct = default) where T : notnull =>
            throw new NotSupportedException();
    }

    private sealed class Outbox(Sender sender) : IGameCommandOutbox
    {
        public ValueTask RegisterCmdAsync(NetworkConnectionId id, IGameCmdMessage m, CancellationToken ct) => sender.SendCmdAsync(id, m, ct);
        public ValueTask RegisterNotiAsync(NetworkConnectionId id, IGameNotiMessage m, CancellationToken ct) => sender.SendNotiAsync(id, m, ct);
        public ValueTask RegisterBatchAsync(NetworkConnectionContext c, IReadOnlyList<IGameServerMessage> m, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask RegisterExplicitAsync(NetworkConnectionId id, GameExplicitMessageDelivery d, CancellationToken ct) => sender.SendExplicitAsync(id, d, ct);
    }

    private sealed class Sessions : ISelectedSessionDomainService
    {
        public void EnterWorld(SelectedSessionIdentity session) { }
        public bool Fence(SelectedSessionIdentity session) => true;
        public SelectedSessionStanding? StandingOf(SelectedSessionIdentity session) =>
            new(SelectedSessionPhase.InWorld, false, false);
        public bool IsInWorld(SelectedSessionIdentity session) => true;
        public bool IsSelected(SelectedSessionIdentity session) => true;
        public bool TryGetInWorld(CharacterId characterId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SelectedSessionIdentity? session) { session = Owner; return true; }
        public bool TryGetInWorld(ushort wireUserId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SelectedSessionIdentity? session) { session = Owner; return true; }
        public bool TryGetInWorld(NetworkConnectionId connectionId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SelectedSessionIdentity? session) { session = Owner; return true; }
        public SelectedSessionIdentity? Select(SelectedSessionIdentity session) => session;
        public bool ReleaseExact(SelectedSessionIdentity session) => true;
        public SelectedSessionIdentity? Find(AccountId accountId) => Owner;
        public SelectedSessionIdentity? FindByCharacter(CharacterId characterId) => Owner;
        public SelectedSessionIdentity? FindByWireUserId(ushort wireUserId) => Owner;
        public SelectedSessionIdentity? FindByConnection(NetworkConnectionId connectionId) => Owner;
    }

    private sealed class Sender : IGameMessageSender
    {
        private readonly RecordedOutbound outbound = new();
        public List<IGameServerMessage> Messages => [.. outbound.CallMessages.Cast<IGameServerMessage>()];
        public ValueTask SendCmdAsync(NetworkConnectionId id, IGameCmdMessage m, CancellationToken ct) => outbound.Game.SendCmdAsync(id, m, ct);
        public ValueTask SendNotiAsync(NetworkConnectionId id, IGameNotiMessage m, CancellationToken ct) => outbound.Game.SendNotiAsync(id, m, ct);
        public ValueTask SendExplicitAsync(NetworkConnectionId id, GameExplicitMessageDelivery d, CancellationToken ct) => outbound.Game.SendExplicitAsync(id, d, ct);
    }
}
