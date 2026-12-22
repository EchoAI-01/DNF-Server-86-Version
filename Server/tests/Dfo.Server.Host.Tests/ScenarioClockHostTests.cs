using System.IO.Pipes;

using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Abstractions.Timing;
using Dfo.Server.Data.Networking;
using Dfo.Server.Host.Clock;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Host.Tests;

public sealed class ScenarioClockHostTests
{
    private const string Initial = "2026-12-22T05:59:50+08:00";

    [Fact]
    public void Host_uses_one_business_clock_and_the_configured_reset_rule()
    {
        using var live = ProductionComposition.Build();
        using var test = ProductionComposition.Build(hostArgs:
            ["--Clock:Mode=test", "--Clock:Instance=day-boundary", $"--Clock:InitialTime={Initial}", "--Clock:StartPaused=true"]);
        Assert.Same(TimeProvider.System, live.Provider.GetRequiredService<TimeProvider>());
        Assert.Same(TimeProvider.System, test.Provider.GetRequiredKeyedService<TimeProvider>(InfrastructureTime.Key));
        var clock = Assert.IsType<ScenarioTimeProvider>(test.Provider.GetRequiredService<TimeProvider>());
        Assert.Same(clock, test.Provider.GetRequiredService<TimeProvider>());
        var days = test.Provider.GetRequiredService<IDailyResetRuleService>();
        Assert.Equal(new DateOnly(2026, 12, 21), days.PeriodDay(clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(new DateOnly(2026, 12, 21), days.PeriodDay(clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new DateOnly(2026, 12, 22), days.PeriodDay(clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(new DateOnly(2026, 12, 22), days.PeriodDay(clock.GetUtcNow()));
        clock.Advance(TimeSpan.FromDays(10));
        Assert.Equal(new DateOnly(2027, 1, 1), days.PeriodDay(clock.GetUtcNow()));
    }

    [Fact]
    public void Telemetry_ingress_in_the_production_graph_keeps_real_time()
    {
        using var test = ProductionComposition.Build(hostArgs: Settings("telemetry-clock"));
        var scenario = Assert.IsType<ScenarioTimeProvider>(test.Provider.GetRequiredService<TimeProvider>());
        scenario.Advance(TimeSpan.FromDays(10));

        var resolver = test.Provider.GetRequiredService<ITelemetrySessionContextResolver>();
        var first = TimeProvider.System.GetUtcNow();
        var resolution = resolver.Resolve(new(new("clock-telemetry"), NetworkEndpointKind.Game, 10010));

        Assert.Equal(TelemetrySessionResolutionKind.Accepted, resolution.Kind);
        Assert.NotNull(resolution.Snapshot);
        Assert.InRange(resolution.Snapshot.ReceivedAtUtc, first, TimeProvider.System.GetUtcNow());
    }

    [Fact]
    public async Task Processes_isolate_their_clocks_and_the_default_Host_has_no_control_pipe()
    {
        var first = Guid.NewGuid().ToString("N");
        var second = Guid.NewGuid().ToString("N");
        await using var firstHost = await EndToEndHostHarness.StartAsync(hostArgs: Settings(first), withoutPvf: true);
        await using var secondHost = await EndToEndHostHarness.StartAsync(hostArgs: Settings(second), withoutPvf: true);
        await using var realHost = await EndToEndHostHarness.StartAsync(withoutPvf: true);
        Assert.Equal("real", realHost.ReportedClockMode);
        Assert.Equal("test", firstHost.ReportedClockMode);
        var duplicate = await Assert.ThrowsAsync<Xunit.Sdk.XunitException>(async () =>
        {
            await using var unexpected = await EndToEndHostHarness.StartAsync(hostArgs: Settings(first), withoutPvf: true);
        });
        Assert.Contains("Cannot reserve the clock pipe", duplicate.Message);

        using var pipeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using (var abandoned = new NamedPipeClientStream(".", ClockSettings.PipeName(first), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await abandoned.ConnectAsync(pipeTimeout.Token);
            await abandoned.WriteAsync(new byte[] { 1 }, pipeTimeout.Token);
        }

        Assert.Equal(new DateTimeOffset(2026, 12, 21, 21, 59, 50, TimeSpan.Zero), await firstHost.ClockUtcAsync(first, "now"));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 22, 0, 10, TimeSpan.Zero), await firstHost.ClockUtcAsync(first, "advance", "20s"));
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 21, 59, 50, TimeSpan.Zero), await secondHost.ClockUtcAsync(second, "now"));
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 6, 0, 10, TimeSpan.FromHours(8)).ToUniversalTime(), await firstHost.ClockUtcAsync(first, "advance", "10d"));
        var set = await secondHost.ClockUtcAsync(second, "set", "2026-12-22T06:00:10+08:00");
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 6, 0, 10, TimeSpan.FromHours(8)), set);
        Assert.Equal(set, await secondHost.ClockUtcAsync(second, "advance", "0s"));
        Assert.Contains("invalid_time_change", (await firstHost.RunClockAsync(first, "set", Initial)).Error);
        Assert.Contains("invalid_command", (await firstHost.RunClockAsync(first, "set", "2026-12-22T06:00:10")).Error);
        Assert.Contains("invalid_command", (await firstHost.RunClockAsync(first, "advance", "-1s")).Error);
        Assert.Contains("invalid_command", (await firstHost.RunClockAsync(first, "reverse")).Error);
        var unavailable = await realHost.RunClockAsync(Guid.NewGuid().ToString("N"), "now");
        Assert.Equal(3, unavailable.ExitCode);
        Assert.Contains("unavailable", unavailable.Error);
        var resumed = await firstHost.ClockUtcAsync(first, "resume");
        var advanced = await firstHost.ClockUtcAsync(first, "pause");
        Assert.True(advanced > resumed);
        Assert.Equal(advanced, await firstHost.ClockUtcAsync(first, "now"));
    }

    [Fact]
    public async Task Paused_Host_can_stop_with_an_open_clock_connection_and_release_its_instance()
    {
        var instance = Guid.NewGuid().ToString("N");
        var args = new[] { "--LauncherAuth:Enabled=false", "--GmWeb:Enabled=false" }.Concat(Settings(instance)).ToArray();
        using var host = ProductionComposition.Build(hostArgs: args);
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await host.StartAsync(bound.Token);

        await using var pipe = new NamedPipeClientStream(".", ClockSettings.PipeName(instance), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(bound.Token);
        await host.StopAsync(bound.Token);

        using var restarted = ProductionComposition.Build(hostArgs: args);
        await restarted.StartAsync(bound.Token);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(0, await ClockControl.RunCliAsync(["clock", "--instance", instance, "now"], stdout, stderr));
        Assert.Contains("2026-12-21T21:59:50+00:00", stdout.ToString());
        await restarted.StopAsync(bound.Token);
    }

    [PvfFact]
    public async Task Cli_jump_drives_production_transaction_and_wire_projection_and_keeps_login_ticket()
    {
        var instance = Guid.NewGuid().ToString("N");
        await using var host = await EndToEndHostHarness.StartAsync(hostArgs: Settings(instance));
        await host.VerifyEquipmentUnlockAtScenarioTimeAsync(instance);
    }

    private static string[] Settings(string instance) =>
        ["--Clock:Mode=test", $"--Clock:Instance={instance}", $"--Clock:InitialTime={Initial}", "--Clock:StartPaused=true"];
}
