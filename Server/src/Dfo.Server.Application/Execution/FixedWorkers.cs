using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Dfo.Server.Abstractions.Execution;

namespace Dfo.Server.Application.Execution;

public sealed partial class GameplayExecutor
{
    private sealed partial class Workers
    {
        // Forced disposal must also reach jobs whose delivery is deferred by a shared operation.
        private readonly ConcurrentDictionary<Job, byte> pending = new();
        private Task global = Task.CompletedTask;
        private Task lastReturn = Task.CompletedTask;
        private long handoffs;

        private GameplayAccess Access(Job job, GameplayOwner? owner) =>
            job.Stale ? GameplayAccess.Exclusive : (job.Access, owner) switch
            {
                (GameplayAccess.TownStep, { Scene.Kind: SceneKind.Town }) => GameplayAccess.TownStep,
                (GameplayAccess.RoomReady, { Scene.Kind: SceneKind.Dungeon, Advanced: true }) => GameplayAccess.RoomReady,
                (GameplayAccess.RoomMove, { Scene.Kind: SceneKind.Dungeon, Advanced: true })
                    when layout.Fixed => GameplayAccess.RoomMove,
                (GameplayAccess.RoomKill, { Scene.Kind: SceneKind.Dungeon, Advanced: true })
                    when layout.RoomWrites => GameplayAccess.RoomKill,
                (GameplayAccess.RoomKill or GameplayAccess.CombatWrite, { Scene.Kind: SceneKind.Dungeon })
                    => GameplayAccess.CombatWrite,
                _ => GameplayAccess.Exclusive
            };

        private void CheckTicket(Job job, GameplayOwner? owner)
        {
            job.Stale = job.Ticket is { } ticket && !Directory.IsCurrent(ticket);
            if (!job.Stale) return;
            // The leader may already have returned the whole party. Only accept the immediately
            // preceding dungeon's confirmation, never a new selection or another visit.
            if (job.Access == GameplayAccess.ReturnConfirmation
                && job.Ticket is { Scene.Kind: not SceneKind.Town and not SceneKind.Duel } old
                && owner is { Scene.Kind: SceneKind.Town } && owner.Session == old.Session
                && owner.Previous == old.Generation)
            {
                job.Stale = false;
                Interlocked.Increment(ref lateReturns);
            }
            else Interlocked.Increment(ref stale);
        }

        // Only the input reader appends reservations. Dependencies always refer to earlier
        // inputs. Same-lane delivery order is sufficient for FIFO; the worker owns execution.
        private void Route(Job job)
        {
            var owner = job.Source is { } source ? Directory.Capture(source.ConnectionId) : null;
            var projection = job.ProjectionRun != Guid.Empty;
            var index = projection ? layout.Room(job.ProjectionRun) : layout.Select(Directory, job.Source, owner);
            var lane = lanes[index];
            // The producer captured the route before queueing. Do not grant local permissions
            // to a job that entered unbound, or after that selection has already changed.
            var access = job.Ticket is not null && job.Ticket.Generation == owner?.Generation
                ? Access(job, owner) : GameplayAccess.Exclusive;
            if (owner is not null) scenes[(int)owner.Scene.Kind]++;
            job.Worker = index;
            job.Returning = job.Access == GameplayAccess.ReturnConfirmation
                && owner is { Scene.Kind: SceneKind.Dungeon, Advanced: true }
                && job.Ticket?.Generation == owner.Generation && job.Source is { EndpointKind: Data.Networking.NetworkEndpointKind.Game };
            job.Exclusive = access == GameplayAccess.Exclusive && !job.Returning && !projection;
            var end = job.Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (layout.Model != OwnerModel.Legacy)
            {
                RouteOwner(job, lane, access, end.Task);
                return;
            }
            // Once the town receives a transfer, unrelated runs hashed to the source lane
            // can proceed. Keep the departing run behind its publication, including stale inputs.
            var after = job.Ticket?.Scene == lane.Departing ? Both(global, lane.Departure) : global;
            if (projection)
            {
                // The source lane can already be free while a party is being handed to town.
                // Wait for publication before rechecking the room and its recipients.
                after = Both(after, lastReturn);
            }
            else if (job.Returning)
            {
                // Reserve source and destination as one ordered operation. Ownership writers
                // share the directory. Other rooms retain their own queues and valid tickets.
                var town = lanes[layout.Select(Directory, job.Source, null)];
                after = Both(Both(after, lastReturn), Both(lane.Tail, town.Tail));
                after = Both(after, writer);
                lane.Departing = job.Ticket!.Scene;
                lane.Departure = lastReturn = town.Tail = town.Delivery = end.Task;
            }
            else if (job.Exclusive)
            {
                after = Both(after, lastReturn);
                foreach (var other in lanes) after = Both(after, other.Tail);
                global = end.Task;
                writer = Task.CompletedTask;
            }
            else if (access == GameplayAccess.CombatWrite)
            {
                after = Both(Both(after, writer), lastReturn);
                foreach (var other in lanes) after = Both(after, other.LastKill);
                writer = end.Task;
            }
            else if (access is GameplayAccess.RoomKill or GameplayAccess.RoomMove)
            {
                after = Both(after, writer);
                lane.LastKill = end.Task;
            }
            lane.Tail = end.Task;
            pending.TryAdd(job, 0);
            if (executor.abandoned) job.Abandon(null);
            lane.Delivery = DeliverAsync(Both(after, lane.Delivery), lane, job);
        }

