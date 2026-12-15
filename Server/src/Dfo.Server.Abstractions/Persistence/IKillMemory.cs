using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Persistence;

/// <summary>Only reusable while the same unflushed solo batch owns the character.</summary>
public sealed record KillSnapshot(SelectedSessionIdentity Session, DungeonRunId Run, long RoomVersion,
    IdentifiedKill Monster, ExperienceAward Award, CharacterSkillProtocolMirrorState Points, long Second);

public interface IKillMemory
{
    KillSnapshot? Previous { get; }
    void ExcludeGrowthWeapon();
    ValueTask LearnAsync(KillSnapshot snapshot, CancellationToken ct);
    bool TryRepeat(KillSnapshot snapshot, ExperienceAward next);
}
