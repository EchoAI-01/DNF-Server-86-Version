using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.Dungeons;
using Dfo.Server.Protocol.Game.TimedEntrance;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Protocol.Tests.Game.TimedEntrance;

/// <summary>
/// Wire codec and command handler coverage for C2S/S2C CMD 0x026B <c>TIMER_MODIFY_INFO</c> (#140).
/// </summary>
[Trait("Category", "Unit")]
public sealed class TimedEntranceCodecTests
{
    [Fact]
    public void Timer_modify_info_request_decodes_four_byte_seconds_and_rejects_short_body()
    {
        Assert.Equal(300u, TimerModifyInfoPayloadCodec.Decode([0x2C, 0x01, 0x00, 0x00]));
        Assert.Throws<InvalidDataException>(() => TimerModifyInfoPayloadCodec.Decode([0x2C, 0x01, 0x00]));
    }

    [Theory]
    [InlineData(false, false, new byte[] { 0x01, 0x00, 0x00 })]
    [InlineData(true, false, new byte[] { 0x01, 0x01, 0x00 })]
    [InlineData(false, true, new byte[] { 0x01, 0x00, 0x01 })]
    public void Timer_modify_info_response_encodes_three_byte_wire_states(
        bool conditionMet, bool timedOut, byte[] expectedBody)
    {
        var frame = Assert.Single(new TimerModifyInfoEncoder().Encode(new TimerModifyInfoResponse(conditionMet, timedOut)));
        Assert.Equal(expectedBody, frame[15..]);
    }

    [Fact]
    public async Task Command_handler_starts_timer_and_replies_active_state()
    {
        var connection = new NetworkConnectionContext(
            new NetworkConnectionId("timed-1"), NetworkEndpointKind.Game, 10011);
        var session = SelectedSessionIdentity.Create(new AccountId(1), new CharacterId(10), connection.ConnectionId, 1, 10011);
        var sessions = new StubSessions(session);
        var timed = new StubTimedEntrance
        {
            NextStart = new TimedEntranceStartResult(Accepted: true, ConditionMet: false, TimedOut: false),
        };
        var outbox = new RecordingOutbox();
        var handler = new GameTimerModifyInfoCommandHandler(
            sessions, timed, outbox, NullLogger<GameTimerModifyInfoCommandHandler>.Instance);

        var metadata = new GameMessageMetadata(1, 0x026B, 0, 1);
        var command = new GameTimerModifyInfoCommand(
            new NetworkDispatchContext(connection),
            new TimerModifyInfoRequest(metadata, 300));

        var handled = await handler.HandleAsync(
            new CommandExecutionContext(Guid.NewGuid(), typeof(GameTimerModifyInfoCommand), typeof(bool)),
            command, default);

        Assert.True(handled);
        Assert.Equal((session.CharacterId, 300u), timed.LastStart);
        var reply = Assert.IsType<TimerModifyInfoResponse>(Assert.Single(outbox.Messages));
        Assert.Equal(new TimerModifyInfoResponse(ConditionMet: false, TimedOut: false), reply);
    }

    [Fact]
    public async Task Deadline_handler_pushes_timeout_frame_to_in_world_participants()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var accountId = new AccountId(2);
            var characterId = new CharacterId(20);
            var runId = DungeonRunId.New();
            var connectionId = new NetworkConnectionId("timed-2");
            var session = SelectedSessionIdentity.Create(accountId, characterId, connectionId, 1, 10011);
            var sessions = new StubSessions(session);
            var runs = TestParties.Runs();
            var startCell = new MazeCell(0, 2);
            var layout = new DungeonLayout(2005, 0, 4, 5, startCell, new(2, 2), 17059, 17068,
                new Dictionary<MazeCell, DungeonCellDefinition>
                {
                    [startCell] = DungeonCellDefinition.Fixed(17059),
                });
            runs.PreparePartyEntry([new(accountId, characterId, 0, true)], layout, DungeonDifficulty.Normal,
                new DungeonCellSeed(startCell, 17059, 100, [], []), runId, DateTimeOffset.UnixEpoch);

