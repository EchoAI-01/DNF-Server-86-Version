using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Marriage;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World.BossTower;
using Dfo.Server.Abstractions.World.IllusionTower;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Execution;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.CharacterDeath;
using Dfo.Server.Protocol.Game.DeleteItem;
using Dfo.Server.Protocol.Game.DungeonClear;
using Dfo.Server.Protocol.Game.DungeonEntry;
using Dfo.Server.Protocol.Game.DungeonSelection;
using Dfo.Server.Protocol.Game.FinishLoading;
using Dfo.Server.Protocol.Game.GroundPickup;
using Dfo.Server.Protocol.Game.IllusionTowerContinue;
using Dfo.Server.Protocol.Game.IllusionTowerInfo;
using Dfo.Server.Protocol.Game.IllusionTowerMap;
using Dfo.Server.Protocol.Game.IllusionTowerRanking;
using Dfo.Server.Protocol.Game.IllusionTowerReward;
using Dfo.Server.Protocol.Game.MonsterDeath;
using Dfo.Server.Protocol.Game.Party;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Protocol.Game.TownProjection;
using Dfo.Server.Protocol.Game.Weakness;
using Dfo.Server.Protocol.Game;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Collections.Immutable;

using Dfo.Server.Protocol.Game.ExpertJobs;

namespace Dfo.Server.Protocol.Game.Party;

internal static class TownArrivalProjection
{
    /// <summary>The return requests for these entries, one per entry and in its order.</summary>
    internal static TownReturnRequest[] TownReturnRequests(IReadOnlyList<TownAreaEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.Select(entry =>
        {
            ArgumentNullException.ThrowIfNull(entry);
            return new TownReturnRequest(entry.Session, entry.Runtime.ChannelId, entry.Position);
        }).ToArray();
    }

