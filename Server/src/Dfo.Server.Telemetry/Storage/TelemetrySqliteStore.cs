using System.Globalization;
using Dfo.Server.Data.Telemetry;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Telemetry.Storage;

internal sealed record PreparedTelemetryEvent(
    DateTimeOffset ReceivedAtUtc,
    byte Selector,
    ushort MessageTypeCode,
    string MessageTypeName,
    TelemetryCategory Category,
    TelemetryStorageMode StorageMode,
    string ConnectionId,
    int ListenerPort,
    long? AccountId,
    long? CharacterId,
    string? SessionState,
    ushort Sequence,
    int BodyLength,
    bool BodyTruncated,
    TelemetryParseStatus ParseStatus,
    int SchemaVersion,
    string? Summary,
    string? PayloadJson,
    string? RawHex,
    string? ParseError,
    string? SourceTag,
    IReadOnlyList<TelemetryMetricPoint> Metrics);

internal sealed class TelemetrySqliteStore(TelemetrySqliteDatabase database)
{
    public string DatabasePath => database.DatabasePath;

    public bool IsAvailable => database.IsAvailable;

    public string? LastError => database.LastError;

    public bool Initialize() => database.EnsureInitialized();

    public void ReleaseConnectionPool() => database.ReleaseConnectionPool();

