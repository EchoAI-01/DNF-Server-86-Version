using System.Buffers.Binary;
using Dfo.Server.Data.Guilds;
using Dfo.Server.Abstractions.Characters;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Parties;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Protocol.Game.TownProjection;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Protocol.Game.DungeonEntry;
using Dfo.Server.Protocol.Game.Dungeons;
using Microsoft.Extensions.Logging;

using Dfo.Server.Protocol.Game.Party;
namespace Dfo.Server.Protocol.Game.DungeonSelection;
internal sealed partial class GameDungeonSelectionCommandHandler
{
    private async ValueTask<bool> BackToVillageAsync(CommandExecutionContext execution,
        NetworkDispatchContext context,
        BackToVillageRequest message,
        CancellationToken cancellationToken)
    {
        if (GameRequestFreshness.IsStale(message.Metadata)) return true;
        var session = sessions.FindByConnection(context.Connection.ConnectionId);
        switch (session is null ? null : DungeonLocator.Locate(session, participation, bossTowers, illusionTowers))
        {
            case DungeonPlace.InBossTower boss:
                await SelectionLeaveTowerAsync(execution, bossKind, boss.Session, boss.Run, new BackToVillageResponse(), cancellationToken).ConfigureAwait(false);
                return true;
            case DungeonPlace.InIllusionTower illusion:
                await SelectionLeaveTowerAsync(execution, illusionKind, illusion.Session, illusion.Run, new BackToVillageResponse(), cancellationToken).ConfigureAwait(false);
                return true;
            default:
                return await BackToVillageOrdinaryAsync(execution, context, message, session, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> BackToVillageOrdinaryAsync(
        CommandExecutionContext execution,
        NetworkDispatchContext context,
        BackToVillageRequest message,
        SelectedSessionIdentity? session,
        CancellationToken cancellationToken)
    {
        // Where they are standing is asked of the service that owns it. It is recorded and dropped
        // with the published session, so this conjunct admits exactly the connections the two
        // before it do.
        var result = session is null ? null
            : await currentViews.TryLoadReturnAsync(session, cancellationToken).ConfigureAwait(false);
        if (session is null || result is null
            || onlineCharacters.PositionOf(session) is not { } position)
        {
            logger.LogWarning(
                "Back to village {ConnectionId}: no published session, ignoring",
                context.Connection.ConnectionId);
            return false;
        }

        // The leader's fan-out consumes every attached member's one-shot selection intent. A
        // follower can still have its own button request queued behind that push; acknowledging it
        // is required, but replaying a self-only town projection would erase the party roster that
        // the leader has just restored.
        if (!entryIntents.ClearExact(session))
        {
            await outbox.RegisterExplicitAsync(
                context.Connection.ConnectionId,
                new GameExplicitMessageDelivery([new BackToVillageResponse()], []),
                cancellationToken).ConfigureAwait(false);
            return false;
        }

        var returning = (await ResolveReturningMembersAsync(session, result, position, cancellationToken)
                .ConfigureAwait(false))
            .Where(value => sessions.IsInWorld(value.Session))
            .ToArray();
        var requester = returning.SingleOrDefault(value => value.Session == session);
        if (requester is null)
            return false;

        List<TownAreaEntry> areaEntries = [];
        var endedRuns = 0;
        returning = returning
            .Where(value => sessions.IsInWorld(value.Session))
            .ToArray();
        requester = returning.SingleOrDefault(value => value.Session == session);
        if (requester is null)
            return false;

        var currentRun = dungeonRuns.Find(session.CharacterId);
        // The frozen audience is read before the step, where the departure's sessions have always come from.
        var frozen = currentRun is null ? [] : departureSink.Find(currentRun.RunId);
        IReadOnlyList<CharacterId> ended = currentRun is null ? [] : await workUnits.WriteAsync(execution, new("return-to-selection",
                returning.Select(member => new SelectedSessionRecipient(member.Session,
                    member.Session == session ? context.Connection : null,
                    member.Session == session ? message.Metadata : null)).ToArray()),
                (_, token) => exits.ReturnToSelectionAsync(session, currentRun, token), cancellationToken).ConfigureAwait(false);
        if (ended.Count > 0)
            await dungeonDepartures.DepartAsync(new(currentRun!.RunId, DungeonDepartureReason.ReturnToSelection, currentRun,
                    ended.Select(character => new DungeonDepartingMember(character,
                        frozen.FirstOrDefault(member => member.CharacterId == character), true)).ToArray()),
                cancellationToken).ConfigureAwait(false);
        foreach (var member in returning)
        {
            if (ended.Contains(member.Session.CharacterId))
                endedRuns++;

            areaEntries.Add(new TownAreaEntry(
                member.Session,
                member.Runtime,
                member.Position));
        }

        logger.LogInformation(
            "Back to village {ConnectionId} user={WireUserId}: {TownId}:{AreaId} pos=({X},{Y}) "
                + "members={MemberCount} runsEnded={RunsEnded}",
            context.Connection.ConnectionId,
            session.WireUserId,
            position.TownId,
            position.AreaId,
            position.X,
            position.Y,
            returning.Length,
            endedRuns);

        await outbox.RegisterExplicitAsync(
            context.Connection.ConnectionId,
            new GameExplicitMessageDelivery([new BackToVillageResponse()], []),
            cancellationToken).ConfigureAwait(false);
        await ReturnTownAsync(areaEntries, cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    private async ValueTask<IReadOnlyList<ReturningMember>> ResolveReturningMembersAsync(
        SelectedSessionIdentity requester,
        TownReturnView requesterRuntime,
        CharacterPositionState requesterPosition,
        CancellationToken cancellationToken)
    {
        var returning = new List<ReturningMember>
        {
            new(requester, requesterRuntime, requesterPosition),
        };
        var requesterCharacter = new PartyCharacterSnapshot(
            requester.AccountId, requester.CharacterId, requester.WireUserId, null);
        var party = parties.FindParty(requesterCharacter);
        if (entryIntents is null
            || party.IsVirtual
            || party.LeaderWireUserId != requester.WireUserId)
        {
            return returning;
        }

        foreach (var member in party.Members.OrderBy(value => value.Slot))
        {
            var current = sessions.TryGetInWorld(member.CharacterId, out var inWorld) ? inWorld : null;
            var runtime = current is null ? null
                : await currentViews.TryLoadReturnAsync(current, cancellationToken).ConfigureAwait(false);
            if (current is null
                || current == requester
                || current.AccountId != member.Character.AccountId
                || current.WireUserId != member.WireUserId
                || runtime is null
                || onlineCharacters.PositionOf(current) is not { } position
                || !entryIntents.ClearExact(current))
            {
                continue;
            }

            returning.Add(new ReturningMember(current, runtime, position));
        }

        return returning;
    }

    private sealed record ReturningMember(
        SelectedSessionIdentity Session,
        TownReturnView Runtime,
        CharacterPositionState Position);
    private async ValueTask<bool> EnterSelectDungeonAsync(CommandExecutionContext execution,
        NetworkDispatchContext context,
        EnterSelectDungeonRequest message,
        CancellationToken cancellationToken)
    {
        if (GameRequestFreshness.IsStale(message.Metadata)) return true;
        var session = sessions.FindByConnection(context.Connection.ConnectionId);
        // The one hand-over between channels: a released Boss tower run leaves the leader in town,
        // so the same request opens the ordinary selection without locating it again. A run the
        // tower kept ends the request with its owner.
        var raidChannel = session is not null
            && await antonRaid.IsRaidChannelAsync(session, cancellationToken).ConfigureAwait(false);
        if (!raidChannel && session is not null
            && DungeonLocator.Locate(session, participation, bossTowers, illusionTowers) is DungeonPlace.InBossTower boss
            && !await SelectionPrepareBossAsync(execution, boss, message.Selection, cancellationToken).ConfigureAwait(false))
            return true;
        return await EnterOrdinarySelectionAsync(execution, context, message, session, raidChannel, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> EnterOrdinarySelectionAsync(
        CommandExecutionContext execution,
        NetworkDispatchContext context,
        EnterSelectDungeonRequest message,
        SelectedSessionIdentity? session, bool raidChannel,
        CancellationToken cancellationToken)
    {
        var result = session is null ? null
            : await currentViews.TryLoadDungeonAsync(session, includeSupport: false, cancellationToken).ConfigureAwait(false);
        if (session is null || result is null)
        {
            // Reached before a character is published. Nothing can be answered from an unpublished
            // session, and inventing a spawn would put the client somewhere the server does not
            // believe it is.
            logger.LogWarning(
                "Enter select dungeon {ConnectionId}: no published session, ignoring selection {Selection}",
                context.Connection.ConnectionId,
                message.Selection);
            return false;
        }

        var standing = result.Character.Position;
        var requesterCharacter = new PartyCharacterSnapshot(
            session.AccountId, session.CharacterId, session.WireUserId, null);
        var roster = parties.FindParty(requesterCharacter);
        if (roster.LeaderWireUserId != session.WireUserId)
        {
            logger.LogWarning(
                "Enter select dungeon {ConnectionId}: non-leader ignored",
                context.Connection.ConnectionId);
            return false;
        }
        var attached = await ResolveSelectionMembersAsync(
            session, result, roster, cancellationToken).ConfigureAwait(false);
        if (attached.Count != roster.Members.Length)
            return false;
        if (attached.Any(x => !sessions.IsInWorld(x.Session)))
            return false;
        var raidIntent = raidChannel ? antonRaid.Selection(session, message.Selection) : null;
        if (raidChannel && raidIntent is null)
            return false;
        var intent = raidIntent ?? (message.Selection == 0
            ? DungeonEntryIntent.Interactive
            : entryIntents!.Find(session) is { Kind: DungeonEntryIntentKind.OrdinaryRechallenge } retry
                && retry.MatchesRechallengeDungeon(message.Selection)
                ? retry
                : entryIntents.Find(session) is { Kind: DungeonEntryIntentKind.LinkedContinuation } linked
                    && linked.MatchesLinkedContinuation(message.Selection)
                    && attached.All(member => entryIntents.Find(member.Session) is { } peer
                        && peer.MatchesLinkedContinuation(message.Selection)
                        && peer.LinkedSourceDungeonId == linked.LinkedSourceDungeonId
                        && peer.LinkedDifficulty == linked.LinkedDifficulty)
                    ? linked
                    : DungeonEntryIntent.Directed(message.Selection));
        var selecting = attached.Select(member => member.Session).ToArray();
        // A new opening always drops previous guild gate proofs, including directed retries.
        intent = intent with { GuildSelection = null };
        if (selecting.Any(member => onlineCharacters.PositionOf(member) is
            { TownId: GuildHallTown.TownId, AreaId: GuildHallTown.DungeonGateAreaId }))
        {
            var selection = await workUnits.ReadOnlyAsync(execution, new("guild-dungeon-selection-origins", []),
                token => halls.CaptureGatesAsync(selecting, token), cancellationToken).ConfigureAwait(false);
            if (selection.Origins.Count > 0)
                intent = intent with { GuildSelection = selection };
        }
        var wireUserIds = attached
            .Select(value => value.Session.WireUserId)
            .ToImmutableArray();
        foreach (var member in attached)
        {
            // A repeat request while the same session is already selecting has no town standing.
            var origin = onlineCharacters.StandingOf(member.Session)?.Area
                ?? entryIntents.Find(member.Session)?.SelectionOrigin;
            entryIntents.Record(member.Session, intent with { SelectionOrigin = origin });
        }
        await TownDepartureProjection.TownProjectDeparturesAsync(sessions, townAreas, projections, projectionState, currentViews, parties,
            transit.LeaveTown(selecting, TownAreaDepartureReason.DungeonSelection),
            cancellationToken).ConfigureAwait(false);
        logger.LogInformation(
            "Enter select dungeon {ConnectionId} user={WireUserId}: selection={Selection} intent={Intent} "
                + "town={TownId} area={AreaId}->0xFF pos=({X},{Y})",
            context.Connection.ConnectionId,
            session.WireUserId,
            message.Selection,
            intent,
            standing.TownId,
            standing.AreaId,
            standing.X,
            standing.Y);

        // Addressed to the connection the request arrived on. The session records the connection
        // it was published against, and while the two are the same today, a reply belongs to the
        // asker by construction. Both are logged so a divergence shows up as data rather than as
        // silence.
        if (session.ConnectionId != context.Connection.ConnectionId)
        {
            logger.LogWarning(
                "Enter select dungeon {ConnectionId}: session is bound to {SessionConnectionId}",
                context.Connection.ConnectionId,
                session.ConnectionId);
        }

        // A21 defers NOTI 0x001B for tutorial entry. USER_AREA belongs to the return to town.
        const SelectedSessionRefreshTopic antonTopic = SelectedSessionRefreshTopic.AntonConquest;
        var deliveries = new List<(
            SelectedSessionIdentity Session,
            IReadOnlyList<IGameServerMessage> Messages,
            DateTimeOffset? AntonPeriod)>();
        foreach (var member in attached)
        {
            var refreshed = await currentState.RefreshDungeonAsync(member.Runtime, cancellationToken)
                .ConfigureAwait(false);
            var equipment = refreshed.Equipment;
            var deferSelection = visits.DefersSelectionState(refreshed.Character.Progression.Level, refreshed.Character.TutorialCompleted);
            List<IGameServerMessage> notifications =
            [
                new ExtendedUserStateMessage(
                    refreshed.Character,
                    refreshed.Public,
                    refreshed.Skills,
                    equipment,
                    refreshed.PreparedAt),
            ];
            // Populate the activity cache before USER_STATE and the permission list rebuild selection.
            if (!deferSelection)
                notifications.AddRange(Dfo.Server.Protocol.Game.DarkElfRuins.RuinsProjection.Selection(
                    await ruins.SelectionAsync(member.Session.CharacterId, cancellationToken).ConfigureAwait(false)));
            notifications.AddRange([
                new EnterSelectDungeonAcknowledgement(),
                new UserStateNotification(member.Session.WireUserId, 0x01),
                new UdpHostNotification(roster.LeaderMember.Slot),
            ]);
            notifications.AddRange(await HousingCurrentProjection.ReadAsync(housing, member.Session, cancellationToken).ConfigureAwait(false));
            DateTimeOffset? antonPeriod = null;
            if (!deferSelection)
            {
                notifications.Add(new DungeonPermissionStateMessage(refreshed.Dungeons));
                if (await antonConquest.IsSelectingAsync(member.Session, cancellationToken).ConfigureAwait(false))
                {
                    // Normal and awakening share a gate. Populate both caches before NOTI 0x001B draws the map.
                    antonPeriod = refresh.CurrentPeriod(antonTopic);
                    var states = await antonConquest.ReadAllSyncStatesAsync(member.Session.CharacterId,
                        clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                    notifications.AddRange(UsageQuotaViewChangedHandler.ProjectAntonConquest(states));
                }
                if (intent.GuildSelection?.Origins.ContainsKey(member.Session) == true)
                {
                    notifications.Add(new Dfo.Server.Protocol.Game.GuildDungeon.GuildDungeonInfoMessage(
                        await guildDungeons.ReadAsync(member.Session.CharacterId, cancellationToken).ConfigureAwait(false)));
                    if (await guildDungeons.ReadRepeatBonusAsync(member.Session.CharacterId, cancellationToken).ConfigureAwait(false) is { } repeatBonus)
                        notifications.Add(new Dfo.Server.Protocol.Game.GuildDungeon.GuildDungeonRepeatBonusInfoMessage(repeatBonus));
                }
                var tower = despair is null ? null
                    : await despair.ReadStatusAsync(member.Session.CharacterId, cancellationToken).ConfigureAwait(false);
                if (tower is not null)
                    notifications.AddRange(tower.DungeonIds.Select(id =>
                        new DungeonRemainingEntriesMessage(id, tower.FreeEntriesRemaining)));
                if (await sao.ReadStatusAsync(cancellationToken).ConfigureAwait(false) is { } saoProgress)
                    notifications.Add(new SaoCurrentFloorNotification(saoProgress));
                notifications.Add(new EnterSelectDungeonNotification(
                    wireUserIds, checked((ushort)(tower?.NextFloor ?? 1)), roster.HellInterest, roster.AncientGateInterest));
                if (roster.HellInterest != 0)
                    notifications.Add(new HellPartyInterestNotification(roster.HellInterest));
            }
            deliveries.Add((member.Session, notifications, antonPeriod));
        }

        if (!sessions.IsInWorld(session))
            return false;
        deliveries = deliveries
            .Where(value => sessions.IsInWorld(value.Session))
            .ToList();
        var direct = deliveries.SingleOrDefault(value => value.Session == session);
        if (direct == default)
            return false;

        // Logged here rather than left to the dispatch layer. The first live run produced this
        // handler's own log line and no frames at all, with nothing reported anywhere -- the
        // dispatch-layer catch is known not to fire, so an exception raised past this point has no
        // reporting path unless the handler provides one.
        try
        {
            await outbox.RegisterExplicitAsync(
                context.Connection.ConnectionId,
                new GameExplicitMessageDelivery(
                    direct.Messages,
                    [.. deliveries
                        .Where(value => value.Session != session)
                        .Select(value => new GameExplicitMessageTarget(
                            value.Session.ConnectionId,
                            value.Messages))]),
                cancellationToken).ConfigureAwait(false);
            foreach (var member in deliveries)
            {
                if (member.AntonPeriod is { } period)
                    refresh.MarkRegistered(antonTopic, period, member.Session, new PeriodRefreshState(period));
                await SelectionQuotaAsync(member.Session, cancellationToken).ConfigureAwait(false);
            }
            logger.LogInformation(
                "Enter select dungeon {ConnectionId}: {Count} notifications handed to the sender",
                context.Connection.ConnectionId,
                deliveries.Sum(value => value.Messages.Count));
        }
        catch (Exception)
        {
            logger.LogDebug(
                "Enter select dungeon {ConnectionId}: sending the notification burst failed",
                context.Connection.ConnectionId);
            throw;
        }
        return true;
    }

    private async ValueTask<IReadOnlyList<(
        SelectedSessionIdentity Session,
        DungeonEntryView Runtime)>> ResolveSelectionMembersAsync(
        SelectedSessionIdentity requester,
        DungeonEntryView requesterRuntime,
        PartySnapshot roster,
        CancellationToken cancellationToken)
    {
        var members = new List<(SelectedSessionIdentity, DungeonEntryView)>();
        foreach (var member in roster.Members.OrderBy(value => value.Slot))
        {
            var current = sessions.TryGetInWorld(member.CharacterId, out var inWorld) ? inWorld : null;
            // The requester's view was read by this command already; nothing has written since.
            var runtime = current is null ? null
                : current == requester ? requesterRuntime
                : await currentViews.TryLoadDungeonAsync(current, includeSupport: false, cancellationToken).ConfigureAwait(false);
            if (current is null
                || current.AccountId != member.Character.AccountId
                || current.WireUserId != member.WireUserId
                || runtime is null)
            {
                return [];
            }
            members.Add((current, runtime));
        }

        return members.Any(value => value.Item1 == requester)
            ? members
            : [];
    }
}
