using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.SaveQuestNotify;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Protocol.Tests.Game.SelectCharacter;
using Dfo.Server.Protocol.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Protocol.Tests.Game.SaveQuestNotify;

[Trait("Category", "Unit")]
public sealed class SaveQuestNotifyTests
{
    [Fact]
    public void Protocol_registers_decoder_handler_and_command_for_cmd_0x01FB()
    {
        var services = new ServiceCollection();
        new ProtocolModule().ConfigureServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var registration = Assert.Single(
            provider.GetServices<GameMessageDecoderRegistration>(),
            value => value.Selector == 1 && value.Type == 0x01FB);
        var decoder = (IGameMessageDecoder)provider.GetRequiredService(registration.DecoderType);

        // Real A21 wire sample from issue #130 (quest 13511).
        var request = Assert.IsType<SaveQuestNotifyRequest>(
            decoder.Decode(GameMessageMetadata.Empty, Convert.FromHexString("01C7340000")));
        Assert.Equal([13511], request.QuestIds);

        Assert.Contains(
            provider.GetServices<MessageHandlerRegistration>(),
            value => value.MessageType == ClientMessageType.GameSaveQuestNotify);
        Assert.Contains(
            provider.GetServices<CommandHandlerRegistration>(),
            value => value.CommandType == typeof(GameSaveQuestNotifyCommand));
    }

    [Fact]
    public void Codec_decodes_empty_and_multi_slot_lists_preserving_slot_order()
    {
        var empty = SaveQuestNotifyPayloadCodec.Decode(GameMessageMetadata.Empty, [0x00]);
        Assert.Empty(empty.QuestIds);

        var body = BuildBody(13511, 2005, 1016, 102);
        var full = SaveQuestNotifyPayloadCodec.Decode(GameMessageMetadata.Empty, body);
        Assert.Equal([13511, 2005, 1016, 102], full.QuestIds);
    }

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public void Codec_rejects_malformed_out_of_bounds_non_positive_or_duplicate_bodies(byte[] body)
    {
        Assert.Throws<InvalidDataException>(() =>
            SaveQuestNotifyPayloadCodec.Decode(GameMessageMetadata.Empty, body));
    }

    public static IEnumerable<object[]> InvalidBodies()
    {
        yield return [Array.Empty<byte>()];
        yield return [new byte[] { 0x00, 0x01 }]; // trailing byte on count=0
        yield return [new byte[] { 0x01, 0xC7, 0x34, 0x00 }]; // truncated questId
        yield return [new byte[] { 0x01, 0xC7, 0x34, 0x00, 0x00, 0xFF }]; // trailing byte on count=1
        yield return [new byte[] { 0x02, 0xC7, 0x34, 0x00, 0x00 }]; // count=2 but only 1 questId
        yield return [BuildRawBody(5, 1, 2, 3, 4, 5)]; // exceeds 4-slot UI limit
        yield return [BuildRawBody(1, 0)]; // zero questId
        yield return [BuildRawBody(1, -1)]; // negative / > int.MaxValue questId
        yield return [BuildRawBody(2, 13511, 13511)]; // adjacent duplicate
        yield return [BuildRawBody(3, 13511, 1016, 13511)]; // non-adjacent duplicate
    }

    [Fact]
    public async Task Thin_handler_forwards_command_with_exact_context_and_message()
    {
        var bus = new CapturingCommandBus();
        var handler = new SaveQuestNotifyHandler(bus);
        var context = new NetworkDispatchContext(
            new NetworkConnectionContext(new NetworkConnectionId("conn-1"), NetworkEndpointKind.Game, 10011));
        var message = new SaveQuestNotifyRequest(GameMessageMetadata.Empty, [13511, 1016]);

        await handler.HandleAsync(context, message, CancellationToken.None);

        var sent = Assert.IsType<GameSaveQuestNotifyCommand>(bus.LastCommand);
        Assert.Same(context, sent.Dispatch);
        Assert.Same(message, sent.Input);
    }

