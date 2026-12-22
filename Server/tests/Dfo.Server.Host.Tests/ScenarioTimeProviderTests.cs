
using Dfo.Server.Host.Clock;
using Microsoft.Extensions.Configuration;

namespace Dfo.Server.Host.Tests;

[Trait("Category", "Unit")]
public sealed class ScenarioTimeProviderTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 5, 59, 50, TimeSpan.FromHours(8));
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Wall_time_elapsed_delays_and_periodic_timer_move_together()
    {
        using var clock = new ScenarioTimeProvider(Start, paused: true);
        var timestamp = clock.GetTimestamp();
        using var periodic = new PeriodicTimer(TimeSpan.FromMilliseconds(50), clock);
        var tick = periodic.WaitForNextTickAsync().AsTask();
        var delay = Task.Delay(TimeSpan.FromSeconds(10), clock);
        clock.Advance(TimeSpan.FromMilliseconds(49));
        Assert.False(tick.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await tick.WaitAsync(Bound));

        var nextTick = periodic.WaitForNextTickAsync().AsTask();
        clock.Set(Start.AddSeconds(10));
        Assert.True(await nextTick.WaitAsync(Bound));
        await delay.WaitAsync(Bound);
        Assert.Equal(TimeSpan.FromSeconds(10), clock.GetElapsedTime(timestamp));
        Assert.Equal(Start.AddSeconds(10).ToUniversalTime(), clock.GetUtcNow());
        Assert.Equal(TimeSpan.Zero, clock.GetUtcNow().Offset);

        var afterJump = periodic.WaitForNextTickAsync().AsTask();
        clock.Advance(TimeSpan.FromDays(10));
        Assert.True(await afterJump.WaitAsync(Bound));
        var afterOneWake = periodic.WaitForNextTickAsync().AsTask();
        clock.Advance(TimeSpan.Zero);
        clock.Advance(TimeSpan.FromMilliseconds(49));
        Assert.False(afterOneWake.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await afterOneWake.WaitAsync(Bound));

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Set(Start));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.MaxValue));
    }

    [Fact]
    public async Task Pause_and_resume_keep_the_remaining_time_and_run_at_real_speed()
    {
        using var clock = new ScenarioTimeProvider(Start, paused: false);
        var frozen = clock.SetPaused(true);
        var delayed = Task.Delay(TimeSpan.FromSeconds(2), clock);
        clock.Advance(TimeSpan.FromMilliseconds(1900));
        var adjusted = clock.Read();
        Assert.Equal(frozen.UtcNow.AddMilliseconds(1900), adjusted.UtcNow);
        Assert.False(delayed.IsCompleted);
        var resumed = clock.SetPaused(false);
        Assert.Equal(adjusted.UtcNow, resumed.UtcNow);
        await delayed.WaitAsync(Bound);
        Assert.True(clock.GetUtcNow() >= adjusted.UtcNow.AddMilliseconds(100));
        Assert.True(clock.SetPaused(true).Paused);
    }

    [Fact]
    public async Task Change_cancellation_and_disposal_cover_disabled_and_in_flight_timers()
    {
        using var clock = new ScenarioTimeProvider(Start, paused: true);
        using var canceled = new CancellationTokenSource();
        var delay = Task.Delay(TimeSpan.FromSeconds(10), clock, canceled.Token);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delay.WaitAsync(Bound));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var calls = 0;
        await using var timer = clock.CreateTimer(_ =>
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            release.Wait(Bound);
        }, null, Timeout.InfiniteTimeSpan, TimeSpan.FromMilliseconds(50));
        try
        {
            clock.Advance(TimeSpan.FromDays(10));
            Assert.False(entered.Task.IsCompleted);
            Assert.True(timer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(50)));
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.False(entered.Task.IsCompleted);
            Assert.True(timer.Change(TimeSpan.Zero, TimeSpan.FromMilliseconds(50)));
            await entered.Task.WaitAsync(Bound);
            clock.Advance(TimeSpan.FromDays(10));

            var drained = timer.DisposeAsync().AsTask();
            Assert.False(drained.IsCompleted);
            Assert.False(timer.Change(TimeSpan.Zero, TimeSpan.Zero));
            release.Set();
            await drained.WaitAsync(Bound);
            Assert.Equal(1, calls);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public void Stopped_clock_disarms_its_timers_and_rejects_changes()
    {
        var clock = new ScenarioTimeProvider(Start, paused: true);
        using var timer = clock.CreateTimer(_ => throw new InvalidOperationException(), null,
            TimeSpan.FromSeconds(1), TimeSpan.Zero);
        clock.Dispose();
        Assert.False(timer.Change(TimeSpan.Zero, TimeSpan.Zero));
        Assert.Throws<ObjectDisposedException>(() => clock.Advance(TimeSpan.FromSeconds(5)));
        Assert.Throws<ObjectDisposedException>(() => clock.CreateTimer(_ => { }, null, TimeSpan.Zero, TimeSpan.Zero));
        Assert.Equal(Start, clock.GetUtcNow());
    }

    [Theory]
    [InlineData("Clock:Mode", "automatic")]
    [InlineData("Clock:Instance", "production")]
    [InlineData("Clock:InitialTime", "2026-12-22T05:59:50+08:00")]
    [InlineData("Clock:Mode", "test")]
    [InlineData("Clock:Unexpected", "true")]
    public void Incomplete_or_conflicting_clock_configuration_fails(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        Assert.Throws<InvalidOperationException>(() => ClockSettings.From(configuration));
    }
}
