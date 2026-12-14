using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.World;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Protocol.Game.AntonConquest;
using Dfo.Server.Protocol.Game.DungeonClear;
using Dfo.Server.Protocol.Game.Dungeons;
using Microsoft.Extensions.Logging;
namespace Dfo.Server.Protocol.Game.CardReward;
internal sealed partial class GameCardCommandHandler(
    ISelectedSessionDomainService selectedSessions, ISelectedCharacterCurrentViewDomainService currentViews,
    IDungeonRunCardDomainService runs, IDungeonRunTimerDomainService returns, ICardFlipDomainService flips, ICommandWorkUnits units, IGameCommandOutbox outbox,
    IDungeonCardPresentationControl cardPresentation, DungeonRunDeliveryRegistry deliveries,
    IPartyService parties, IAntonConquestDomainService antonConquest, TimeProvider clock, ILogger<GameCardCommandHandler> logger)
    : ICommandHandler<GameScoreScrollStateCommand, bool>, ICommandHandler<GameCardSelectRightStateCommand, bool>,
      ICommandHandler<GameSelectCardCommand, bool>, ICommandHandler<DungeonCardLayoutCommand, bool>,
      ICommandHandler<DungeonCardAutoFlipCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution, GameScoreScrollStateCommand command, CancellationToken ct)
    { await ScrollAsync(command.Dispatch, command.Input, ct).ConfigureAwait(false); return true; }
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution, GameCardSelectRightStateCommand command, CancellationToken ct)
    { await RightAsync(command.Dispatch, command.Input, ct).ConfigureAwait(false); return true; }
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution, GameSelectCardCommand command, CancellationToken ct)
    { await SelectAsync(execution, command.Dispatch, command.Input, ct).ConfigureAwait(false); return true; }
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution, DungeonCardLayoutCommand command, CancellationToken ct)
    {
        if (command.PendingCancellation.IsCancellationRequested) return true;
        try { await OpenLayoutAsync(command.Session, command.RunId, command.PendingCancellation).ConfigureAwait(false); }
        catch (OperationCanceledException) when (command.PendingCancellation.IsCancellationRequested) { }
        return true;
    }
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution, DungeonCardAutoFlipCommand command, CancellationToken ct)
    {
        if (command.PendingCancellation.IsCancellationRequested) return true;
        try
        {
            if (!IsCurrent(command.Session, command.RunId, out var run) || !run.CardLayoutOpen
                || run.ClearRewardCards is not { } fixedCards || fixedCards.IsClaimed(ClearRewardCardKind.Free, 0)) return true;
            // The executor cannot advance another reservation between attempts in this job.
            var result = await AwardAsync(execution, command.Session.AccountId, command.Session.CharacterId,
                ClearRewardCardKind.Free, 0, command.RunId, command.PendingCancellation).ConfigureAwait(false);
            if (result.Status == SelectCardStatus.Flipped && result.Change is not null)
                await ProjectAsync(execution, command.Session, ClearRewardCardKind.Free, result, clock.GetUtcNow(), command.PendingCancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (command.PendingCancellation.IsCancellationRequested) { }
        return true;
    }
    private ISelectedSessionDomainService Sessions => selectedSessions;
    private IDungeonRunCardDomainService Runs => runs;
    private bool Admitted(SelectedSessionIdentity session, DungeonRunId runId) =>
        DungeonPartyRecipients.FindCurrent(parties, selectedSessions, runs, deliveries, session, runId).Contains(session);
    private bool IsCurrent(SelectedSessionIdentity session, DungeonRunId runId, out DungeonRunState run)
    {
        var current = runs.Find(session.CharacterId);
        if (selectedSessions.IsInWorld(session) && current is not null && current.RunId == runId) { run = current; return true; }
        run = null!; return false;
    }
    internal async ValueTask OpenLayoutAsync(SelectedSessionIdentity session, DungeonRunId runId, CancellationToken cancellationToken)
    {
        if (!this.IsCurrent(session, runId, out var run)
            || run.ClearRewardCards is null
            || !run.IsSettled)
        {
            cardPresentation.Cancel(session.CharacterId, runId);
            return;
        }

        if (runs.TryOpenCardLayout(session.CharacterId, runId) is null)
            return;
        if (!this.IsCurrent(session, runId, out _))
        {
            cardPresentation.Cancel(session.CharacterId, runId);
            return;
        }

        await outbox.RegisterExplicitAsync(
            session.ConnectionId,
            new GameExplicitMessageDelivery(
                [
                    new ScoreScrollStateResponse(),
                    new CardSelectRightStateResponse(
                        run.Participants
                            .Where(participant => runs.Find(participant.CharacterId)?.RunId == runId)
                            .Select(participant => participant.Slot)
                            .ToArray()),
                ],
                []),
            cancellationToken).ConfigureAwait(false);
        if (runs.Find(session.CharacterId) is { } afterLayout
            && afterLayout.RunId == runId
            && afterLayout.CardSelections.Count > 0)
        {
            await outbox.RegisterCmdAsync(
                session.ConnectionId,
                new SelectCardResponse(afterLayout.CardSelections)
                {
                    FacesAlreadyProjected = run.Layout.Mode is DungeonRunMode.Sao,
                },
                cancellationToken).ConfigureAwait(false);
        }

        returns.ScheduleClearReturn(session.CharacterId, runId, clock.GetUtcNow());
        cardPresentation.ScheduleAutoFlip(session, runId);
    }
    private async ValueTask SelectAsync(CommandExecutionContext execution, NetworkDispatchContext context, SelectCardRequest message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var session = selectedSessions.FindByConnection(context.Connection.ConnectionId);

        // The published session as well as the identity, because a paid flip is priced by the
        // level the character stands at and the level is one of the things a published session
        // carries. Reading it here is a read of state this handler does not own and does not
        // change; what is done with it is the command's.
        var published = session is null ? null
            : await currentViews.TryLoadAsync(session, cancellationToken).ConfigureAwait(false);
        if (session is null || published is null)
        {
            logger.LogWarning(
                "Select card {ConnectionId}: no published session, ignoring {Kind} position {Index}",
                context.Connection.ConnectionId,
                message.Kind,
                message.Index);
            return;
        }

        var run = runs.Find(session.CharacterId);
        if (run is null || !selectedSessions.IsInWorld(session))
            return;
        if (!Admitted(session, run.RunId))
            return;
        if (message.Kind == ClearRewardCardKind.Paid
            && message.SaoLower != (run.Layout.Mode is DungeonRunMode.Sao))
            return;

        var result = await AwardAsync(execution, session.AccountId, session.CharacterId, message.Kind,
            message.Kind is ClearRewardCardKind.Free ? 0 : message.Index, run.RunId, cancellationToken).ConfigureAwait(false);

        if (result.Status is not SelectCardStatus.Flipped)
        {
            logger.LogInformation(
                "Select card {ConnectionId} character={CharacterId}: {Kind} position {Index} "
                    + "handed nothing over, {Status}",
                context.Connection.ConnectionId,
                session.CharacterId.Value,
                message.Kind,
                message.Index,
                result.Status);
            return;
        }

        logger.LogInformation(
            "Select card {ConnectionId} character={CharacterId}: {Kind} wire position {Index} "
                + "confirmed, party reveal ready={RevealReady}, bag {Bag}, charged {Charged}, paid {Paid}",
            context.Connection.ConnectionId,
            session.CharacterId.Value,
            message.Kind,
            message.Index,
            result.Change?.Selections.Count > 0,
            result.Delivered is null ? "unchanged" : "told",
            result.GoldCharged,
            result.GoldPaid);

        if (message.Kind is ClearRewardCardKind.Free)
            cardPresentation.Cancel(session.CharacterId, run.RunId);

        await ProjectAsync(execution, session, message.Kind, result, published.World.PreparedAt, cancellationToken).ConfigureAwait(false);
    }
    private async ValueTask ProjectAsync(CommandExecutionContext execution, SelectedSessionIdentity session, ClearRewardCardKind kind, SelectCardResult result, DateTimeOffset at, CancellationToken ct)
    {
        var recipients = DungeonPartyRecipients.FindCurrent(parties, selectedSessions, runs, deliveries, session, result.Change!.RunId);
        var delivery = DungeonCardSelectionProjection.CreateDelivery(selectedSessions, runs, recipients, session, result, at, out _);
        if (delivery is not null) await outbox.RegisterSessionExplicitAsync(session, delivery, ct).ConfigureAwait(false);

        if (kind == ClearRewardCardKind.Free
            && result.Change.Selections.Count > 0
            && runs.Find(session.CharacterId) is { Layout.Mode: DungeonRunMode.AntonConquest { Plan.IsRewardable: true } } run
            && run.RunId == result.Change.RunId)
        {
            await ProjectAntonAwakeningRewardsAsync(execution, session, run.RunId, recipients, at, ct).ConfigureAwait(false);
        }
    }

    private async ValueTask ProjectAntonAwakeningRewardsAsync(
        CommandExecutionContext execution,
        SelectedSessionIdentity actor,
        DungeonRunId runId,
        IReadOnlyList<SelectedSessionIdentity> candidates,
        DateTimeOffset at,
        CancellationToken ct)
    {
        var current = candidates
            .Where(member => selectedSessions.IsInWorld(member) && runs.Find(member.CharacterId)?.RunId == runId)
            .ToArray();
        if (current.Length == 0)
            return;

        var granted = await units.WriteAsync(execution, new("anton-awakening-reward", []),
            (_, token) => antonConquest.GrantAwakeningRewardsAsync(runId, current, token), ct).ConfigureAwait(false);
        if (granted.Count == 0)
            return;

        var lines = granted.Select(entry => new AntonAwakeningModeRewardLine(
            entry.WireUserId,
            entry.CardType,
            entry.Flags,
            checked((uint)entry.ItemId),
            checked((uint)entry.Quantity))).ToArray();
        var rewardNoti = new AntonAwakeningModeRewardMessage(lines);
        var clearNoti = new ExerciseModeClearMessage(0);
        var byCharacter = granted.ToDictionary(entry => entry.CharacterId);

        List<IGameServerMessage> BuildFrames(SelectedSessionIdentity target)
        {
            List<IGameServerMessage> frames = [rewardNoti, clearNoti];
            if (byCharacter.TryGetValue(target.CharacterId, out var entry) && entry.Landed.Count > 0)
            {
                var projected = Project(entry.Landed);
                if (projected.CharacterItem is { } bag)
                    frames.Add(GameInventoryDelivery.Notification(bag));
                if (projected.AccountMaterial is { } material)
                    frames.Add(GameInventoryDelivery.VirtualResourceNotification(
                        [new InventoryRuntimeValueState(material.SlotIndex, material.ItemId, material.Value)], at));
            }
            return frames;
        }

        var targets = current
            .Where(member => selectedSessions.IsInWorld(member) && runs.Find(member.CharacterId)?.RunId == runId)
            .ToArray();
        if (targets.Length == 0)
            return;

        IReadOnlyList<IGameServerMessage> required = targets.Contains(actor) ? BuildFrames(actor) : [];
        var secondary = targets
            .Where(member => member != actor)
            .Select(member => new GameExplicitMessageTarget(member.ConnectionId, BuildFrames(member)))
            .ToArray();
        await outbox.RegisterSessionExplicitAsync(actor, new GameExplicitMessageDelivery(required, secondary), ct)
            .ConfigureAwait(false);
    }
    private async ValueTask ScrollAsync(NetworkDispatchContext context, ScoreScrollStateRequest message, CancellationToken cancellationToken)
    {
        var session = selectedSessions.FindByConnection(context.Connection.ConnectionId);

        if (session is not null
            && runs.Find(session.CharacterId) is { Layout.Mode.Capabilities.PresentsClearCards: true } run)
        {
            logger.LogInformation(
                "Score scroll state {ConnectionId} character={CharacterId}: "
                    + "routed through card presentation",
                context.Connection.ConnectionId,
                session.CharacterId.Value);
            await OpenLayoutAsync(
                session, run.RunId, cancellationToken).ConfigureAwait(false);
            return;
        }

        logger.LogInformation("Score scroll state {ConnectionId} character={CharacterId}: acknowledged",
            context.Connection.ConnectionId, session?.CharacterId.Value);
        IReadOnlyList<IGameServerMessage> frames = [new ScoreScrollStateResponse()];
        await outbox.RegisterExplicitAsync(
            context.Connection.ConnectionId,
            new GameExplicitMessageDelivery(frames, []),
            cancellationToken).ConfigureAwait(false);
    }
    private async ValueTask RightAsync(NetworkDispatchContext context, CardSelectRightStateRequest message, CancellationToken ct)
    {
        var session = selectedSessions.FindByConnection(context.Connection.ConnectionId);
        if (session is not null && runs.Find(session.CharacterId) is { } run)
        {
            if (run is { IsSettled: true, Layout.Mode.Kind: DungeonRunKind.Beanstalk } && selectedSessions.IsInWorld(session))
            {
                // A21 still requests the ordinary results layout for this mail-only activity.
                await outbox.RegisterCmdAsync(context.Connection.ConnectionId, new CardSelectRightStateResponse([]), ct)
                    .ConfigureAwait(false);
                returns.ScheduleClearReturn(session.CharacterId, run.RunId, clock.GetUtcNow());
                logger.LogInformation("Beanstalk no-card result acknowledged character={CharacterId} run={RunId}", session.CharacterId, run.RunId);
                return;
            }
            await OpenLayoutAsync(session, run.RunId, ct).ConfigureAwait(false);
            return;
        }
        logger.LogInformation("Card layout {ConnectionId} character={CharacterId}: layout sent", context.Connection.ConnectionId, session?.CharacterId.Value);
        await outbox.RegisterCmdAsync(context.Connection.ConnectionId, new CardSelectRightStateResponse(), ct).ConfigureAwait(false);
    }
}