    public async ValueTask WriteBatchAsync(
        IReadOnlyList<PreparedTelemetryEvent> events,
        CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        if (!database.EnsureInitialized())
        {
            throw new InvalidOperationException(
                database.LastError ?? "Telemetry SQLite database is unavailable.");
        }

        var rollups = AggregateHourlyRollups(events);

        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        await InsertEventsAsync(connection, transaction, events, cancellationToken).ConfigureAwait(false);
        await UpsertRollupsAsync(connection, transaction, rollups, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        database.ClearRuntimeError();
    }

    public async ValueTask<(int DeletedEvents, int DeletedRollups)> CleanupExpiredAsync(
        DateTimeOffset nowUtc,
        int rawRetentionDays,
        int rollupRetentionDays,
        CancellationToken cancellationToken)
    {
        if (!database.EnsureInitialized())
        {
            return (0, 0);
        }

        var rawCutoffMs = nowUtc.AddDays(-rawRetentionDays).ToUnixTimeMilliseconds();
        var rollupCutoffMs = nowUtc.AddDays(-rollupRetentionDays).ToUnixTimeMilliseconds();

        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        int deletedEvents;
        await using (var deleteEvents = connection.CreateCommand())
        {
            deleteEvents.CommandText = "DELETE FROM telemetry_events WHERE received_at_unix_ms < $cutoff;";
            deleteEvents.Parameters.AddWithValue("$cutoff", rawCutoffMs);
            deletedEvents = await deleteEvents.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int deletedRollups;
        await using (var deleteRollups = connection.CreateCommand())
        {
            deleteRollups.CommandText = "DELETE FROM telemetry_hourly_rollups WHERE bucket_start_unix_ms < $cutoff;";
            deleteRollups.Parameters.AddWithValue("$cutoff", rollupCutoffMs);
            deletedRollups = await deleteRollups.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (deletedEvents > 0 || deletedRollups > 0)
        {
            await using var vacuum = connection.CreateCommand();
            vacuum.CommandText = "PRAGMA incremental_vacuum(256);";
            await vacuum.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return (deletedEvents, deletedRollups);
    }

    public async ValueTask<IReadOnlyList<TelemetryEventRecord>> QueryEventsAsync(
        TelemetryEventQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!database.EnsureInitialized())
        {
            return Array.Empty<TelemetryEventRecord>();
        }

        var limit = Math.Clamp(query.Limit, 1, 1000);
        var offset = Math.Max(0, query.Offset);

        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var clauses = new List<string>();
        if (query.FromUtc is { } fromUtc)
        {
            clauses.Add("received_at_unix_ms >= $fromMs");
            command.Parameters.AddWithValue("$fromMs", fromUtc.ToUnixTimeMilliseconds());
        }

        if (query.ToUtc is { } toUtc)
        {
            clauses.Add("received_at_unix_ms <= $toMs");
            command.Parameters.AddWithValue("$toMs", toUtc.ToUnixTimeMilliseconds());
        }

        if (query.MessageTypeCode is { } messageTypeCode)
        {
            clauses.Add("message_type_code = $typeCode");
            command.Parameters.AddWithValue("$typeCode", (int)messageTypeCode);
        }

        if (query.Category is { } category)
        {
            clauses.Add("category = $category");
            command.Parameters.AddWithValue("$category", (int)category);
        }

        if (query.AccountId is { } accountId)
        {
            clauses.Add("account_id = $accountId");
            command.Parameters.AddWithValue("$accountId", accountId);
        }

        if (query.CharacterId is { } characterId)
        {
            clauses.Add("character_id = $characterId");
            command.Parameters.AddWithValue("$characterId", characterId);
        }

        if (query.ParseStatus is { } parseStatus)
        {
            clauses.Add("parse_status = $parseStatus");
            command.Parameters.AddWithValue("$parseStatus", (int)parseStatus);
        }

        var where = clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses);
        command.CommandText = $"""
            SELECT id, received_at_utc, selector, message_type_code, message_type_name, category,
                   connection_id, listener_port, account_id, character_id, session_state, sequence,
                   body_length, body_truncated, parse_status, schema_version, summary, payload_json,
                   raw_hex, parse_error, source_tag
            FROM telemetry_events{where}
            ORDER BY received_at_unix_ms DESC, id DESC
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);

        var results = new List<TelemetryEventRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new TelemetryEventRecord(
                Id: reader.GetInt64(0),
                ReceivedAtUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Selector: (byte)reader.GetInt32(2),
                MessageTypeCode: (ushort)reader.GetInt32(3),
                MessageTypeName: reader.GetString(4),
                Category: (TelemetryCategory)reader.GetInt32(5),
                ConnectionId: reader.GetString(6),
                ListenerPort: reader.GetInt32(7),
                AccountId: reader.IsDBNull(8) ? null : reader.GetInt64(8),
                CharacterId: reader.IsDBNull(9) ? null : reader.GetInt64(9),
                SessionState: reader.IsDBNull(10) ? null : reader.GetString(10),
                Sequence: (ushort)reader.GetInt32(11),
                BodyLength: reader.GetInt32(12),
                BodyTruncated: reader.GetInt32(13) != 0,
                ParseStatus: (TelemetryParseStatus)reader.GetInt32(14),
                SchemaVersion: reader.GetInt32(15),
                Summary: reader.IsDBNull(16) ? null : reader.GetString(16),
                PayloadJson: reader.IsDBNull(17) ? null : reader.GetString(17),
                RawHex: reader.IsDBNull(18) ? null : reader.GetString(18),
                ParseError: reader.IsDBNull(19) ? null : reader.GetString(19),
                SourceTag: reader.IsDBNull(20) ? null : reader.GetString(20)));
        }

        return results;
    }

    public async ValueTask<IReadOnlyList<TelemetryHourlyRollupRecord>> QueryHourlyRollupsAsync(
        TelemetryRollupQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!database.EnsureInitialized())
        {
            return Array.Empty<TelemetryHourlyRollupRecord>();
        }

        var limit = Math.Clamp(query.Limit, 1, 2000);

        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var clauses = new List<string>();
        if (query.FromUtc is { } fromUtc)
        {
            clauses.Add("bucket_start_unix_ms >= $fromMs");
            command.Parameters.AddWithValue("$fromMs", TruncateToHourUtc(fromUtc).ToUnixTimeMilliseconds());
        }

        if (query.ToUtc is { } toUtc)
        {
            clauses.Add("bucket_start_unix_ms <= $toMs");
            command.Parameters.AddWithValue("$toMs", TruncateToHourUtc(toUtc).ToUnixTimeMilliseconds());
        }

        if (query.MessageTypeCode is { } messageTypeCode)
        {
            clauses.Add("message_type_code = $typeCode");
            command.Parameters.AddWithValue("$typeCode", (int)messageTypeCode);
        }

        if (query.Category is { } category)
        {
            clauses.Add("category = $category");
            command.Parameters.AddWithValue("$category", (int)category);
        }

        if (!string.IsNullOrWhiteSpace(query.MetricName))
        {
            clauses.Add("metric_name = $metricName");
            command.Parameters.AddWithValue("$metricName", query.MetricName.Trim());
        }

        var where = clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses);
        command.CommandText = $"""
            SELECT bucket_start_utc, message_type_code, message_type_name, category, metric_name,
                   sample_count, sum_value, min_value, max_value
            FROM telemetry_hourly_rollups{where}
            ORDER BY bucket_start_unix_ms DESC, message_type_code ASC, metric_name ASC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<TelemetryHourlyRollupRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new TelemetryHourlyRollupRecord(
                BucketStartUtc: DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                MessageTypeCode: (ushort)reader.GetInt32(1),
                MessageTypeName: reader.GetString(2),
                Category: (TelemetryCategory)reader.GetInt32(3),
                MetricName: reader.GetString(4),
                SampleCount: reader.GetInt64(5),
                SumValue: reader.GetDouble(6),
                MinValue: reader.GetDouble(7),
                MaxValue: reader.GetDouble(8)));
        }

        return results;
    }

