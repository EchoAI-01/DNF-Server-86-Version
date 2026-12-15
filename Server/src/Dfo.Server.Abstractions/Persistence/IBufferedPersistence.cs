using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

/// <summary>Permission to buffer a specific operation. Any additional durable write overrides it.</summary>
public enum WriteIntent { Durable, MonsterKill, LearnSkill }

/// <summary>The single gameplay executor orders all buffer mutations and drains it before shutdown.</summary>
public interface IBufferedPersistence
{
    ValueTask BeginAsync(WriteIntent intent, IReadOnlyCollection<CharacterId> owners, CancellationToken ct);
    bool HasPending(CharacterId owner);
    ValueTask FlushDueAsync(CancellationToken ct);
    ValueTask DrainAfterStopAsync(CancellationToken ct);
}
