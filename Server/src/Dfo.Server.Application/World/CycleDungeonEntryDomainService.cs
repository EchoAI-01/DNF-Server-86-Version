using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.World;

internal sealed class CycleDungeonEntryDomainService(ISelectedSessionDomainService sessions,
    IDungeonEntryIntentDomainService intents, ICharacterDomainService characters,
    ICharacterQuestLogDomainService quests, ICycleDungeonRuleService rules,
    IDungeonVisitDomainService visits, ICharacterDungeonDifficultyDomainService difficulties,
    IDungeonDifficultyRuleService difficultyRules, IQuestDefinitionDomainService definitions,
    IQuestProgressDomainService questProgress, ILogger<CycleDungeonEntryDomainService> logger) : ICycleDungeonEntryDomainService
{
    public async ValueTask<CycleDungeonPreparation> PrepareAsync(SelectedSessionIdentity session, int dungeonId, int questId,
        CancellationToken cancellationToken)
    {
        var before = intents.Find(session);
        if (!sessions.IsInWorld(session) || before is null)
            return new(false, Refusal: "No current dungeon selection.");
        var facts = await FactsAsync(session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
        var region = facts is null ? null : await rules.EligibleAsync(dungeonId, questId, facts, cancellationToken).ConfigureAwait(false);
        if (region is null) return new(false, Refusal: "Cycle pair or character prerequisites rejected.");
        // A21 retry opens selection with the previous dungeon ID (000F), then prepares
        // a new random pair (0308). That nonzero selection is initially Directed, but
        // this explicit cycle command may rebind it within the eligible region's pool.
        if (before.Value.Kind == DungeonEntryIntentKind.Directed
            && !region.Candidates.Any(x => x.DungeonId == before.Value.DirectedDungeonId))
            return new(false, Refusal: "Directed selection is outside the eligible cycle region.");
        if (before.Value.Kind is not (DungeonEntryIntentKind.Interactive or DungeonEntryIntentKind.Cycle or DungeonEntryIntentKind.Directed))
            return new(false, Refusal: "Selection does not support cycle preparation.");
        // The native retry sends preparation before abandoning its previous quest.
        // Preparation changes only the selection; persisted quest conflicts belong
        // to acceptance, after the client has performed its own cancellation.
        if (!sessions.IsInWorld(session)
            || !intents.TryReplaceExact(session, before.Value, DungeonEntryIntent.Cycle(dungeonId, questId)))
            return new(false, Refusal: "Selection changed while preparing.");
        return new(true, questId);
    }

    public async ValueTask<bool> CanAcceptAsync(AccountId accountId, CharacterId characterId, int questId,
        CancellationToken cancellationToken)
    {
        var session = sessions.Find(accountId);
        if (session is null || session.CharacterId != characterId || !sessions.IsInWorld(session) || intents.Find(session) is not { } intent
            || intent.Kind != DungeonEntryIntentKind.Cycle || intent.CycleQuestId != questId
            || intent.DirectedDungeonId is not > 0) return false;
        var facts = await FactsAsync(accountId, characterId, cancellationToken).ConfigureAwait(false);
        var region = facts is null ? null : await rules.EligibleAsync(intent.DirectedDungeonId!.Value, questId, facts, cancellationToken).ConfigureAwait(false);
        if (region is null) return false;
        var carried = await quests.LogOf(accountId, characterId).CarriedAsync(cancellationToken).ConfigureAwait(false);
        if (carried.Any(x => x.QuestId != questId && rules.RewardsForQuest(x.QuestId).Count > 0)) return false;
        return sessions.IsInWorld(session) && intents.Find(session) == intent;
    }

    public async ValueTask<DungeonEntryAttempt> EnterAsync(DungeonEntryContext context, CancellationToken cancellationToken)
    {
        var intent = context.Facts.Intent;
        if (intent.Kind != DungeonEntryIntentKind.Cycle || intent.DirectedDungeonId != context.DungeonId
            || intent.CycleQuestId is not > 0
            || context.RequestMode != 0 || context.PracticeMode != 0 || context.Participants.Count == 0
            || context.Participants.Count(x => x.IsLeader) != 1
            || context.Participants.Select(x => x.CharacterId).Distinct().Count() != context.Participants.Count)
            return DungeonEntryAttempt.Refused(DungeonEntryFailure.MissingPrerequisite,
                $"Cycle selection mismatch: intent={intent}, requestedDungeon={context.DungeonId}, "
                + $"difficulty={context.Facts.Difficulty}, requestMode={context.RequestMode}, "
                + $"practiceMode={context.PracticeMode}, participants={context.Participants.Count}.");
        if (!Enum.IsDefined(context.Facts.Difficulty))
            return DungeonEntryAttempt.Refused(DungeonEntryFailure.DifficultyNotUnlocked);
        var commonMaximum = DungeonDifficulty.Tier4;
        var pending = new List<(DungeonRunParticipant Member, IQuestLog Log)>();
        foreach (var member in context.Participants)
        {
            var facts = await FactsAsync(member.AccountId, member.CharacterId, cancellationToken).ConfigureAwait(false);
            var region = facts is null ? null : await rules.EligibleAsync(context.DungeonId, intent.CycleQuestId.Value, facts, cancellationToken).ConfigureAwait(false);
            if (region is null || member.IsLeader && !facts!.CarriedQuestIds.Contains(intent.CycleQuestId.Value))
                return new(null, DungeonEntryFailure.MissingPrerequisite, member.Slot,
                    $"Cycle member prerequisites: eligible={region is not null}, "
                    + $"questCarried={facts?.CarriedQuestIds.Contains(intent.CycleQuestId.Value) == true}.");
            if (!facts!.CarriedQuestIds.Contains(intent.CycleQuestId.Value))
            {
                if (facts.CarriedQuestIds.Any(x => rules.RewardsForQuest(x).Count > 0))
                    return new(null, DungeonEntryFailure.MissingPrerequisite, member.Slot, "Member carries another cycle quest.");
                pending.Add((member, quests.LogOf(member.AccountId, member.CharacterId)));
            }
            var maximum = await difficulties.GetMaximumAsync(member.CharacterId, context.DungeonId, cancellationToken).ConfigureAwait(false);
            if (!Enum.IsDefined(maximum)) return new(null, DungeonEntryFailure.DifficultyNotUnlocked, member.Slot);
            if (maximum < commonMaximum) commonMaximum = maximum;
        }
        DungeonDifficulty? difficulty;
        try
        {
            difficulty = await difficultyRules.NearestUnlockedAsync(context.DungeonId,
                context.Facts.Difficulty, commonMaximum, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException error)
        {
            return DungeonEntryAttempt.Refused(DungeonEntryFailure.ConfigurationInvalid, error.Message);
        }
        if (difficulty is null) return DungeonEntryAttempt.Refused(DungeonEntryFailure.DifficultyNotUnlocked);
        logger.LogInformation("Cycle difficulty resolved: dungeon={DungeonId} quest={QuestId} requested={Requested} actual={Actual} commonMaximum={Maximum}",
            context.DungeonId, intent.CycleQuestId, context.Facts.Difficulty, difficulty.Value, commonMaximum);
        var accepted = new List<(DungeonRunParticipant Member, IQuestLog Log, QuestAcceptance Taken)>();
        async ValueTask UndoAcceptancesAsync()
        {
            foreach (var (_, log, _) in accepted)
                if (!await log.GiveUpAsync(intent.CycleQuestId.Value, cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Cycle acceptance changed inside the entry transaction.");
        }
        QuestDefinition? definition = null;
        if (pending.Count > 0)
        {
            definition = await definitions.FindAsync(intent.CycleQuestId.Value, cancellationToken).ConfigureAwait(false);
            if (definition is not { Grade: QuestGrade.Circle } || definition.EventItems is { Count: > 0 })
                return DungeonEntryAttempt.Refused(DungeonEntryFailure.ConfigurationInvalid, "Unsupported party cycle acceptance declaration.");
            // A21 binds the cycle quest board only inside CMD 0x001F acceptance (RVA 0x00D38836),
            // and guards the follow-up CMD 0x0010 entry on IsPartyLeader (RVA 0x00D38844).
            // Newly accepted members therefore receive CMD 0x001F in their entry batch instead of
            // an asynchronous NOTI 0x023F, which neither binds the board nor is safe before 0x001F.
            foreach (var (member, log) in pending)
            {
                var taken = await log.AcceptAsync(definition, cancellationToken).ConfigureAwait(false);
                if (!taken.Accepted)
                {
                    await UndoAcceptancesAsync().ConfigureAwait(false);
                    return new(null, DungeonEntryFailure.MissingPrerequisite, member.Slot, $"Member cycle acceptance refused: {taken.Refusal}.");
                }
                accepted.Add((member, log, taken));
            }
        }
        var attempt = await visits.TryEnterPartyAsync(context.Participants, context.DungeonId,
            context.Facts with { Difficulty = difficulty.Value }, cancellationToken).ConfigureAwait(false);
        if (attempt.Entry is null)
        {
            await UndoAcceptancesAsync().ConfigureAwait(false);
            return attempt;
        }
        if (accepted.Count == 0)
            return attempt;

        var acceptedQuestId = checked((ushort)definition!.QuestId);
        var acceptedQuests = new List<DungeonEntryAcceptedQuest>(accepted.Count);
        foreach (var (member, log, taken) in accepted)
        {
            var progress = definition.SeekingItems is { Count: > 0 }
                ? (await questProgress.ReportAsync(
                    member.AccountId, member.CharacterId,
                    [new QuestHoldingsChanged()], cancellationToken).ConfigureAwait(false))
                    .NotificationSnapshot
                : null;
            if (progress is null && taken.TriggerValue != definition.InitialTrigger)
                progress = new QuestProgressSnapshot(await log.CarriedAsync(cancellationToken).ConfigureAwait(false));
            acceptedQuests.Add(new(member.CharacterId, acceptedQuestId, definition.InitialTrigger, progress));
        }
        return attempt with { Entry = attempt.Entry with { AcceptedQuests = acceptedQuests } };
    }

    private async ValueTask<WorldContentSubject?> FactsAsync(AccountId accountId, CharacterId characterId, CancellationToken ct)
    {
        var character = characters.Get(characterId);
        var identity = await character.IdentityAsync(ct).ConfigureAwait(false);
        var progress = await character.ProgressAsync(ct).ConfigureAwait(false);
        if (identity is null || progress is null) return null;
        var log = quests.LogOf(accountId, characterId);
        var cleared = await log.ClearedAsync(ct).ConfigureAwait(false);
        var carried = await log.CarriedAsync(ct).ConfigureAwait(false);
        return new(progress.Level, identity.Job, identity.GrowType,
            cleared.Where(x => x.Mark != 0).ToDictionary(x => x.QuestId, x => (int)x.Mark),
            carried.Select(x => x.QuestId).ToArray(), [], [], 0, 0);
    }
}
