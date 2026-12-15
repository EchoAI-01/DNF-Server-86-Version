using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Application.Execution;
using Dfo.Server.Persistence.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Tests.Execution;

public sealed partial class GameplayOwnershipTests
{
    internal static GameplayExecutor Configured(string mode, string? key = null, string? value = null,
        Dfo.Server.Abstractions.Persistence.IBufferedPersistence? buffer = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILogger<GameplayExecutor>>(new RecordingExecutionLogger<GameplayExecutor>());
        services.AddSingleton<Dfo.Server.Abstractions.Persistence.IBufferedPersistence>(
            buffer ?? new SqliteWriteBuffer(null!, TimeProvider.System, rooms: true));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gameplay:Partitioned"] = "true",
            ["Gameplay:FixedWorkers"] = "true",
            ["Database:RoomWrites"] = "true",
            ["Gameplay:OwnerWorkers"] = mode
        }).Build();
        if (key is not null) config[key] = value;
        WorkerLayout.Configure(services, config);
        return services.BuildServiceProvider().GetRequiredService<GameplayExecutor>();
    }

    [Fact]
    public void OwnerWorkersRejectUnknownModel() =>
        Assert.Throws<InvalidOperationException>(() => Configured("D"));

    [Theory]
    [InlineData("Gameplay:RoomWorkers", "4")]
    [InlineData("Gameplay:TownWorkers", "1")]
    [InlineData("Gameplay:FixedWorkers", "false")]
    [InlineData("Database:RoomWrites", "false")]
    [InlineData("Gameplay:Partitioned", "false")]
    [InlineData("Database:BufferedWrites", "true")]
    public void OwnerWorkersRejectIncompatibleSettings(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => Configured("C", key, value));

    [Fact]
    public async Task OwnerWorkersOrdinaryAwaitKeepsItsPartitionButDoesNotStallAnother()
    {
        await using var executor = Configured("C");
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, Second);
        Enter(batch, Carl, new Guid(4, 0, 0, new byte[8]));
        batch.Publish();
        var started = Signal();
        var finish = Signal();
        var busy = Run(executor, Alice, GameplayAccess.RoomKill, async _ =>
        {
            started.SetResult();
            await finish.Task.WaitAsync(ExecutionTest.Patience);
        });
        await started.Task.WaitAsync(ExecutionTest.Patience);
        var collision = Run(executor, Carl, GameplayAccess.RoomKill, _ =>
        {
            Assert.True(finish.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        try
        {
            await Run(executor, Bob, GameplayAccess.RoomKill, _ => ValueTask.CompletedTask)
                .WaitAsync(ExecutionTest.Patience);
            Assert.False(collision.IsCompleted);
        }
        finally { finish.TrySetResult(); }
        await Task.WhenAll(busy, collision).WaitAsync(ExecutionTest.Patience);
    }

    [Theory]
    [InlineData("B", 1)]
    [InlineData("C", 4)]
    public async Task OwnerWorkersRouteChannelsAndWholeRuns(string mode, int expected)
    {
        await using var executor = Configured(mode);
        var world = World(executor.Ownership);
        async Task<int> Lane(SelectedSessionIdentity player, GameplayAccess access)
        {
            int lane = -1;
            await Run(executor, player, access, _ =>
            {
                lane = OwnershipChanges.Current!.Worker;
                return ValueTask.CompletedTask;
            });
            return lane;
        }
        var town = await Lane(Alice, GameplayAccess.TownStep);
        Assert.Equal(town, await Lane(Bob, GameplayAccess.TownStep));
        var other = await Lane(Carl, GameplayAccess.TownStep);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, Second);
        Enter(batch, Carl, new Guid(4, 0, 0, new byte[8]));
        batch.Publish();
        var room = await Lane(Alice, GameplayAccess.RoomKill);
        Assert.Equal(room, await Lane(Carl, GameplayAccess.RoomMove));
        Assert.Equal(expected, new[] { town, other, room, await Lane(Bob, GameplayAccess.RoomReady) }.Distinct().Count());
    }

    [Theory]
    [InlineData("B")]
    [InlineData("C")]
    public async Task OwnerWorkersStopDrainsEverySuspendedRunBeforeProjectionAndSharedLoot(string mode)
    {
        await using var executor = Configured(mode);
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, new Guid(4, 0, 0, new byte[8]));
        batch.Publish();
        var buffer = new SqliteWriteBuffer(null!, TimeProvider.System, rooms: true);
        var waiting = Signal();
        var settled = 0;
        await buffer.Writer!.WaitAsync();
        Task Submit(SelectedSessionIdentity player) => Run(executor, player, GameplayAccess.RoomKill, async ct =>
        {
            var db = new SqliteDatabaseParticipant(":memory:", buffer: buffer);
            if (player == Bob) waiting.SetResult();
            await db.ReserveAsync(ct);
            await db.RollbackAsync(default);
            Interlocked.Increment(ref settled);
        });
        var one = Submit(Alice);
        var two = Submit(Bob);
        var projection = executor.RunAsync(new GameplayWork(GameplayShardKey.RoomProjection(First),
            GameplayCallChain.NewRoot(GameplayCallSource.Timer), "room", _ =>
            {
                Assert.True(one.IsCompletedSuccessfully);
                return ValueTask.CompletedTask;
            }), default).AsTask();
        var pickup = Run(executor, Bob, GameplayAccess.CombatWrite, _ =>
        {
            Assert.Equal(2, Volatile.Read(ref settled));
            return ValueTask.CompletedTask;
        });
        var shutdown = executor.StopAsync(default).AsTask();
        try
        {
            await waiting.Task.WaitAsync(ExecutionTest.Patience);
            Assert.False(projection.IsCompleted || pickup.IsCompleted || shutdown.IsCompleted);
        }
        finally { buffer.Writer.Release(); }
        await Task.WhenAll(one, two, pickup, projection, shutdown).WaitAsync(ExecutionTest.Patience);
        Assert.Equal(1, buffer.Writer.CurrentCount);
    }

    [Theory]
    [InlineData("B", false)]
    [InlineData("C", false)]
    [InlineData("C", true)]
    public async Task OwnerWorkersSuspendOnlyTheRunWaitingForSqlite(string mode, bool cancel)
    {
        await using var executor = Configured(mode);
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, First);
        Enter(batch, Carl, new Guid(6, 0, 0, new byte[8]));
        batch.Publish();
        // ReserveAsync only uses the buffer's real single-writer permit, no SQL is executed.
        var buffer = new SqliteWriteBuffer(null!, TimeProvider.System, rooms: true);
        var db = new SqliteDatabaseParticipant(":memory:", buffer: buffer);
        using var stop = new CancellationTokenSource();
        var started = Signal();
        var running = Signal();
        var finish = Signal();
        var settled = Signal();
        await buffer.Writer!.WaitAsync();
        var slow = Run(executor, Alice, GameplayAccess.RoomKill, async ct =>
        {
            started.SetResult();
            try { await db.ReserveAsync(ct); }
            finally
            {
                await db.RollbackAsync(default);
                settled.SetResult();
            }
        }, stop.Token);
        await started.Task.WaitAsync(ExecutionTest.Patience);
        var same = Run(executor, Bob, GameplayAccess.RoomMove, _ =>
        {
            Assert.True(settled.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        var fast = Run(executor, Carl, GameplayAccess.RoomKill, async _ =>
        {
            running.SetResult();
            await finish.Task.WaitAsync(ExecutionTest.Patience);
        });
        var barrier = Run(executor, Bob, GameplayAccess.Exclusive, _ =>
        {
            Assert.True(settled.Task.IsCompleted && finish.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        try
        {
            await running.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(same.IsCompleted || barrier.IsCompleted);
            if (cancel) stop.Cancel();
            else
            {
                buffer.Writer.Release();
                // A grant cannot hold SQLite hostage while waiting to resume on this busy lane.
                Assert.True(await buffer.Writer.WaitAsync(TimeSpan.FromSeconds(2)));
                buffer.Writer.Release();
            }
            Assert.False(settled.Task.IsCompleted);
        }
        finally
        {
            finish.TrySetResult();
            if (cancel || !running.Task.IsCompleted) stop.Cancel();
        }
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);
        else await slow.WaitAsync(ExecutionTest.Patience);
        await Task.WhenAll(same, fast, barrier).WaitAsync(ExecutionTest.Patience);
    }
}
