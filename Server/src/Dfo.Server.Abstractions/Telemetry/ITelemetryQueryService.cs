using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Abstractions.Telemetry;

/// <summary>Read-only query and health contract for future diagnostics and GM Web dashboards.</summary>
public interface ITelemetryQueryService
{
    ValueTask<IReadOnlyList<TelemetryEventRecord>> QueryEventsAsync(
        TelemetryEventQuery query,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<TelemetryHourlyRollupRecord>> QueryHourlyRollupsAsync(
        TelemetryRollupQuery query,
        CancellationToken cancellationToken = default);

    TelemetryHealthSnapshot GetHealth();
}
