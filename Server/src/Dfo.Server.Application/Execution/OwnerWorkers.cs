using Dfo.Server.Abstractions.Execution;

namespace Dfo.Server.Application.Execution;

public sealed partial class GameplayExecutor
{
    private sealed partial class Workers
    {
        // Admission owns the index. Only tails since the last shared fence are needed.
        private readonly Dictionary<Guid, Task> runs = new();
        private readonly Dictionary<Guid, Task> combat = new();
        private int sweepAt = 256;

        private Task OwnerFence() =>
            Task.WhenAll(runs.Values.Concat(lanes.Select(lane => lane.Tail)).Append(global).Append(writer).Append(lastReturn));

        private void RouteOwner(Job job, Lane lane, GameplayAccess access, Task end)
        {
            Task after;
            if (job.Exclusive)
            {
                after = OwnerFence();
                runs.Clear();
                combat.Clear();
                writer = lastReturn = Task.CompletedTask;
                global = end;
            }
            else if (access == GameplayAccess.TownStep)
            {
                after = Both(global, lane.Tail);
                lane.Tail = end;
            }
            else
            {
                var run = job.ProjectionRun != Guid.Empty ? job.ProjectionRun : job.Ticket!.Scene.Instance;
                after = Both(global, runs.GetValueOrDefault(run, Task.CompletedTask));
                if (job.Returning)
                {
                    // One publication at a time until the directory supports per-party leases.
                    var town = lanes[layout.Select(Directory, job.Source, null)];
                    after = Both(after, Both(writer, Both(town.Tail, lastReturn)));
                    town.Tail = lastReturn = end;
                }
                else if (access == GameplayAccess.CombatWrite)
                {
                    // Shared loot still needs a fence against earlier kills and movement.
                    after = Both(after, Both(Both(writer, lastReturn), Task.WhenAll(combat.Values)));
                    combat.Clear();
                    writer = end;
                }
                else
                {
                    if (access is GameplayAccess.RoomKill or GameplayAccess.RoomMove)
                    {
                        after = Both(after, writer);
                        combat[run] = end;
                    }
                    job.Turn = lane.Turn;
                }

                runs[run] = end;
                if (runs.Count >= sweepAt)
                {
                    foreach (var key in runs.Where(pair => pair.Value.IsCompleted).Select(pair => pair.Key).ToArray())
                    {
                        runs.Remove(key);
                        combat.Remove(key);
                    }
                    sweepAt = runs.Count + 256;
                }
            }

            pending.TryAdd(job, 0);
            if (executor.abandoned) job.Abandon(null);
            _ = DeliverAsync(after, lane, job);
        }
    }
}
