using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Parties;
using Dfo.Server.Application.Raids;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Channel;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.AntonRaid;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.Party;
using Dfo.Server.Protocol.Tests.Game.SelectCharacter;
using Dfo.Server.Testing;

namespace Dfo.Server.Protocol.Tests.Game.AntonRaid;

[Trait("Category", "Unit")]
public sealed class AntonRaidPeerCommandTests
{
    [Fact]
    public Task Standby_sees_only_raid_rosters_and_joining_does_not_clear_the_new_party() => TestGameplay.RunAsync(async () =>
    {
        var sessions = TestSessions.Directory(out var registry);
        var first = sessions.InWorld(registry, new(1), new(1), "first", 10200);
        var second = sessions.InWorld(registry, new(2), new(2), "second", 10200);
        var viewer = sessions.InWorld(registry, new(3), new(3), "back", 10200);
        var outside = sessions.InWorld(registry, new(4), new(4), "outside", 10200);
        var inner = TestParties.Create();
        var parties = new PartyClientProjectionService(inner, new PartyClientIdRegistry());
        var lease = inner.Rent(Guid.NewGuid(), 2);
        var rosters = new AntonRaidObserverRosters(parties, sessions);
        var sink = new ApprovalProjection();
        static PartyCharacterSnapshot Peer(SelectedSessionIdentity s) => new(s.AccountId, s.CharacterId, s.WireUserId, null);
        static AntonRaidMember Member(SelectedSessionIdentity s, byte squad) => new(s, default, 0, 0, squad);
        AntonRaidRecruitmentChange Change(byte squad) => new(1, new(1, default,
            [Member(first, 1), Member(second, 2), Member(viewer, squad)]) { Stage = AntonRaidStage.Attacking },
            [], [first, second, viewer, outside]);

        Assert.NotNull(inner.Replace(lease, [new(1, [Peer(first)]), new(2, [Peer(second)])]));
        await rosters.RefreshAsync(Change(0), sink, default);
        Assert.Equal([viewer], Assert.IsType<NotificationAudience.TheseSessions>(sink.Audience).Sessions);
        var frames = Assert.IsType<AntonRaidRuntimeChanged>(sink.Message).Messages;
        Assert.Equal([first.WireUserId, second.WireUserId],
            frames.Select(frame => Assert.IsType<PartyRosterMessage>(frame).Snapshot!.LeaderWireUserId));
        Assert.True(parties.FindParty(Peer(viewer)).IsVirtual);

        Assert.NotNull(inner.Replace(lease, [new(1, [Peer(first), Peer(viewer)]), new(2, [Peer(second)])]));
        await rosters.WithdrawJoiningAsync(Change(1), sink, default);
        var clear = Assert.IsType<PartyRosterMessage>(Assert.Single(Assert.IsType<AntonRaidRuntimeChanged>(sink.Message).Messages));
        Assert.Equal(parties.FindParty(Peer(second)).PartyId, clear.ClearedPartyId);
        Assert.NotEqual(parties.FindParty(Peer(viewer)).PartyId, clear.ClearedPartyId);
        var after = new ApprovalProjection();
        await rosters.RefreshAsync(Change(1), after, default);
        Assert.Null(after.Message);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Approval_uses_sender_party_status_without_a_command_read_only_work_unit(bool leaderInvites) => TestGameplay.RunAsync(async () =>
    {
        var sessions = TestSessions.Directory(out var registry);
        var leader = sessions.InWorld(registry, new(1), new(1), "leader", 10200);
        var applicant = sessions.InWorld(registry, new(2), new(2), "applicant", 10200);
        var town = new OnlineCharacterLocationDomainService();
        var runtime = new OnlineCharacterRuntimeDomainService(TimeProvider.System, town);
        var area = new TownAreaKey(200, 19, 1);
        var position = new CharacterPositionState(19, 1, 100, 20, 0);
        runtime.Begin(leader, area, position, true, 100);
        runtime.Begin(applicant, area, position, true, 100);
        var parties = TestParties.Create();
        var content = TestRequired.Absent<IAntonRaidContentSource>((method, _) =>
            method.Name == nameof(IAntonRaidContentSource.Load)
                ? new AntonRaidRules(2, 20, default, default, default, 0, 0, 0, 0, []) : null);
        var raidRules = new AntonRaidRuleService(content, new PartyModeRuleService());
        var activities = new Dfo.Server.Application.Activities.CharacterActivityStore(TestRequired.TransactionScope(), sessions);
        var raids = new AntonRaidDomainService(sessions, town, town, parties, ChannelEntryOptions.Legacy, TimeProvider.System,
            parties, raidRules, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, activities,
            TestRequired.Absent<IAntonRaidRewardSettlementDomainService>());
        var raid = raids.Create(new(leader, "Leader"u8.ToArray(), 0, 0, 0), "RaidLab"u8.ToArray());
        Assert.True(raid.Succeeded);

        var channels = TestRequired.Absent<IChannelEntryDomainService>((method, _) =>
            method.Name == nameof(IChannelEntryDomainService.ResolveAsync)
                ? ValueTask.FromResult(new ChannelEntryIdentity(200, 10200, ChannelEntryKind.Raid)) : null);
        var views = TestRequired.Absent<ISelectedCharacterCurrentViewDomainService>((method, args) =>
            method.Name == nameof(ISelectedCharacterCurrentViewDomainService.TryLoadAsync)
                ? ValueTask.FromResult<SelectCharacterResult?>(View((SelectedSessionIdentity)args![0]!)) : null);
        var projections = new ApprovalProjection();
        var workUnits = TestRequired.Absent<ICommandWorkUnits>((method, _) =>
            throw new InvalidOperationException($"Application unexpectedly opened a command work unit via {method.Name}."));
        var order = TestRequired.Absent<IOutboundOrdering>();
        var partyProjection = new PartyProjectionStreamRegistry();
        var squadProjection = new AntonRaidSquadProjection(new PartyClientIdRegistry(), projections, partyProjection,
            parties, order, sessions, town, new AntonRaidObserverRosters(parties, sessions), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AntonRaidSquadProjection>.Instance);
        var outbox = TestRequired.Absent<IGameCommandOutbox>();
        var returnProjection = new DungeonTownReturnProjection(sessions, TestRequired.Absent<IDungeonRunQueryDomainService>(),
            views, runtime, TestRequired.Absent<ITownTransitDomainService>(), town, outbox, TestRequired.Absent<IWeaknessDomainService>(),
            projections, parties, partyProjection, ProtocolAlgorithmFixture.Default<Dfo.Server.Protocol.Game.TownProjection.TownReturnProjection>());
        var rewards = new AntonRaidRewardProjection(TestRequired.Absent<IAntonRaidRewardSettlementDomainService>(),
            raids, sessions, views, outbox, TimeProvider.System);
        var sender = leaderInvites ? leader : applicant;
        var recipient = leaderInvites ? applicant : leader;
        var display = new PartyInviteDisplayState(23, 137, 64, 0);
        var memberStatus = TestRequired.Absent<IPartyMemberStatusDomainService>((method, args) =>
        {
            Assert.Equal(nameof(IPartyMemberStatusDomainService.InvitationOfAsync), method.Name);
            var peer = Assert.IsType<PartyCharacterSnapshot>(args![0]);
            Assert.Equal(sender.CharacterId, peer.CharacterId);
            Assert.Equal(sender.AccountId, peer.AccountId);
            return ValueTask.FromResult(display);
        });
        var handler = ProtocolAlgorithmFixture.Create<GameAntonRaidCommandHandler>(sessions, raids, channels, views, workUnits,
            projections, parties, order, partyProjection, outbox, squadProjection, returnProjection, rewards, activities, town, memberStatus);
        var command = new GameAntonRaidCommand(new(new(sender.ConnectionId, NetworkEndpointKind.Game, 10200)),
            new(GameMessageMetadata.Empty, ClientMessageType.GameRequestAntonRaidPeer, Value: uint.MaxValue, Target: recipient.WireUserId));
        var request = new CommandRequestContext.ProtocolNonEffect(command.Dispatch, command.Message, command.Frame, () => true);
        var execution = new CommandExecutionContext(Guid.NewGuid(), typeof(GameAntonRaidCommand), handler.GetType()) { Request = request };

        Assert.True(await handler.HandleAsync(execution, command, default));

        var notice = Assert.IsType<AntonRaidApprovalIssued>(projections.Message);
        Assert.Equal([recipient], Assert.IsType<NotificationAudience.TheseSessions>(projections.Audience).Sessions);
        Assert.Equal(sender.CharacterId, notice.Sender.Character.Identity.CharacterId);
        Assert.Equal(sender.WireUserId, notice.Invite.InviterWireUserId);
        Assert.Equal(display, notice.Invite.Display);
        var expected = PartyInviteRequestEncoder.EncodeBody(new(sender.WireUserId, display));
        Assert.Equal(0, expected[2]);
        expected[2] = 10;
        Assert.Equal(expected, PartyInviteRequestEncoder.EncodeBody(notice.Invite));
        Assert.True(raids.Respond(recipient, sender, accepted: true).Succeeded);

        SelectCharacterResult View(SelectedSessionIdentity session)
        {
            var template = SelectCharacterPayloadTestData.CreateComplete();
            return template with { Character = template.Character with
            {
                Identity = template.Character.Identity with { CharacterId = session.CharacterId },
                Position = position,
            } };
        }
    });

    private sealed class ApprovalProjection : ICommandProjections
    {
        public NotificationAudience? Audience { get; private set; }
        public object? Message { get; private set; }

        public ValueTask<NotificationDelivery> ProjectAsync<TNotification>(NotificationAudience audience,
            TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : class, INotification<TNotification>
        {
            Audience = audience;
            Message = notification;
            return ValueTask.FromResult(new NotificationDelivery([]));
        }
    }
}
