using Dfo.Server.Abstractions.Timing;
using Dfo.Server.Abstractions;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Telemetry.Ingress;
using Dfo.Server.Telemetry.Parsers;
using Dfo.Server.Telemetry.Processing;
using Dfo.Server.Telemetry.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Telemetry;

/// <summary>
/// Standalone client telemetry module: bypasses the gameplay CMD/executor pipeline for one-way
/// client reports, parses payloads off the receive path, and persists events and hourly rollups
/// into an isolated SQLite database.
/// </summary>
public sealed class TelemetryModule : IServerModule
{
    public string Name => "Telemetry";

    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = BindOptions(configuration);
        services.AddSingleton(options);
        services.AddInfrastructureTime();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITelemetrySessionContextResolver, DefaultTelemetrySessionContextResolver>();

        RegisterDefaultRoutes(services);
        RegisterDefaultParsers(services);

        services.AddSingleton<TelemetrySqliteDatabase>();
        services.AddSingleton<TelemetrySqliteStore>();
        services.AddSingleton<GameTelemetryPipeline>();
        services.AddSingleton<IGameTelemetryIngress>(provider => provider.GetRequiredService<GameTelemetryPipeline>());
        services.AddSingleton<ITelemetryCollector>(provider => provider.GetRequiredService<GameTelemetryPipeline>());
        services.AddSingleton<ITelemetryQueryService, TelemetryQueryService>();
        services.AddHostedService<TelemetryBackgroundService>();
    }

    internal static TelemetryOptions BindOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection(TelemetryOptions.SectionName);
        var defaults = new TelemetryOptions();

        var configuredPath = section[nameof(TelemetryOptions.DatabasePath)];
        var databasePath = !string.IsNullOrWhiteSpace(configuredPath)
            ? configuredPath.Trim()
            : DeriveSiblingDatabasePath(configuration["Database:Path"]);

        return new TelemetryOptions
        {
            Enabled = ParseBool(section[nameof(TelemetryOptions.Enabled)], defaults.Enabled),
            DatabasePath = databasePath,
            QueueCapacity = Math.Max(1, ParseInt(section[nameof(TelemetryOptions.QueueCapacity)], defaults.QueueCapacity)),
            BatchSize = Math.Max(1, ParseInt(section[nameof(TelemetryOptions.BatchSize)], defaults.BatchSize)),
            FlushIntervalMs = Math.Max(50, ParseInt(section[nameof(TelemetryOptions.FlushIntervalMs)], defaults.FlushIntervalMs)),
            MaxBodyBytes = Math.Max(64, ParseInt(section[nameof(TelemetryOptions.MaxBodyBytes)], defaults.MaxBodyBytes)),
            DefaultRawHexCaptureBytes = Math.Max(0, ParseInt(section[nameof(TelemetryOptions.DefaultRawHexCaptureBytes)], defaults.DefaultRawHexCaptureBytes)),
            RawRetentionDays = Math.Max(1, ParseInt(section[nameof(TelemetryOptions.RawRetentionDays)], defaults.RawRetentionDays)),
            RollupRetentionDays = Math.Max(1, ParseInt(section[nameof(TelemetryOptions.RollupRetentionDays)], defaults.RollupRetentionDays)),
            CleanupIntervalMinutes = Math.Max(1, ParseInt(section[nameof(TelemetryOptions.CleanupIntervalMinutes)], defaults.CleanupIntervalMinutes)),
            ShutdownDrainTimeoutMs = Math.Max(100, ParseInt(section[nameof(TelemetryOptions.ShutdownDrainTimeoutMs)], defaults.ShutdownDrainTimeoutMs)),
            ResetOnSchemaMismatch = ParseBool(section[nameof(TelemetryOptions.ResetOnSchemaMismatch)], defaults.ResetOnSchemaMismatch),
        };
    }

    private static void RegisterDefaultRoutes(IServiceCollection services)
    {
        // 4 structured hardware & exit-flush telemetry reports
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameClientSpecStatistic, TelemetryCategory.Hardware));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameClientHardwareDetail, TelemetryCategory.Hardware));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameClientSpecProfile, TelemetryCategory.Hardware));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameSessionMetrics, TelemetryCategory.Performance));

        // 2 one-way map-entry reports (0x0252 SecurityStatus remains in Protocol because it sends a 6-byte ACK)
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameCeraQuery, TelemetryCategory.Runtime));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameRuntimeTingStatistic, TelemetryCategory.Runtime));

        // 10 unparsed one-way client reports (stored as Unparsed with bounded raw hex + hourly rollups)
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameFpsPerformanceStatistic, TelemetryCategory.Performance));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameFrameLagPerDungeon, TelemetryCategory.Performance));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameLagStatistics, TelemetryCategory.Performance));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameLogDomainConnect, TelemetryCategory.Network));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameLogConnectProcess, TelemetryCategory.Network));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameCharacterStatistic, TelemetryCategory.Behavior));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameOverflowInfo, TelemetryCategory.Diagnostic));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GamePi, TelemetryCategory.Diagnostic));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameRequestIgaVersion, TelemetryCategory.Diagnostic));
        services.AddSingleton(TelemetryRouteRegistration.ForGameMessage(
            ClientMessageType.GameSyncItemSpace, TelemetryCategory.Runtime));
    }

    private static void RegisterDefaultParsers(IServiceCollection services)
    {
        services.AddSingleton<ITelemetryPayloadParser, ClientSpecStatisticParser>();
        services.AddSingleton<ITelemetryPayloadParser, ClientHardwareDetailParser>();
        services.AddSingleton<ITelemetryPayloadParser, ClientSpecProfileParser>();
        services.AddSingleton<ITelemetryPayloadParser, SessionMetricsParser>();
        services.AddSingleton<ITelemetryPayloadParser, CeraQueryParser>();
        services.AddSingleton<ITelemetryPayloadParser, RuntimeTingStatisticParser>();
        services.AddSingleton<ITelemetryPayloadParser, SecurityStatusParser>();
    }

    private static string DeriveSiblingDatabasePath(string? mainDatabasePath)
    {
        if (string.IsNullOrWhiteSpace(mainDatabasePath))
        {
            return Path.Combine("Data", "dfo-telemetry.db");
        }

        var directory = Path.GetDirectoryName(mainDatabasePath.Trim());
        return string.IsNullOrEmpty(directory)
            ? "dfo-telemetry.db"
            : Path.Combine(directory, "dfo-telemetry.db");
    }

    private static bool ParseBool(string? raw, bool fallback) =>
        bool.TryParse(raw, out var value) ? value : fallback;

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, out var value) ? value : fallback;
}
