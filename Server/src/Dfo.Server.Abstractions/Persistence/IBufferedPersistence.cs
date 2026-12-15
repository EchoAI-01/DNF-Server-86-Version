using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

/// <summary>Permission to buffer a specific operation. Any additional durable write overrides it.</summary>
public enum WriteIntent { Durable, MonsterKill, LearnSkill }

/// <summary>Committed batches are visible until a successful flush. Shutdown drains after gameplay stops.</summary>
public interface IBufferedPersistence
{
    ValueTask BeginAsync(WriteIntent intent, IReadOnlyCollection<CharacterId> owners, CancellationToken ct);
    bool HasPending(CharacterId owner);
    ValueTask FlushDueAsync(CancellationToken ct);
    ValueTask DrainAfterStopAsync(CancellationToken ct);
}

/// <summary>Flush committed data only. Never call from inside a writable transaction.</summary>
public interface IRoomWriteBuffer
{
    ValueTask FlushRoomsAsync(CancellationToken ct);
    ValueTask FlushPartyAsync(IEnumerable<CharacterId> owners, CancellationToken ct);
}
