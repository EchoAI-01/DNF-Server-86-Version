using System.Threading.Channels;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Execution;

internal sealed record WorkerLayout(int Towns, int Rooms, bool RoomWrites = false)
{
    internal static void Configure(IServiceCollection services, IConfiguration config)
    {
        var rooms = bool.TryParse(config["Database:RoomWrites"], out var value) && value;
        if (!bool.TryParse(config["Gameplay:Partitioned"], out var enabled) || !enabled)
        {
            if (rooms) throw new InvalidOperationException("Database:RoomWrites requires Gameplay:Partitioned.");
            return;
        }
        if (bool.TryParse(config["Database:BufferedWrites"], out var buffered) && buffered)
            throw new InvalidOperationException("Partitioned gameplay cannot use Database:BufferedWrites.");
        var layout = new WorkerLayout(Count("TownWorkers", 2), Count("RoomWorkers", 4), rooms);
        services.AddSingleton(provider => new GameplayExecutor(
            provider.GetRequiredService<ILogger<GameplayExecutor>>(), layout));

        int Count(string name, int fallback) => config["Gameplay:" + name] is not { } raw ? fallback
            : int.TryParse(raw, out var value) && value is >= 1 and <= 64 ? value
            : throw new InvalidOperationException($"Gameplay:{name} must be between 1 and 64.");
    }

    // Zero is the process-wide lane. Room identity does not change on map traversal.
    internal int Select(GameplayOwnership directory, NetworkConnectionContext? source, GameplayOwner? owner)
    {
        if (source is not { EndpointKind: NetworkEndpointKind.Game }) return 0;
        if (owner is null || owner.Scene.Kind == SceneKind.Town)
            return 1 + (int)((uint)directory.ChannelOf(source.ListenerPort) % (uint)Towns);
        return 1 + Towns + (int)((uint)owner.Scene.Instance.GetHashCode() % (uint)Rooms);
    }
}

public sealed partial class GameplayExecutor
{
    internal GameplayExecutor(ILogger<GameplayExecutor> logger, WorkerLayout layout) : this(logger) =>
        workers = new Workers(this, layout);

    private readonly Workers? workers;
    internal GameplayOwnership? Ownership => workers?.Directory;
    internal int PeakParallelism => workers?.Peak ?? 0;

    /// <summary>
    /// One admission reader orders all transfers and global operations. Only jobs known to leave
    /// membership intact may pass each other. Room kills can overlap between ordinary runs.
    /// Pickups and other combat writers still fence all earlier kills and precede later kills.
    /// </summary>
    private sealed class Workers(GameplayExecutor executor, WorkerLayout layout)
    {
        internal readonly GameplayOwnership Directory = new();
        private readonly Lane[] lanes = Enumerable.Range(0, 1 + layout.Towns + layout.Rooms)
            .Select(_ => new Lane()).ToArray();
        private Task writer = Task.CompletedTask;
        private volatile Job? admitting;

        // Disposal can time out while a lane is waiting for another writer or for a stuck body.
        // Reject the queued callers immediately. A body that has already started keeps its result.
        internal void AbandonPending()
        {
            admitting?.Abandon(null);
            foreach (var lane in lanes)
            {
                lane.Waiting?.Abandon(null);
                while (lane.Queue.Reader.TryRead(out var pending))
                {
                    pending.Abandon(null);
                    pending.Finished!.TrySetResult();
                }
            }
        }

        private int active;
        internal int Peak;
        private long transfers;
        private long stale;
        private long lateReturns;
        private readonly long[] scenes = new long[Enum.GetValues<SceneKind>().Length];

