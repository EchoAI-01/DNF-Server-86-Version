using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Application.Tests.Pvp;
using Dfo.Server.Application.Activities;
using Dfo.Server.Application.World;
using Dfo.Server.Testing;
using Dfo.Server.Application.Execution;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Execution;

[Trait("Category", "Unit")]
public sealed partial class GameplayOwnershipTests
{
    private static readonly SelectedSessionIdentity Alice = Session(1);
    private static readonly SelectedSessionIdentity Bob = Session(2);
    private static readonly SelectedSessionIdentity Carl = Session(3, 10012);
    private static readonly Guid First = new(2, 0, 0, new byte[8]);
    private static readonly Guid Second = new(3, 0, 0, new byte[8]);
    private static readonly WorkerLayout Layout = new(2, 2);

    private static SelectedSessionIdentity Session(int id, int port = 10011) =>
        SelectedSessionIdentity.Create(new(id), new(id), new($"test-{id}"), 1, port);

    private static NetworkConnectionContext Connection(SelectedSessionIdentity session) =>
        new(session.ConnectionId, NetworkEndpointKind.Game, session.ListenerPort);

    private static GameplayExecutor Start(bool fixedRouting = false) => new(new RecordingExecutionLogger<GameplayExecutor>(),
        Layout with { RoomWrites = fixedRouting, Fixed = fixedRouting });
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static GameplayOwnership World(GameplayOwnership? directory = null)
    {
        var world = directory ?? new();
        var start = world.Begin(true);
        start.Channel(10011, 22);
        start.Channel(10012, 23);
        foreach (var session in new[] { Alice, Bob, Carl }) start.Bind(session);
        start.Publish();
        return world;
    }

    private static void Enter(OwnershipChanges batch, SelectedSessionIdentity member, Guid run)
    {
        batch.Dungeon(member.CharacterId, new(DungeonParticipationMode.Ordinary, run));
        batch.Advanced(member.CharacterId, run);
    }

    private static Task Run(GameplayExecutor executor, SelectedSessionIdentity session, GameplayAccess access,
        Func<CancellationToken, ValueTask> body, CancellationToken ct = default) =>
        executor.RunAsync(new GameplayWork(GameplayShardKey.Protocol(access), ExecutionTest.Root(session.ConnectionId.Value),
            "test", body, Connection(session)), ct).AsTask();

