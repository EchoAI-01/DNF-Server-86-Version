using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Users;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.World;

/// <summary>
/// The town step lane moves a character inside its area off the executor and sends the step once, shared, to the
/// peers whose own arrival has been sent; the first report of a session and a mover still arriving go to the command.
/// </summary>
[Trait("Category", "Unit")]
public sealed class TownStepLaneTests
{
    private static readonly TownAreaKey Square = new(11, 1, 1);
    private static readonly TownAreaKey Gate = new(11, 2, 1);

    [Fact]
    public void A_step_moves_the_mover_and_sends_one_encoding_to_the_peers_that_share_its_area()
    {
        var town = new Town();
        var mover = town.Stand(1, Square);
        var peer = town.Stand(2, Square);
        town.Stand(3, Square, sharesTownPresence: false);
        town.Stand(4, Gate);

        Assert.Equal(TownStepOutcome.Sent, town.Step(mover, 120, 60, 2));

        var entries = Assert.Single(town.Sender.Submitted);
        Assert.Equal([mover.ConnectionId, peer.ConnectionId], entries.Select(entry => entry.Connection.ConnectionId));
        Assert.Equal([OutboundDelivery.Required, OutboundDelivery.BestEffort], entries.Select(entry => entry.Delivery));
        Assert.Equal(1, town.Encoder.Calls);
        Assert.True(entries[1].Frames.Span.SequenceEqual(entries[0].Frames.Span));
        Assert.Equal<IServerNetworkMessage>(new Probe(mover.WireUserId, 120), entries[1].Messages.Single());
        Assert.Equal(new CharacterPositionState(Square.TownId, Square.AreaId, 120, 60, 2), town.Locations.PositionOf(mover));
    }

    [Fact]
    public void An_encoder_that_logs_each_frame_encodes_once_per_recipient()
    {
        var town = new Town(logsEachFrame: true);
        var mover = town.Stand(1, Square);
        town.Stand(2, Square);
        town.Stand(3, Square);

        Assert.Equal(TownStepOutcome.Sent, town.Step(mover, 120, 60, 2));

        Assert.Equal(3, Assert.Single(town.Sender.Submitted).Length);
        Assert.Equal(3, town.Encoder.Calls);
    }

    [Fact]
    public void The_first_report_of_a_session_goes_to_the_command_without_moving_anyone()
    {
        var town = new Town();
        var mover = town.Stand(1, Square, confirmed: false);
        town.Stand(2, Square);

        Assert.Equal(TownStepOutcome.Executor, town.Step(mover, 120, 60, 2));

        Assert.Empty(town.Sender.Submitted);
        Assert.Equal(new CharacterPositionState(Square.TownId, Square.AreaId, 100, 50, 1), town.Locations.PositionOf(mover));
    }

    /// <remarks>
    /// The arrival's own job sends the area to the newcomer and the newcomer to the area. Until that job ends the
    /// newcomer hears no lane step, and its own steps go through the executor, behind that job.
    /// </remarks>
    [Fact]
    public void A_character_whose_arrival_job_is_still_running_neither_hears_nor_makes_a_lane_step()
    {
        var town = new Town();
        var mover = town.Stand(1, Square);
        var peer = town.Stand(2, Square);
        var newcomer = town.Session(3);

        TestGameplay.Run(() =>
        {
            town.Runtime.Begin(newcomer, Square, new(Square.TownId, Square.AreaId, 100, 50, 1), sharesTownPresence: true, hpPercent: 100);
            town.Runtime.TryConfirmInitialTownPosition(newcomer);

            Assert.Equal(TownStepOutcome.Sent, town.Step(mover, 120, 60, 2));
            Assert.Equal([mover.ConnectionId, peer.ConnectionId],
                town.Sender.Submitted[^1].Select(entry => entry.Connection.ConnectionId));
            Assert.Equal(TownStepOutcome.Executor, town.Step(newcomer, 130, 60, 2));
        });

        Assert.Equal(TownStepOutcome.Sent, town.Step(mover, 121, 60, 2));
        Assert.Equal([mover.ConnectionId, peer.ConnectionId, newcomer.ConnectionId],
            town.Sender.Submitted[^1].Select(entry => entry.Connection.ConnectionId));
        Assert.Equal(TownStepOutcome.Sent, town.Step(newcomer, 130, 60, 2));
    }

