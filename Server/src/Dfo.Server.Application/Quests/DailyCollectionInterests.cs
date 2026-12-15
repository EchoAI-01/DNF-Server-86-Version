using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Quests;

internal sealed class DailyCollectionInterests(QuestEventInterests catalog, IQuestContentRuleService content,
    IDailyChallengeStore periods, ICharacterDailyChallengeEntryTable entries, IDailyResetRuleService days,
    IDomainTransactionAccessor transactions)
{
    // Assignments are fixed until the next game day. Never cache remaining counts:
    // removing a stack can make a previously satisfied objective incomplete again.
    private sealed record Assignment(CharacterId Character, long Period, int[] Items);
    private readonly Assignment?[] slots = new Assignment?[4096];

    private int Slot(CharacterId character) => (int)((uint)character.Value % (uint)slots.Length);

    internal async ValueTask<bool> MatchesAsync(InventoryContentsChanged change, DateTimeOffset at, CancellationToken ct)
    {
        if (!await catalog.ItemsAsync(change, daily: true, ct).ConfigureAwait(false)) return false;
        if (change.ChangedItemIds.IsDefaultOrEmpty || content is not IContentReadiness { IsLoaded: true }
            || !change.Container.TryGetCharacterOwner(out var character, out var type)
            || type != InventoryContainerType.Main) return true;

        var period = days.PeriodStart(at).UtcTicks;
        int[]? items;
        if (Volatile.Read(ref slots[Slot(character)]) is { } current
            && current.Character == character && current.Period == period)
            items = current.Items;
        else
        {
            if (await periods.FindPeriodAsync(character, ct).ConfigureAwait(false) != period) return true;
            var assigned = await entries.ReadAsync(character, 4, ct).ConfigureAwait(false);
            items = await RememberAsync(character, period, assigned.Select(x => x.TrackLikeId), ct).ConfigureAwait(false);
        }
        return items is null || items.Any(change.ChangedItemIds.Contains);
    }

    internal async ValueTask<int[]?> RememberAsync(CharacterId character, long period, IEnumerable<int> quests,
        CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(DailyCollectionInterests) + "." + nameof(RememberAsync));
        if (content is not IContentReadiness { IsLoaded: true }) return null;
        var items = new HashSet<int>();
        foreach (var id in quests)
        {
            var quest = await content.FindAsync(id, ct).ConfigureAwait(false);
            if (quest is null) return null;
            if (quest is { ObjectiveTypeCode: "seeking", SeekingItems: { } required })
                foreach (var item in required) items.Add(item.ItemId);
        }
        var value = new Assignment(character, period, [.. items]);
        if (transactions.Current is { IsReadOnly: false } tx)
            tx.RegisterAfterCommit((this, character), _ =>
            {
                Volatile.Write(ref slots[Slot(character)], value);
                return ValueTask.CompletedTask;
            });
        return value.Items;
    }
}
