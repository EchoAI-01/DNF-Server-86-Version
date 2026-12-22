
using System.IO.Pipes;
using Dfo.Server.Host.Clock;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Host.Tests;

[Trait("Category", "Unit")]
public sealed class ClockControlTests
{
    [Fact]
    public async Task A_client_that_disconnects_before_the_host_is_ready_does_not_strand_the_listener()
    {
        var instance = Guid.NewGuid().ToString("N");
        var initial = new DateTimeOffset(2026, 12, 22, 6, 0, 0, TimeSpan.Zero);
        using var lifetime = new DelayedStart();
        using var clock = new ScenarioTimeProvider(initial, paused: true);
        using var service = new ClockControl(new(instance, initial, true), clock, lifetime, NullLogger<ClockControl>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await service.StartAsync(timeout.Token);
        try
        {
            await using (var early = new NamedPipeClientStream(".", ClockSettings.PipeName(instance), PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await early.ConnectAsync(timeout.Token);
                // Close before signaling readiness, so the Windows server has never called ConnectNamedPipe.
            }

            lifetime.Ready();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await ClockControl.RunCliAsync(["clock", "--instance", instance, "now"], stdout, stderr);
            Assert.True(exit == 0, stderr.ToString());
            Assert.Contains("2026-12-22T06:00:00+00:00", stdout.ToString());
        }
        finally
        {
            await service.StopAsync(timeout.Token);
        }
    }

    private sealed class DelayedStart : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource started = new();
        public CancellationToken ApplicationStarted => started.Token;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => throw new NotSupportedException();
        public void Ready() => started.Cancel();
        public void Dispose() => started.Dispose();
    }
}
