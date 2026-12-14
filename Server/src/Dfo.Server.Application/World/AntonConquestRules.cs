using System.Collections.Immutable;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.World;

internal static class AntonConquestRules
{
    // PVF n_quest/Anton/Anton_upgrade_01.qst: "(完成该任务后， 可以激活暴走安徒恩地下城)".
    public const int AwakeningUnlockQuestId = 2682;

    public static IReadOnlyList<int> RequiredUnlockQuests(AntonConquestSequenceDefinition sequence) =>
        sequence.ShowIndividualProcess ? [AwakeningUnlockQuestId] : [];

    public static IReadOnlyList<int> PrerequisitesFor(AntonConquestSequenceDefinition sequence, int dungeonId)
    {
        var index = sequence.DungeonIds.IndexOf(dungeonId);
        if (index <= 0)
            return [];
        var prerequisites = new int[index];
        for (var i = 0; i < index; i++)
            prerequisites[i] = sequence.DungeonIds[i];
        return prerequisites;
    }

    public static AntonConquestSyncState BuildSyncState(
        AntonConquestSequenceDefinition sequence,
        IReadOnlySet<int> clearedDungeons)
    {
        var progress = 0;
        while (progress < sequence.DungeonIds.Length
            && clearedDungeons.Contains(sequence.DungeonIds[progress]))
        {
            progress++;
        }

        uint routeMask = 0;
        if (sequence.ShowIndividualProcess)
        {
            // A21 ApplyRouteMask (VA 0x00A97900) tests bit i against [dungeon index check][i]
            // for every stage in the sequence (including [entrance except dungeon] 247) to drive
            // the per-slot completion badge rendered via IsCleared (VA 0x00A971C0 / 0x02626EAA).
            for (var i = 0; i < sequence.DungeonIds.Length && i < 31; i++)
            {
                if (clearedDungeons.Contains(sequence.DungeonIds[i]))
                    routeMask |= 1u << i;
            }
        }

        var permissions = BuildPermissionEntries(sequence, clearedDungeons, progress);
        return new AntonConquestSyncState(
            sequence.SequenceKey,
            checked((byte)Math.Min(progress, byte.MaxValue)),
            routeMask,
            permissions);
    }

    public static AntonAwakeningRewardDraw? DrawAwakeningReward(
        AntonConquestSequenceDefinition sequence,
        int dungeonId,
        ulong seed)
    {
        if (!sequence.RewardableDungeonIds.Contains(dungeonId) || sequence.ClearRewardGroups.IsDefaultOrEmpty)
            return null;

        long totalOuter = 0;
        foreach (var group in sequence.ClearRewardGroups)
            totalOuter += group.Weight;
        if (totalOuter <= 0)
            return null;

        var outerRoll = (long)(NextRandom(ref seed) % (ulong)totalOuter);
        AntonConquestRewardGroup? chosenGroup = null;
        foreach (var group in sequence.ClearRewardGroups)
        {
            if (outerRoll < group.Weight)
            {
                chosenGroup = group;
                break;
            }
            outerRoll -= group.Weight;
        }
        if (chosenGroup is null || chosenGroup.Entries.IsDefaultOrEmpty)
            return null;

        long totalInner = 0;
        foreach (var entry in chosenGroup.Entries)
            totalInner += entry.Weight;
        if (totalInner <= 0)
            return null;

        var innerRoll = (long)(NextRandom(ref seed) % (ulong)totalInner);
        foreach (var entry in chosenGroup.Entries)
        {
            if (innerRoll < entry.Weight)
                return new AntonAwakeningRewardDraw(
                    sequence.SequenceKey,
                    dungeonId,
                    chosenGroup.RewardGroupItemId,
                    chosenGroup.CardState,
                    entry.ItemId,
                    entry.Count);
            innerRoll -= entry.Weight;
        }

        return null;
    }

    public static ulong DeriveRewardSeed(ulong layoutSeed, Guid runId, int characterId)
    {
        var bytes = runId.ToByteArray();
        var low = BitConverter.ToUInt64(bytes, 0);
        var high = BitConverter.ToUInt64(bytes, 8);
        return layoutSeed ^ low ^ (high * 0x9E3779B97F4A7C15UL)
            ^ (unchecked((ulong)characterId) * 0xBF58476D1CE4E5B9UL);
    }

    public static bool AcceptsQuota(UsageQuotaKey key, UsageQuotaValue value) =>
        key.Family == UsageQuotaFamily.AntonConquest
        && key.Day is not null
        && value.LastUsedAt is null
        && value.UsedCount == 1
        && (key.Name.StartsWith("clear.", StringComparison.Ordinal)
            || key.Name.StartsWith("drop.", StringComparison.Ordinal)
            || key.Name.StartsWith("reward.", StringComparison.Ordinal));

    private static IReadOnlyList<CharacterDungeonProgressState> BuildPermissionEntries(
        AntonConquestSequenceDefinition sequence,
        IReadOnlySet<int> clearedDungeons,
        int progress)
    {
        if (clearedDungeons.Count == 0)
            return [];

        var difficulty = (byte)sequence.Difficulty;
        var completedState = (byte)Math.Min(4, difficulty + 1);
        var unlockedState = difficulty;
        var previewState = (byte)Math.Max(1, difficulty - 1);

        var entries = new List<CharacterDungeonProgressState>();
        for (var i = 0; i < sequence.DungeonIds.Length; i++)
        {
            var dungeonId = sequence.DungeonIds[i];
            if (clearedDungeons.Contains(dungeonId))
                entries.Add(new(dungeonId, completedState));
            else if (i == progress)
                entries.Add(new(dungeonId, unlockedState));
            else if (i == progress + 1)
                entries.Add(new(dungeonId, previewState));
        }

        return entries;
    }

    private static ulong NextRandom(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
