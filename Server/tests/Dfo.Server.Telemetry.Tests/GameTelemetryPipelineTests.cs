using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Telemetry.Ingress;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Telemetry.Tests;

[Trait("Category", "Unit")]
public sealed class GameTelemetryPipelineTests
{
    private static readonly NetworkConnectionContext TestConnection = new(
        new NetworkConnectionId("game:test-1"),
        NetworkEndpointKind.Game,
        10011);

    [Fact]
    public void TryAccept_RoutesRegisteredMessagesAndReturnsFalseForGameplayMessages()
    {
        var resolver = new StubResolver(TelemetrySessionResolution.Accepted(new TelemetrySessionSnapshot(
            new DateTimeOffset(2026, 8, 27, 12, 0, 0, TimeSpan.Zero),
            TestConnection.ConnectionId,
            10011,
            new AccountId(42),
            new CharacterId(1001),
            OnlineUserState.CharacterActive)));
        var pipeline = CreatePipeline(new TelemetryOptions { QueueCapacity = 8 }, resolver,
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameClientHardwareDetail, TelemetryCategory.Hardware));

        Assert.False(pipeline.TryAccept(0x01, 0x0003, 0, 1, 1, true, [], TestConnection));
        Assert.True(pipeline.TryAccept(0x01, 0x01DD, 0x1234, 2, 2, true, [0xAA, 0xBB], TestConnection));

