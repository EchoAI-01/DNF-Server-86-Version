using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Data.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Achievements;

internal sealed class AchievementDomainService(IAchievementRuleService rules, IAchievementPersistence persistence,
    IEventService events, IAchievementCharacterFactsDomainService characterFacts,
    ITitleBookPersistence titlePersistence, ITitleBookRuleService titleRules,
    ICharacterTable characters) : IAchievementDomainService, IDomainEventSubscriber<MonsterDefeated>,
    IDomainEventSubscriber<DungeonCompleted>, IDomainEventSubscriber<QuestCompleted>, IDomainEventSubscriber<ItemUsed>,
    IDomainEventSubscriber<MaterialConsumed>, IDomainEventSubscriber<CharacterLevelChanged>,
    IDomainEventSubscriber<InventoryContentsChanged>, IDomainEventSubscriber<AntonRaidAchievementClear>
{
    public async ValueTask PrepareAsync(CharacterId character, int level, CancellationToken ct)
    {
        var facts = await characterFacts.ReadAsync(character, ct);
        await PrepareAsync(character, facts with { Level = level }, ct);
    }
    private async ValueTask PrepareAsync(CharacterId character, AchievementCharacterFacts facts, CancellationToken ct)
    {
        var progress = await CurrentProgressAsync(character, ct);
        var activated = titleRules.ActivatedAchievements((await titlePersistence.ReadUnlockedSlotsAsync(character, ct)).ToHashSet());
        var confirmed = rules.CompletedFromFacts(progress, facts.ClearedQuests, activated);
        var storedComplete = new HashSet<int>();
        foreach (var row in progress)
            if (row.Completed) storedComplete.Add(row.AchievementId);
        foreach (var d in rules.ClearQuestRules())
            if (!confirmed.Contains(d.Id) && storedComplete.Contains(d.Id))
            {
                await persistence.ResetPendingAsync(character, d.Id, rules.InitialRemaining(d), ct);
                await events.EnqueueAsync(new AchievementProgressChanged(character, d.Id), ct);
            }
        var known = new HashSet<int>(progress.Count + activated.Count);
        foreach (var row in progress) known.Add(row.AchievementId);
        known.UnionWith(activated);
        foreach (var definition in rules.Catalog())
            if (facts.Level >= definition.MinimumLevel && !known.Contains(definition.Id))
                await persistence.EnsureAsync(character, definition.Id, rules.InitialRemaining(definition), ct);
        await ReconcileAuthoritativeAsync(character, facts, ct);
    }
    public async ValueTask<IReadOnlyList<CharacterAchievementProgressState>> GetAsync(CharacterId character, CancellationToken ct) =>
        (await CurrentProgressAsync(character, ct)).Select(Project).ToArray();
    /// <summary>The character's rows of rules the catalog still has.</summary>
    private async ValueTask<IReadOnlyList<AchievementProgress>> CurrentProgressAsync(CharacterId character, CancellationToken ct)
    {
        var stored = await persistence.ReadAsync(character, ct);
        var current = 0;
        foreach (var row in stored)
            if (rules.IsKnown(row.AchievementId)) current++;
        if (current == stored.Count) return stored;
        var rows = new AchievementProgress[current];
        current = 0;
        foreach (var row in stored)
            if (rules.IsKnown(row.AchievementId)) rows[current++] = row;
        return rows;
    }
    public ValueTask<IReadOnlyList<int>> UnlockSatisfiedAchievementsAsync(CharacterId character, CancellationToken ct) =>
        CheckSatisfiedAsync(character, static _ => true, ct);

    private async ValueTask<IReadOnlyList<int>> CheckSatisfiedAsync(CharacterId character,
        Func<AchievementDefinition, bool> relevant, CancellationToken ct)
    {
        var progress = (await CurrentProgressAsync(character, ct)).ToDictionary(x => x.AchievementId);
        var unlocked = titleRules.ActivatedAchievements((await titlePersistence.ReadUnlockedSlotsAsync(character, ct)).ToHashSet());
        var candidates = rules.Catalog().Where(x => !unlocked.Contains(x.Id)
            && relevant(x) && rules.CanCheckSnapshot(x) && (!progress.TryGetValue(x.Id, out var p) || p.P2 == 0 && p.P3 == 0)).ToArray();
        // Completed non-dependency rules need no character snapshot.
        var needsCheck = candidates.Where(x => !progress.TryGetValue(x.Id, out var p) || !p.Completed
            || x.Condition.Type is "clear quest" or "clearquest").ToArray();
        if (needsCheck.Length == 0) return [];
        var facts = await characterFacts.ReadForUnlockAsync(character, needsCheck, ct);
        var completed = rules.CompletedFromFacts(progress.Values.ToArray(), facts.ClearedQuests, unlocked).ToHashSet();
        var pending = needsCheck.Where(x => !completed.Contains(x.Id)).ToArray();
        foreach (var d in pending.Where(x => progress.TryGetValue(x.Id, out var p) && p.Completed))
            await persistence.ResetPendingAsync(character, d.Id, rules.InitialRemaining(d), ct);
        var newlyCompleted = new List<int>();
        bool Cleared(int id) => completed.Contains(id) || !rules.IsKnown(id) && facts.ClearedQuests.Contains(id);
        for (var pass = 0; pass < pending.Length; pass++)
        {
            var changed = false;
            foreach (var d in pending)
            {
                if (completed.Contains(d.Id) || facts.Level < d.MinimumLevel || facts.Level > d.MaximumLevel) continue;
                if (d.RequiresHardcore is { } mode && facts.Hardcore != mode) continue;
                var groups = d.PrerequisiteGroups.Count > 0 ? d.PrerequisiteGroups
                    : d.Prerequisites.Count > 0 ? new[] { d.Prerequisites } : [];
                if (groups.Count > 0 && !groups.Any(g => g.Where(x => x > 0).All(Cleared))) continue;
                var satisfied = d.Condition.Type is "clear quest" or "clearquest"
                    ? d.Condition.Values.All(Cleared) : await rules.IsSatisfiedAsync(d, facts, ct) == true;
                if (!satisfied) continue;
                if (!progress.ContainsKey(d.Id)) await persistence.EnsureAsync(character, d.Id, rules.InitialRemaining(d), ct);
                if (await CompleteAsync(character, d.Id, ushort.MaxValue, ct))
                {
                    completed.Add(d.Id); newlyCompleted.Add(d.Id); changed = true;
                }
            }
            if (!changed) break;
        }
        return newlyCompleted;
    }
    public async ValueTask<CharacterAchievementProgressState?> ReconcileAsync(CharacterId character, int achievementId, bool reportedSingleStep, CancellationToken ct)
    {
        var definition = rules.Catalog().FirstOrDefault(d => d.Id == achievementId);
        if (definition is null) return null;
        var facts = await characterFacts.ReadAsync(character, ct);
        await PrepareAsync(character, facts, ct);
        if (reportedSingleStep && rules.IsClientReportedClear(definition)
            && await EligibleAsync(character, definition, facts, ct)
            && await CompleteAsync(character, achievementId, 1, ct))
            await ReconcileAuthoritativeAsync(character, facts, ct);
        return (await GetAsync(character, ct)).FirstOrDefault(x => x.AchievementId == achievementId);
    }
    private static CharacterAchievementProgressState Project(AchievementProgress p) => new(p.AchievementId,
        (ushort)Math.Clamp(p.Remaining, 0, ushort.MaxValue), (ushort)Math.Clamp(p.P2, 0, ushort.MaxValue),
        (ushort)Math.Clamp(p.P3, 0, ushort.MaxValue), (ushort)Math.Clamp(p.P4, 0, ushort.MaxValue));
    private async ValueTask<bool> EligibleAsync(CharacterId character, AchievementDefinition d, AchievementCharacterFacts facts, CancellationToken ct)
    {
        if (facts.Level < d.MinimumLevel || facts.Level > d.MaximumLevel) return false;
        if (d.RequiresHardcore is { } mode && facts.Hardcore != mode) return false;
        var groups = d.PrerequisiteGroups.Count > 0 ? d.PrerequisiteGroups
            : d.Prerequisites.Count > 0 ? new[] { d.Prerequisites } : [];
        if (groups.Count == 0) return true;
        foreach (var group in groups)
        {
            var fulfilled = true;
            foreach (var prerequisite in group)
            {
                if (prerequisite <= 0) continue;
                if (rules.IsKnown(prerequisite)
                    ? !await persistence.IsCompletedAsync(character, prerequisite, ct)
                    : !facts.ClearedQuests.Contains(prerequisite)) { fulfilled = false; break; }
            }
            if (fulfilled) return true;
        }
        return false;
    }
    private async ValueTask<bool> CompleteAsync(CharacterId character, int id, int count, CancellationToken ct)
    {
        if (await persistence.IsCompletedAsync(character, id, ct)) return true;
        var before = (await persistence.ReadAsync(character, ct)).FirstOrDefault(x => x.AchievementId == id);
        if (before is null || before.Remaining <= 0 || before.P2 != 0 || before.P3 != 0) return false;
        var complete = await persistence.AdvanceAsync(character, id, count, ct);
        await events.EnqueueAsync(new AchievementProgressChanged(character, id), ct);
        if (complete) await events.EnqueueAsync(new AchievementCompleted(character, id), ct);
        return complete;
    }
    private async ValueTask ReconcileAuthoritativeAsync(CharacterId character, AchievementCharacterFacts facts, CancellationToken ct)
    {
        var progress = await CurrentProgressAsync(character, ct);
        var completed = rules.CompletedFromFacts(progress, facts.ClearedQuests,
            titleRules.ActivatedAchievements((await titlePersistence.ReadUnlockedSlotsAsync(character, ct)).ToHashSet())).ToHashSet();
        bool Cleared(int id)
        {
            if (completed.Contains(id)) return true;
            if (rules.IsKnown(id)) return false;
            return facts.ClearedQuests.Contains(id);
        }
        // Follow completed dependencies to a fixed point. Unsupported rules never complete from client deltas.
        var passes = rules.Catalog().Count;
        for (var pass = 0; pass < passes; pass++)
        {
            var changed = false;
            foreach (var d in rules.ClearQuestRules())
            {
                if (completed.Contains(d.Id) || !rules.IsSupported(d)) continue;
                var fulfilled = true;
                foreach (var required in d.Condition.Values)
                    if (!Cleared(required)) { fulfilled = false; break; }
                // Eligibility reads stored completions, so it is asked only of what the quests already fulfil.
                if (!fulfilled || !await EligibleAsync(character, d, facts, ct)) continue;
                if (!progress.Any(x => x.AchievementId == d.Id))
                    await persistence.EnsureAsync(character, d.Id, rules.InitialRemaining(d), ct);
                if (await CompleteAsync(character, d.Id, ushort.MaxValue, ct)) { completed.Add(d.Id); changed = true; }
            }
            if (!changed) break;
        }
    }
    /// <param name="eventId">The outbox delivery being consumed, which may arrive again; none for a
    /// follow-up, which runs once.</param>
    private async ValueTask ApplyAsync(Guid? eventId, CharacterGameplayFact fact, CancellationToken ct)
    {
        if (fact.Kind is not ("level.changed" or "quest.completed")) await ContributeAsync(eventId, fact, ct);
        else if (await FirstDeliveryAsync(eventId, fact.CharacterId, ct)) await SettleAsync(fact, ct);
    }
    private ValueTask<bool> FirstDeliveryAsync(Guid? eventId, CharacterId character, CancellationToken ct) =>
        eventId is { } delivered ? persistence.TryConsumeFactAsync(character, delivered, ct) : ValueTask.FromResult(true);

    /// <summary>A new level or a cleared quest changes what the whole catalog asks of the character,
    /// so the catalog is prepared and settled again, as on entering the game.</summary>
    private async ValueTask SettleAsync(CharacterGameplayFact fact, CancellationToken ct)
    {
        var facts = await characterFacts.ReadAsync(fact.CharacterId, ct);
        await PrepareAsync(fact.CharacterId, facts.Level, ct);
        if (fact.Kind == "level.changed") await UnlockSatisfiedAchievementsAsync(fact.CharacterId, ct);
        else await CheckSatisfiedAsync(fact.CharacterId, static x => x.Condition.Type is "first grow" or "awakening", ct);
        await ReconcileAuthoritativeAsync(fact.CharacterId, facts, ct);
    }

    /// <summary>Counts a kill, a clear or a used item toward the rules it names, and does nothing else.</summary>
    /// <remarks>
    /// These are the commonest facts and most count toward no rule at all -- the catalog may have no
    /// hunt for any monster -- so nothing is read until a rule matches. Preparing the catalog's rows
    /// and settling the rules that follow cleared quests belongs to entering the game, levelling and
    /// completing quests (<see cref="SettleAsync"/>); a fact here adds to that only when it completes
    /// a rule, since another rule may name the one it completed. A fact that counts toward nothing is
    /// not recorded as consumed either: delivering it again would change nothing.
    /// </remarks>
    private async ValueTask ContributeAsync(Guid? eventId, CharacterGameplayFact fact, CancellationToken ct)
    {
        var character = fact.CharacterId;
        AchievementCharacterFacts? facts = null;
        bool? first = null;
        var completed = false;
        foreach (var d in rules.ContributorsOf(fact))
        {
            var count = rules.Contribution(d, fact);
            if (count <= 0) continue;
            if (!(first ??= await FirstDeliveryAsync(eventId, character, ct))) return;
            var row = (await persistence.ReadAsync(character, ct)).FirstOrDefault(x => x.AchievementId == d.Id);
            if (row is { Completed: true }) continue;
            facts ??= await characterFacts.ReadAsync(character, ct);
            if (!await EligibleAsync(character, d, facts, ct)) continue;
            if (row is null)
            {
                // The row entering the game would have prepared, unless a title already stands for the rule.
                if (titleRules.ActivatedAchievements((await titlePersistence.ReadUnlockedSlotsAsync(character, ct)).ToHashSet()).Contains(d.Id))
                    continue;
                await persistence.EnsureAsync(character, d.Id, rules.InitialRemaining(d), ct);
            }
            completed |= await CompleteAsync(character, d.Id, count, ct);
        }
        if (completed) await ReconcileAuthoritativeAsync(character, facts!, ct);
    }
    public ValueTask HandleAsync(DomainEventEnvelope<AntonRaidAchievementClear> e, CancellationToken ct) =>
        ApplyAsync(e.EventId, new(e.Payload.Character, "raid.phase-cleared", e.Payload.Phase,
            RaidRole: e.Payload.Role), ct);

    public async ValueTask HandleAsync(DomainEventEnvelope<InventoryContentsChanged> e, CancellationToken ct)
    {
        var container = e.Payload.Container;
        var changed = e.Payload.ChangedItemIds.IsDefaultOrEmpty ? null : e.Payload.ChangedItemIds.ToHashSet();
        if (container.TryGetCharacterOwner(out var character, out var type))
        {
            if (RelevantTo(type, changed) is { } relevant) await CheckInventoryAsync(character, relevant, ct);
        }
        else if (container.TryGetAccountOwner(out var account, out type) && type == InventoryContainerType.SharedMaterial
            && RelevantTo(type, changed) is { } shared)
        {
            foreach (var row in await characters.ReadByAccountAsync(account, ct))
                await CheckInventoryAsync(new CharacterId(row.CharacterId), shared, ct);
        }
    }
    /// <summary>The rules a change of <paramref name="type"/> may satisfy, or none when the catalog has
    /// no such rule, so a change nothing asks about reads nothing.</summary>
    /// <param name="changed">The items that changed; none when unknown, which asks every such rule.</param>
    private Func<AchievementDefinition, bool>? RelevantTo(InventoryContainerType type, IReadOnlySet<int>? changed)
    {
        Func<AchievementDefinition, bool> relevant = d => MatchesInventory(d, type)
            && (changed is null || type is not (InventoryContainerType.Main or InventoryContainerType.SharedMaterial)
                || NamesAny(d, changed));
        foreach (var d in rules.Catalog())
            if (relevant(d)) return relevant;
        return null;
    }
    /// <summary>Whether a bag rule may be satisfied by a change of <paramref name="changed"/>.</summary>
    /// <remarks>A bag rule asks for counts of the items it names, so only a change of one of them can
    /// satisfy it; its level gate is asked again on levelling. One gated on prerequisites as well is
    /// asked at every change, since they may have been met since it was last asked.</remarks>
    private static bool NamesAny(AchievementDefinition d, IReadOnlySet<int> changed)
    {
        if (d.Prerequisites.Count > 0 || d.PrerequisiteGroups.Count > 0) return true;
        var values = d.Condition.Values;
        for (var i = 0; i < values.Count; i += 2)
            if (changed.Contains(values[i])) return true;
        return false;
    }
    // A follow-up (see DomainEventFollowUps) runs once, so it needs no consumption record.
    private async ValueTask CheckInventoryAsync(CharacterId character, Func<AchievementDefinition, bool> relevant, CancellationToken ct)
    {
        if (await characters.FindStandingAsync(character, ct) is null) return;
        var completed = await CheckSatisfiedAsync(character, relevant, ct);
        if (completed.Count > 0)
            await ReconcileAuthoritativeAsync(character, await characterFacts.ReadAsync(character, ct), ct);
    }
    private static bool MatchesInventory(AchievementDefinition d, InventoryContainerType type) => type switch
    {
        InventoryContainerType.Main or InventoryContainerType.SharedMaterial => d.Condition.Type == "seeking"
            && d.Condition.Values.FirstOrDefault() > 0,
        InventoryContainerType.Avatar => d.Condition.Type == "seeking"
            && d.Condition.Values.FirstOrDefault() == -7 && d.Condition.SubType != 25,
        InventoryContainerType.Pet => d.Condition.Type == "seeking" && d.Condition.SubType == 25,
        InventoryContainerType.Equipment => d.Condition.Type == "equipped item"
            || d.Condition.Type == "seeking" && d.Condition.Values.FirstOrDefault() == -7,
        _ => false,
    };
    public ValueTask HandleAsync(DomainEventEnvelope<MonsterDefeated> e, CancellationToken ct) => ApplyAsync(null,
        new(e.Payload.CharacterId, "monster.defeated", e.Payload.MonsterId, 1, e.Payload.DungeonId, e.Payload.Difficulty), ct);
    public ValueTask HandleAsync(DomainEventEnvelope<DungeonCompleted> e, CancellationToken ct) => ApplyAsync(e.EventId,
        new(e.Payload.CharacterId, "dungeon.cleared", e.Payload.DungeonId, 1, e.Payload.DungeonId, e.Payload.Difficulty), ct);
    public ValueTask HandleAsync(DomainEventEnvelope<QuestCompleted> e, CancellationToken ct) => ApplyAsync(e.EventId, new(e.Payload.CharacterId, "quest.completed", e.Payload.QuestId), ct);
    public ValueTask HandleAsync(DomainEventEnvelope<ItemUsed> e, CancellationToken ct) => ApplyAsync(e.EventId, new(e.Payload.CharacterId, "item.used", e.Payload.ItemId, e.Payload.Count), ct);
    public ValueTask HandleAsync(DomainEventEnvelope<MaterialConsumed> e, CancellationToken ct) => ApplyAsync(e.EventId, new(e.Payload.CharacterId, "material.consumed", e.Payload.ItemId, e.Payload.Count), ct);
    public ValueTask HandleAsync(DomainEventEnvelope<CharacterLevelChanged> e, CancellationToken ct) => ApplyAsync(e.EventId, new(e.Payload.CharacterId, "level.changed", e.Payload.After), ct);
}

internal sealed class CharacterGameplayFactDomainService(IEventService events, DomainEventFollowUps followUps) : ICharacterGameplayFactDomainService
{
    // A kill is the most frequent fact there is and only feeds progress that may be lost; see DomainEventFollowUps.
    public ValueTask RecordMonsterDefeatedAsync(MonsterDefeated fact, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        followUps.Follow(fact);
        return ValueTask.CompletedTask;
    }
    public async ValueTask RecordDungeonCompletedAsync(DungeonCompleted fact, CancellationToken ct) => _ = await events.EnqueueAsync(fact, ct);
}
