using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.Party;

namespace Dfo.Server.Protocol.Game.AntonRaid;

// A21's character menu reads the target's party from NOTI 0009. Leased squads
// are absent from the public directory. Only unassigned raid members need this view.
internal sealed class AntonRaidObserverRosters(IPartyService parties, ISelectedSessionDomainService sessions)
{
    // Projection history only, so we can withdraw obsolete wire IDs on a move,
    // leadership change or departure. Membership always comes from the live party.
    private readonly Dictionary<uint, Published> published = [];
    private sealed record Published(HashSet<SelectedSessionIdentity> Viewers, ushort[] Ids);

    internal async ValueTask WithdrawJoiningAsync(AntonRaidRecruitmentChange change, ICommandProjections projections, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidObserverRosters) + "." + nameof(WithdrawJoiningAsync));
        if (change.Raid is not { } raid || !published.TryGetValue(change.Number, out var previous))
            return;

        // A standby preview must never clear an old party after the new peer list.
        foreach (var member in raid.Members)
        {
            var viewer = member.Session;
            if (member.Squad == 0 || member.RejoinUntil is not null || !previous.Viewers.Contains(viewer)
                || !sessions.IsInWorld(viewer) || PartyOf(viewer) is not { IsLeased: true } own)
                continue;
            var clears = previous.Ids.Where(id => id != own.PartyId).Select(PartyRosterMessage.Clear).ToArray();
            await AntonRaidRuntimeProjection.SendAsync(projections, [viewer], clears, ct).ConfigureAwait(false);
            previous.Viewers.Remove(viewer);
        }
    }

    internal async ValueTask RefreshAsync(AntonRaidRecruitmentChange change, ICommandProjections projections, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidObserverRosters) + "." + nameof(RefreshAsync));
        var raid = change.Raid;
        var viewers = raid is { Stage: AntonRaidStage.Attacking or AntonRaidStage.Break or AntonRaidStage.Settling }
            ? raid.Members.Where(m => m.Squad == 0 && m.RejoinUntil is null && sessions.IsInWorld(m.Session))
                .Select(m => m.Session).ToHashSet()
            : [];
        var snapshots = viewers.Count == 0 ? [] : raid!.Members
            .Where(m => m.Squad != 0 && m.RejoinUntil is null && sessions.IsInWorld(m.Session))
            .DistinctBy(m => m.Squad)
            .Select(m => PartyOf(m.Session))
            .Where(p => p.IsLeased && p.Members.All(peer => raid.Members.Any(m =>
                m.RejoinUntil is null && m.Session.CharacterId == peer.CharacterId && m.Session.WireUserId == peer.WireUserId)))
            .ToArray();
        var ids = snapshots.Select(p => p.PartyId).ToArray();
        if (published.TryGetValue(change.Number, out var previous))
        {
            foreach (var viewer in previous.Viewers.Where(sessions.IsInWorld))
            {
                var stillWatching = viewers.Contains(viewer);
                // A former observer may already have received a full member refresh.
                var own = stillWatching ? (ushort)0 : PartyOf(viewer).PartyId;
                var clears = previous.Ids.Where(id => id != own && (!stillWatching || !ids.Contains(id)))
                    .Select(PartyRosterMessage.Clear).ToArray();
                await AntonRaidRuntimeProjection.SendAsync(projections, [viewer], clears, ct).ConfigureAwait(false);
            }
        }
        if (ids.Length == 0)
        {
            published.Remove(change.Number);
            return;
        }
        await AntonRaidRuntimeProjection.SendAsync(projections, viewers.ToArray(),
            snapshots.Select(PartyRosterMessage.Refresh).ToArray(), ct).ConfigureAwait(false);
        published[change.Number] = new(viewers, ids);
    }

    private PartySnapshot PartyOf(SelectedSessionIdentity session) =>
        parties.FindParty(new(session.AccountId, session.CharacterId, session.WireUserId, null));
}
