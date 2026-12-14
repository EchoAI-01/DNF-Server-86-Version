using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;

namespace Dfo.Server.Application.Quests;

internal sealed class QuestEventInterests(IQuestContentRuleService content, IDailyChallengeStore periods,
    ICharacterDailyChallengeTable groups, ICharacterDailyChallengeEntryTable entries, IDailyResetRuleService days)
{
    private sealed record Index(HashSet<int> Seeking, HashSet<int> Collection);
    private Index? index;

    internal async ValueTask<bool> ItemsAsync(InventoryContentsChanged change, bool daily, CancellationToken ct)
    {
        if (change.ChangedItemIds.IsDefaultOrEmpty || content is not IContentReadiness { IsLoaded: true }) return true;
        var current = Volatile.Read(ref index);
        if (current is null)
        {
            // Active quests and account membership can change before consumption. Use the entire
            // content set so a change never loses a potentially relevant offline/shared delivery.
            var built = new Index([], []);
            foreach (var quest in await content.AllAsync(ct).ConfigureAwait(false))
            {
                if (quest.SeekingItems is not { } requirements) continue;
                foreach (var item in requirements)
                {
                    if (item.ItemId > 0) built.Seeking.Add(item.ItemId);
                    if (quest.ObjectiveTypeCode == "seeking") built.Collection.Add(item.ItemId);
                }
            }
            current = Interlocked.CompareExchange(ref index, built, null) ?? built;
        }
        var watched = daily ? current.Collection : current.Seeking;
        foreach (var id in change.ChangedItemIds)
            if (watched.Contains(id)) return true;
        return false;
    }

    internal async ValueTask<bool> KillAsync(MonsterDefeated kill, DateTimeOffset at, CancellationToken ct)
    {
        if (content is not IContentReadiness { IsLoaded: true }) return true;
        var character = kill.CharacterId;
        // A first kill can initialize the game day. Only the assigned objectives for an already
        // initialized period are stable. A delivery crossing the reset is rejected by AdvanceAsync.
        if (await periods.FindPeriodAsync(character, ct).ConfigureAwait(false) != days.PeriodStart(at).UtcTicks)
            return true;
        foreach (var group in await groups.ReadAsync(character, ct).ConfigureAwait(false))
        {
            if (group.GroupIndex is < 0 or > 4) continue;
            foreach (var entry in await entries.ReadAsync(character, group.GroupIndex, ct).ConfigureAwait(false))
            {
                if (entry.ValueB <= 0) continue;
                var quest = await content.FindAsync(entry.TrackLikeId, ct).ConfigureAwait(false);
                if (quest is null || quest.Grade == QuestGrade.Challenge && DailyChallengeRuleService.CouldMatchKill(quest, kill))
                    return true;
            }
        }
        return false;
    }
}
