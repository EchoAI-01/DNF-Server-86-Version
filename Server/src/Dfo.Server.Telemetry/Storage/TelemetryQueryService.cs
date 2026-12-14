using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Telemetry.Ingress;

namespace Dfo.Server.Telemetry.Storage;

internal sealed class TelemetryQueryService(
    TelemetrySqliteStore store,
    GameTelemetryPipeline pipeline) : ITelemetryQueryService
{
    public ValueTask<IReadOnlyList<TelemetryEventRecord>> QueryEventsAsync(
        TelemetryEventQuery query,
        CancellationToken cancellationToken = default) =>
        store.QueryEventsAsync(query, cancellationToken);

    public ValueTask<IReadOnlyList<TelemetryHourlyRollupRecord>> QueryHourlyRollupsAsync(
        TelemetryRollupQuery query,
        CancellationToken cancellationToken = default) =>
        store.QueryHourlyRollupsAsync(query, cancellationToken);

    public TelemetryHealthSnapshot GetHealth() =>
        pipeline.SnapshotHealth(store.IsAvailable, store.DatabasePath, store.LastError);
}