        private static Task Both(Task first, Task second) =>
            first.IsCompleted ? second : second.IsCompleted || ReferenceEquals(first, second) ? first
                : Task.WhenAll(first, second);

        // A delayed post never occupies its destination consumer. No gameplay runs inline here.
        private async Task DeliverAsync(Task ready, Lane lane, Job job)
        {
            await ready.ConfigureAwait(false);
            if (job.Group is { } group)
                await group.Admit(job.Prepared?.Task ?? job.Finished!.Task).ConfigureAwait(false);
            if ((job.Exclusive || job.Returning) && job.Source is { } source)
            {
                // An immediately preceding group departure may have moved this confirmation
                // to the already reserved town. Never follow a stale ticket into a third lane.
                var target = layout.Select(Directory, source, Directory.Capture(source.ConnectionId));
                if (job.Exclusive || target == layout.Select(Directory, source, null))
                {
                    job.Worker = target;
                    lane = lanes[target];
                }
            }
            if (lane.Queue.Writer.TryWrite(job)) return;
            pending.TryRemove(job, out _);
            job.Abandon(null);
            job.Prepared?.TrySetResult();
            job.Finished!.TrySetResult();
        }

        private async Task ConsumeFixedAsync(Lane lane)
        {
            await foreach (var job in lane.Queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (layout.Model == OwnerModel.Legacy)
                {
                    await ExecuteFixedAsync(lane, job).ConfigureAwait(false);
                    continue;
                }

                // Exactly one running turn. A waiting job still owns its RunId until Finished.
                await lane.Turn.WaitAsync().ConfigureAwait(false);
                _ = ExecuteFixedAsync(lane, job);
            }
        }

        private async Task ExecuteFixedAsync(Lane lane, Job job)
        {
            var forwarded = false;
            try
            {
                if (job.Handoff is { Body: { } body } town)
                {
                    town.Resume(await town.Requested.ConfigureAwait(false));
                    await body.ConfigureAwait(false);
                }
                else
                {
                    if (executor.abandoned) { job.Abandon(null); return; }
                    var owner = job.Source is { } source ? Directory.Capture(source.ConnectionId) : null;
                    CheckTicket(job, owner);
                    if (layout.Model != OwnerModel.Single && job.Access == GameplayAccess.ReturnConfirmation && !job.Stale
                        && owner is { Scene.Kind: SceneKind.Dungeon } && job.Source is { } connection)
                        job.Handoff = new(owner, layout.Select(Directory, connection, null));
                    var count = Interlocked.Increment(ref active);
                    try
                    {
                        int seen;
                        while ((seen = Volatile.Read(ref Peak)) < count && Interlocked.CompareExchange(ref Peak, count, seen) != seen) { }
                        var running = job.RunAsync();
                        if (job.Handoff is not { } transfer)
                            await running.ConfigureAwait(false);
                        else
                        {
                            var task = running.AsTask();
                            if (await Task.WhenAny(task, transfer.Requested).ConfigureAwait(false) == transfer.Requested)
                            {
                                transfer.Body = task;
                                // The transfer reservation holds the destination open even during shutdown.
                                forwarded = lanes[transfer.Destination].Queue.Writer.TryWrite(job);
                                if (forwarded)
                                {
                                    Interlocked.Increment(ref handoffs);
                                    return;
                                }
                                // Defensive fallback. Never strand a running command if the mailbox breaks.
                                var error = new InvalidOperationException("Reserved town consumer closed during transfer.");
                                transfer.Fail(error);
                                await task.ConfigureAwait(false);
                                throw error;
                            }
                            await task.ConfigureAwait(false);
                        }
                    }
                    finally { Interlocked.Decrement(ref active); }
                }
                lane.Record(job);
            }
            catch (Exception error)
            {
                executor.abandoned = true;
                executor.queue.Writer.TryComplete(error);
                job.Abandon(error);
                executor.Log(LogLevel.Critical, error, "Fixed worker failed");
            }
            finally
            {
                if (!forwarded)
                {
                    pending.TryRemove(job, out _);
                    job.Prepared?.TrySetResult();
                    job.Finished!.TrySetResult();
                }
                if (layout.Model != OwnerModel.Legacy) lane.Turn.Release();
            }
        }
    }
}
