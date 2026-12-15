using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.Execution;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Execution;

public sealed partial class GameplayOwnershipTests
{
    [Fact]
    public void InvalidPreparationConfigurationIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => Configured("C", "Gameplay:SelectionPreparation", "unknown"));
    }

    [Fact]
    public async Task FailedSnapshotWaitsForAdmittedMovementBeforeResumingCleanup()
    {
        await using var executor = Configured("C", "Gameplay:SelectionPreparation", "true");
        World(executor.Ownership);
        var reading = Signal();
        var admitted = Signal();
        var failed = Signal();
        var finish = Signal();
        var moveDone = false;
        var selection = Run(executor, Alice, GameplayAccess.SelectCharacter, async _ =>
        {
            try
            {
                await SelectionPreparation.Current!.ReadAsync<bool>(Alice, async () =>
                {
                    reading.SetResult();
                    await admitted.Task.WaitAsync(ExecutionTest.Patience);
                    failed.SetResult();
                    throw new IOException("snapshot failed");
                });
            }
            finally
            {
                Assert.True(moveDone);
                OwnershipChanges.Current!.Release(Alice);
            }
        });
        await reading.Task.WaitAsync(ExecutionTest.Patience);
        var moving = Run(executor, Carl, GameplayAccess.TownStep, async _ =>
        {
            admitted.SetResult();
            await finish.Task.WaitAsync(ExecutionTest.Patience);
            moveDone = true;
        });
        try
        {
            await failed.Task.WaitAsync(ExecutionTest.Patience);
            Assert.False(selection.IsCompleted);
        }
        finally { finish.TrySetResult(); }
        await moving.WaitAsync(ExecutionTest.Patience);
        await Assert.ThrowsAsync<IOException>(() => selection.WaitAsync(ExecutionTest.Patience));
        Assert.Null(executor.Ownership!.Capture(Alice.ConnectionId));
    }

    [Theory]
    [InlineData("B")]
    [InlineData("C")]
    public async Task SelectionReadersCanFinishInReverseOrderWithoutOverwritingBindingsOrEscapingShutdown(string mode)
    {
        await using var executor = Configured(mode, "Gameplay:SelectionPreparation", "true");
        var world = World(executor.Ownership);
        var reading = Signal();
        var finish = Signal();
        Task Select(SelectedSessionIdentity session) => Run(executor, session, GameplayAccess.SelectCharacter, async _ =>
        {
            var changes = OwnershipChanges.Current!;
            changes.Release(session);
            await SelectionPreparation.Current!.ReadAsync(session, async () =>
            {
                Assert.Null(world.Capture(session.ConnectionId));
                if (session == Alice)
                {
                    reading.SetResult();
                    await finish.Task.WaitAsync(ExecutionTest.Patience);
                }
                return true;
            });
            changes.Bind(session);
        });
        var first = Select(Alice);
        await reading.Task.WaitAsync(ExecutionTest.Patience);
        var second = Select(Bob);
        var shared = Run(executor, Carl, GameplayAccess.Exclusive, _ =>
        {
            Assert.NotNull(world.Capture(Alice.ConnectionId));
            return ValueTask.CompletedTask;
        });
        var stop = executor.StopAsync(default).AsTask();
        try
        {
            await second.WaitAsync(ExecutionTest.Patience);
            Assert.False(first.IsCompleted || shared.IsCompleted || stop.IsCompleted);
        }
        finally { finish.TrySetResult(); }
        await Task.WhenAll(first, shared, stop).WaitAsync(ExecutionTest.Patience);
        Assert.Equal(Alice, world.Capture(Alice.ConnectionId)!.Session);
        Assert.Equal(Bob, world.Capture(Bob.ConnectionId)!.Session);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectionRefusesPendingWritesOnEitherSideOfTheSnapshot(bool pending)
    {
        var reads = 0;
        var buffer = TestRequired.Absent<IBufferedPersistence>((method, _) =>
            method.Name == nameof(IBufferedPersistence.HasPending) ? pending : null);
        await using var executor = Configured("C", "Gameplay:SelectionPreparation", "true", buffer);
        World(executor.Ownership);
        var expectedReads = pending ? 0 : 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(executor, Alice, GameplayAccess.SelectCharacter, async _ =>
        {
            await SelectionPreparation.Current!.ReadAsync(Alice, () =>
            {
                reads++;
                pending = true;
                return ValueTask.FromResult(true);
            });
        }));
        Assert.Equal(expectedReads, reads);
        await Run(executor, Bob, GameplayAccess.Exclusive, _ => ValueTask.CompletedTask).WaitAsync(ExecutionTest.Patience);
    }
}
