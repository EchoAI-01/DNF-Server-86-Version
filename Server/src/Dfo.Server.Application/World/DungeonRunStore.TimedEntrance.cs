using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

internal sealed partial class DungeonRunStore
{
    /// <summary>
    /// Owns the server-authoritative countdown state for <c>[boss room entrance condition] [time condition]</c>
    /// runs (Gent Infiltrate DGN 2005 / 8001).
    /// </summary>
    internal sealed class TimedEntranceService(
        DungeonRunStore store,
        TimeProvider clock,
        IDungeonDeadlineWake deadlines) : ITimedEntranceDomainService
    {
        public TimedEntranceStartResult StartTimer(CharacterId characterId, uint reportedSeconds)
        {
            GameplayWriteAssertion.Writing(nameof(TimedEntranceService) + "." + nameof(StartTimer));
            lock (store.gate)
            {
                if (store.RunOf(characterId) is not { } run
                    || run.Layout.BossRoomEntrance is not { HasTimeCondition: true, TimeCondition: { } timeCondition })
                {
                    return new(Accepted: false, ConditionMet: false, TimedOut: false);
                }

                var now = clock.GetUtcNow();
                if (run.ModeState is DungeonRunModeState.TimedEntrance existing)
                {
                    if (!existing.Completed && !existing.TimedOut && existing.Deadline is null)
                    {
                        run.ModeState = existing with { Deadline = now.AddSeconds(timeCondition.TimerSeconds) };
                        run.RuntimeRevision++;
                        deadlines.Wake(DungeonDeadlineKind.TimedEntrance);
                        return new(Accepted: true, ConditionMet: false, TimedOut: false);
                    }
                    return new(Accepted: true, ConditionMet: existing.SucceededInTime, TimedOut: existing.TimedOut);
                }

                // Always derive the deadline from PVF [timer info], never trusting the client's reported seconds.
                run.ModeState = new DungeonRunModeState.TimedEntrance(now.AddSeconds(timeCondition.TimerSeconds));
                run.RuntimeRevision++;
                deadlines.Wake(DungeonDeadlineKind.TimedEntrance);
                return new(Accepted: true, ConditionMet: false, TimedOut: false);
            }
        }

        public IReadOnlyList<TimedEntranceDeadline> PendingDeadlines()
        {
            lock (store.gate)
            {
                return store.runsById.Values
                    .Where(run => run.ModeState is DungeonRunModeState.TimedEntrance
                        { Deadline: not null, Completed: false, TimeoutNotified: false })
                    .Select(run => new TimedEntranceDeadline(
                        run.RunId,
                        ((DungeonRunModeState.TimedEntrance)run.ModeState!).Deadline!.Value))
                    .ToArray();
            }
        }

        public TimedEntranceTimeoutResult? TryExpire(DungeonRunId runId)
        {
            GameplayWriteAssertion.Writing(nameof(TimedEntranceService) + "." + nameof(TryExpire));
            lock (store.gate)
            {
                var now = clock.GetUtcNow();
                if (!store.runsById.TryGetValue(runId, out var run)
                    || run.ModeState is not DungeonRunModeState.TimedEntrance
                        { Deadline: { } deadline, Completed: false, TimeoutNotified: false } state
                    || now < deadline)
                {
                    return null;
                }

                run.ModeState = state with { TimedOut = true, TimeoutNotified = true };
                run.RuntimeRevision++;
                var recipients = run.Participants
                    .OrderBy(participant => participant.Slot)
                    .Select(participant => participant.CharacterId)
                    .ToArray();
                return new TimedEntranceTimeoutResult(run.RunId, recipients);
            }
        }
    }
}
