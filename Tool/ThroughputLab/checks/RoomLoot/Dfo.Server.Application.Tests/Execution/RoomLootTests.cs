using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Application.Execution;
using Dfo.Server.Data.World;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Testing;
namespace Dfo.Server.Application.Tests.Execution;

public sealed partial class GameplayOwnershipTests
{
    [Fact]
    public async Task RoomLoot_Open_run_waits_for_prior_kill_but_a_disjoint_run_can_pick_up()
    {
        await using var executor = Configured("C");
        var batch = World(executor.Ownership).Begin(true);
        Enter(batch, Alice, First);
        Enter(batch, Carl, First);
        Enter(batch, Bob, Second);
        batch.Publish();
        var busy = Signal();
        var release = Signal();
        var kill = Run(executor,Alice,GameplayAccess.RoomKill, async _ =>
        {
            busy.SetResult();
            await release.Task.WaitAsync(ExecutionTest.Patience);
        });
        await busy.Task.WaitAsync(ExecutionTest.Patience);
        var next = Run(executor,Carl,GameplayAccess.RoomLoot, _ =>
        {
            Assert.True(release.Task.IsCompleted);
            return ValueTask.CompletedTask;
        });
        try
        {
            await Run(executor,Bob,GameplayAccess.RoomLoot, _=> ValueTask.CompletedTask)
                .WaitAsync(ExecutionTest.Patience/2);
            Assert.False(next.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(kill,next).WaitAsync(ExecutionTest.Patience);
    }

    [Theory]
    [InlineData("B")]
    [InlineData("C")]
    public async Task RoomLoot_While_waiting_for_storage_releases_lane_but_preserves_room_and_shared_boundaries(string model)
    {
        await using var executor = Configured(model);
        var batch = World(executor.Ownership).Begin(true);
        Enter(batch,Alice,First);
        Enter(batch,Carl,First);
        Enter(batch,Bob,new Guid(4,0,0,new byte[8]));
        batch.Publish();
        var buffer = new SqliteWriteBuffer(null!,TimeProvider.System,rooms:true);
        await buffer.Writer!.WaitAsync();
        var started = Signal();
        var settled = false;
        var pickup = Run(executor,Alice,GameplayAccess.RoomLoot,async ct=>
        {
            var db = new SqliteDatabaseParticipant(":memory:",buffer:buffer);
            started.SetResult();
            await db.ReserveAsync(ct);
            await db.RollbackAsync(default);
            settled=true;
        });
        await started.Task.WaitAsync(ExecutionTest.Patience);
        Task? next=null;
        Task? shared=null;
        try
        {
            next = Run(executor,Carl,GameplayAccess.RoomMove,_=>
            {
                Assert.True(settled);return ValueTask.CompletedTask;
            });
            await Run(executor,Bob,GameplayAccess.RoomKill,_=> ValueTask.CompletedTask).WaitAsync(ExecutionTest.Patience/2);
            shared=Run(executor,Bob,GameplayAccess.CombatWrite,_=>
            {
                Assert.True(settled);return ValueTask.CompletedTask;
            });
            Assert.False(next.IsCompleted || shared.IsCompleted);
        }
        finally { buffer.Writer.Release(); }
        await Task.WhenAll(pickup,next!,shared!).WaitAsync(ExecutionTest.Patience);
        Assert.Equal(1,buffer.Writer.CurrentCount);
    }
}
