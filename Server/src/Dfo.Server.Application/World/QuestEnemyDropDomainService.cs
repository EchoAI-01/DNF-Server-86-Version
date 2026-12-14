using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

/// <summary>Reads current recipient facts for quest rewards, independently of ground drops.</summary>
internal sealed class QuestEnemyDropDomainService(
    IQuestEnemyDropRuleService rules,
    ICharacterQuestLogDomainService logs,
    ICharacterContainerDomainService containers,
    GameplayBenefitsQuery<AccountId> dropBenefits, IItemDeliveryDomainService delivery)
    : IQuestEnemyDropDomainService, IDungeonQuestDropCapture
{
    public async ValueTask<IDungeonQuestDropPlan> CaptureAsync(DungeonRunParticipant participant,
        int dungeonId, DungeonDifficulty difficulty, CancellationToken cancellationToken)
    {
        var carried = await logs.LogOf(participant.AccountId, participant.CharacterId)
            .CarriedAsync(cancellationToken).ConfigureAwait(false);
        if (carried.Count == 0) return DungeonQuestDropPlan.Empty;
        var helper = (await dropBenefits.ReadAsync(participant.AccountId, cancellationToken,
            GameplayBenefitScope.For(participant.AccountId)).ConfigureAwait(false)).Effects<QuestHelperDropBenefit>().Any();
        var prepared = await rules.PrepareAsync(carried.Select(q => q.QuestId).ToArray(), helper, cancellationToken)
            .ConfigureAwait(false);
        var ids = prepared.Definitions.SelectMany(q => q.EnemyRewardItems)
            .Where(r => (r.DungeonId == -1 || r.DungeonId == dungeonId)
                && (r.Difficulty == -1 || r.Difficulty == (int)difficulty))
            .Select(r => r.ItemId).Distinct().ToArray();
        if (ids.Length == 0) return DungeonQuestDropPlan.Empty;

        var held = new Dictionary<int, long>();
        foreach (var group in ids.GroupBy(id => AccountMaterialCatalog.ContainsItem(id)
                     ? InventoryContainerType.SharedMaterial : InventoryContainerType.Main))
        {
            var bag = containers.FindContainer(participant.CharacterId, group.Key, isDefault: true)
                ?? throw new InvalidOperationException("Quest inventory unavailable during dungeon entry.");
            var items = await bag.GetAllAsync(cancellationToken).ConfigureAwait(false);
            foreach (var id in group)
                held[id] = items.Where(item => item.ItemId == id).Sum(item => (long)item.Count)
                    + await delivery.PendingQuantityAsync(participant.CharacterId, id, cancellationToken).ConfigureAwait(false);
        }
        return new DungeonQuestDropPlan(prepared, held);
    }

    internal ValueTask<IReadOnlyList<RolledDrop>> DrawAsync(
        MonsterDropRequest request, MonsterDropParticipant participant, CancellationToken cancellationToken) =>
        this.DrawAsync(QuestEnemyDropRequest.FromMonster(request), participant, cancellationToken);

    public async ValueTask<IReadOnlyList<RolledDrop>> DrawAsync(
        QuestEnemyDropRequest kill,
        MonsterDropParticipant participant,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kill);
        var result = new List<RolledDrop>();
        var bag = containers.FindContainer(participant.CharacterId, InventoryContainerType.Main);
        if (bag is null)
            return result;
        var held = (await bag.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(item => item.ItemId > 0)
            .GroupBy(item => item.ItemId)
            .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.Count));
        var carried = await logs.LogOf(participant.AccountId, participant.CharacterId)
            .CarriedAsync(cancellationToken).ConfigureAwait(false);
        var hasQuestHelper = carried.Count > 0 && (await dropBenefits.ReadAsync(participant.AccountId, cancellationToken,
            GameplayBenefitScope.For(participant.AccountId)).ConfigureAwait(false)).Effects<QuestHelperDropBenefit>().Any();
        return await rules.DrawAsync(kill, participant,
            carried.Select(active => active.QuestId).ToArray(), held, hasQuestHelper, cancellationToken)
            .ConfigureAwait(false);
    }
}
