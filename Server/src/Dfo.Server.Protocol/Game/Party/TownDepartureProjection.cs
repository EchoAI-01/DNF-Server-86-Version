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

internal static class TownDepartureProjection
{
    /// <summary>Projects committed departures to the areas they left and to their parties.</summary>
    internal static async ValueTask<IReadOnlyList<TownAreaMembershipChange>> TownProjectDeparturesAsync(ISelectedSessionDomainService sessions, ITownAreaDomainService townAreas, ICommandProjections projections, IPartyProjectionStateDomainService projectionState, ISelectedCharacterCurrentViewDomainService currentViews, IPartyService parties, 
        IReadOnlyList<TownDepartureResult> departed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(departed);
        if (departed.Count == 0)
            return [];

        foreach (var departure in departed)
            if (departure.Change.ClosedExpertStore is { } closure)
                await ExpertStoreProjection.ClosedAsync(sessions, townAreas, projections, closure, includeOwner: true, cancellationToken).ConfigureAwait(false);

        // Read the live audience after the whole batch has left: an earlier snapshot can still
        // hold a teammate who is entering selection in the same batch.
        HashSet<TownAreaKey>? redrawn = null;
        foreach (var departure in departed)
        {
            var previous = departure.Previous;
            if (!previous.SharesTownPresence) continue;
            if (departure.Change.DepartureReason == TownAreaDepartureReason.DungeonSelection)
            {
                // A21 removes a known remote actor whose town/area differs from its own (NOTI-0x0017).
                // FF:FF goes only to observers; the character keeps its real return position.
                var position = previous.Position;
                var away = new EntrySpawnState(byte.MaxValue, byte.MaxValue, position.X, position.Y,
                    position.Direction, AreaState: 0, IsTransient: false);
                await TownMovementProjection.PublishPeerTransferAsync(sessions, townAreas, projections, previous,
                    new UserAreaNotification(previous.Session.WireUserId, away, away.AreaId), cancellationToken)
                    .ConfigureAwait(false);
            }
            else if ((redrawn ??= []).Add(previous.Area))
            {
                await TownArrivalProjection.TownPublishCurrentRosterCoreAsync(sessions, townAreas, projections,
                    currentViews, previous.Area, cancellationToken).ConfigureAwait(false);
            }
        }
        foreach (var departure in departed)
        {
            var previous = departure.Previous;
            await PartyTownProjection.PartyTownRefreshMovedPartyAsync(sessions, townAreas, projections, projectionState, parties,
                previous.Session, previous.SharesTownPresence ? TownArrivalProjection.TownScope(previous.Area) : null,
                cancellationToken).ConfigureAwait(false);
        }
        return departed.Select(departure => departure.Change).ToArray();
    }
}