    /// <summary>Pairs committed admissions back with the entries their requests were made from.</summary>
    internal static List<TownAreaAdmission> TownAdmissions(IReadOnlyList<TownAreaEntry> entries,
        IReadOnlyList<TownReturnRequest> requests, IReadOnlyList<TownReturnAdmission> admitted)
    {
        var entryOf = new Dictionary<TownReturnRequest, TownAreaEntry>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < requests.Count; index++) entryOf.Add(requests[index], entries[index]);
        return admitted.Select(admission => new TownAreaAdmission(entryOf[admission.Request], admission.Change,
            admission.Previous is { SharesTownPresence: true } previous ? TownScope(previous.Area) : null)).ToList();
    }

    /// <summary>Registers owner, previous-area and peer projections of committed admissions in their fixed order.</summary>
    internal static async ValueTask<int> ProjectAsync(
        ISelectedSessionDomainService sessions, ITownAreaDomainService townAreas,
        ISelectedCharacterCurrentViewDomainService currentViews, IGameCommandOutbox outbox,
        IWeaknessDomainService weaknessState, bool projectWeakness, ICommandProjections projections,
        IPartyTownProjectionDelivery partyTown,
        TownReturnProjection townReturn, List<TownAreaAdmission> admissions, CancellationToken token, bool ownState = true,
        TownArrivalKind kind = TownArrivalKind.Reconcile)
    {
        var deliveries = await TownCaptureDeliveriesAsync(sessions, townAreas, currentViews, townReturn, admissions, token, ownState).ConfigureAwait(false);
        await TownProjectOwnersAsync(sessions, outbox, weaknessState, projectWeakness, deliveries, token).ConfigureAwait(false);
        foreach (var admission in admissions)
            if (admission.Change.ClosedExpertStore is { } closure)
                await ExpertStoreProjection.ClosedAsync(sessions, townAreas, projections, closure, includeOwner: true, token).ConfigureAwait(false);
        foreach (var delivery in deliveries)
        {
            _ = await projections.ProjectAsync(new NotificationAudience.TheseCharacters([delivery.Admission.Entry.Session.CharacterId]),
                new PrivateStoreArrival(delivery.Admission.Entry.Session), token).ConfigureAwait(false);
            await ExpertStoreProjection.ArrivedAsync(projections, delivery.Admission.Entry.Session, token).ConfigureAwait(false);
            await PublicUpgradeArrival.PublishAsync(projections, delivery.Admission.Entry.Session, token).ConfigureAwait(false);
        }
        await TownProjectPreviousAreasAsync(sessions, townAreas, projections, currentViews, admissions, token).ConfigureAwait(false);
        await TownProjectPeersAsync(projections, partyTown, admissions, deliveries, kind, token).ConfigureAwait(false);
        return deliveries.Count;
    }

    internal static async ValueTask<List<TownReturnDelivery>> TownCaptureDeliveriesAsync(ISelectedSessionDomainService sessions, ITownAreaDomainService townAreas, ISelectedCharacterCurrentViewDomainService currentViews, TownReturnProjection townReturn, List<TownAreaAdmission> admissions, CancellationToken cancellationToken, bool ownState = true)
    {
        var deliveries = new List<TownReturnDelivery>();
        foreach (var admission in admissions)
        {
            var current = townAreas.Find(admission.Change.CurrentArea!.Key);
            var own = current?.Members.SingleOrDefault(
                member => member.Session == admission.Entry.Session);
            if (own is null)
                continue;
            var peers = await TownArrivalProjection.TownVisibleParticipantsAsync(sessions, currentViews, 
                current!, admission.Entry.Session, cancellationToken).ConfigureAwait(false);
            deliveries.Add(new TownReturnDelivery(
                admission,
                current!,
                peers,
                await townReturn.FramesAsync(
                    admission.Entry.Session,
                    admission.Entry.Runtime,
                    own.Position,
                    cancellationToken,
                    peers.Select(candidate => candidate.Participant).ToArray(),
                    ownState).ConfigureAwait(false)));
        }

        return deliveries;
    }

    internal static async ValueTask TownProjectOwnersAsync(ISelectedSessionDomainService sessions, IGameCommandOutbox outbox, IWeaknessDomainService weaknessState, bool projectWeakness, List<TownReturnDelivery> deliveries, CancellationToken cancellationToken)
    {
        foreach (var delivery in deliveries)
        {
            // FAIL_CLEAR_DUNGEON captures the client's current dungeon for its result window.
            // A give-up must send it before the town frames discard that context, exactly once.
            if (projectWeakness && delivery.Admission.Entry.ProjectWeaknessBeforeTown)
                await TownWeaknessProjection.RegisterAsync(sessions, weaknessState, outbox, delivery.Admission.Entry.Session, cancellationToken).ConfigureAwait(false);
            await outbox.RegisterExplicitAsync(
                delivery.Admission.Entry.Session.ConnectionId,
                new GameExplicitMessageDelivery(delivery.Frames, []),
                cancellationToken).ConfigureAwait(false);
            if (projectWeakness && !delivery.Admission.Entry.ProjectWeaknessBeforeTown)
                await TownWeaknessProjection.RegisterAsync(sessions, weaknessState, outbox, delivery.Admission.Entry.Session, cancellationToken).ConfigureAwait(false);
        }

    }

    internal static async ValueTask TownProjectPreviousAreasAsync(ISelectedSessionDomainService sessions, ITownAreaDomainService townAreas, ICommandProjections projections, ISelectedCharacterCurrentViewDomainService currentViews, List<TownAreaAdmission> admissions, CancellationToken cancellationToken)
    {
        foreach (var previousArea in admissions
            .Where(admission => admission.Change.PreviousArea is { } previous
                && previous.Key != admission.Change.CurrentArea?.Key)
            .Select(admission => admission.Change.PreviousArea!.Key)
            .Distinct())
        {
            await TownArrivalProjection.TownPublishCurrentRosterCoreAsync(sessions, townAreas, projections, currentViews, previousArea, cancellationToken)
                .ConfigureAwait(false);
        }

    }

    private static async ValueTask TownProjectPeersAsync(
        ICommandProjections projections, IPartyTownProjectionDelivery partyTown,
        List<TownAreaAdmission> admissions, List<TownReturnDelivery> deliveries,
        TownArrivalKind kind, CancellationToken cancellationToken)
    {
        var returning = admissions.Select(value => value.Entry.Session.CharacterId).ToHashSet();
        // A21 binds a party roster slot only when its UID changes. Publish every returning
        // character before a leader can introduce its party to an observer.
        foreach (var delivery in deliveries)
        {
            var admission = delivery.Admission;
            if (admission.Change.Kind == TownAreaMembershipChangeKind.Unchanged)
                continue;
            var own = delivery.Area.Members.Single(member => member.Session == admission.Entry.Session);
            if (!own.SharesTownPresence)
                continue;
            var observers = delivery.Peers.Select(peer => peer.Session)
                .Where(session => !returning.Contains(session.CharacterId)).ToArray();
            if (observers.Length == 0)
                continue;

            var newcomer = admission.Entry.Runtime.Display.At(own.Position);
            // A return can carry a character snapshot captured before dungeon exit.
            if (newcomer.Public.Identity is { } identity)
            {
                newcomer = newcomer with
                {
                    Public = newcomer.Public with
                    {
                        Identity = identity with { UserState = TownReturnProjection.StandingInTown },
                    },
                };
            }
            // Returning owners already received their full town entry. A reconcile keeps them in
            // the roster sent to observers, because AREA_USERS replaces the entire roster.
            var state = new TownPresenceSynchronizationState(
                own.Position.TownId, own.Position.AreaId, newcomer,
                kind == TownArrivalKind.Reconcile
                    ? delivery.Peers.Select(peer => peer.Participant).ToArray() : []);
            await TownPublishArrivalCoreAsync(projections, partyTown, state, observers, kind, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var delivery in deliveries)
        {
            var admission = delivery.Admission;
            if (delivery.Peers.Any(peer => !returning.Contains(peer.Session.CharacterId)))
                await partyTown.RefreshObservedPartiesAsync([admission.Entry.Session], cancellationToken)
                    .ConfigureAwait(false);
            if (admission.Change.Kind != TownAreaMembershipChangeKind.Unchanged)
                await partyTown.RefreshMovedPartyAsync(admission.Entry.Session, admission.PreviousScope, cancellationToken)
                    .ConfigureAwait(false);
        }
    }

    internal static async ValueTask TownPublishArrivalCoreAsync(
        ICommandProjections projections, IPartyTownProjectionDelivery partyTown,
        TownPresenceSynchronizationState state, IReadOnlyList<SelectedSessionIdentity> peerSessions,
        TownArrivalKind kind, CancellationToken cancellationToken)
    {
        var publication = await PartyExactNotificationDelivery.PublishWithRetryAsync(
            projections, peerSessions, new TownParticipantPublished(state) { Kind = kind },
            cancellationToken).ConfigureAwait(false);
        // Only a roster reconcile repairs observers' directories. A crossing or a dungeon return
        // leaves them as they are; RefreshMovedPartyAsync publishes the party whose leader moved.
        if (kind == TownArrivalKind.Reconcile && !publication.Registered.IsEmpty)
            await partyTown.RefreshObservedPartiesAsync(publication.Registered, cancellationToken)
                .ConfigureAwait(false);
    }

    internal static async ValueTask TownPublishCurrentRosterCoreAsync(ISelectedSessionDomainService sessions, ITownAreaDomainService townAreas, ICommandProjections projections, ISelectedCharacterCurrentViewDomainService currentViews, 
        TownAreaKey key,
        CancellationToken cancellationToken)
    {
        var snapshot = townAreas.Find(key);
        if (snapshot is null)
            return;

        // Every viewer sharing town presence sees the same occupants; only who leads the list differs.
        // Each occupant's exact session and area state is resolved once for this redraw. Resolved per
        // viewer, the session lookups grew with the square of the area's population on every departure.
        var sharing = snapshot.Members.Where(candidate => candidate.SharesTownPresence).ToArray();
        var present = new (SelectedSessionIdentity? Exact, AreaUserPresence? User)[sharing.Length];
        for (var index = 0; index < sharing.Length; index++)
        {
            var occupant = sharing[index];
            var exact = TownArrivalProjection.TownExactSession(sessions, occupant);
            var areaState = exact is null ? null
                : await currentViews.TryReadAreaStateAsync(exact, cancellationToken).ConfigureAwait(false);
            present[index] = (exact, exact is not null && areaState is { } state
                ? new AreaUserPresence(exact.WireUserId, occupant.Position.X, occupant.Position.Y,
                    occupant.Position.Direction, state)
                : null);
        }

        for (var own = 0; own < sharing.Length; own++)
        {
            if (present[own].Exact is not { } recipient)
                continue;
            var users = new List<AreaUserPresence>(sharing.Length);
            if (present[own].User is { } self)
                users.Add(self);
            for (var index = 0; index < sharing.Length; index++)
            {
                if (index != own && present[index].User is { } user)
                    users.Add(user);
            }

            await projections.ProjectAsync(
                new NotificationAudience.TheseSessions([recipient]),
                new TownAreaRosterReconciled(key.TownId, key.AreaId, users),
                cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async ValueTask<IReadOnlyList<(SelectedSessionIdentity Session, TownParticipantEntryState Participant)>>
        TownVisibleParticipantsAsync(ISelectedSessionDomainService sessions, ISelectedCharacterCurrentViewDomainService currentViews, TownAreaSnapshot area, SelectedSessionIdentity viewer,
            CancellationToken cancellationToken)
    {
        var result = new List<(SelectedSessionIdentity, TownParticipantEntryState)>();
        foreach (var member in area.VisibleTo(viewer.CharacterId)
                     .Where(member => member.CharacterId != viewer.CharacterId))
        {
            var candidate = await TownArrivalProjection.TownTryCreateParticipantAsync(sessions, currentViews, member, cancellationToken)
                .ConfigureAwait(false);
            if (candidate.Session is not null && candidate.Participant is not null)
                result.Add((candidate.Session, candidate.Participant));
        }
        return result;
    }

    internal static async ValueTask<(SelectedSessionIdentity? Session, TownParticipantEntryState? Participant)>
        TownTryCreateParticipantAsync(ISelectedSessionDomainService sessions, ISelectedCharacterCurrentViewDomainService currentViews, TownAreaMember member, CancellationToken cancellationToken)
    {
        var session = TownArrivalProjection.TownExactSession(sessions, member);
        var participant = session is null ? null
            : await currentViews.TryReadParticipantAsync(session, cancellationToken).ConfigureAwait(false);
        if (session is null || participant is null)
        {
            return (null, null);
        }
        return (session, participant.At(member.Position));
    }

    internal static SelectedSessionIdentity? TownExactSession(ISelectedSessionDomainService sessions, TownAreaMember member)
    {
        return sessions.TryGetInWorld(member.CharacterId, out var session) && member.Session == session ? session : null;
    }

    internal static PartyDirectoryScope TownScope(TownAreaKey key) =>
        new(key.ChannelId, key.TownId, key.AreaId, key.Instance);
}
