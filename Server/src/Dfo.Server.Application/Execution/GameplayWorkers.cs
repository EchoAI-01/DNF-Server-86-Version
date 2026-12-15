using System.Threading.Channels;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Execution;

internal enum OwnerModel { Legacy, Single, Split }

internal sealed record WorkerLayout(int Towns, int Rooms, bool RoomWrites = false, bool Fixed = false)
{
    internal bool SelectionPreparation { get; init; }
    internal Dfo.Server.Abstractions.Persistence.IBufferedPersistence? Buffer { get; init; }
    internal OwnerModel Model { get; init; }
    internal static void Configure(IServiceCollection services, IConfiguration config)
    {
        var model = config["Gameplay:OwnerWorkers"] switch
        {
            null => OwnerModel.Legacy,
            "B" => OwnerModel.Single,
            "C" => OwnerModel.Split,
            _ => throw new InvalidOperationException("Gameplay:OwnerWorkers must be B or C.")
        };
        var prepare = config["Gameplay:SelectionPreparation"] is { } flag
            && (bool.TryParse(flag, out var enabledFlag) ? enabledFlag
                : throw new InvalidOperationException("Gameplay:SelectionPreparation must be true or false."));
        if (prepare && model == OwnerModel.Legacy)
            throw new InvalidOperationException("Gameplay:SelectionPreparation requires Gameplay:OwnerWorkers.");
        var rooms = bool.TryParse(config["Database:RoomWrites"], out var value) && value;
        var fixedWorkers = bool.TryParse(config["Gameplay:FixedWorkers"], out var useFixed) && useFixed;
        if (model != OwnerModel.Legacy && !fixedWorkers)
            throw new InvalidOperationException("Gameplay:OwnerWorkers requires Gameplay:FixedWorkers.");
        if (fixedWorkers && !rooms) throw new InvalidOperationException("Gameplay:FixedWorkers requires Database:RoomWrites.");
        if (!bool.TryParse(config["Gameplay:Partitioned"], out var enabled) || !enabled)
        {
            if (rooms) throw new InvalidOperationException("Database:RoomWrites requires Gameplay:Partitioned.");
            return;
        }
        if (bool.TryParse(config["Database:BufferedWrites"], out var buffered) && buffered)
            throw new InvalidOperationException("Partitioned gameplay cannot use Database:BufferedWrites.");
        var layout = model == OwnerModel.Legacy
            ? new WorkerLayout(Count("TownWorkers", 2), Count("RoomWorkers", 4), rooms, fixedWorkers)
            : new WorkerLayout(2, 2, rooms, fixedWorkers) { Model = model };
        if (model != OwnerModel.Legacy && (Count("TownWorkers", 2) != 2 || Count("RoomWorkers", 2) != 2))
            throw new InvalidOperationException("Owner workers use a fixed 2+2 routing layout.");
        services.AddSingleton(provider => new GameplayExecutor(
            provider.GetRequiredService<ILogger<GameplayExecutor>>(), prepare ? layout with
            {
                SelectionPreparation = true,
                Buffer = provider.GetRequiredService<Dfo.Server.Abstractions.Persistence.IBufferedPersistence>()
            } : layout));

        int Count(string name, int fallback) => config["Gameplay:" + name] is not { } raw ? fallback
            : int.TryParse(raw, out var value) && value is >= 1 and <= 64 ? value
            : throw new InvalidOperationException($"Gameplay:{name} must be between 1 and 64.");
    }

    // Zero is the process-wide lane. Room identity does not change on map traversal.
    internal int Select(GameplayOwnership directory, NetworkConnectionContext? source, GameplayOwner? owner)
    {
        if (Model == OwnerModel.Single) return 0;
        if (source is not { EndpointKind: NetworkEndpointKind.Game }) return Model == OwnerModel.Split ? 1 : 0;
        if (owner is null || owner.Scene.Kind == SceneKind.Town)
            return 1 + (int)((uint)directory.ChannelOf(source.ListenerPort) % (uint)Towns);
        return Room(owner.Scene.Instance);
    }

    internal int Room(Guid instance) => Model == OwnerModel.Single ? 0 : 1 + Towns + (int)((uint)instance.GetHashCode() % (uint)Rooms);
}

public sealed partial class GameplayExecutor
{
    internal GameplayExecutor(ILogger<GameplayExecutor> logger, WorkerLayout layout) : this(logger) =>
        workers = new Workers(this, layout);