            var timed = new StubTimedEntrance
            {
                NextExpire = new TimedEntranceTimeoutResult(runId, [characterId]),
            };
            var outbox = new RecordingOutbox();
            var handler = new TimedEntranceDeadlineCommandHandler(timed, runs, sessions, outbox);

            var handled = await handler.HandleAsync(
                new CommandExecutionContext(Guid.NewGuid(), typeof(ExpireTimedEntranceCommand), typeof(bool)),
                new ExpireTimedEntranceCommand(runId), default);

            Assert.True(handled);
            var reply = Assert.IsType<TimerModifyInfoResponse>(Assert.Single(outbox.Messages));
            Assert.Equal(new TimerModifyInfoResponse(ConditionMet: false, TimedOut: true), reply);
        });
    }

    private sealed class StubTimedEntrance : ITimedEntranceDomainService
    {
        public (CharacterId CharacterId, uint Seconds)? LastStart { get; private set; }
        public TimedEntranceStartResult NextStart { get; init; } = new(false, false, false);
        public TimedEntranceTimeoutResult? NextExpire { get; init; }

        public TimedEntranceStartResult StartTimer(CharacterId characterId, uint reportedSeconds)
        {
            LastStart = (characterId, reportedSeconds);
            return NextStart;
        }

        public IReadOnlyList<TimedEntranceDeadline> PendingDeadlines() => [];
        public TimedEntranceTimeoutResult? TryExpire(DungeonRunId runId) => NextExpire;
    }

    private sealed class StubSessions(SelectedSessionIdentity session) : ISelectedSessionDomainService
    {
        public SelectedSessionIdentity? Select(SelectedSessionIdentity candidate) => throw new NotSupportedException();
        public void EnterWorld(SelectedSessionIdentity candidate) => throw new NotSupportedException();
        public bool Fence(SelectedSessionIdentity candidate) => throw new NotSupportedException();
        public bool ReleaseExact(SelectedSessionIdentity candidate) => throw new NotSupportedException();
        public SelectedSessionIdentity? Find(AccountId accountId) => accountId == session.AccountId ? session : null;
        public SelectedSessionIdentity? FindByCharacter(CharacterId characterId) =>
            characterId == session.CharacterId ? session : null;
        public SelectedSessionIdentity? FindByWireUserId(ushort wireUserId) =>
            wireUserId == session.WireUserId ? session : null;
        public SelectedSessionIdentity? FindByConnection(NetworkConnectionId connectionId) =>
            connectionId == session.ConnectionId ? session : null;
        public SelectedSessionStanding? StandingOf(SelectedSessionIdentity candidate) => throw new NotSupportedException();
        public bool IsSelected(SelectedSessionIdentity candidate) => candidate == session;
        public bool IsInWorld(SelectedSessionIdentity candidate) => candidate == session;
        public bool TryGetInWorld(CharacterId characterId, out SelectedSessionIdentity found)
        {
            if (characterId == session.CharacterId) { found = session; return true; }
            found = default!;
            return false;
        }
        public bool TryGetInWorld(ushort wireUserId, out SelectedSessionIdentity found)
        {
            if (wireUserId == session.WireUserId) { found = session; return true; }
            found = default!;
            return false;
        }
        public bool TryGetInWorld(NetworkConnectionId connectionId, out SelectedSessionIdentity found)
        {
            if (connectionId == session.ConnectionId) { found = session; return true; }
            found = default!;
            return false;
        }
    }

    private sealed class RecordingOutbox : IGameCommandOutbox
    {
        public List<IServerNetworkMessage> Messages { get; } = [];
        public ValueTask RegisterCmdAsync(NetworkConnectionId connectionId, IGameCmdMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return ValueTask.CompletedTask;
        }
        public ValueTask RegisterNotiAsync(NetworkConnectionId connectionId, IGameNotiMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return ValueTask.CompletedTask;
        }
        public ValueTask RegisterBatchAsync(NetworkConnectionContext expectedConnection, IReadOnlyList<IGameServerMessage> messages, CancellationToken cancellationToken)
        {
            Messages.AddRange(messages);
            return ValueTask.CompletedTask;
        }
        public ValueTask RegisterExplicitAsync(NetworkConnectionId requiredDirectConnectionId, GameExplicitMessageDelivery delivery, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
