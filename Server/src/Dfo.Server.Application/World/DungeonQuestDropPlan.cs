using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

/// <summary>Only actual awards consume a run's allowance. Unopened objects and failed grants cost nothing.</summary>
internal sealed class DungeonQuestDropPlan(QuestDropRules rules, Dictionary<int, long> held) : IDungeonQuestDropPlan
{
    public static readonly DungeonQuestDropPlan Empty = new(new([], new HashSet<int>(), []), []);
    private readonly QuestHelperDropAdjustment helper = new(rules.HelperItems, rules.MinimumRates);

    public bool Protects(int itemId) => held.ContainsKey(itemId);

    public IReadOnlyList<RolledDrop> Draw(QuestEnemyDropRequest request, MonsterDropParticipant participant) =>
        held.Count == 0 ? [] : QuestMonsterDropRules.Draw(request, participant, rules.Definitions, held, helper);

    public int Reserve(IDomainTransaction transaction, RolledDrop drop, int count)
    {
        if (count <= 0 || !held.ContainsKey(drop.ItemId)) return 0;
        var awards = transaction.Enlist(this, () => new Awards(held));
        return awards.Reserve(drop.ItemId, drop.GrantLimit, count);
    }

    private sealed class Awards(Dictionary<int, long> committed) : ITransactionParticipant
    {
        private readonly Dictionary<int, long> pending = [];
        public bool CommitCanFail => false;

        public int Reserve(int itemId, int limit, int requested)
        {
            var current = pending.GetValueOrDefault(itemId, committed[itemId]);
            if (current >= limit) return 0;
            var count = (int)Math.Min(requested, limit - current);
            pending[itemId] = current + count;
            return count;
        }

        public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask CommitAsync(CancellationToken ct)
        {
            foreach (var (itemId, quantity) in pending) committed[itemId] = quantity;
            return ValueTask.CompletedTask;
        }
    }
}
