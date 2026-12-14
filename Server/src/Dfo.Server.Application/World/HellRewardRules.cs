using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

internal static class HellRewardRules
{
    // 70 CLuckPoint::GetItemRarity compares cumulative thresholds inclusively.
    public static DropRarity? RarityFor(int roll, IReadOnlyList<int> cumulativeThresholds, int epicBonusPercent = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(roll);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(roll, 1000000);
        // Widen only the epic interval toward lower grades. Keep the same RNG draw and piece attempts.
        const int epic = (int)DropRarity.Epic;
        if (epicBonusPercent > 0 && cumulativeThresholds.Count > epic)
        {
            var lower = cumulativeThresholds[epic - 1];
            var upper = Math.Min(1_000_000, cumulativeThresholds[epic]);
            var extra = Math.Max(0L, (long)upper - lower) * epicBonusPercent / 100;
            if (roll <= lower && roll > lower - extra) return DropRarity.Epic;
        }
        for (var index = 0; index < cumulativeThresholds.Count; index++)
            if (roll <= cumulativeThresholds[index]) return (DropRarity)index;
        return null;
    }
}