    [Fact]
    public void A_connection_without_a_character_standing_in_town_is_ignored()
    {
        var town = new Town();
        var away = town.Stand(1, Square);
        TestGameplay.Run(() => town.Runtime.LeaveTown(away, TownAreaDepartureReason.DungeonEntry));
        var stranger = new NetworkConnectionContext(new("Game:9"), NetworkEndpointKind.Game, 10011);

        Assert.Equal(TownStepOutcome.Ignored, town.Step(away, 120, 60, 2));
        Assert.Equal(TownStepOutcome.Ignored,
            town.Lane.TryStep(stranger, 120, 60, 2, (short)120, static (user, x) => new Probe(user, x)));
        Assert.Empty(town.Sender.Submitted);
    }

    [Fact]
    public void Without_a_network_every_step_goes_to_the_command()
    {
        var town = new Town(network: false);
        var mover = town.Stand(1, Square);

        Assert.Equal(TownStepOutcome.Executor, town.Step(mover, 120, 60, 2));
    }

    private sealed record Probe(ushort User, short X) : IServerNetworkMessage
    {
        public ServerMessageType MessageType => default;
    }

    private sealed class Town
    {
        private readonly OnlineStateRegistry state;

        public Town(bool logsEachFrame = false, bool network = true)
        {
            Sessions = TestSessions.Directory(out state);
            Runtime = new OnlineCharacterRuntimeDomainService(TimeProvider.System, Locations);
            Encoder = new CountingEncoder(logsEachFrame);
            using var services = new ServiceCollection().BuildServiceProvider();
            var safety = TestSessionSafety.Create(services);
            var logins = new Dfo.Server.Application.Authentication.LoginSessionRegistry(TestRequired.TransactionScope(), TimeProvider.System,
                new Dfo.Server.Application.Authentication.LoginSessionOptions(),
                onlineUsers: TestRequired.Absent<Dfo.Server.Abstractions.OnlineUsers.IOnlineUserDomainService>(),
                closer: TestRequired.Absent<INetworkConnectionCloser>());
            Lane = network
                ? new TownStepLane(Sessions, Runtime, safety, logins, new GameConnections(), Encoder, Sender)
                : new TownStepLane(Sessions, Runtime, safety, logins);
        }

        public Dfo.Server.Application.Sessions.SelectedSessionDomainService Sessions { get; }
        public OnlineCharacterLocationDomainService Locations { get; } = new();
        public OnlineCharacterRuntimeDomainService Runtime { get; }
        public CountingEncoder Encoder { get; }
        public RecordingSender Sender { get; } = new();
        public TownStepLane Lane { get; }

        public SelectedSessionIdentity Session(int id) =>
            Sessions.InWorld(state, new AccountId(id), new CharacterId(id), $"Game:{id}");

        public SelectedSessionIdentity Stand(int id, TownAreaKey area, bool sharesTownPresence = true, bool confirmed = true)
        {
            var session = Session(id);
            TestGameplay.Run(() =>
            {
                Runtime.Begin(session, area, new(area.TownId, area.AreaId, 100, 50, 1), sharesTownPresence, hpPercent: 100);
                if (confirmed) Runtime.TryConfirmInitialTownPosition(session);
            });
            return session;
        }

        public TownStepOutcome Step(SelectedSessionIdentity session, short x, short y, byte direction) =>
            Lane.TryStep(new NetworkConnectionContext(session.ConnectionId, NetworkEndpointKind.Game, 10011),
                x, y, direction, x, static (user, state) => new Probe(user, state));
    }

    private sealed class GameConnections : INetworkConnectionContexts
    {
        public bool TryGet(NetworkConnectionId connectionId, out NetworkConnectionContext? connection)
        {
            connection = new(connectionId, NetworkEndpointKind.Game, 10011);
            return true;
        }
    }

    private sealed class CountingEncoder(bool logsEachFrame) : IOutboundMessageEncoder
    {
        public int Calls { get; private set; }

        public bool LogsEachFrame => logsEachFrame;

        public byte[] EncodeMessage(NetworkConnectionContext connection, IServerNetworkMessage message) =>
            [0x16, (byte)++Calls];

        public byte[] EncodeBatch(NetworkConnectionContext connection, IReadOnlyList<IServerNetworkMessage> messages) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingSender : IOutboundSender
    {
        public List<OutboundEntry[]> Submitted { get; } = [];

        public void Submit(IReadOnlyList<OutboundEntry> entries) => Submitted.Add([.. entries]);
    }
}
