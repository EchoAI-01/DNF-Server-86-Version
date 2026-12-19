using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.World;

public readonly record struct TimedEntranceStartResult(bool Accepted, bool ConditionMet, bool TimedOut);

public readonly record struct TimedEntranceDeadline(DungeonRunId RunId, DateTimeOffset At);

public sealed record TimedEntranceTimeoutResult(DungeonRunId RunId, IReadOnlyList<CharacterId> Recipients);

/// <summary>
/// Manages the server-authoritative countdown for <c>[boss room entrance condition] [time condition]</c>
/// runs (Gent Infiltrate DGN 2005 / 8001, CMD 0x026B).
/// </summary>
public interface ITimedEntranceDomainService
{
    /// <summary>Starts the run's countdown on the first valid report, or returns its current status.</summary>
    TimedEntranceStartResult StartTimer(CharacterId characterId, uint reportedSeconds);

    /// <summary>Active timed entrances whose deadline has not yet completed or timed out.</summary>
    IReadOnlyList<TimedEntranceDeadline> PendingDeadlines();

    /// <summary>Marks one due run timed out once and returns its current participants for projection.</summary>
    TimedEntranceTimeoutResult? TryExpire(DungeonRunId runId);
}
