using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Ingress;

internal sealed record RawTelemetryEnvelope(
    DateTimeOffset ReceivedAtUtc,
    byte Selector,
    ushort Type,
    ClientMessageType MessageType,
    TelemetryCategory Category,
    TelemetryStorageMode StorageMode,
    int? RawHexCaptureBytes,
    NetworkConnectionId ConnectionId,
    int ListenerPort,
    long? AccountId,
    long? CharacterId,
    string? SessionState,
    uint Checksum,
    ushort Sequence,
    long InboundOrdinal,
    bool SequenceIsFresh,
    byte[] Body,
    int OriginalBodyLength,
    bool BodyTruncated,
    string? SourceTag);
