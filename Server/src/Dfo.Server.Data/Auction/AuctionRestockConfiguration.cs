using System.Text.Json.Serialization;

namespace Dfo.Server.Data.Auction;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AuctionRestockCategory : byte
{
    Equipment,
    Material,
    Consumable,
    Gold,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AuctionRestockEquipmentFamily : byte
{
    Weapon,
    Armor,
    Accessory,
    Title,
    SpecialEquipment,
}

/// <summary>Equipment scope, target rows and price terms for the house-owned restock.</summary>
public sealed record AuctionRestockEquipmentRule(
    bool Enabled,
    byte MinimumRarity,
    byte MaximumRarity,
    int MinimumLevel,
    int MaximumLevel,
    bool IncludeMagicSealed,
    int NormalToMagicPercent,
    IReadOnlyList<AuctionRestockEquipmentFamily> Families,
    int TargetRowsMin,
    int TargetRowsMax,
    int PriceMultiplierPercent,
    int PriceRandomMinPercent,
    int PriceRandomMaxPercent)
{
    public static AuctionRestockEquipmentRule Default { get; } = new(
        true, 2, 3, 0, 255, true, 90,
        [AuctionRestockEquipmentFamily.Weapon, AuctionRestockEquipmentFamily.Armor,
         AuctionRestockEquipmentFamily.Accessory, AuctionRestockEquipmentFamily.Title,
         AuctionRestockEquipmentFamily.SpecialEquipment],
        4, 8, 100, 78, 128);
}

/// <summary>Material or consumable scope, random quantities and price terms.</summary>
public sealed record AuctionRestockCategoryRule(
    bool Enabled,
    byte MinimumRarity,
    byte MaximumRarity,
    int MinimumLevel,
    int MaximumLevel,
    int TargetRowsMin,
    int TargetRowsMax,
    int QuantityMin,
    int QuantityMax,
    int PriceMultiplierPercent,
    int PriceRandomMinPercent,
    int PriceRandomMaxPercent)
{
    public static AuctionRestockCategoryRule DefaultMaterial { get; } = new(
        true, 0, 4, 0, 255, 8, 16, 100, 999, 105, 78, 128);

    public static AuctionRestockCategoryRule DefaultConsumable { get; } = new(
        true, 0, 4, 0, 255, 4, 8, 10, 100, 105, 78, 128);
}

/// <summary>Gold consignment target rows and price band.</summary>
public sealed record AuctionRestockGoldRule(
    bool Enabled,
    int TargetRowsPerTier,
    int ReferenceCeraPerMillion,
    int PriceMinPercent,
    int PriceMaxPercent)
{
    public static AuctionRestockGoldRule Default { get; } = new(true, 100, 100, 94, 108);
}

/// <summary>A target/quantity override for one rarity, optionally only inside one category.</summary>
public sealed record AuctionRestockRarityRule(
    AuctionRestockCategory Category,
    byte Rarity,
    bool Enabled,
    int? TargetRowsMin,
    int? TargetRowsMax,
    int? QuantityMin,
    int? QuantityMax);

/// <summary>A price baseline/random-range override for a whole category or one rarity in a category.</summary>
public sealed record AuctionRestockPriceRule(
    AuctionRestockCategory? Category,
    byte? Rarity,
    int PriceMultiplierPercent,
    int PriceRandomMinPercent,
    int PriceRandomMaxPercent);

/// <summary>An item-level exception; enabled=true also whitelists an item excluded by category/rarity filters.</summary>
public sealed record AuctionRestockItemRule(
    int ItemId,
    bool? Enabled,
    int? TargetRowsMin,
    int? TargetRowsMax,
    int? QuantityMin,
    int? QuantityMax,
    int? PriceMultiplierPercent,
    int? PriceRandomMinPercent,
    int? PriceRandomMaxPercent);

/// <summary>The complete editable auction restock preset.</summary>
public sealed record AuctionRestockConfiguration(
    bool Enabled,
    int FullWindowStartHour,
    int FullWindowHours,
    int ListingHours,
    int MaxListingsPerSeller,
    int ExpiredCleanupMinutes,
    int MaxInsertPerRun,
    AuctionRestockEquipmentRule Equipment,
    AuctionRestockCategoryRule Material,
    AuctionRestockCategoryRule Consumable,
    AuctionRestockGoldRule Gold,
    IReadOnlyList<AuctionRestockRarityRule> RarityRules,
    IReadOnlyList<AuctionRestockPriceRule> PriceRules,
    IReadOnlyList<AuctionRestockItemRule> ItemRules)
{
    public static AuctionRestockConfiguration Default { get; } = new(
        false, 4, 2, 48, 10, 1440, 0,
        AuctionRestockEquipmentRule.Default,
        AuctionRestockCategoryRule.DefaultMaterial,
        AuctionRestockCategoryRule.DefaultConsumable,
        AuctionRestockGoldRule.Default,
        [
            new(AuctionRestockCategory.Equipment, 2, true, 4, 4, null, null),
            new(AuctionRestockCategory.Equipment, 3, true, 8, 8, null, null),
        ],
        [], []);
}

/// <summary>One settings row as persistence keeps it; the JSON is validated when read.</summary>
public sealed record AuctionRestockStoredDocument(long Revision, string Input, DateTimeOffset UpdatedAt, string UpdatedBy);