    private readonly Workers? workers;
    internal GameplayOwnership? Ownership => workers?.Directory;
    internal long Routed => workers?.Routed ?? 0;
    internal int PeakParallelism => workers?.Peak ?? 0;

    /// <summary>
    /// One admission reader orders all transfers and global operations. Only jobs known to leave
    /// membership intact may pass each other. Room kills can overlap between ordinary runs.
    /// Pickups and other combat writers still fence all earlier kills and precede later kills.
    /// </summary>
    private sealed partial class Workers(GameplayExecutor executor, WorkerLayout layout)
    {
        internal readonly GameplayOwnership Directory = new();
        private readonly Lane[] lanes = Enumerable.Range(0, layout.Model == OwnerModel.Single ? 1 : 1 + layout.Towns + layout.Rooms)
            .Select(_ => new Lane()).ToArray();
        private Task writer = Task.CompletedTask;
        private volatile Job? admitting;

        // Disposal can time out while a lane is waiting for another writer or for a stuck body.
        // Reject the queued callers immediately. A body that has already started keeps its result.
        internal void AbandonPending()
        {
            admitting?.Abandon(null);
            if (layout.Fixed)
            {
                // An accepted handoff belongs to a running job and must still reach its destination.
                foreach (var job in pending.Keys) job.Abandon(null);
                return;
            }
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
        internal long Routed;
        internal int Peak;
        private long transfers;
        private long stale;
        private long lateReturns;
        private readonly long[] scenes = new long[Enum.GetValues<SceneKind>().Length];

        internal async Task RunAsync(ChannelReader<Job> input)
        {
            var consumers = lanes.Select(lane => layout.Fixed ? ConsumeFixedAsync(lane) : ConsumeLaneAsync(lane)).ToArray();
            try
            {
                await foreach (var job in input.ReadAllAsync().ConfigureAwait(false))
                {
                    admitting = job;
                    if (executor.abandoned) { job.Abandon(null); continue; }
                    try
                    {
                        if (layout.Fixed)
                        {
                            Route(job);
                            Interlocked.Increment(ref Routed);
                            continue;
                        }
                        var owner = job.Source is { } source ? Directory.Capture(source.ConnectionId) : null;
                        var index = layout.Select(Directory, job.Source, owner);
                        job.Worker = index;
                        var lane = lanes[index];
                        if (owner is not null) scenes[(int)owner.Scene.Kind]++;
                        CheckTicket(job, owner);
                        var access = Access(job, owner);
                        job.Exclusive = access == GameplayAccess.Exclusive;
                        if (job.Exclusive)
                            foreach (var other in lanes) await other.Tail.ConfigureAwait(false);
                        if (executor.abandoned) { job.Abandon(null); continue; }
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
                // Once producers stop, all reservations (including town continuations) must finish
                // before any destination can close.
                if (layout.Model != OwnerModel.Legacy)
                    await OwnerFence().ConfigureAwait(false);
                else if (layout.Fixed)
                    await Task.WhenAll(lanes.Select(lane => lane.Tail).Append(lastReturn)).ConfigureAwait(false);
                foreach (var lane in lanes) lane.Queue.Writer.TryComplete();
                await Task.WhenAll(consumers).ConfigureAwait(false);
                if (layout.Model != OwnerModel.Legacy)
                    executor.Log(LogLevel.Information, null, "Gameplay owner model={Model}", layout.Model);
                executor.Log(LogLevel.Information, null,
                    "Gameplay partitions jobs={Jobs} concurrentEligible={Eligible} peak={Peak} transfers={Transfers} stale={Stale} lateReturns={LateReturns} scenes={Scenes} lanes={Lanes} queueMs={QueueMs} bodyMs={BodyMs} fixed={Fixed} townHandoffs={Handoffs}",
                    lanes.Sum(x => x.Jobs), lanes.Sum(x => x.Eligible), Peak, transfers, stale,
                    lateReturns, string.Join(",", scenes), string.Join(",", lanes.Select(x => x.Jobs)), lanes.Sum(x => x.QueueMs), lanes.Sum(x => x.BodyMs), layout.Fixed, handoffs);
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
                { SingleReader = false, SingleWriter = false, AllowSynchronousContinuations = false });
            internal readonly SemaphoreSlim Turn = new(1, 1);
            internal volatile Job? Waiting;
            internal GameplayScene? Departing;
            internal Task Departure = Task.CompletedTask;
            internal Task Delivery = Task.CompletedTask;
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