        internal async Task RunAsync(ChannelReader<Job> input)
        {
            var consumers = lanes.Select(lane => ConsumeLaneAsync(lane)).ToArray();
            try
            {
                await foreach (var job in input.ReadAllAsync().ConfigureAwait(false))
                {
                    admitting = job;
                    if (executor.abandoned) { job.Abandon(null); continue; }
                    try
                    {
                        var owner = job.Source is { } source ? Directory.Capture(source.ConnectionId) : null;
                        var index = layout.Select(Directory, job.Source, owner);
                        var lane = lanes[index];
                        job.Stale = job.Ticket is { } ticket && !Directory.IsCurrent(ticket);
                        if (owner is not null) scenes[(int)owner.Scene.Kind]++;
                        // The leader can return a whole party before a peer's confirmation reaches the front.
                        // Let the existing no-run EPLP rules handle it, never a newer run or selection.
                        if (job.Stale && job.Access == GameplayAccess.ReturnConfirmation
                            && job.Ticket is { Scene.Kind: not SceneKind.Town and not SceneKind.Duel } old
                            && owner is { Scene.Kind: SceneKind.Town } && owner.Session == old.Session
                            && owner.Previous == old.Generation)
                        {
                            job.Stale = false;
                            lateReturns++;
                        }
                        var access = job.Stale ? GameplayAccess.Exclusive : (job.Access, owner) switch
                        {
                            (GameplayAccess.TownStep, { Scene.Kind: SceneKind.Town }) => GameplayAccess.TownStep,
                            (GameplayAccess.RoomReady, { Scene.Kind: SceneKind.Dungeon, Advanced: true }) => GameplayAccess.RoomReady,
                            (GameplayAccess.RoomKill, { Scene.Kind: SceneKind.Dungeon, Advanced: true })
                                when layout.RoomWrites => GameplayAccess.RoomKill,
                            (GameplayAccess.RoomKill or GameplayAccess.CombatWrite, { Scene.Kind: SceneKind.Dungeon })
                                => GameplayAccess.CombatWrite,
                            _ => GameplayAccess.Exclusive
                        };
                        job.Exclusive = access == GameplayAccess.Exclusive;
                        if (job.Exclusive)
                            foreach (var other in lanes) await other.Tail.ConfigureAwait(false);
                        if (executor.abandoned) { job.Abandon(null); continue; }
                        if (job.Stale) stale++;
                        if (access == GameplayAccess.CombatWrite && layout.RoomWrites)
                        {
                            // The last kill per lane covers every earlier kill there (FIFO).
                            foreach (var other in lanes)
                                if (!other.LastKill.IsCompleted) writer = Task.WhenAll(writer, other.LastKill);
                        }
                        job.DependsOn = access is GameplayAccess.CombatWrite or GameplayAccess.RoomKill
                            ? writer : Task.CompletedTask;
                        if (index == 0)
                        {
                            await job.RunAsync().ConfigureAwait(false);
                            lane.Record(job);
                            continue;
                        }
                        var end = job.Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        lane.Tail = end.Task;
                        if (access == GameplayAccess.CombatWrite) writer = end.Task;
                        if (access == GameplayAccess.RoomKill) lane.LastKill = end.Task;
                        if (!lane.Queue.Writer.TryWrite(job))
                            throw new InvalidOperationException("Gameplay worker closed during admission.");
                        if (executor.abandoned) job.Abandon(null);
                        // A transition may change any participant's route. Resolve the next input only after it publishes.
                        if (job.Exclusive) await end.Task.ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        job.Abandon(error);
                        throw;
                    }
                    finally { admitting = null; }
                }
            }
            finally
            {
                foreach (var lane in lanes) lane.Queue.Writer.TryComplete();
                await Task.WhenAll(consumers).ConfigureAwait(false);
                executor.Log(LogLevel.Information, null,
                    "Gameplay partitions jobs={Jobs} concurrentEligible={Eligible} peak={Peak} transfers={Transfers} stale={Stale} lateReturns={LateReturns} scenes={Scenes} lanes={Lanes} queueMs={QueueMs} bodyMs={BodyMs}",
                    lanes.Sum(x => x.Jobs), lanes.Sum(x => x.Eligible), Peak, transfers, stale,
                    lateReturns, string.Join(",", scenes), string.Join(",", lanes.Select(x => x.Jobs)), lanes.Sum(x => x.QueueMs), lanes.Sum(x => x.BodyMs));
            }
        }

        private async Task ConsumeLaneAsync(Lane lane)
        {
            await foreach (var job in lane.Queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    lane.Waiting = job;
                    if (executor.abandoned) { job.Abandon(null); continue; }
                    await job.DependsOn.ConfigureAwait(false);
                    if (executor.abandoned) { job.Abandon(null); continue; }
                    var count = Interlocked.Increment(ref active);
                    try
                    {
                        int seen;
                        while ((seen = Volatile.Read(ref Peak)) < count && Interlocked.CompareExchange(ref Peak, count, seen) != seen) { }
                        await job.RunAsync().ConfigureAwait(false);
                        lane.Record(job);
                    }
                    finally { Interlocked.Decrement(ref active); }
                }
                catch (Exception error)
                {
                    executor.abandoned = true;
                    executor.queue.Writer.TryComplete(error);
                    job.Abandon(error);
                    executor.Log(LogLevel.Critical, error, "A gameplay worker failed");
                }
                finally { lane.Waiting = null; job.Finished!.TrySetResult(); }
            }
        }

        internal void Publish(OwnershipChanges changes)
        {
            try
            {
                changes.Publish();
                if (changes.Transfers != 0) transfers += changes.Transfers;
            }
            catch (Exception error)
            {
                executor.abandoned = true;
                executor.queue.Writer.TryComplete(error);
                throw;
            }
        }

        private sealed class Lane
        {
            internal readonly System.Threading.Channels.Channel<Job> Queue =
                System.Threading.Channels.Channel.CreateUnbounded<Job>(new UnboundedChannelOptions
                { SingleReader = false, SingleWriter = true, AllowSynchronousContinuations = false });
            internal volatile Job? Waiting;
            internal Task Tail = Task.CompletedTask;
            internal Task LastKill = Task.CompletedTask;
            internal long Jobs, Eligible;
            internal double QueueMs, BodyMs;

            internal void Record(Job job)
            {
                Jobs++;
                if (!job.Exclusive) Eligible++;
                QueueMs += job.QueueMs;
                BodyMs += job.BodyMs;
            }
        }
    }
}
