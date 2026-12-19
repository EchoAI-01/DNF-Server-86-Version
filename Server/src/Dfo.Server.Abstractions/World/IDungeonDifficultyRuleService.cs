using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.World;

public interface IDungeonDifficultyRuleService
{
    bool Allows(DungeonDifficulty requested, DungeonDifficulty maximum);
    ValueTask<bool> AllowsAsync(int dungeonId, DungeonDifficulty requested, DungeonDifficulty maximum,
        CancellationToken cancellationToken) => ValueTask.FromResult(Allows(requested, maximum));
    /// <summary>
    /// Whether <paramref name="requested"/> is allowed by A21's scenario-mode Normal(0) override
    /// (<c>CNSelectDungeonModule::sendSelectDungeonPacket</c> VA 0x0272DCE8) for a dungeon exposed
    /// by an active <c>worldmap/*.wdm</c> <c>[in progress]</c> quest.
    /// </summary>
    ValueTask<bool> AllowsScenarioNormalAsync(int dungeonId, DungeonDifficulty requested,
        IReadOnlyCollection<int> activeQuestIds, CancellationToken cancellationToken) =>
        ValueTask.FromResult(false);
    /// <summary>Supported, unlocked tiers, without story-entry progression exemptions.</summary>
    ValueTask<bool> IsUnlockedAsync(int dungeonId, DungeonDifficulty requested, DungeonDifficulty maximum,
        CancellationToken cancellationToken);
    ValueTask<DungeonDifficulty?> NearestUnlockedAsync(int dungeonId, DungeonDifficulty requested,
        DungeonDifficulty maximum, CancellationToken cancellationToken);
    ValueTask<DungeonDifficulty?> NextAfterClearAsync(int dungeonId, DungeonDifficulty cleared, CancellationToken cancellationToken);
}