    [Fact]
    public async Task RoomProjectionWaitsForItsOwnRunWhileAnotherRunCanProject()
    {
        await using var executor = Start(true);
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, Second);
        batch.Publish();
        var entered = Signal();
        var release = Signal();
        var kill = Run(executor, Alice, GameplayAccess.RoomKill, async _ =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await entered.Task.WaitAsync(ExecutionTest.Patience);
        Task Project(Guid run) => executor.RunAsync(new GameplayWork(GameplayShardKey.RoomProjection(run),
            GameplayCallChain.NewRoot(GameplayCallSource.Timer), "room", _ =>
            {
                if (run == First) Assert.True(release.Task.IsCompleted);
                return ValueTask.CompletedTask;
            }), default).AsTask();
        var same = Project(First);
        try
        {
            await Project(Second).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(same.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(kill, same).WaitAsync(ExecutionTest.Patience);
    }

    [Fact]
    public async Task RepeatMovementKeepsPartyOrderedWhileAnotherRunCanKill()
    {
        await using var executor = new GameplayExecutor(new RecordingExecutionLogger<GameplayExecutor>(),
            Layout with { RoomWrites = true, Fixed = true });
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Carl, First);
        Enter(batch, Bob, Second);
        batch.Publish();
        Dfo.Server.Application.Commands.IProtocolCommand move = new Dfo.Server.Protocol.Game.DungeonEntry.GameMoveMapCommand(new(Connection(Alice)), null!);
        var entered = Signal();
        var release = Signal();
        var first = Run(executor, Alice, move.Access, async _ =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
            OwnershipChanges.Current!.Advanced(Alice.CharacterId, First);
            OwnershipChanges.Current!.Advanced(Carl.CharacterId, First);
        });
        await entered.Task.WaitAsync(ExecutionTest.Patience);
        var peer = Run(executor, Carl, GameplayAccess.RoomReady, _ =>
        {
            Assert.True(release.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        try
        {
            await Run(executor, Bob, GameplayAccess.RoomKill, _ => ValueTask.CompletedTask)
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(peer.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(first, peer).WaitAsync(ExecutionTest.Patience);
    }

    [Fact]
    public async Task RouterKeepsReadingWhileGlobalWorkHoldsTheExecutionFence()
    {
        await using var executor = new GameplayExecutor(new RecordingExecutionLogger<GameplayExecutor>(),
            Layout with { RoomWrites = true, Fixed = true });
        World(executor.Ownership);
        var entered = Signal();
        var release = Signal();
        var global = executor.RunAsync(ExecutionTest.Work(async _ =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
            return true;
        }), default).AsTask();
        await entered.Task.WaitAsync(ExecutionTest.Patience);
        var next = Run(executor, Carl, GameplayAccess.TownStep, _ =>
        {
            Assert.True(release.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (executor.Routed != 2) await Task.Delay(1, timeout.Token);
            Assert.False(next.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(next, global).WaitAsync(ExecutionTest.Patience);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnContinuesOnTownWorkerAndPublishesPartyBeforeOutboxEvenOnFailure(bool split)
    {
        await using var executor = split ? Configured("C") : Start(true);
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, First);
        batch.Publish();
        var ticket = world.Capture(Alice.ConnectionId)!;
        var outbox = false;
        var exit = Run(executor, Alice, GameplayAccess.ReturnConfirmation, async _ =>
        {
            var owner = OwnershipChanges.Current!;
            Assert.Equal(Layout.Select(world, Connection(Alice), ticket), owner.Worker);
            owner.Dungeon(Alice.CharacterId, null);
            owner.Dungeon(Bob.CharacterId, null);
            GameplayJob.OnEnd("return", _ =>
            {
                outbox = world.Capture(Alice.ConnectionId)!.Scene.Kind == SceneKind.Town
                    && world.Capture(Bob.ConnectionId)!.Scene.Kind == SceneKind.Town;
                return null;
            });
            await TownHandoff.SwitchAsync();
            Assert.Same(owner, OwnershipChanges.Current);
            Assert.Equal(1, owner.Worker);
            Assert.False(world.IsCurrent(ticket));
            throw new IOException("projection failed after committed exit");
        });
        await Assert.ThrowsAsync<IOException>(() => exit.WaitAsync(ExecutionTest.Patience));
        Assert.True(outbox);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(2, true)]
    [InlineData(2, true, true)]
    public async Task ReceivingTownDoesNotBlockAnotherDungeonOrInvalidateItsTicket(int rooms, bool split = false, bool prepare = false)
    {
        await using var executor = split ? Configured("C", "Gameplay:SelectionPreparation", prepare.ToString()) : new GameplayExecutor(new RecordingExecutionLogger<GameplayExecutor>(),
            Layout with { Rooms = rooms, RoomWrites = true, Fixed = true });
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, First);
        Enter(batch, Carl, Second);
        batch.Publish();
        var other = world.Capture(Carl.ConnectionId)!;
        var entered = Signal();
        var release = Signal();
        var returning = Run(executor, Alice, GameplayAccess.ReturnConfirmation, async _ =>
        {
            var owner = OwnershipChanges.Current!;
            owner.Dungeon(Alice.CharacterId, null);
            owner.Dungeon(Bob.CharacterId, null);
            await TownHandoff.SwitchAsync();
            entered.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await entered.Task.WaitAsync(ExecutionTest.Patience);
        try
        {
            await Run(executor, Carl, GameplayAccess.RoomKill, _ =>
            {
                Assert.False(OwnershipChanges.Current!.StaleInput);
                Assert.True(world.IsCurrent(other));
                return ValueTask.CompletedTask;
            }).WaitAsync(TimeSpan.FromSeconds(2));
            var stale = Run(executor, Bob, GameplayAccess.RoomReady, _ =>
            {
                Assert.True(OwnershipChanges.Current!.StaleInput);
                Assert.Equal(SceneKind.Town, world.Capture(Bob.ConnectionId)!.Scene.Kind);
                return ValueTask.CompletedTask;
            });
            var late = Run(executor, Bob, GameplayAccess.ReturnConfirmation, _ =>
            {
                Assert.False(OwnershipChanges.Current!.StaleInput);
                Assert.Equal(SceneKind.Town, world.Capture(Bob.ConnectionId)!.Scene.Kind);
                return ValueTask.CompletedTask;
            });
            var disconnect = executor.RunAsync(ExecutionTest.Work(_ =>
            {
                OwnershipChanges.Current!.Release(Bob);
                return ValueTask.FromResult(true);
            }), default).AsTask();
            var stopping = executor.StopAsync(default).AsTask();
            Assert.False(disconnect.IsCompleted);
            Assert.False(stopping.IsCompleted);
            release.TrySetResult();
            await Task.WhenAll(returning, stale, late, disconnect, stopping).WaitAsync(ExecutionTest.Patience);
            Assert.Null(world.Capture(Bob.ConnectionId));
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public void FrozenPartyCannotBeWrittenOrAcceptedTwiceAndOldTownTicketNeverRevives()
    {
        var world = World();
        var old = world.Capture(Alice.ConnectionId)!;
        var other = world.Capture(Bob.ConnectionId)!;
        var move = world.Begin(true);
        Enter(move, Alice, First);
        Enter(move, Bob, First);
        Assert.True(world.IsCurrent(old));
        move.Take();
        Assert.False(world.IsCurrent(old));
        Assert.False(world.IsCurrent(other));
        Assert.Throws<InvalidOperationException>(() => move.Release(Alice));
        move.Accept();
        Assert.Throws<InvalidOperationException>(move.Accept);
        var room = world.Capture(Alice.ConnectionId)!;
        Assert.Equal(room.Scene, world.Capture(Bob.ConnectionId)!.Scene);
        Assert.True(world.IsCurrent(room));
        var back = world.Begin(true);
        back.Dungeon(Alice.CharacterId, null);
        back.Publish();
        Assert.False(world.IsCurrent(old));
        Assert.False(world.IsCurrent(room));
        Assert.Equal(old.Scene, world.Capture(Alice.ConnectionId)!.Scene);
        Assert.True(world.IsCurrent(world.Capture(Bob.ConnectionId)!));
    }

    [Fact]
    public void DisconnectOfOldGenerationCannotReleaseReplacementOrRollbackATransfer()
    {
        var world = World();
        var old = world.Capture(Alice.ConnectionId)!;
        var abandoned = world.Begin(true);
        Enter(abandoned, Alice, First);
        var replacement = Alice with { ConnectionGeneration = 2, ConnectionId = new("replacement") };
        var select = world.Begin(true);
        select.Bind(replacement);
        select.Release(Alice);
        select.Publish();
        Assert.Throws<InvalidOperationException>(abandoned.Take);
        Assert.Null(world.Capture(Alice.ConnectionId));
        Assert.False(world.IsCurrent(old));
        Assert.Equal(replacement, world.Capture(replacement.ConnectionId)!.Session);
    }

    [Fact]
    public void ChannelAndInstanceDetermineTheLaneAcrossTownTowerAndDuel()
    {
        var world = World();
        int Lane(SelectedSessionIdentity member) =>
            Layout.Select(world, Connection(member), world.Capture(member.ConnectionId));
        Assert.Equal(1, Lane(Alice));
        Assert.Equal(Lane(Alice), Lane(Bob));
        Assert.NotEqual(Lane(Alice), Lane(Carl));
        foreach (var mode in Enum.GetValues<DungeonParticipationMode>())
        {
            var enter = world.Begin(true);
            enter.Dungeon(Alice.CharacterId, new(mode, Second));
            enter.Dungeon(Carl.CharacterId, new(mode, Second));
            enter.Publish();
            Assert.Equal(Lane(Alice), Lane(Carl));
            Assert.True(Lane(Alice) > Layout.Towns);
        }
        var duel = world.Begin(true);
        duel.Dungeon(Alice.CharacterId, null);
        duel.Duel(Alice.CharacterId, First);
        duel.Duel(Bob.CharacterId, First);
        duel.Publish();
        var seat = world.Capture(Alice.ConnectionId)!;
        Assert.Equal(SceneKind.Duel, seat.Scene.Kind);
        var ready = world.Begin(true);
        ready.Duel(Alice.CharacterId, First);
        ready.Publish();
        Assert.True(world.IsCurrent(seat));
        Assert.Equal(Lane(Alice), Lane(Bob));
        Assert.NotEqual(Lane(Alice), Lane(Carl));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DifferentLanesOverlapButPartyAndGlobalWorkAreOrdered(bool rooms)
    {
        await using var executor = Start();
        var world = World(executor.Ownership);
        if (rooms)
        {
            var move = world.Begin(true);
            Enter(move, Alice, First);
            Enter(move, Bob, First);
            Enter(move, Carl, Second);
            move.Publish();
        }
        var local = rooms ? GameplayAccess.RoomReady : GameplayAccess.TownStep;
        var release = Signal();
        var running = Signal();
        var first = Run(executor, Alice, local, async _ =>
        {
            running.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await running.Task.WaitAsync(ExecutionTest.Patience);
        var second = Run(executor, Bob, local, _ => ValueTask.CompletedTask);
        await Run(executor, Carl, local, _ => ValueTask.CompletedTask).WaitAsync(ExecutionTest.Patience);
        Assert.False(second.IsCompleted);
        var global = executor.RunAsync(ExecutionTest.Work(_ => ValueTask.FromResult(true)), default).AsTask();
        Assert.False(global.IsCompleted);
        var stopping = executor.StopAsync(default).AsTask();
        Assert.False(stopping.IsCompleted);
        release.SetResult();
        await Task.WhenAll(first, second, global, stopping).WaitAsync(ExecutionTest.Patience);
        Assert.Equal(2, executor.PeakParallelism);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommittedTransferPrecedesOutboxAndQueuedOldInputIsStaleEvenAfterBodyFailure(bool fixedRouting)
    {
        await using var executor = Start(fixedRouting);
        var world = World(executor.Ownership);
        var started = Signal();
        var release = Signal();
        var observed = false;
        var move = Run(executor, Alice, GameplayAccess.Exclusive, async _ =>
        {
            Enter(OwnershipChanges.Current!, Alice, First);
            GameplayJob.OnEnd("observe route", _ =>
            {
                observed = world.Capture(Alice.ConnectionId)?.Scene.Instance == First;
                return null;
            });
            started.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
            throw new IOException("projection failed after commit");
        });
        await started.Task.WaitAsync(ExecutionTest.Patience);
        var old = Run(executor, Alice, GameplayAccess.TownStep, _ =>
        {
            Assert.True(OwnershipChanges.Current!.StaleInput);
            return ValueTask.CompletedTask;
        });
        release.SetResult();
        await Assert.ThrowsAsync<IOException>(() => move);
        await old;
        Assert.True(observed);
        await Run(executor, Alice, GameplayAccess.RoomReady, _ =>
        {
            Assert.False(OwnershipChanges.Current!.StaleInput);
            return ValueTask.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualParticipationOnlyPublishesCommittedPartyAndHandlesLateReturnBeforeDisconnect(bool fixedRouting)
    {
        await using var executor = Start(fixedRouting);
        var world = World(executor.Ownership);
        var scope = TestRequired.TransactionScope();
        var store = new DungeonParticipationDomainService(scope,
            new CharacterActivityStore(scope, TestRequired.Absent<ISelectedSessionDomainService>((_, _) => null)));
        var run = new DungeonParticipationOwner(DungeonParticipationMode.Ordinary, First);
        async ValueTask Claim(bool commit)
        {
            await using var tx = scope.Begin();
            Assert.True(store.TryClaim([Alice.CharacterId, Bob.CharacterId], run));
            if (commit) await tx.CommitAsync(default);
        }
        await Run(executor, Alice, GameplayAccess.Exclusive, _ => Claim(false));
        Assert.Null(store.Find(Alice.CharacterId));
        Assert.Equal(SceneKind.Town, world.Capture(Alice.ConnectionId)!.Scene.Kind);
        await Run(executor, Alice, GameplayAccess.Exclusive, _ => Claim(true));
        Assert.Equal(First, world.Capture(Bob.ConnectionId)!.Scene.Instance);
        var started = Signal();
        var release = Signal();
        var exit = Run(executor, Alice, GameplayAccess.Exclusive, async _ =>
        {
            await using var tx = scope.Begin();
            store.Release(Alice.CharacterId, run);
            store.Release(Bob.CharacterId, run);
            await tx.CommitAsync(default);
            started.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await started.Task.WaitAsync(ExecutionTest.Patience);
        var late = Run(executor, Bob, GameplayAccess.ReturnConfirmation, _ =>
        {
            Assert.False(OwnershipChanges.Current!.StaleInput);
            Assert.Null(store.Find(Bob.CharacterId));
            Assert.Equal(SceneKind.Town, world.Capture(Bob.ConnectionId)!.Scene.Kind);
            return ValueTask.CompletedTask;
        });
        var disconnect = executor.RunAsync(ExecutionTest.Work(_ =>
        {
            OwnershipChanges.Current!.Release(Bob);
            return ValueTask.FromResult(true);
        }), default).AsTask();
        release.SetResult();
        await Task.WhenAll(exit, late, disconnect).WaitAsync(ExecutionTest.Patience);
        Assert.Null(world.Capture(Bob.ConnectionId));
        Assert.Equal(SceneKind.Town, world.Capture(Alice.ConnectionId)!.Scene.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoomKillsOverlapAcrossRunsButNeverPassThePreviousKillOrPickupInOneRun(bool fixedRouting)
    {
        await using var executor = new GameplayExecutor(new RecordingExecutionLogger<GameplayExecutor>(),
            Layout with { RoomWrites = true, Fixed = fixedRouting });
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, Second);
        Enter(batch, Carl, First);
        batch.Publish();
        var entered = Signal();
        var release = Signal();
        var writer = Run(executor, Alice, GameplayAccess.RoomKill, async _ =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await entered.Task.WaitAsync(ExecutionTest.Patience);
        var same = Run(executor, Carl, GameplayAccess.RoomKill, _ => ValueTask.CompletedTask);
        try
        {
            await Run(executor, Bob, GameplayAccess.RoomKill, _ => ValueTask.CompletedTask)
                .WaitAsync(ExecutionTest.Patience);
            Assert.False(same.IsCompleted);
            var pickup = Run(executor, Bob, GameplayAccess.CombatWrite, _ =>
            {
                Assert.True(release.Task.IsCompleted);
                return ValueTask.CompletedTask;
            });
            release.SetResult();
            await Task.WhenAll(writer, same, pickup).WaitAsync(ExecutionTest.Patience);
        }
        finally { release.TrySetResult(); }
    }

    [Theory]
    [InlineData(GameplayAccess.CombatWrite, false)]
    [InlineData(GameplayAccess.RoomKill, false)]
    [InlineData(GameplayAccess.CombatWrite, true)]
    public async Task OnlyOneCombatWriterCanRunAndCancelledInputDoesNotStrandTheNextJob(GameplayAccess access, bool fixedRouting)
    {
        await using var executor = Start(fixedRouting);
        var world = World(executor.Ownership);
        var batch = world.Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Bob, Second);
        batch.Publish();
        var entered = Signal();
        var release = Signal();
        var writer = Run(executor, Alice, access, async _ =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await entered.Task.WaitAsync(ExecutionTest.Patience);
        using var cancel = new CancellationTokenSource();
        var skipped = Run(executor, Bob, access, _ => throw new InvalidOperationException(), cancel.Token);
        var another = Run(executor, Bob, access, _ =>
        {
            Assert.True(release.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => skipped);
        await Run(executor, Carl, GameplayAccess.TownStep, _ => ValueTask.CompletedTask).WaitAsync(ExecutionTest.Patience);
        Assert.False(another.IsCompleted);
        release.SetResult();
        await Task.WhenAll(writer, another).WaitAsync(ExecutionTest.Patience);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, "B")]
    [InlineData(true, "C")]
    public async Task ForcedStopRejectsBothTheLaneBacklogAndTheGlobalJobWaitingForIt(bool fixedRouting, string? mode = null)
    {
        await using var executor = new GameplayExecutor(new RecordingExecutionLogger<GameplayExecutor>(),
            Layout with { RoomWrites = fixedRouting, Fixed = fixedRouting,
                Model = mode switch { "B" => OwnerModel.Single, "C" => OwnerModel.Split, _ => OwnerModel.Legacy } })
            { DisposeTimeout = TimeSpan.FromMilliseconds(100) };
        World(executor.Ownership);
        var running = Signal();
        var release = Signal();
        var blocked = Run(executor, Alice, GameplayAccess.TownStep, async _ =>
        {
            running.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await running.Task.WaitAsync(ExecutionTest.Patience);
        var queued = Run(executor, Bob, GameplayAccess.TownStep, _ => throw new InvalidOperationException());
        var global = Run(executor, Carl, GameplayAccess.Exclusive, _ => throw new InvalidOperationException());
        try
        {
            await executor.DisposeAsync();
            await Assert.ThrowsAsync<GameplayExecutorStoppedException>(() => queued.WaitAsync(ExecutionTest.Patience));
            await Assert.ThrowsAsync<GameplayExecutorStoppedException>(() => global.WaitAsync(ExecutionTest.Patience));
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(blocked, executor.Completion).WaitAsync(ExecutionTest.Patience);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedTransferFromAParallelJobStopsAdmissionEvenIfTheGuardIsCaught(bool fixedRouting)
    {
        await using var executor = Start(fixedRouting);
        World(executor.Ownership);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(executor, Alice, GameplayAccess.TownStep, _ =>
        {
            Assert.Throws<InvalidOperationException>(() => OwnershipChanges.Current!.Release(Alice));
            return ValueTask.CompletedTask;
        }));
        await executor.Completion.WaitAsync(ExecutionTest.Patience);
        await Assert.ThrowsAsync<GameplayExecutorStoppedException>(() =>
            Run(executor, Alice, GameplayAccess.Exclusive, _ => ValueTask.CompletedTask));
    }

    [Fact]
    public async Task ActualDuelSeatCommitTransfersTheGuestButReadyDoesNotRevokeEitherTicket()
    {
        var scope = TestRequired.TransactionScope();
        var fixture = new PvpRoomFixture(scope);
        var host = fixture.Join(1);
        var guest = fixture.Join(2);
        await using var executor = Start();
        var world = executor.Ownership!;
        var start = world.Begin(true);
        start.Bind(host);
        start.Bind(guest);
        start.Publish();
        await Run(executor, host, GameplayAccess.Exclusive, async ct =>
        {
            await using var tx = scope.Begin();
            Assert.IsType<PvpRoomOutcome.Changed>(await fixture.Rooms.CreateAsync(PvpRoomFixture.Creation(host), ct));
            await tx.CommitAsync(ct);
        });
        var hostTicket = world.Capture(host.ConnectionId)!;
        var room = fixture.Rooms.FindSeated(host.CharacterId)!;
        Assert.Equal(room.Id.Value, hostTicket.Scene.Instance);
        await Run(executor, guest, GameplayAccess.Exclusive, async ct =>
        {
            await using var tx = scope.Begin();
            Assert.IsType<PvpRoomOutcome.Changed>(await fixture.Rooms.EnterAsync(guest, room.Number, null, ct));
            await tx.CommitAsync(ct);
        });
        var guestTicket = world.Capture(guest.ConnectionId)!;
        Assert.Equal(hostTicket.Scene, guestTicket.Scene);
        await Run(executor, guest, GameplayAccess.Exclusive, async ct =>
        {
            await using var tx = scope.Begin();
            Assert.IsType<PvpRoomOutcome.Changed>(await fixture.Rooms.SetReadyAsync(guest, true, ct));
            await tx.CommitAsync(ct);
        });
        Assert.True(world.IsCurrent(hostTicket));
        Assert.True(world.IsCurrent(guestTicket));
    }

    [Fact]
    public void UnsafeConfigurationIsRejected()
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gameplay:Partitioned"] = "true",
            ["Database:BufferedWrites"] = "true"
        }).Build();
        Assert.Throws<InvalidOperationException>(() => WorkerLayout.Configure(new ServiceCollection(), settings));
        settings["Database:BufferedWrites"] = "false";
        settings["Gameplay:Partitioned"] = "false";
        settings["Database:RoomWrites"] = "true";
        Assert.Throws<InvalidOperationException>(() => WorkerLayout.Configure(new ServiceCollection(), settings));
        settings["Gameplay:Partitioned"] = "true";
        settings["Database:RoomWrites"] = "false";
        settings["Gameplay:FixedWorkers"] = "true";
        Assert.Throws<InvalidOperationException>(() => WorkerLayout.Configure(new ServiceCollection(), settings));
        settings["Database:RoomWrites"] = "true";
        settings["Gameplay:RoomWorkers"] = "0";
        Assert.Throws<InvalidOperationException>(() => WorkerLayout.Configure(new ServiceCollection(), settings));
    }
}
