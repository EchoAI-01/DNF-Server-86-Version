using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.Party;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.AntonRaid;

internal sealed class AntonRaidSquadProjection(PartyClientIdRegistry numbers,
    ICommandProjections projections, IPartyProjectionStateDomainService projectionState,
    IPartyService parties, IOutboundOrdering ordering, ISelectedSessionDomainService sessions, ITownAreaDomainService towns,
    AntonRaidObserverRosters observers, TimeProvider clock, ILogger<AntonRaidSquadProjection> logger)
{
    internal PartyNotificationPlan Project(PartyNotificationPlan plan) => numbers.Project(plan);

    internal async ValueTask DeliverAsync(IReadOnlyList<PartyNotificationPlan> changes, CancellationToken ct)
    {
        // On a direct move the source can have a higher squad number.
        // Withdraw the old membership before publishing the destination.
        foreach (var change in changes.OrderBy(plan => plan.ClearAudience.IsDefaultOrEmpty))
        {
            var projected = Project(change);
            await PartyNotificationStages.DeliverPartyNotificationsAsync(projections, projectionState, parties, ordering,
                projected, PartyNotificationRecipientCapture.Capture(projected, sessions, towns), ct).ConfigureAwait(false);
        }
    }

    internal async ValueTask DeliverChangesAsync(IReadOnlyList<AntonRaidRecruitmentChange> changes, CancellationToken ct)
    {
        foreach (var change in changes)
        {
            var board = change.Raid;
            logger.LogInformation("Anton roster raid={Raid} team={Team} attempt={Attempt} revision={Revision} stage={Stage} phase={Phase} leader={Leader} members={Members} reserved={Reserved} canceled={Canceled} partyChanges={Changes} recipients={Recipients}",
                change.Number, board?.TeamId, board?.AttemptId, board?.Revision, board?.Stage, board?.Phase,
                board?.LeaderCharacterId, board?.Members.Count, board?.Members.Count(member => member.RejoinUntil.HasValue),
                change.PreparationCanceled, change.Squads.Count, change.Audience.Count);
            await observers.WithdrawJoiningAsync(change, projections, ct).ConfigureAwait(false);
            await DeliverAsync(change.Squads, ct).ConfigureAwait(false);
            await AntonRaidRecruitmentProjection.DeliverAsync(projections, change, ct).ConfigureAwait(false);
            await observers.RefreshAsync(change, projections, ct).ConfigureAwait(false);
            if ((change.Squads.Count > 0 || change.PresenceChanged is not null)
                && board is { Stage: AntonRaidStage.Attacking }
                && change.Battle is { } battle && battle.Instance == board.AttemptId && battle.Phase == board.Phase)
            {
                var online = board.Members.Where(m => m.RejoinUntil is null && m.Session != change.PresenceChanged
                        && sessions.IsInWorld(m.Session))
                    .Select(m => m.Session).ToArray();
                await AntonRaidRuntimeProjection.SendAsync(projections, online,
                    [AntonRaidCombatFrames.Status(battle.WithLineup(board.Members))], ct).ConfigureAwait(false);
            }
            if (change.PreparationCanceled && change.Raid is { } restored)
            {
                var recipients = restored.Members.Where(member => member.RejoinUntil is null && sessions.IsInWorld(member.Session))
                    .Select(member => member.Session).ToArray();
                await AntonRaidRuntimeProjection.SendAsync(projections, recipients,
                    AntonRaidRuntimeNotice.Board(change, clock.GetUtcNow()), ct).ConfigureAwait(false);
            }
        }
    }
}

internal sealed record AntonRaidRuntimeChanged(IReadOnlyList<IGameServerMessage> Messages)
    : INotification<AntonRaidRuntimeChanged>;

internal sealed class AntonRaidRuntimeChangedHandler : INotificationHandler<AntonRaidRuntimeChanged>
{
    public ValueTask<IReadOnlyList<IServerNetworkMessage>> ComposeAsync(
        NotificationRecipient recipient, AntonRaidRuntimeChanged notice, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<IServerNetworkMessage>>(notice.Messages);
}

internal static class AntonRaidRuntimeProjection
{
    internal static async ValueTask SendAsync(ICommandProjections projections, IReadOnlyList<SelectedSessionIdentity> audience,
        IReadOnlyList<IGameServerMessage> messages, CancellationToken ct)
    {
        if (audience.Count != 0 && messages.Count != 0)
            await projections.ProjectAsync(new NotificationAudience.TheseSessions(audience),
                new AntonRaidRuntimeChanged(messages), ct).ConfigureAwait(false);
    }
}