    public void RecordWriteError(string errorMessage) => database.RecordRuntimeError(errorMessage);

    private static async ValueTask InsertEventsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<PreparedTelemetryEvent> events,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO telemetry_events (
                received_at_utc, received_at_unix_ms, selector, message_type_code, message_type_name,
                category, connection_id, listener_port, account_id, character_id, session_state,
                sequence, body_length, body_truncated, parse_status, schema_version, summary,
                payload_json, raw_hex, parse_error, source_tag)
            VALUES (
                $receivedAtUtc, $receivedAtMs, $selector, $typeCode, $typeName,
                $category, $connectionId, $listenerPort, $accountId, $characterId, $sessionState,
                $sequence, $bodyLength, $bodyTruncated, $parseStatus, $schemaVersion, $summary,
                $payloadJson, $rawHex, $parseError, $sourceTag);
            """;

        var pReceivedAtUtc = command.Parameters.Add("$receivedAtUtc", SqliteType.Text);
        var pReceivedAtMs = command.Parameters.Add("$receivedAtMs", SqliteType.Integer);
        var pSelector = command.Parameters.Add("$selector", SqliteType.Integer);
        var pTypeCode = command.Parameters.Add("$typeCode", SqliteType.Integer);
        var pTypeName = command.Parameters.Add("$typeName", SqliteType.Text);
        var pCategory = command.Parameters.Add("$category", SqliteType.Integer);
        var pConnectionId = command.Parameters.Add("$connectionId", SqliteType.Text);
        var pListenerPort = command.Parameters.Add("$listenerPort", SqliteType.Integer);
        var pAccountId = command.Parameters.Add("$accountId", SqliteType.Integer);
        var pCharacterId = command.Parameters.Add("$characterId", SqliteType.Integer);
        var pSessionState = command.Parameters.Add("$sessionState", SqliteType.Text);
        var pSequence = command.Parameters.Add("$sequence", SqliteType.Integer);
        var pBodyLength = command.Parameters.Add("$bodyLength", SqliteType.Integer);
        var pBodyTruncated = command.Parameters.Add("$bodyTruncated", SqliteType.Integer);
        var pParseStatus = command.Parameters.Add("$parseStatus", SqliteType.Integer);
        var pSchemaVersion = command.Parameters.Add("$schemaVersion", SqliteType.Integer);
        var pSummary = command.Parameters.Add("$summary", SqliteType.Text);
        var pPayloadJson = command.Parameters.Add("$payloadJson", SqliteType.Text);
        var pRawHex = command.Parameters.Add("$rawHex", SqliteType.Text);
        var pParseError = command.Parameters.Add("$parseError", SqliteType.Text);
        var pSourceTag = command.Parameters.Add("$sourceTag", SqliteType.Text);

        foreach (var item in events)
        {
            if (item.StorageMode == TelemetryStorageMode.AggregateOnly
                && item.ParseStatus is TelemetryParseStatus.Parsed or TelemetryParseStatus.Unparsed)
            {
                continue;
            }

            pReceivedAtUtc.Value = item.ReceivedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            pReceivedAtMs.Value = item.ReceivedAtUtc.ToUnixTimeMilliseconds();
            pSelector.Value = (int)item.Selector;
            pTypeCode.Value = (int)item.MessageTypeCode;
            pTypeName.Value = item.MessageTypeName;
            pCategory.Value = (int)item.Category;
            pConnectionId.Value = item.ConnectionId;
            pListenerPort.Value = item.ListenerPort;
            pAccountId.Value = item.AccountId is { } accountId ? accountId : DBNull.Value;
            pCharacterId.Value = item.CharacterId is { } characterId ? characterId : DBNull.Value;
            pSessionState.Value = item.SessionState is not null ? item.SessionState : DBNull.Value;
            pSequence.Value = (int)item.Sequence;
            pBodyLength.Value = item.BodyLength;
            pBodyTruncated.Value = item.BodyTruncated ? 1 : 0;
            pParseStatus.Value = (int)item.ParseStatus;
            pSchemaVersion.Value = item.SchemaVersion;
            pSummary.Value = item.Summary is not null ? item.Summary : DBNull.Value;
            pPayloadJson.Value = item.PayloadJson is not null ? item.PayloadJson : DBNull.Value;
            pRawHex.Value = item.RawHex is not null ? item.RawHex : DBNull.Value;
            pParseError.Value = item.ParseError is not null ? item.ParseError : DBNull.Value;
            pSourceTag.Value = item.SourceTag is not null ? item.SourceTag : DBNull.Value;

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async ValueTask UpsertRollupsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Dictionary<RollupKey, RollupAccumulator> rollups,
        CancellationToken cancellationToken)
    {
        if (rollups.Count == 0)
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO telemetry_hourly_rollups (
                bucket_start_unix_ms, bucket_start_utc, message_type_code, message_type_name,
                category, metric_name, sample_count, sum_value, min_value, max_value)
            VALUES (
                $bucketMs, $bucketUtc, $typeCode, $typeName,
                $category, $metricName, $sampleCount, $sumValue, $minValue, $maxValue)
            ON CONFLICT (bucket_start_unix_ms, message_type_code, metric_name) DO UPDATE SET
                sample_count = sample_count + excluded.sample_count,
                sum_value = sum_value + excluded.sum_value,
                min_value = MIN(min_value, excluded.min_value),
                max_value = MAX(max_value, excluded.max_value);
            """;

