using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Abstractions.Inventory;

public readonly record struct EquipmentFailureProtectionBenefit(EquipmentUpgradeKind Kind, int Percent)
    : IGameplayBenefitEffect;

/// <summary>Adds success units on the NPC reinforcement or amplification roll's 100,000-unit scale.</summary>
public readonly record struct EquipmentReinforcementChanceBenefit : IGameplayBenefitEffect
{
    public EquipmentReinforcementChanceBenefit(int successUnits, string? exclusiveGroup = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(successUnits);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(successUnits, 100_000);
        SuccessUnits = successUnits;
        ExclusiveGroup = exclusiveGroup;
    }

    public EquipmentUpgradeKind Kind { get; init; } = EquipmentUpgradeKind.Reinforcement;
    public int RelativePercent { get; private init; }

    public static EquipmentReinforcementChanceBenefit Relative(int percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(percent);
        return new() { RelativePercent = percent };
    }

    public int SuccessUnits { get; }
    public string? ExclusiveGroup { get; }
}