        Assert.True(pipeline.Reader.TryRead(out var envelope));
        Assert.Equal(ClientMessageType.GameClientHardwareDetail, envelope.MessageType);
        Assert.Equal(42L, envelope.AccountId);
        Assert.Equal(1001L, envelope.CharacterId);
        Assert.Equal("CharacterActive", envelope.SessionState);
        Assert.Equal(10011, envelope.ListenerPort);
        Assert.Equal((ushort)2, envelope.Sequence);
        Assert.Equal([0xAA, 0xBB], envelope.Body);
        Assert.False(envelope.BodyTruncated);
    }

    [Fact]
    public void TryAccept_WhenDisabled_ConsumesRouteWithoutEnqueueing()
    {
        var pipeline = CreatePipeline(new TelemetryOptions { Enabled = false }, new DefaultTelemetrySessionContextResolver(TimeProvider.System),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameCeraQuery, TelemetryCategory.Runtime));

        Assert.True(pipeline.TryAccept(0x01, 0x003F, 0, 1, 1, true, [], TestConnection));
        Assert.False(pipeline.Reader.TryRead(out _));
        Assert.Equal(0, pipeline.SnapshotHealth(false, "x", null).TotalAccepted);
    }

    [Fact]
    public void TryAccept_WhenSessionBlocked_SilentlySwallowsWithoutFallingThroughToGameplay()
    {
        var pipeline = CreatePipeline(new TelemetryOptions(), new StubResolver(TelemetrySessionResolution.Blocked),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameCeraQuery, TelemetryCategory.Runtime));

        Assert.True(pipeline.TryAccept(0x01, 0x003F, 0, 1, 1, true, [], TestConnection));
        Assert.False(pipeline.Reader.TryRead(out _));
    }

    [Fact]
    public void TryAccept_TruncatesBodiesExceedingMaxBodyBytesAndTracksCounter()
    {
        var pipeline = CreatePipeline(new TelemetryOptions { MaxBodyBytes = 64 }, new DefaultTelemetrySessionContextResolver(TimeProvider.System),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameFpsPerformanceStatistic, TelemetryCategory.Performance));
        var oversized = new byte[200];
        Array.Fill(oversized, (byte)0x5A);

        Assert.True(pipeline.TryAccept(0x01, 0x02EF, 0, 1, 1, true, oversized, TestConnection));
        Assert.True(pipeline.Reader.TryRead(out var envelope));
        Assert.True(envelope.BodyTruncated);
        Assert.Equal(200, envelope.OriginalBodyLength);
        Assert.Equal(64, envelope.Body.Length);
        Assert.Equal(1, pipeline.SnapshotHealth(true, "x", null).TotalTruncated);
    }

    [Fact]
    public void TryAccept_DropsNewestWhenQueueIsFullWithoutThrowing()
    {
        var pipeline = CreatePipeline(new TelemetryOptions { QueueCapacity = 2 }, new DefaultTelemetrySessionContextResolver(TimeProvider.System),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GamePi, TelemetryCategory.Diagnostic));

        Assert.True(pipeline.TryAccept(0x01, 0x011B, 0, 1, 1, true, [0x01], TestConnection));
        Assert.True(pipeline.TryAccept(0x01, 0x011B, 0, 2, 2, true, [0x02], TestConnection));
        Assert.True(pipeline.TryAccept(0x01, 0x011B, 0, 3, 3, true, [0x03], TestConnection));

        var health = pipeline.SnapshotHealth(true, "x", null);
        Assert.Equal(2, health.TotalAccepted);
        Assert.Equal(1, health.TotalDropped);
        Assert.Equal(2, health.CurrentQueueDepth);

        Assert.True(pipeline.Reader.TryRead(out var first));
        Assert.True(pipeline.Reader.TryRead(out var second));
        Assert.False(pipeline.Reader.TryRead(out _));
        Assert.Equal((ushort)1, first.Sequence);
        Assert.Equal((ushort)2, second.Sequence);
    }

    [Fact]
    public void Constructor_ThrowsOnDuplicateRouteRegistration()
    {
        var route = TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GamePi, TelemetryCategory.Diagnostic);

        Assert.Throws<InvalidOperationException>(() => CreatePipeline(
            new TelemetryOptions(),
            new DefaultTelemetrySessionContextResolver(TimeProvider.System),
            route,
            route));
    }

    [Fact]
    public void TryRecord_EnqueuesAmbientEventsAndHonorsEnabledAndBlockedSession()
    {
        var pipeline = CreatePipeline(new TelemetryOptions { QueueCapacity = 4 }, new DefaultTelemetrySessionContextResolver(TimeProvider.System));

        Assert.True(pipeline.TryRecord(
            ClientMessageType.GameSecurityStatus,
            TelemetryCategory.Security,
            [0x01, 0x00, 0x00, 0x00, 127, 0, 0, 1],
            TestConnection,
            sequence: 7,
            sourceTag: "protocol:security-status"));

        Assert.True(pipeline.Reader.TryRead(out var envelope));
        Assert.Equal((byte)0x01, envelope.Selector);
        Assert.Equal((ushort)0x0252, envelope.Type);
        Assert.Equal("protocol:security-status", envelope.SourceTag);

        var disabled = CreatePipeline(new TelemetryOptions { Enabled = false }, new DefaultTelemetrySessionContextResolver(TimeProvider.System));
        Assert.False(disabled.TryRecord(ClientMessageType.GameSecurityStatus, TelemetryCategory.Security, [], TestConnection));
    }

    [Fact]
    public void BindOptions_DerivesSiblingDatabasePathFromMainDatabasePathWhenBlank()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = Path.Combine("C:", "temp", "run-1", "dfo.db"),
                ["Telemetry:DatabasePath"] = "",
                ["Telemetry:QueueCapacity"] = "512",
            })
            .Build();

        var options = TelemetryModule.BindOptions(config);

        Assert.Equal(Path.Combine("C:", "temp", "run-1", "dfo-telemetry.db"), options.DatabasePath);
        Assert.Equal(512, options.QueueCapacity);
    }

    private static GameTelemetryPipeline CreatePipeline(
        TelemetryOptions options,
        ITelemetrySessionContextResolver resolver,
        params TelemetryRouteRegistration[] routes) =>
        new(options, routes, resolver, TimeProvider.System, NullLogger<GameTelemetryPipeline>.Instance);

    private sealed class StubResolver(TelemetrySessionResolution resolution) : ITelemetrySessionContextResolver
    {
        public TelemetrySessionResolution Resolve(NetworkConnectionContext connection) => resolution;
    }
}