    [Fact]
    public async Task Command_handler_ignores_connection_without_in_world_session()
    {
        var service = new RecordingNotifyService(result: true);
        var units = new RecordingWorkUnits();
        var handler = new GameSaveQuestNotifyCommandHandler(
            new EmptySessions(),
            service,
            units,
            NullLogger<GameSaveQuestNotifyCommandHandler>.Instance);
        var dispatch = new NetworkDispatchContext(
            new NetworkConnectionContext(new NetworkConnectionId("unselected"), NetworkEndpointKind.Game, 10011));

        var saved = await handler.HandleAsync(
            new CommandExecutionContext(Guid.NewGuid(), typeof(GameSaveQuestNotifyCommand), typeof(GameSaveQuestNotifyCommandHandler)),
            new GameSaveQuestNotifyCommand(dispatch, new SaveQuestNotifyRequest(GameMessageMetadata.Empty, [13511])),
            CancellationToken.None);

        Assert.False(saved);
        Assert.Equal(0, units.WriteCalls);
        Assert.Empty(service.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Command_handler_executes_write_unit_and_delegates_to_domain_service(bool domainResult)
    {
        var session = SelectedSessionIdentity.Create(
            new AccountId(7), new CharacterId(42), new NetworkConnectionId("in-world"), 1, 10011);
        var service = new RecordingNotifyService(domainResult);
        var units = new RecordingWorkUnits();
        var handler = new GameSaveQuestNotifyCommandHandler(
            new SingleInWorldSession(session),
            service,
            units,
            NullLogger<GameSaveQuestNotifyCommandHandler>.Instance);
        var dispatch = new NetworkDispatchContext(
            new NetworkConnectionContext(session.ConnectionId, NetworkEndpointKind.Game, 10011));

        var saved = await handler.HandleAsync(
            new CommandExecutionContext(Guid.NewGuid(), typeof(GameSaveQuestNotifyCommand), typeof(GameSaveQuestNotifyCommandHandler)),
            new GameSaveQuestNotifyCommand(dispatch, new SaveQuestNotifyRequest(GameMessageMetadata.Empty, [13511, 1016])),
            CancellationToken.None);

        Assert.Equal(domainResult, saved);
        Assert.Equal(1, units.WriteCalls);
        var call = Assert.Single(service.Calls);
        Assert.Equal(new AccountId(7), call.AccountId);
        Assert.Equal(new CharacterId(42), call.CharacterId);
        Assert.Equal([13511, 1016], call.QuestIds);
    }

    [Fact]
    public void Entry_ack_encodes_four_quest_notify_slots_in_exact_order()
    {
        var source = SelectCharacterPayloadTestData.Create();
        var quests = source.CharacterEntry.Quests with { NotificationQuestIds = [13511, 1016, 102] };
        var body = StateSynchronizationPayloadCodec.EncodeEntryAccepted(
            source.Character,
            source.Account,
            quests,
            townId: 1,
            preparedAt: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));

        var premiumCount = body[17];
        var notifyOffset = 18 + (premiumCount * 9) + 4 + (30 * 6);
        var slots = new int[4];
        for (var i = 0; i < 4; i++)
            slots[i] = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(notifyOffset + (i * 4), 4));

        Assert.Equal([13511, 1016, 102, 0], slots);
    }

    private static byte[] BuildBody(params int[] questIds) => BuildRawBody((byte)questIds.Length, questIds);

