using System.Collections.Concurrent;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Application.Execution;

namespace Dfo.Server.Application.Tests.Execution;

public sealed partial class GameplayOwnershipTests
{
    [Theory]
    [InlineData("B")]
    [InlineData("C")]
    public async Task Admission_orders_each_source_and_drains_cancelled_work(string mode)
    {
        await using var executor = Configured(mode);
        var begin = Signal();
        var allow = Signal();
        var log = new ConcurrentQueue<(int, int)>();
        Task Submit(bool delivery, int n, CancellationToken token = default) =>
            executor.RunAsync(new GameplayWork(GameplayShardKey.World,
                GameplayCallChain.NewRoot(delivery ? GameplayCallSource.Event : GameplayCallSource.Timer),
                "window", _ =>
                {
                    log.Enqueue((delivery ? 1 : 0, n));
                    return ValueTask.CompletedTask;
                }), token).AsTask();

        var first = executor.RunAsync(new GameplayWork(GameplayShardKey.World,
            GameplayCallChain.NewRoot(GameplayCallSource.Timer), "pause", async _ =>
            {
                begin.SetResult();
                await allow.Task;
            }), default).AsTask();
        await begin.Task.WaitAsync(ExecutionTest.Patience);
        using var cancel = new CancellationTokenSource();
        var ordinary = Enumerable.Range(0, 256).Select(i => Submit(false, i)).ToArray();
        var waiting = Submit(true, -1, cancel.Token);
        var events = Enumerable.Range(0, 40).Select(i => Submit(true, i)).ToArray();
        cancel.Cancel();
        allow.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await Task.WhenAll(ordinary.Concat(events).Append(first)).WaitAsync(ExecutionTest.Patience);
        Assert.Equal(Enumerable.Range(0, 256), log.Where(x => x.Item1 == 0).Select(x => x.Item2));
        Assert.Equal(Enumerable.Range(0, 40), log.Where(x => x.Item1 == 1).Select(x => x.Item2));
        if (int.TryParse(Environment.GetEnvironmentVariable("LAB_ADMISSION"), out var width) && width is > 0 and <= 64
            && Environment.GetEnvironmentVariable("LAB_RATIO") == "2")
            Assert.InRange(Array.IndexOf(log.ToArray(), (1, 0)), 0, width + 6);
    }
}
