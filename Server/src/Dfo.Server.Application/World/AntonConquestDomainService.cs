using System.Collections.Immutable;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

internal sealed class AntonConquestDomainService(
    IAntonConquestRuleService rules,
    IDungeonEntryIntentDomainService entryIntents,
    IDailyResetRuleService daily,
    TimeProvider clock,
    ISelectedSessionDomainService sessions,
    IUsageQuotaDomainService quotas,
    IEventService eventBus,
    IDungeonAdmissionDomainService admission,
    IDungeonStructureRuleService layouts,
    IDungeonVisitDomainService visits,
    IDungeonRunCombatDomainService runs,
    IMonsterDropDomainService drops,
    IItemDeliveryDomainService items) : IAntonConquestDomainService
{
    public DungeonRunKind Kind => DungeonRunKind.AntonConquest;

    public bool SupportsDungeon(int dungeonId) => rules.SupportsDungeon(dungeonId);

    public bool SupportsSequence(int sequenceKey) => rules.SupportsSequence(sequenceKey);

    // Selection leaves the town area. Only the session's pending intent retains its actual gate.
    public ValueTask<bool> IsSelectingAsync(SelectedSessionIdentity session, CancellationToken ct) =>
        entryIntents.Find(session) is { Kind: not DungeonEntryIntentKind.AntonRaid, SelectionOrigin: { } origin }
            ? rules.IsGateAsync(origin, ct)
            : ValueTask.FromResult(false);

    public async ValueTask<DungeonEntryAttempt> EnterAsync(DungeonEntryContext context, CancellationToken ct)
    {
        if (rules.FindByDungeon(context.DungeonId) is not { } sequence)
            return DungeonEntryAttempt.Refused(DungeonEntryFailure.DungeonNotFound);
        if (context.IsRaidChannel || context.RequestMode != 0 || context.PracticeMode != 0
            || context.MirrorQuestId is not null
            || context.Facts.Intent.Kind is not (DungeonEntryIntentKind.Interactive or DungeonEntryIntentKind.Directed)
            || context.Participants.Count is < 1 or > 4)
            return DungeonEntryAttempt.Refused(DungeonEntryFailure.MissingPrerequisite);
        if (context.Facts.Difficulty != sequence.Difficulty)
            return DungeonEntryAttempt.Refused(DungeonEntryFailure.DifficultyNotUnlocked);

        var day = daily.PeriodDay(clock.GetUtcNow());
        var prerequisites = rules.PrerequisitesFor(context.DungeonId);
        foreach (var member in context.Participants)
        {
            if (sessions.Find(member.AccountId) is not { } selected
                || selected.CharacterId != member.CharacterId
                || !sessions.IsInWorld(selected))
                return new(null, DungeonEntryFailure.MissingPrerequisite, member.Slot);

            foreach (var prerequisite in prerequisites)
            {
                if (await quotas.ReadAsync(member.CharacterId,
                        UsageQuotaKey.AntonConquestStageClear(sequence.SequenceKey, prerequisite, day), ct)
                    .ConfigureAwait(false) is null)
                    return new(null, DungeonEntryFailure.MissingOrdinaryMapOpening, member.Slot);
            }
        }

        var plan = new AntonConquestRunPlan(
            sequence.SequenceKey,
            day,
            sequence.ShowIndividualProcess,
            rules.IsRewardableDungeon(context.DungeonId));
        var admissionOptions = new DungeonAdmissionOptions
        {
            RequireMinimumLevel = true,
            EnforceOrdinaryDifficulty = false,
            RequiredQuestIds = rules.RequiredUnlockQuests(context.DungeonId),
        };
        return await admission.ExecuteAsync(context, admissionOptions,
            (receipt, token) => visits.ResolveAndEnterAsync(layouts, context.Participants, context.DungeonId,
                context.Facts, receipt, layout => layout with
                {
                    Mode = new DungeonRunMode.AntonConquest(plan),
                }, token), ct).ConfigureAwait(false);
    }

    public async ValueTask CompleteClearAsync(DungeonActorDeathClaim death,
        IReadOnlyList<SelectedSessionIdentity> participants, CancellationToken ct)
    {
        var run = runs.Find(death.CharacterId);
        if (run is null || run.Layout.Mode is not DungeonRunMode.AntonConquest { Plan: var plan }
            || run.RunId != death.RunId || !run.IsBossRoom
            || !runs.IsActorDeathClaimCurrent(death) || !runs.WillClearMap(death))
            throw new InvalidOperationException("Anton Conquest requires the current boss room clear.");

        var dungeonId = run.Layout.DungeonId;
        foreach (var participant in participants.DistinctBy(member => member.CharacterId))
        {
            // A clear belongs to the entry game day even when the boss dies after 06:00.
            var key = UsageQuotaKey.AntonConquestStageClear(plan.SequenceKey, dungeonId, plan.EntryDay);
            if (await quotas.ReadAsync(participant.CharacterId, key, ct).ConfigureAwait(false) is null)
            {
                await eventBus.DirectAsync(
                    new AntonConquestStageCleared(participant.CharacterId, plan.SequenceKey, dungeonId, plan.EntryDay),
                    ct).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask<IReadOnlyList<RolledDrop>> PrepareDailyMonsterDropsAsync(
        DungeonActorDeathClaim death,
        IReadOnlyDictionary<CharacterId, byte> levels,
        CancellationToken ct)
    {
        var run = death.Run;
        if (run.Layout.Mode is not DungeonRunMode.AntonConquest { Plan: var plan })
            return [];

        var monster = death.ActorState?.Actor ?? throw new InvalidOperationException("Anton Conquest monster was not captured.");
        if (!rules.IsDailyDropLimitedMonster(run.Layout.DungeonId, monster.Code))
            return [];

        var key = UsageQuotaKey.AntonConquestMonsterDrop(plan.SequenceKey, monster.Code, plan.EntryDay);
        var claimed = ImmutableArray.CreateBuilder<CharacterId>();
        var result = new List<RolledDrop>();
        foreach (var member in run.Participants.OrderBy(member => member.Slot))
        {
            if (!levels.TryGetValue(member.CharacterId, out var level)
                || await quotas.ReadAsync(member.CharacterId, key, ct).ConfigureAwait(false) is not null)
                continue;

            var context = new MonsterDropContext(
                run.RunId,
                run.Layout.DungeonId,
                run.Layout.Seed,
                death.Actor.Cell,
                run.CurrentRoomMapId,
                run.Difficulty,
                death.Actor.Sequence,
                run.Layout.LevelOf(monster.Level),
                monster.ActorType,
                member.CharacterId,
                [new(member.AccountId, member.CharacterId)],
                run.CurrentCellState.DrawMultipliers);
            var generated = drops.GeneratePersonalIndependent(monster.Code, context, level, member.Slot, ct);
            if (generated.Count == 0)
                continue;

            claimed.Add(member.CharacterId);
            foreach (var drop in generated)
                result.Add(drop with { OwnerCharacterId = member.CharacterId });
        }

        if (claimed.Count > 0)
        {
            await eventBus.DirectAsync(
                new AntonConquestMonsterDropRecorded(plan.SequenceKey, monster.Code, plan.EntryDay, claimed.ToImmutable()),
                ct).ConfigureAwait(false);
        }

        return result;
    }

    public async ValueTask<IReadOnlyList<AntonAwakeningRewardGrantEntry>> GrantAwakeningRewardsAsync(
        DungeonRunId runId,
        IReadOnlyList<SelectedSessionIdentity> participants,
        CancellationToken ct)
    {
        var ordered = participants
            .Where(session => sessions.IsInWorld(session))
            .DistinctBy(session => session.CharacterId)
            .Select(session => (Session: session, Run: runs.Find(session.CharacterId)))
            .Where(pair => pair.Run is { IsSettled: true } run
                && run.RunId == runId
                && run.Layout.Mode is DungeonRunMode.AntonConquest { Plan.IsRewardable: true })
            .OrderBy(pair => pair.Run!.Participants.FirstOrDefault(member => member.CharacterId == pair.Session.CharacterId)?.Slot ?? byte.MaxValue)
            .ThenBy(pair => pair.Session.WireUserId)
            .ToArray();
        if (ordered.Length == 0)
            return [];

        var run = ordered[0].Run!;
        var plan = ((DungeonRunMode.AntonConquest)run.Layout.Mode).Plan;
        var granted = new List<AntonAwakeningRewardGrantEntry>(ordered.Length);
        foreach (var (session, _) in ordered)
        {
            var key = UsageQuotaKey.AntonConquestReward(plan.SequenceKey, run.Layout.DungeonId, plan.EntryDay);
            if (await quotas.ReadAsync(session.CharacterId, key, ct).ConfigureAwait(false) is not null)
                continue;

            var seed = AntonConquestRules.DeriveRewardSeed(unchecked((ulong)run.Layout.Seed), run.RunId.Value, session.CharacterId.Value);
            var draw = rules.DrawAwakeningReward(run.Layout.DungeonId, seed);
            if (draw is null)
                continue;

            await eventBus.DirectAsync(
                new AntonConquestRewardClaimed(session.CharacterId, plan.SequenceKey, run.Layout.DungeonId, plan.EntryDay),
                ct).ConfigureAwait(false);

            var receipt = await items.GrantToInventoryAsync(
                session.AccountId,
                session.CharacterId,
                [new(draw.ItemId, draw.Quantity)],
                "暴走安徒恩通关奖励",
                ct,
                mailOverflow: true,
                options: new()
                {
                    MailBody = "背包空间不足，暴走安徒恩通关奖励已通过邮件发放。",
                    NotifyOnline = true,
                }).ConfigureAwait(false);

            granted.Add(new AntonAwakeningRewardGrantEntry(
                session.CharacterId,
                session.WireUserId,
                draw.CardType,
                Flags: 0,
                draw.ItemId,
                draw.Quantity,
                receipt.Inventory,
                receipt.MailedCount > 0));
        }

        return granted;
    }

    public async ValueTask<AntonConquestSyncState?> ReadSyncStateAsync(
        CharacterId character, int sequenceKey, DateTimeOffset at, CancellationToken ct)
    {
        if (rules.FindBySequence(sequenceKey) is not { } sequence)
            return null;

        var day = daily.PeriodDay(at);
        var cleared = new HashSet<int>();
        foreach (var dungeonId in sequence.DungeonIds)
        {
            if (await quotas.ReadAsync(character,
                    UsageQuotaKey.AntonConquestStageClear(sequenceKey, dungeonId, day), ct).ConfigureAwait(false) is not null)
                cleared.Add(dungeonId);
        }

        return rules.BuildSyncState(sequenceKey, cleared);
    }

    public async ValueTask<IReadOnlyList<AntonConquestSyncState>> ReadAllSyncStatesAsync(
        CharacterId character, DateTimeOffset at, CancellationToken ct)
    {
        var states = new List<AntonConquestSyncState>();
        foreach (var key in rules.SequenceKeys)
        {
            if (await ReadSyncStateAsync(character, key, at, ct).ConfigureAwait(false) is { } state)
                states.Add(state);
        }

        return states;
    }
}