    private static byte[] BuildRawBody(byte count, params int[] questIds)
    {
        var body = new byte[1 + (questIds.Length * sizeof(int))];
        body[0] = count;
        for (var i = 0; i < questIds.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1 + (i * sizeof(int)), 4), questIds[i]);
        return body;
    }

    private sealed class CapturingCommandBus : ICommandBus
    {
        public object? LastCommand { get; private set; }

        public ValueTask<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
            where TResult : notnull
        {
            LastCommand = command;
            return ValueTask.FromResult((TResult)(object)true);
        }

        public ValueTask<TResult> SendInternalAsync<TResult>(
            ICommand<TResult> command, InternalCommandOrigin origin, CancellationToken ct = default)
            where TResult : notnull =>
            throw new NotSupportedException();
    }

    private sealed class RecordingNotifyService(bool result) : IQuestNotifySelectionDomainService
    {
        public List<(AccountId AccountId, CharacterId CharacterId, int[] QuestIds)> Calls { get; } = [];

        public ValueTask<bool> SaveAsync(
            AccountId accountId,
            CharacterId characterId,
            IReadOnlyList<int> questIds,
            CancellationToken cancellationToken)
        {
            Calls.Add((accountId, characterId, [.. questIds]));
            return ValueTask.FromResult(result);
        }
    }

    private sealed class RecordingWorkUnits : ICommandWorkUnits
    {
        public int WriteCalls { get; private set; }

        public ValueTask<CommandWriteResult<TResult>> WriteResultAsync<TResult>(
            CommandExecutionContext context,
            CommandWorkUnitDeclaration declaration,
            Func<CommandWorkUnit, CancellationToken, ValueTask<TResult>> action,
            CancellationToken cancellationToken = default)
            where TResult : notnull =>
            throw new NotSupportedException();

        public async ValueTask<TResult> WriteAsync<TResult>(
            CommandExecutionContext context,
            CommandWorkUnitDeclaration declaration,
            Func<CommandWorkUnit, CancellationToken, ValueTask<TResult>> action,
            CancellationToken cancellationToken = default)
            where TResult : notnull
        {
            WriteCalls++;
            return await action(null!, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask<TResult> ReadOnlyAsync<TResult>(
            CommandExecutionContext context,
            CommandWorkUnitDeclaration declaration,
            Func<CancellationToken, ValueTask<TResult>> action,
            CancellationToken cancellationToken = default)
            where TResult : notnull =>
            throw new NotSupportedException();
    }

    private sealed class EmptySessions : ISelectedSessionDomainService
    {
        public SelectedSessionIdentity? Select(SelectedSessionIdentity session) => null;
        public void EnterWorld(SelectedSessionIdentity session) { }
        public bool Fence(SelectedSessionIdentity session) => false;
        public bool ReleaseExact(SelectedSessionIdentity session) => false;
        public SelectedSessionIdentity? Find(AccountId accountId) => null;
        public SelectedSessionIdentity? FindByCharacter(CharacterId characterId) => null;
        public SelectedSessionIdentity? FindByWireUserId(ushort wireUserId) => null;
        public SelectedSessionIdentity? FindByConnection(NetworkConnectionId connectionId) => null;
        public SelectedSessionStanding? StandingOf(SelectedSessionIdentity session) => null;
        public bool IsSelected(SelectedSessionIdentity session) => false;
        public bool IsInWorld(SelectedSessionIdentity session) => false;
        public bool IsInWorld(SelectedSessionIdentity session, out bool missing) { missing = true; return false; }
        public bool TryGetInWorld(CharacterId characterId, [NotNullWhen(true)] out SelectedSessionIdentity? session) { session = null; return false; }
        public bool TryGetInWorld(ushort wireUserId, [NotNullWhen(true)] out SelectedSessionIdentity? session) { session = null; return false; }
        public bool TryGetInWorld(NetworkConnectionId connectionId, [NotNullWhen(true)] out SelectedSessionIdentity? session) { session = null; return false; }
    }

    private sealed class SingleInWorldSession(SelectedSessionIdentity active) : ISelectedSessionDomainService
    {
        public SelectedSessionIdentity? Select(SelectedSessionIdentity session) => null;
        public void EnterWorld(SelectedSessionIdentity session) { }
        public bool Fence(SelectedSessionIdentity session) => false;
        public bool ReleaseExact(SelectedSessionIdentity session) => false;
        public SelectedSessionIdentity? Find(AccountId accountId) => active.AccountId == accountId ? active : null;
        public SelectedSessionIdentity? FindByCharacter(CharacterId characterId) => active.CharacterId == characterId ? active : null;
        public SelectedSessionIdentity? FindByWireUserId(ushort wireUserId) => active.WireUserId == wireUserId ? active : null;
        public SelectedSessionIdentity? FindByConnection(NetworkConnectionId connectionId) => active.ConnectionId == connectionId ? active : null;
        public SelectedSessionStanding? StandingOf(SelectedSessionIdentity session) => null;
        public bool IsSelected(SelectedSessionIdentity session) => session == active;
        public bool IsInWorld(SelectedSessionIdentity session) => session == active;
        public bool IsInWorld(SelectedSessionIdentity session, out bool missing) { missing = session != active; return session == active; }
        public bool TryGetInWorld(CharacterId characterId, [NotNullWhen(true)] out SelectedSessionIdentity? session)
        {
            session = active.CharacterId == characterId ? active : null;
            return session is not null;
        }
        public bool TryGetInWorld(ushort wireUserId, [NotNullWhen(true)] out SelectedSessionIdentity? session)
        {
            session = active.WireUserId == wireUserId ? active : null;
            return session is not null;
        }
        public bool TryGetInWorld(NetworkConnectionId connectionId, [NotNullWhen(true)] out SelectedSessionIdentity? session)
        {
            session = active.ConnectionId == connectionId ? active : null;
            return session is not null;
        }
    }
}