        var pBucketMs = command.Parameters.Add("$bucketMs", SqliteType.Integer);
        var pBucketUtc = command.Parameters.Add("$bucketUtc", SqliteType.Text);
        var pTypeCode = command.Parameters.Add("$typeCode", SqliteType.Integer);
        var pTypeName = command.Parameters.Add("$typeName", SqliteType.Text);
        var pCategory = command.Parameters.Add("$category", SqliteType.Integer);
        var pMetricName = command.Parameters.Add("$metricName", SqliteType.Text);
        var pSampleCount = command.Parameters.Add("$sampleCount", SqliteType.Integer);
        var pSumValue = command.Parameters.Add("$sumValue", SqliteType.Real);
        var pMinValue = command.Parameters.Add("$minValue", SqliteType.Real);
        var pMaxValue = command.Parameters.Add("$maxValue", SqliteType.Real);

        foreach (var (key, acc) in rollups)
        {
            pBucketMs.Value = key.BucketStartUnixMs;
            pBucketUtc.Value = acc.BucketStartUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            pTypeCode.Value = (int)key.MessageTypeCode;
            pTypeName.Value = acc.MessageTypeName;
            pCategory.Value = (int)acc.Category;
            pMetricName.Value = key.MetricName;
            pSampleCount.Value = acc.SampleCount;
            pSumValue.Value = acc.SumValue;
            pMinValue.Value = acc.MinValue;
            pMaxValue.Value = acc.MaxValue;

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static Dictionary<RollupKey, RollupAccumulator> AggregateHourlyRollups(
        IReadOnlyList<PreparedTelemetryEvent> events)
    {
        var map = new Dictionary<RollupKey, RollupAccumulator>();
        foreach (var item in events)
        {
            var bucketUtc = TruncateToHourUtc(item.ReceivedAtUtc);
            var bucketMs = bucketUtc.ToUnixTimeMilliseconds();

            foreach (var metric in item.Metrics)
            {
                if (double.IsNaN(metric.Value) || double.IsInfinity(metric.Value))
                {
                    continue;
                }

                var key = new RollupKey(bucketMs, item.MessageTypeCode, metric.Name);
                if (!map.TryGetValue(key, out var acc))
                {
                    acc = new RollupAccumulator(bucketUtc, item.MessageTypeName, item.Category, metric.Value);
                    map[key] = acc;
                }
                else
                {
                    acc.Add(metric.Value);
                }
            }
        }

        return map;
    }

    internal static DateTimeOffset TruncateToHourUtc(DateTimeOffset value)
    {
        var utc = value.UtcDateTime;
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    private readonly record struct RollupKey(long BucketStartUnixMs, ushort MessageTypeCode, string MetricName);

    private sealed class RollupAccumulator
    {
        public RollupAccumulator(DateTimeOffset bucketStartUtc, string messageTypeName, TelemetryCategory category, double initial)
        {
            BucketStartUtc = bucketStartUtc;
            MessageTypeName = messageTypeName;
            Category = category;
            SampleCount = 1;
            SumValue = initial;
            MinValue = initial;
            MaxValue = initial;
        }

        public DateTimeOffset BucketStartUtc { get; }
        public string MessageTypeName { get; }
        public TelemetryCategory Category { get; }
        public long SampleCount { get; private set; }
        public double SumValue { get; private set; }
        public double MinValue { get; private set; }
        public double MaxValue { get; private set; }

        public void Add(double value)
        {
            SampleCount++;
            SumValue += value;
            if (value < MinValue) MinValue = value;
            if (value > MaxValue) MaxValue = value;
        }
    }
}
