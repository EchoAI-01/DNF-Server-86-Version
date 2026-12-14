namespace Dfo.Server.Abstractions.Content;

/// <summary>The client resolves the speed effects by id. Only kill experience is settled here.</summary>
public sealed record OneMatchBuffDefinition(int BuffId, int HunterExperiencePercent);

public enum CountedPotionKind { ClearExperience, BossEquipment }

public sealed record CountedPotionDefinition(int BuffId, CountedPotionKind Kind, int Percent, int Uses,
    int MinimumDungeonLevel, int MaximumDungeonLevel)
{
    public bool Applies(int level) => level >= MinimumDungeonLevel && level <= MaximumDungeonLevel;
}

// Stable persistence keys. All grades of one effect share its replacement slot.
public enum PotionBuffKind { Epic = 1, Reinforcement = 2, TownSpeed = 3, ClearExperience = 4, DungeonStats = 5 }

public sealed record PotionBuffOption(int BuffId, int Weight, int Amount);

public sealed record PotionBuffDefinition(PotionBuffKind Kind, IReadOnlyList<PotionBuffOption> Options)
{
    public PotionBuffOption Pick(int roll)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(roll);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(roll, 100);
        foreach (var option in Options)
        {
            if (roll < option.Weight) return option;
            roll -= option.Weight;
        }
        throw new InvalidDataException("Incomplete potion buff distribution.");
    }
}
