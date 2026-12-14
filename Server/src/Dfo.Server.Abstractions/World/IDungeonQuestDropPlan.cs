using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.World;

public interface IDungeonQuestDropCapture
{
    ValueTask<IDungeonQuestDropPlan> CaptureAsync(DungeonRunParticipant participant, int dungeonId,
        DungeonDifficulty difficulty, CancellationToken cancellationToken);
}

/// <summary>One entrant's rule set and shared item limits for this run only.</summary>
public interface IDungeonQuestDropPlan
{
    bool Protects(int itemId);
    IReadOnlyList<RolledDrop> Draw(QuestEnemyDropRequest request, MonsterDropParticipant participant);
    int Reserve(IDomainTransaction transaction, RolledDrop drop, int count);
}

public sealed record QuestDropRules(IReadOnlyList<QuestDefinition> Definitions,
    IReadOnlySet<int> HelperItems, IReadOnlyList<int> MinimumRates);
