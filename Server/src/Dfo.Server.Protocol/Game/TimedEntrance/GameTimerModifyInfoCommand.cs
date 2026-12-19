using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.Dungeons;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.TimedEntrance;

public sealed record GameTimerModifyInfoCommand(NetworkDispatchContext Dispatch, TimerModifyInfoRequest Input)
    : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

internal sealed class GameTimerModifyInfoCommandHandler(
    ISelectedSessionDomainService sessions,
    ITimedEntranceDomainService timedEntrances,
    IGameCommandOutbox outbox,
    ILogger<GameTimerModifyInfoCommandHandler> logger) : ICommandHandler<GameTimerModifyInfoCommand, bool>
{
    public async ValueTask<bool> HandleAsync(
        CommandExecutionContext execution, GameTimerModifyInfoCommand command, CancellationToken cancellationToken)
    {
        if (GameRequestFreshness.IsStale(command.Input.Metadata))
            return false;

        var connection = command.Dispatch.Connection;
        if (sessions.FindByConnection(connection.ConnectionId) is not { } sender || !sessions.IsInWorld(sender))
            return false;

        var result = timedEntrances.StartTimer(sender.CharacterId, command.Input.ConfiguredSeconds);
        if (!result.Accepted)
        {
            if (logger.IsEnabled(LogLevel.Debug))
                logger.LogDebug("TIMER_MODIFY_INFO ignored character={CharacterId} reportedSeconds={Seconds}",
                    sender.CharacterId, command.Input.ConfiguredSeconds);
            return false;
        }

        await outbox.RegisterSessionCmdAsync(
            sender,
            new TimerModifyInfoResponse(result.ConditionMet, result.TimedOut),
            cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed record ScanTimedEntrancesCommand : ICommand<IReadOnlyList<TimedEntranceDeadline>>;
internal sealed record ExpireTimedEntranceCommand(DungeonRunId RunId) : ICommand<bool>;

internal sealed class TimedEntranceDeadlineCommandHandler(
    ITimedEntranceDomainService timedEntrances,
    IDungeonRunQueryDomainService runs,
    ISelectedSessionDomainService sessions,
    IGameCommandOutbox outbox)
    : ICommandHandler<ScanTimedEntrancesCommand, IReadOnlyList<TimedEntranceDeadline>>,
        ICommandHandler<ExpireTimedEntranceCommand, bool>
{
    public ValueTask<IReadOnlyList<TimedEntranceDeadline>> HandleAsync(
        CommandExecutionContext context, ScanTimedEntrancesCommand command, CancellationToken ct) =>
        ValueTask.FromResult(timedEntrances.PendingDeadlines());

    public async ValueTask<bool> HandleAsync(
        CommandExecutionContext context, ExpireTimedEntranceCommand command, CancellationToken ct)
    {
        var expired = timedEntrances.TryExpire(command.RunId);
        if (expired is null)
            return false;

        var response = new TimerModifyInfoResponse(ConditionMet: false, TimedOut: true);
        foreach (var characterId in expired.Recipients)
        {
            if (!sessions.TryGetInWorld(characterId, out var session)
                || runs.Find(characterId)?.RunId != expired.RunId)
                continue;

            await outbox.RegisterSessionCmdAsync(session, response, ct).ConfigureAwait(false);
        }

        return true;
    }
}

internal sealed class TimedEntranceDeadlineSource(TimeProvider clock) : DungeonDeadlineSource
{
    public override DungeonDeadlineKind Kind => DungeonDeadlineKind.TimedEntrance;

    public override async ValueTask<DateTimeOffset?> RunAsync(DungeonDeadlineRound round, CancellationToken ct)
    {
        var pending = await round.SubmitAsync(new ScanTimedEntrancesCommand(), ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var deadline in pending.Where(item => item.At <= now))
            await round.ItemAsync(new ExpireTimedEntranceCommand(deadline.RunId), "expire", ct).ConfigureAwait(false);

        var remaining = await round.SubmitAsync(new ScanTimedEntrancesCommand(), ct).ConfigureAwait(false);
        var next = remaining.Select(item => (DateTimeOffset?)item.At).Min();
        return next <= now ? now.AddSeconds(1) : next;
    }
}
