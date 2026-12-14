using Dfo.Server.Application.World;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Marriage;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Testing;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Sessions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.ExpertJobs;
using Dfo.Server.Protocol.Game.Party;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Protocol.Game.TownProjection;
using Dfo.Server.Protocol.Tests.Game.SelectCharacter;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Marriage;
using Dfo.Server.Protocol.Game.MarriageProposal;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Protocol.Tests.Game.TownProjection;

public sealed class TownAreaProjectionDeliveryTests
{
    [Fact]
    public async Task Wedding_standing_forces_both_actors_on_each_church_client_including_their_own()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var bride = Session(1, "bride"); var groom = Session(2, "groom");
            var guest = Session(3, "guest"); var outside = Session(4, "outside");
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var areas = new SessionPresenceDomainService();
            var positions = new OnlineCharacterRuntimeDomainService(TimeProvider.System, areas.Locations);
            var views = new FixedCurrentViews();
            bride = sessions.EnterWorldWithConnection(state, bride);
            groom = sessions.EnterWorldWithConnection(state, groom);
            guest = sessions.EnterWorldWithConnection(state, guest);
            outside = sessions.EnterWorldWithConnection(state, outside);
            foreach (var actor in new[] { bride, groom, guest, outside })
            {
                var area = actor == outside ? (byte)6 : (byte)12;
                positions.Begin(actor, new(2, area, 100, 200, 5), 100);
                ((ITownAreaDomainService)areas).Enter(Member(actor, new(11, 2, area), 100));
            }
            var sender = new RecordingSender(); var notifications = new RecordingNotificationBus();
            var handler = ProtocolAlgorithmFixture.Create<GameMarriageCommandHandler>(sessions, views, positions, areas,
                SharedTownMovementDomainService.Instance, notifications, sender);
            var origin = new InternalCommandOrigin(Dfo.Server.Abstractions.Execution.GameplayCallSource.Timer,
                Dfo.Server.Abstractions.Execution.GameplayCallChain.NewRoot(Dfo.Server.Abstractions.Execution.GameplayCallSource.Timer), "test:wedding-standing");
            var request = new CommandRequestContext.TrustedInternal(origin);
            var context = new CommandExecutionContext(Guid.NewGuid(), typeof(AdvanceWeddingTickCommand), handler.GetType()) { Request = request };
            var stage = typeof(GameMarriageCommandHandler).GetMethod("WeddingPositionAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            try
            {
                await (ValueTask)stage.Invoke(handler, [context, new MarriageWeddingStanding(bride, new(2, 12, 670, 330, 5)), CancellationToken.None])!;
                await (ValueTask)stage.Invoke(handler, [context, new MarriageWeddingStanding(groom, new(2, 12, 685, 360, 5)), CancellationToken.None])!;
            }
            finally { await request.DrainOperationsAsync(); request.Close(); }
            var received = sender.Deliveries.SelectMany(sent =>
                sent.Delivery.RequiredDirectMessages.Select(message => (sent.ConnectionId, Message: message))
                    .Concat(sent.Delivery.BestEffortTargets.SelectMany(target => target.OrderedMessages.Select(message => (target.ConnectionId, Message: message)))))
                .ToArray();
            foreach (var recipient in new[] { bride, groom, guest })
            {
                var messages = received.Where(x => x.ConnectionId == recipient.ConnectionId).Select(x => x.Message).ToArray();
                Assert.Equal(2, messages.Length);
                Assert.All(messages, message => Assert.Equal((ServerMessageType)0x008A, message.MessageType));
                Assert.Equal(new[] { ((ushort)bride.WireUserId, (short)670, (short)330), ((ushort)groom.WireUserId, (short)685, (short)360) },
                    messages.Cast<ForcedTownPositionNotification>().Select(message => (message.UserId, message.X, message.Y)));
            }
            Assert.DoesNotContain(received, x => x.ConnectionId == outside.ConnectionId);
            Assert.Empty(notifications.Publications);
            Assert.Equal((short)670, ((ITownAreaDomainService)areas).Find(bride.CharacterId)!.Position.X);
            Assert.Equal((short)685, positions.PositionOf(groom.CharacterId)!.X);
        });
    }

    /// <summary>XO-7 (spec appendix D): both partners' standing positions are delivered before either cinema.</summary>
    [Fact]
    public async Task A_wedding_tick_delivers_both_positions_before_either_partners_cinema()
    {
        var bride = Session(1, "bride"); var groom = Session(2, "groom");
        await using var outbound = new Dfo.Server.Protocol.Tests.Outbox.XoDelivery();
        outbound.Connect(bride, groom);
        outbound.Transport.Slow(bride.ConnectionId, TimeSpan.FromMilliseconds(300));

        await outbound.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var areas = new SessionPresenceDomainService();
            var positions = new OnlineCharacterRuntimeDomainService(TimeProvider.System, areas.Locations);
            var views = new FixedCurrentViews();
            bride = sessions.EnterWorldWithConnection(state, bride);
            groom = sessions.EnterWorldWithConnection(state, groom);
            foreach (var actor in new[] { bride, groom })
            {
                positions.Begin(actor, new(2, 12, 100, 200, 5), 100);
                ((ITownAreaDomainService)areas).Enter(Member(actor, new(11, 2, 12), 100));
            }
            var delivery = global::Dfo.Server.Testing.ProtocolAlgorithmFixture.Create<global::Dfo.Server.Protocol.Game.TownProjection.TownAreaProjectionDelivery>(areas, sessions, views, new RecordingNotificationBus(), new RecordingPartyProjection(), outbound.Game, SharedTownMovementDomainService.Instance);
            var room = new MarriageChurchRoom(7, Guid.NewGuid(), 11, 2, 12, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));
            var church = new MarriageChurchSnapshot(room, groom.CharacterId, [1], [2], new(2, 12, 670, 330));
            var ceremony = new MarriageCeremony(room.CeremonyId, Guid.NewGuid(), bride, groom, 1, 0,
                MarriageCeremonyState.Reserved, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));
            var transition = new MarriageWeddingTransition(new MarriageWedding(ceremony, MarriageWeddingPhase.Cancelled, 0),
                [new MarriageWeddingAdmission(bride, church), new MarriageWeddingAdmission(groom, church)], [])
            {
                Standing = [new MarriageWeddingStanding(bride, new(2, 12, 670, 330, 5)), new MarriageWeddingStanding(groom, new(2, 12, 685, 360, 5))],
            };
            // Projection oracle with controlled committed transition; production timer/bus tests own lifecycle/FIFO.
            var handler = new GameMarriageCommandHandler(sessions,new OneWedding(ceremony.Id),ProtocolAlgorithmFixture.Default<IMarriageCoupleDomainService>(),ProtocolAlgorithmFixture.Default<IMarriageVenueDomainService>(),ProtocolAlgorithmFixture.Default<IQuestOfferRefreshDomainService>(),ProtocolAlgorithmFixture.Default<ICharacterDomainService>(),views,                positions,areas,ProtocolAlgorithmFixture.Default<IPartyService>(),new PartyProjectionStreamRegistry(),global::Dfo.Server.Testing.ProtocolAlgorithmFixture.QueryFor(sessions),                new WeddingTransitionUnits(transition),new global::Dfo.Server.Testing.TestCommandProjections(new RecordingNotificationBus()),                new Dfo.Server.Protocol.Tests.Support.GameOutboxFixture(outbound.Game),TimeProvider.System,                NullLogger<GameMarriageCommandHandler>.Instance,ordering: outbound.Ordering,housing: ProtocolAlgorithmFixture.Default<IMarriageHousingQueryDomainService>(),transit: ProtocolAlgorithmFixture.TownTransit(null, sessions, areas, positions, SharedTownMovementDomainService.Instance),
                divorce: TestRequired.Absent<IMarriageDivorceDomainService>((method, _) =>
                    method.Name == nameof(IMarriageDivorceDomainService.ExpiredAsync)
                        ? ValueTask.FromResult<IReadOnlyList<MarriageDivorceInvitation>>([]) : null),
                marriageEnd: ProtocolAlgorithmFixture.Default<MarriageEndProjection>());
            var origin = new InternalCommandOrigin(Dfo.Server.Abstractions.Execution.GameplayCallSource.Timer,
                Dfo.Server.Abstractions.Execution.GameplayCallChain.NewRoot(Dfo.Server.Abstractions.Execution.GameplayCallSource.Timer), "test:wedding");
            var request = new CommandRequestContext.TrustedInternal(origin);
            try
            {
                await handler.HandleAsync(new(Guid.NewGuid(), typeof(AdvanceWeddingTickCommand), handler.GetType()) { Request = request }, new AdvanceWeddingTickCommand(), default);
            }
            finally { await request.DrainOperationsAsync(); request.Close(); }
        });
        await outbound.SettledAsync();

        var cinema = outbound.Recorder.Entries.Single(entry => entry.Connection.ConnectionId == groom.ConnectionId
            && entry.Messages.Any(message => message is WeddingInfoMessage));
        Assert.Contains(outbound.Recorder.Entries.TakeWhile(entry => !ReferenceEquals(entry, cinema)),
            entry => entry.Connection.ConnectionId == bride.ConnectionId && entry.Messages.Any(message => message is ForcedTownPositionNotification));
        var cinemaAt = outbound.Transport.Delivered.ToList().LastIndexOf(groom.ConnectionId.Value);
        Assert.True(cinemaAt > outbound.Delivered(bride.ConnectionId), "a cinema was delivered before the bride's position");
    }

    private sealed class OneWedding(Guid ceremony) : Dfo.Server.Abstractions.Marriage.IMarriageQueryDomainService
    {
        public ValueTask<IReadOnlyList<Guid>> ActiveWeddingsAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<Guid>>([ceremony]);
        public ValueTask<MarriageEngagementSnapshot> SnapshotAsync(AccountId account, CharacterId character, CancellationToken ct) =>
            ValueTask.FromResult(MarriageEngagementSnapshot.Empty);
        public ValueTask<MarriageView?> ViewAsync(SelectedSessionIdentity actor, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<MarriageProposal?> ReceivedProposalAsync(CharacterId character, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<MarriageCeremony?> ReceivedReservationAsync(CharacterId character, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> IsMarriedAsync(Guid relation, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<MarriageWeddingPhase?> WeddingPhaseAsync(Guid ceremony, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<MarriageChurchSnapshot?> AppearanceAsync(SelectedSessionIdentity actor, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> CanCrossAsync(SelectedSessionIdentity actor, int channelId, byte townId, byte areaId, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> CanLeaveAsync(SelectedSessionIdentity actor, byte town, byte area, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<ushort> RemainingInvitationsAsync(Guid ceremony, CharacterId actor, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<uint>> InvitedAsync(Guid ceremony, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<AccountId>> CoupleAccountsAsync(SelectedSessionIdentity actor, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class WeddingTransitionUnits(MarriageWeddingTransition transition) : ICommandWorkUnits
    {
        public ValueTask<CommandWriteResult<T>> WriteResultAsync<T>(CommandExecutionContext context, CommandWorkUnitDeclaration declaration,
            Func<CommandWorkUnit, CancellationToken, ValueTask<T>> action, CancellationToken token = default) where T : notnull =>
            ValueTask.FromResult<CommandWriteResult<T>>(new CommandWriteResult<T>.Returned((T)(object)new MarriageWeddingAdvanceResult(transition)));
        public ValueTask<T> WriteAsync<T>(CommandExecutionContext c, CommandWorkUnitDeclaration d, Func<CommandWorkUnit, CancellationToken, ValueTask<T>> a, CancellationToken ct = default) where T : notnull => throw new NotSupportedException();
        public ValueTask<T> ReadOnlyAsync<T>(CommandExecutionContext c, CommandWorkUnitDeclaration d, Func<CancellationToken, ValueTask<T>> a, CancellationToken ct = default) where T : notnull => throw new NotSupportedException();
    }

    private sealed class UnusedQueue : Dfo.Server.Abstractions.Execution.IGameplayQueue
    {
        public ValueTask<T> RunAsync<T>(Dfo.Server.Abstractions.Execution.GameplayWork<T> work, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask RunAsync(Dfo.Server.Abstractions.Execution.GameplayWork work, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task Wedding_entry_moves_both_partners_to_one_church_and_projects_their_presence()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var first = Session(1, "groom"); var second = Session(2, "bride");
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state); first = sessions.EnterWorldWithConnection(state, first); second = sessions.EnterWorldWithConnection(state, second);
            var views = new FixedCurrentViews(); views.Publish(first, Entry(first, 100)); views.Publish(second, Entry(second, 300));
            var areas = new SessionPresenceDomainService();
            var positions = new OnlineCharacterRuntimeDomainService(TimeProvider.System, areas.Locations);
            foreach (var session in new[] { first, second })
            {
                positions.Begin(session, new(3, 6, 100, 200, 1), 100);
                ((ITownAreaDomainService)areas).Enter(Member(session, new(11, 3, 6), 100));
            }
            var notifications = new RecordingNotificationBus(); var sender = new RecordingSender();
            var projection = global::Dfo.Server.Testing.ProtocolAlgorithmFixture.Create<global::Dfo.Server.Protocol.Game.TownProjection.TownAreaProjectionDelivery>(areas, sessions, views, notifications, new RecordingPartyProjection(), sender, SharedTownMovementDomainService.Instance);
            var room = new MarriageChurchRoom(7, Guid.NewGuid(), 11, 2, 12, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));
            var handler = MarriageChurchTestDriver.Create(sessions, sender, positions, areas, views, notifications, room);
            foreach (var session in new[] { first, second })
                await handler.HandleAsync(new NetworkDispatchContext(new(session.ConnectionId, NetworkEndpointKind.Game, 10011)),
                    new WeddingChurchEnterRequest(GameMessageMetadata.Empty, (uint)(session == first ? 2 : 1), room.AreaId, 0), default);
            Assert.Equal(new[] { first.CharacterId, second.CharacterId },
                ((ITownAreaDomainService)areas).Find(new TownAreaKey(11, 2, 12))!.Members.Select(x => x.CharacterId));
            Assert.Equal(12, positions.PositionOf(first.CharacterId)!.AreaId); Assert.Equal(12, positions.PositionOf(second.CharacterId)!.AreaId);
            Assert.Equal(2, sender.Deliveries.SelectMany(x => x.Delivery.RequiredDirectMessages).OfType<WeddingChurchEnterAck>().Count(x => x.Status == 0));
            Assert.Contains(sender.Deliveries.Where(x => x.ConnectionId == second.ConnectionId)
                .SelectMany(x => x.Delivery.RequiredDirectMessages).OfType<CurrentUserStateMessage>(),
                x => x.Character.Identity.CharacterId == first.CharacterId);
            Assert.Contains(notifications.Publications, x => x.Notification is TownParticipantPublished publication
                && publication.State.Newcomer.Character.Identity.CharacterId == second.CharacterId);
        });
    }

    [Fact]
    public async Task Returning_to_town_receives_existing_players_and_publishes_itself_to_them()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var returning = Session(1, "returning");
            var existing = Session(2, "existing");
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            returning = sessions.EnterWorldWithConnection(state, returning);
            existing = sessions.EnterWorldWithConnection(state, existing);
            var currentViews = new FixedCurrentViews();
            var beforeExit = Entry(returning, x: 100);
            var dungeonIdentity = new CharacterPublicIdentityEntryState(3, 4, 1);
            var returningResult = beforeExit with
            {
                CharacterEntry = beforeExit.CharacterEntry with
                {
                    Public = beforeExit.CharacterEntry.Public with { Identity = dungeonIdentity },
                },
            };
            var existingResult = Entry(existing, x: 300);
            currentViews.Publish(returning, returningResult);
            currentViews.Publish(existing, existingResult);
            var areas = new SessionPresenceDomainService();
            var key = new TownAreaKey(11, 3, 6);
            ((ITownAreaDomainService)areas).Enter(Member(existing, key, x: 300));
            AwayFrom(areas, returning, key);
            var notifications = new RecordingNotificationBus();
            var sender = new RecordingSender();
            var parties = new RecordingPartyProjection();
            var delivery = new TownArrivalProjectionDriver(areas, sessions, currentViews, notifications, parties, sender, SharedTownMovementDomainService.Instance);

            Assert.Equal(1, await delivery.EnterAsync(
                [new TownAreaEntry(
                    returning,
                    returningResult,
                    new CharacterPositionState(3, 6, 100, 200, 1))],
                CancellationToken.None));
            var frames = Assert.Single(sender.Deliveries).Delivery.RequiredDirectMessages;

            Assert.Contains(
                frames.OfType<CurrentUserStateMessage>(),
                frame => frame.Character.Identity.CharacterId == existing.CharacterId);
            Assert.Single(notifications.Publications, entry => entry.Notification is Dfo.Server.Protocol.Game.PublicUpgradeArrival arrival && arrival.Session == returning);
            var expertStores = Assert.Single(notifications.Publications, entry => entry.Notification is ExpertStoreArrival);
            Assert.Equal(returning, Assert.IsType<ExpertStoreArrival>(expertStores.Notification).Viewer);
            Assert.Equal([returning], Assert.IsType<NotificationAudience.TheseSessions>(expertStores.Audience).Sessions);
            var publication = Assert.Single(notifications.Publications,
                entry => entry.Notification is not (PrivateStoreArrival or ExpertStoreArrival or Dfo.Server.Protocol.Game.PublicUpgradeArrival));
            Assert.Equal(
                [existing],
                Assert.IsType<NotificationAudience.TheseSessions>(publication.Audience).Sessions);
            var arrival = Assert.IsType<TownParticipantPublished>(publication.Notification);
            Assert.Equal(returning.CharacterId, arrival.State.Newcomer.Character.Identity.CharacterId);
            Assert.Equal(dungeonIdentity with { UserState = 0 }, arrival.State.Newcomer.Public.Identity);
            Assert.Equal(TownArrivalKind.DungeonReturn, arrival.Kind);
            Assert.Empty(arrival.State.ExistingCharacters);
            Assert.Equal([returning], parties.Observed);
            Assert.Equal([returning], parties.Moved);
            Assert.Equal([returning.WireUserId, existing.WireUserId],
                Assert.Single(frames.OfType<AreaUsersNotification>()).Users.Select(value => value.WireUserId));
            var messages = await new TownParticipantPublishedHandler(
                TownPresenceNotificationTests.NoStreetAssaultFlags(), TestRequired.DisabledPublicUpgrade)
                .ComposeAsync(new NotificationRecipient(existing.CharacterId, existing.ConnectionId),
                    arrival, CancellationToken.None);
            Assert.Collection(messages,
                message => Assert.IsType<CurrentUserStateMessage>(message),
                message => Assert.IsType<TownReadyStateMessage>(message),
                message => Assert.IsType<UserVisibilityMessage>(message),
                message => Assert.Equal(returning.WireUserId,
                    Assert.IsType<Dfo.Server.Protocol.Game.DungeonSelection.UserAreaNotification>(message).WireUserId),
                message => Assert.Equal(returningResult.CharacterEntry.Public.Condition.MoodValue,
                    Assert.IsType<CurrentUserStateMessage>(message).Public.Condition.MoodValue));
            Assert.Equal(
                [returning.CharacterId, existing.CharacterId],
                ((ITownAreaDomainService)areas).Find(key)!.Members
                    .Select(member => member.CharacterId));
        });
    }

    [Fact]
    public async Task Returning_to_a_shared_area_does_not_inherit_the_hidden_login_gate_policy()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var returning = Session(1, "returning");
            var existing = Session(2, "existing");
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            returning = sessions.EnterWorldWithConnection(state, returning);
            existing = sessions.EnterWorldWithConnection(state, existing);
            var currentViews = new FixedCurrentViews();
            var returningBaseline = Entry(returning, x: 100);
            var returningResult = returningBaseline with
            {
                World = returningBaseline.World with
                {
                    Channel = returningBaseline.World.Channel with
                    {
                        Spawn = returningBaseline.World.Channel.Spawn with
                        {
                            SharesTownPresence = false,
                        },
                    },
                },
            };
            var existingResult = Entry(existing, x: 300);
            currentViews.Publish(returning, returningResult);
            currentViews.Publish(existing, existingResult);
            var areas = new SessionPresenceDomainService();
            var key = new TownAreaKey(11, 3, 6);
            ((ITownAreaDomainService)areas).Enter(Member(existing, key, x: 300));
            AwayFrom(areas, returning, key);
            var notifications = new RecordingNotificationBus();
            var sender = new RecordingSender();
            var delivery = new TownArrivalProjectionDriver(areas, sessions, currentViews, notifications, new RecordingPartyProjection(), sender, new SharedTownMovement());

            Assert.Equal(1, await delivery.EnterAsync(
                [new TownAreaEntry(
                    returning,
                    returningResult,
                    new CharacterPositionState(3, 6, 100, 200, 1))],
                CancellationToken.None));
            var frames = Assert.Single(sender.Deliveries).Delivery.RequiredDirectMessages;

            Assert.Contains(
                frames.OfType<CurrentUserStateMessage>(),
                frame => frame.Character.Identity.CharacterId == existing.CharacterId);
            Assert.Single(notifications.Publications,
                entry => entry.Notification is ExpertStoreArrival arrival && arrival.Viewer == returning);
            Assert.IsType<TownParticipantPublished>(Assert.Single(notifications.Publications,
                entry => entry.Notification is not (PrivateStoreArrival or ExpertStoreArrival or Dfo.Server.Protocol.Game.PublicUpgradeArrival)).Notification);
        });
    }

    [Fact]
    public async Task Batch_return_builds_every_direct_roster_from_the_final_area_state()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var first = Session(1, "first");
            var second = Session(2, "second");
            var existing = Session(3, "existing");
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            first = sessions.EnterWorldWithConnection(state, first);
            second = sessions.EnterWorldWithConnection(state, second);
            existing = sessions.EnterWorldWithConnection(state, existing);
            var currentViews = new FixedCurrentViews();
            var firstResult = Entry(first, 100);
            var secondResult = Entry(second, 200);
            var existingResult = Entry(existing, 300);
            currentViews.Publish(first, firstResult);
            currentViews.Publish(second, secondResult);
            currentViews.Publish(existing, existingResult);
            var areas = new SessionPresenceDomainService();
            var key = new TownAreaKey(11, 3, 6);
            ((ITownAreaDomainService)areas).Enter(Member(existing, key, 300));
            AwayFrom(areas, first, key);
            AwayFrom(areas, second, key);
            var sender = new RecordingSender();
            var notifications = new RecordingNotificationBus();
            var parties = new RecordingPartyProjection
            {
                BeforePartyUpdate = () => Assert.Equal(2,
                    notifications.Publications.Count(p => p.Notification is TownParticipantPublished)),
            };
            var delivery = new TownArrivalProjectionDriver(areas, sessions, currentViews,
                notifications, parties, sender, SharedTownMovementDomainService.Instance);
            Assert.Equal(2, await delivery.EnterAsync(
                [new TownAreaEntry(
                     first, firstResult, new CharacterPositionState(3, 6, 100, 200, 1)),
                 new TownAreaEntry(
                     second, secondResult, new CharacterPositionState(3, 6, 200, 200, 1))],
                CancellationToken.None));

            Assert.Equal([first, second], parties.Observed);
            Assert.Equal([first, second], parties.Moved);
            var arrivals = notifications.Publications.Where(p => p.Notification is TownParticipantPublished).ToArray();
            Assert.All(arrivals, p => Assert.Equal([existing],
                Assert.IsType<NotificationAudience.TheseSessions>(p.Audience).Sessions));
            Assert.Equal([first.CharacterId, second.CharacterId],
                arrivals.Select(p => ((TownParticipantPublished)p.Notification).State.Newcomer.Character.Identity.CharacterId));
            Assert.Equal(3, currentViews.LoadCount); // Both viewers share the existing occupant.
            var firstFrames = sender.Deliveries
                .Single(value => value.ConnectionId == first.ConnectionId)
                .Delivery.RequiredDirectMessages;
            Assert.Equal(
                [second.CharacterId, existing.CharacterId],
                firstFrames.TakeWhile(message => message is not AreaUsersNotification)
                    .OfType<CurrentUserStateMessage>()
                    .Select(message => message.Character.Identity.CharacterId));
            var secondFrames = sender.Deliveries
                .Single(value => value.ConnectionId == second.ConnectionId)
                .Delivery.RequiredDirectMessages;
            Assert.Equal(
                [first.CharacterId, existing.CharacterId],
                secondFrames.TakeWhile(message => message is not AreaUsersNotification)
                    .OfType<CurrentUserStateMessage>()
                    .Select(message => message.Character.Identity.CharacterId));
        });
    }

    [Fact]
    public async Task Delayed_old_roster_projection_re_reads_the_latest_revision()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var first = Session(1, "first");
            var second = Session(2, "second");
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            first = sessions.EnterWorldWithConnection(state, first);
            second = sessions.EnterWorldWithConnection(state, second);
            var currentViews = new FixedCurrentViews();
            currentViews.Publish(first, Entry(first, 100));
            currentViews.Publish(second, Entry(second, 200));
            var areas = new SessionPresenceDomainService();
            var store = (ITownAreaDomainService)areas;
            var key = new TownAreaKey(11, 3, 6);
            var oldSnapshot = store.Enter(Member(first, key, 100)).CurrentArea!;
            store.Enter(Member(second, key, 200));
            var notifications = new RecordingNotificationBus();
            var delivery = global::Dfo.Server.Testing.ProtocolAlgorithmFixture.Create<global::Dfo.Server.Protocol.Game.TownProjection.TownAreaProjectionDelivery>(areas, sessions, currentViews, notifications, new RecordingPartyProjection(), new RecordingSender(), SharedTownMovementDomainService.Instance);

            await delivery.PublishRosterAsync(oldSnapshot, CancellationToken.None);

            var rosters = notifications.Publications
                .Select(publication => publication.Notification)
                .OfType<TownAreaRosterReconciled>()
                .ToArray();
            Assert.Equal(2, rosters.Length);
            Assert.All(rosters, roster => Assert.Equal(2, roster.RemainingUsers.Count));
            Assert.Equal(2, currentViews.LoadCount);
        });
    }

    [Fact]
    public async Task Late_old_session_cannot_replace_the_current_area_lease()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var old = Session(1, "old");
            var replacement = SelectedSessionIdentity.Create(
                old.AccountId,
                old.CharacterId,
                new NetworkConnectionId("replacement"),
                2,
                10011);
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            old = sessions.EnterWorldWithConnection(state, old);
            replacement = sessions.EnterWorldWithConnection(state, replacement);
            var currentViews = new FixedCurrentViews();
            var replacementResult = Entry(replacement, 300);
            currentViews.Publish(replacement, replacementResult);
            var areas = new SessionPresenceDomainService();
            var store = (ITownAreaDomainService)areas;
            var key = new TownAreaKey(11, 3, 6);
            store.Enter(Member(replacement, key, 300));
            var delivery = new TownArrivalProjectionDriver(areas, sessions, currentViews, new RecordingNotificationBus(), new RecordingPartyProjection(), new RecordingSender(), SharedTownMovementDomainService.Instance);

            Assert.Equal(0, await delivery.EnterAsync(
                [new TownAreaEntry(
                    old,
                    Entry(old, 100),
                    new CharacterPositionState(3, 6, 100, 200, 1))],
                CancellationToken.None));
            Assert.Equal(replacement, store.Find(old.CharacterId)!.Session);
        });
    }

    private static SelectedSessionIdentity Session(int id, string connection) =>
        SelectedSessionIdentity.Create(
            new AccountId(id),
            new CharacterId(id),
            new NetworkConnectionId(connection),
            2,
            10011);

    /// <summary>A returning session left town for a dungeon; the return lands its record back.</summary>
    private static void AwayFrom(SessionPresenceDomainService areas, SelectedSessionIdentity session, TownAreaKey key)
    {
        ((ITownAreaDomainService)areas).Enter(Member(session, key, x: 0));
        ((ITownAreaDomainService)areas).LeaveExact(session, TownAreaDepartureReason.DungeonEntry);
    }

    private static TownAreaMember Member(
        SelectedSessionIdentity session,
        TownAreaKey key,
        short x) =>
        new(
            session,
            key,
            new CharacterPositionState(key.TownId, key.AreaId, x, 200, 1),
            true);

    [Fact]
    public async Task Appearance_broadcast_reads_once_and_keeps_private_frames_on_the_owner()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = TestSessions.Directory(out var state);
            var owner = sessions.EnterWorldWithConnection(state, Session(1, "owner"));
            var peer = sessions.EnterWorldWithConnection(state, Session(2, "peer"));
            var views = new FixedCurrentViews();
            views.Publish(owner, Entry(owner, 100));
            var handler = new CharacterUserStateRefreshHandler(sessions, views, new VisiblePair(owner, peer));
            var refresh = new CharacterUserStateRefresh(owner);
            var remote = await handler.ComposeAsync(new(peer.CharacterId, peer.ConnectionId, peer), refresh, default);
            var local = await handler.ComposeAsync(new(owner.CharacterId, owner.ConnectionId, owner), refresh, default);
            Assert.Single(remote.OfType<CurrentUserStateMessage>());
            Assert.Empty(remote.OfType<ExtendedUserStateMessage>());
            Assert.Single(local.OfType<ExtendedUserStateMessage>());
            Assert.Equal(1, views.LoadCount);
            await handler.ComposeAsync(new(peer.CharacterId, peer.ConnectionId, peer), new(owner), default);
            Assert.Equal(2, views.LoadCount);
        });
    }

    private sealed class VisiblePair(params SelectedSessionIdentity[] viewers) : ICharacterVisibleSessionDomainService
    {
        public IReadOnlyList<SelectedSessionIdentity> Resolve(SelectedSessionIdentity owner) => viewers;
    }

    [Fact]
    public async Task Profile_never_outlives_a_trade_license()
    {
        var owner = Session(1, "owner");
        var view = Entry(owner, 100);
        var now = DateTimeOffset.FromUnixTimeSeconds(1000);
        var display = TownParticipantEntryState.From(view, view.Character.Position) with
        {
            Equipment = [],
            Public = view.CharacterEntry.Public with
            {
                HasBlackDiamond = true, HasPrivateStorePermission = true, PrivateStorePermissionRecheckAt = 1002,
                TownDisguise = null, Extras = view.CharacterEntry.Public.Extras with { NameTagExpireTime = 0 },
            },
        };
        var slot = new TownDisplaySlot();
        var reads = 0;
        ValueTask<TownDisplaySlot.Profile> Read()
        {
            reads++;
            return ValueTask.FromResult(new TownDisplaySlot.Profile(display.Character, display.Public, view.CharacterEntry.Skills));
        }
        ValueTask<TownDisplaySlot.Profile> At(int seconds) => slot.Details.ReadAsync(now.AddSeconds(seconds), Read,
            static (profile, at) => TownDisplaySlot.Deadline(profile.Public, at));

        Assert.Same(await At(0), await At(1));
        Assert.Equal(1, reads);
        display = display with { Public = display.Public with { HasPrivateStorePermission = false } };
        Assert.False((await At(2)).Public.HasPrivateStorePermission);
        Assert.Equal(2, reads);
        await At(7);
        Assert.Equal(3, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_countdown_on_equipment_or_avatar_is_read_on_each_display(bool avatar)
    {
        var view = Entry(Session(1, "owner"), 100);
        var display = TownParticipantEntryState.From(view, view.Character.Position);
        var equipment = Assert.Single(display.Equipment);
        var timed = avatar
            ? equipment with { Core = equipment.Core with { ItemKind = 8, ExpireTime = 0 },
                AvatarDetail = new(1100, 0, [], 0, 0, 0) }
            : equipment with { Core = equipment.Core with { ExpireTime = 1100 } };
        var slot = new TownDisplaySlot();
        var now = DateTimeOffset.FromUnixTimeSeconds(1000);
        IReadOnlyList<InventoryItemState> items = [timed];
        ValueTask<IReadOnlyList<InventoryItemState>> Read() => ValueTask.FromResult(items);

        Assert.Same(timed, Assert.Single(await slot.Equipment.ReadAsync(now, Read, TownDisplaySlot.EquipmentDeadline)));
        items = [];
        Assert.Empty(await slot.Equipment.ReadAsync(now.AddSeconds(1), Read, TownDisplaySlot.EquipmentDeadline));
    }

    [Fact]
    public void Steps_reuse_the_sorted_audience_and_leave_captured_positions_intact()
    {
        TestGameplay.Run(() =>
        {
            var locations = new OnlineCharacterLocationDomainService();
            var area = new TownAreaKey(11, 3, 6);
            var first = Session(1, "first");
            var second = Session(2, "second");
            var hidden = Session(3, "private");
            locations.Begin(second, area, Member(second, area, 200).Position, true);
            locations.Begin(hidden, area, Member(hidden, area, 300).Position, false);
            locations.Begin(first, area, Member(first, area, 100).Position, true);
            var old = locations.Find(area)!;
            var step = locations.StepForBroadcast(second, 250, 120, 2)!;
            var stationary = locations.StepForBroadcast(second, 250, 120, 2)!;
            Assert.Same(step.Audience, stationary.Audience);
            Assert.Equal([first, second], step.Audience);
            Assert.Empty(locations.StepForBroadcast(hidden, 400, 100, 1)!.Audience);
            Assert.Equal(200, old.Members[1].Position.X);
            Assert.Equal(250, locations.Find(area)!.Members[1].Position.X);
            Assert.Equal(old.MembershipRevision, locations.Find(area)!.MembershipRevision);
            Assert.True(locations.End(first));
            Assert.Equal([second], locations.StepForBroadcast(second, 260, 150, 3)!.Audience);
            Assert.Equal([first, second], step.Audience);
            Assert.Null(locations.StepForBroadcast(first, 100, 100, 1));
        });
    }

    [Fact]
    public async Task Display_fragments_invalidate_independently_only_after_commit()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var slot = new TownDisplaySlot();
            var scope = TestRequired.TransactionScope();
            var at = DateTimeOffset.FromUnixTimeSeconds(1000);
            var gearLoads = 0;
            var petLoads = 0;
            async Task Read()
            {
                await slot.Equipment.ReadAsync(at, () =>
                {
                    gearLoads++;
                    return ValueTask.FromResult<IReadOnlyList<InventoryItemState>>([]);
                });
                await slot.Pets.ReadAsync(at, () =>
                {
                    petLoads++;
                    return ValueTask.FromResult<IReadOnlyList<CharacterPetRuntimeState>>([]);
                });
            }

            await Read();
            await using (var rollback = scope.Begin())
                slot.InvalidateOnCommit(rollback.Transaction, DisplayChanges.All);
            await using (var write = scope.Begin())
            {
                slot.InvalidateOnCommit(write.Transaction, DisplayChanges.Pets);
                await Read();
                Assert.Equal((1, 1), (gearLoads, petLoads));
                await write.CommitAsync(default);
            }
            await Read();
            Assert.Equal((1, 2), (gearLoads, petLoads));
            slot.Invalidate(DisplayChanges.Equipment);
            await Read();
            Assert.Equal((2, 2), (gearLoads, petLoads));
            at = at.AddSeconds(5);
            await Read();
            Assert.Equal((3, 3), (gearLoads, petLoads));
        });
    }

    [Fact]
    public async Task Appearance_only_reuses_the_exact_live_profile_and_gear_versions()
    {
        var slot = new TownDisplaySlot();
        var view = Entry(Session(1, "owner"), 100);
        var profile = new TownDisplaySlot.Profile(view.Character, view.CharacterEntry.Public, view.CharacterEntry.Skills);
        IReadOnlyList<InventoryItemState> gear = [];
        var rules = new CharacterAppearanceRuleService();
        var at = DateTimeOffset.FromUnixTimeSeconds(1000);
        await slot.Details.ReadAsync(at, () => ValueTask.FromResult(profile));
        async ValueTask<CharacterPublicEntryState> Render(int seconds)
        {
            var now = at.AddSeconds(seconds);
            var current = await slot.Details.ReadAsync(now, () => ValueTask.FromResult(profile));
            var items = await slot.Equipment.ReadAsync(now, () => ValueTask.FromResult(gear));
            return slot.ProjectAppearance(rules, current, items, now);
        }

        var initial = await Render(3);
        slot.Invalidate(DisplayChanges.Pets);
        Assert.Same(initial, await Render(4));
        var refreshed = await Render(5);
        Assert.NotSame(initial, refreshed);
        slot.Invalidate(DisplayChanges.Equipment);
        var changed = await Render(5);
        Assert.NotSame(refreshed, changed);
        Assert.NotSame(changed, slot.ProjectAppearance(rules, profile, new List<InventoryItemState>(), at.AddSeconds(5)));
        Assert.Same(changed, await Render(5));
        slot.Invalidate(DisplayChanges.Profile);
        Assert.NotSame(changed, await Render(5));
    }

    [Fact]
    public async Task Late_fragment_read_cannot_overwrite_a_newer_generation()
    {
        var fragment = new TownDisplaySlot.Fragment<string>();
        var at = DateTimeOffset.UnixEpoch;
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = fragment.ReadAsync(at, () => new(gate.Task));
        fragment.Invalidate();
        Assert.Equal("new", await fragment.ReadAsync(at, () => new("new")));
        gate.SetResult("old");
        await delayed;
        Assert.Equal("new", await fragment.ReadAsync(at, () => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Display_follows_motion_and_rejects_an_old_visit_without_caching_the_composed_view()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = TestSessions.Directory(out var state);
            var owner = sessions.EnterWorldWithConnection(state, Session(1, "first"));
            var locations = new OnlineCharacterLocationDomainService();
            var area = new TownAreaKey(11, 3, 6);
            var initial = Member(owner, area, 100);
            locations.Begin(owner, area, initial.Position, true);
            var member = locations.StandingOf(owner)!;
            var data = new TownQuery(Entry(owner, 100));
            var scope = TestRequired.TransactionScope();
            var views = new SelectedCharacterCurrentViewDomainService(sessions, data, locations, scope, TimeProvider.System);
            var original = await views.TryLoadTownAsync(member, default);
            Assert.NotNull(original);
            var moved = locations.StepForBroadcast(owner, 444, 555, 2)!.Own;
            var same = await views.TryLoadTownAsync(moved, default);
            Assert.Equal(444, same!.Spawn.X);
            Assert.Equal(555, same.Character.Position.Y);
            Assert.Equal(2, data.Loads);
            var slot = locations.DisplayOf(owner)!;
            data.Mood = 42;
            Assert.Equal(42, (await views.TryLoadTownAsync(moved, default))!.Public.Condition.MoodValue);
            Assert.Equal(0, original.Public.Condition.MoodValue);
            Assert.Equal(3, data.Loads);
            locations.Depart(owner, TownAreaDepartureReason.DungeonEntry);
            locations.Arrive(owner, area, moved.Position, true);
            Assert.Null(await views.TryLoadTownAsync(moved, default));
            Assert.Same(slot, locations.DisplayOf(owner));
            Assert.NotNull(await views.TryLoadTownAsync(locations.StandingOf(owner)!, default));
            Assert.Equal(4, data.Loads);
        });
    }

    private sealed class TownQuery(SelectCharacterResult view) : ICharacterCurrentStateQueryDomainService
    {
        public int Loads { get; private set; }
        public int Mood { get; set; }
        public ValueTask<SelectCharacterResult> ReadAsync(SelectedSessionIdentity session, CancellationToken token) =>
            throw new InvalidOperationException("The public projection must not load a private view.");

        public ValueTask<TownParticipantEntryState> ReadTownAsync(SelectedSessionIdentity session,
            CharacterPositionState position, CancellationToken token)
        {
            Loads++;
            var state = view.CharacterEntry.Public;
            return ValueTask.FromResult(TownParticipantEntryState.From(view, position) with
            {
                Equipment = [],
                Public = state with
                {
                    Condition = state.Condition with { MoodValue = Mood },
                    Extras = state.Extras with { NameTagExpireTime = 0 },
                    HasPrivateStorePermission = false, HasBlackDiamond = false, TownDisguise = null,
                },
            });
        }
    }

    private static SelectCharacterResult Entry(SelectedSessionIdentity session, short x)
    {
        var result = SelectCharacterPayloadTestData.CreateComplete();
        var position = new CharacterPositionState(3, 6, x, 200, 1);
        return result with
        {
            Character = result.Character with
            {
                Identity = result.Character.Identity with { CharacterId = session.CharacterId },
                Position = position,
            },
            World = result.World with
            {
                Channel = result.World.Channel with
                {
                    ChannelId = 11,
                    Spawn = result.World.Channel.Spawn with
                    {
                        TownId = 3,
                        AreaId = 6,
                        X = x,
                        Y = 200,
                        Direction = 1,
                        SharesTownPresence = true,
                    },
                },
            },
        };
    }

    private sealed record Publication(NotificationAudience Audience, object Notification);

    private sealed class RecordingNotificationBus : Dfo.Server.Testing.ProjectionEventService
    {
        public List<Publication> Publications { get; } = [];

        public override ValueTask<NotificationDelivery> ProjectAsync<TNotification>(
            NotificationAudience audience,
            TNotification notification,
            CancellationToken cancellationToken)
        {
            Publications.Add(new Publication(audience, notification));
            if (notification is TownParticipantPublished && audience is NotificationAudience.TheseSessions exact)
                return ValueTask.FromResult(new NotificationDelivery([.. exact.Sessions.Select(session =>
                    new NotificationAttempt(session.CharacterId, NotificationOutcome.Registered))]));
            return ValueTask.FromResult(new NotificationDelivery([]));
        }
    }

    private sealed class RecordingPartyProjection : IPartyTownProjectionDelivery
    {
        public Action? BeforePartyUpdate { get; init; }
        public List<SelectedSessionIdentity> Observed { get; } = [];
        public List<SelectedSessionIdentity> Moved { get; } = [];

        public ValueTask RefreshObservedPartiesAsync(
            IReadOnlyList<SelectedSessionIdentity> recipients,
            CancellationToken cancellationToken)
        {
            BeforePartyUpdate?.Invoke();
            Observed.AddRange(recipients);
            return ValueTask.CompletedTask;
        }

        public ValueTask RefreshMovedPartyAsync(
            SelectedSessionIdentity mover,
            PartyDirectoryScope? previousScope,
            CancellationToken cancellationToken)
        {
            BeforePartyUpdate?.Invoke();
            Moved.Add(mover);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SharedTownMovement : ITownMovementDomainService
    {
        public ValueTask<bool> DeclaresAreaAsync(
            int townId, int areaId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);

        public ValueTask<bool> SharesTownPresenceAsync(
            int townId, int areaId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);

        public ValueTask<bool> CanEnterTownAsync(
            Dfo.Server.Data.Channel.ChannelEntryIdentity channel,
            int townId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);
    }

    private sealed record SentDelivery(
        NetworkConnectionId ConnectionId,
        GameExplicitMessageDelivery Delivery);

    /// <summary>
    /// What a real registration adapter registered, rebuilt as delivery plans from its outbox (a single send as a plan
    /// of its one message); every call goes to the real protocol sender over it (TASK-25).
    /// </summary>
    private sealed class RecordingSender : IGameMessageSender
    {
        private readonly RecordedOutbound outbound = new();

        public RecordedView<SentDelivery> Deliveries =>
            new(outbound, () => [.. outbound.GameCallDeliveries.Select(call => new SentDelivery(call.Direct, call.Delivery))]);

        public ValueTask SendCmdAsync(NetworkConnectionId connectionId, IGameCmdMessage message, CancellationToken cancellationToken) =>
            outbound.Game.SendCmdAsync(connectionId, message, cancellationToken);
        public ValueTask SendNotiAsync(NetworkConnectionId connectionId, IGameNotiMessage message, CancellationToken cancellationToken) =>
            outbound.Game.SendNotiAsync(connectionId, message, cancellationToken);
        public ValueTask SendExplicitAsync(NetworkConnectionId requiredDirectConnectionId, GameExplicitMessageDelivery delivery, CancellationToken cancellationToken) =>
            outbound.Game.SendExplicitAsync(requiredDirectConnectionId, delivery, cancellationToken);
    }
}
