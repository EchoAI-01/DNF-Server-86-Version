using System.Collections.Immutable;

namespace Dfo.Server.Abstractions.Content;

public sealed record AvatarCompoundWeightedItem(int ItemId, int Weight);
public sealed record AvatarCompoundPart(string EquipmentType, int RareRate, int UpperRate,
    ImmutableArray<AvatarCompoundWeightedItem> Rare, ImmutableArray<AvatarCompoundWeightedItem> Advanced);
public abstract record AvatarConverterDefinition(int ItemId, int ConsumeCount);
public sealed record BindCubeDefinition(int ItemId, int ConsumeCount, byte Category, int RareRateBonus)
    : AvatarConverterDefinition(ItemId, ConsumeCount);
public sealed record AbsoluteBindCubeDefinition(int ItemId, int IngredientGrade,
    IReadOnlyDictionary<QuestJobRequirement, IReadOnlyDictionary<string, int>> Targets)
    : AvatarConverterDefinition(ItemId, 1);
public sealed record AvatarCompoundDefinition(int NormalGrade, int AdvancedGrade,
    ImmutableArray<BindCubeDefinition> Converters, ImmutableArray<AvatarCompoundPart> Parts);
public sealed record AvatarCompoundItemDefinition(int ItemId, string EquipmentType, int Grade,
    ImmutableArray<int> Abilities, bool Permanent, bool Sealed)
{
    public ItemJobRestriction Jobs { get; init; } = ItemJobRestriction.Any;
    public int MinimumLevel { get; init; }
}
public interface IAvatarCompoundDefinitionSource
{
    ValueTask<AvatarCompoundDefinition?> ForJobAsync(byte job, CancellationToken ct);
    ValueTask<AvatarCompoundItemDefinition?> ItemAsync(int itemId, CancellationToken ct);
    ValueTask<AvatarConverterDefinition?> ConverterAsync(byte job, int itemId, CancellationToken ct);
}
