using Dfo.Server.Data.Auction;

namespace Dfo.Server.Application.Auction;

/// <summary>Validates and normalizes the GM-editable auction restock preset.</summary>
internal static class AuctionRestockConfigurationRules
{
    internal const int MaximumRarity = 6;
    internal const int MaximumTargetRows = 10_000;
    internal const int MaximumQuantity = 1_000_000;
    internal const int MaximumPricePercent = 1_000;
    internal const int MaximumItemRules = 100;
    internal const int MaximumRarityRules = 100;
    internal const int MaximumPriceRules = 100;

    internal static AuctionRestockConfiguration Validate(AuctionRestockConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration, "拍卖行配置缺失。");
        if (configuration.FullWindowStartHour is < 0 or > 23) throw Invalid("全量补货开始小时必须在 0–23。");
        if (configuration.FullWindowHours is < 1 or > 24) throw Invalid("全量补货时长必须在 1–24 小时。");
        if (configuration.ListingHours is < 1 or > 24 * 14) throw Invalid("挂牌时长必须在 1–336 小时。");
        if (configuration.MaxListingsPerSeller is < 1 or > 1000) throw Invalid("每个假人卖家最多挂牌数必须在 1–1000。");
        if (configuration.ExpiredCleanupMinutes is < 1 or > 525_600) throw Invalid("过期清理宽限必须在 1–525600 分钟。");
        if (configuration.MaxInsertPerRun is < 0 or > 1_000_000) throw Invalid("单次补货上限必须在 0–1000000。");
        if (configuration.Equipment is null || configuration.Material is null || configuration.Consumable is null
            || configuration.Gold is null) throw Invalid("拍卖行分类配置缺失。");
        if (configuration.RarityRules is null || configuration.PriceRules is null || configuration.ItemRules is null)
            throw Invalid("拍卖行规则列表缺失。");

        var equipment = ValidateEquipment(configuration.Equipment);
        var material = ValidateCategory(configuration.Material, "材料");
        var consumable = ValidateCategory(configuration.Consumable, "消耗品");
        var gold = ValidateGold(configuration.Gold);

        if (configuration.RarityRules.Count > MaximumRarityRules) throw Invalid($"稀有度规则最多 {MaximumRarityRules} 条。");
        var rarityRules = new List<AuctionRestockRarityRule>();
        var rarityKeys = new HashSet<(AuctionRestockCategory, byte)>();
        foreach (var rule in configuration.RarityRules)
        {
            if (rule is null) throw Invalid("稀有度规则不能为空。");
            if (rule.Category == AuctionRestockCategory.Gold) throw Invalid("金币寄售不使用稀有度规则。");
            if (!Enum.IsDefined(rule.Category)) throw Invalid("稀有度规则的分类无效。");
            if (rule.Rarity > MaximumRarity) throw Invalid("稀有度必须在 0–6。");
            if (!rarityKeys.Add((rule.Category, rule.Rarity))) throw Invalid($"稀有度规则重复：{rule.Category} {rule.Rarity}。");
            ValidatePair(rule.TargetRowsMin, rule.TargetRowsMax, 0, MaximumTargetRows, "目标行数");
            ValidatePair(rule.QuantityMin, rule.QuantityMax, 1, MaximumQuantity, "数量");
            rarityRules.Add(rule);
        }

        if (configuration.PriceRules.Count > MaximumPriceRules) throw Invalid($"价格规则最多 {MaximumPriceRules} 条。");
        var priceRules = new List<AuctionRestockPriceRule>();
        var priceKeys = new HashSet<(AuctionRestockCategory?, byte?)>();
        foreach (var rule in configuration.PriceRules)
        {
            if (rule is null) throw Invalid("价格规则不能为空。");
            if (rule.Category == AuctionRestockCategory.Gold) throw Invalid("金币寄售价格使用金币寄售配置。");
            if (rule.Category is { } category && !Enum.IsDefined(category)) throw Invalid("价格规则的分类无效。");
            if (rule.Rarity is { } rarity && rarity > MaximumRarity) throw Invalid("价格规则稀有度必须在 0–6。");
            if (!priceKeys.Add((rule.Category, rule.Rarity))) throw Invalid("价格规则重复。");
            ValidatePrice(rule.PriceMultiplierPercent, rule.PriceRandomMinPercent, rule.PriceRandomMaxPercent);
            priceRules.Add(rule);
        }

        if (configuration.ItemRules.Count > MaximumItemRules) throw Invalid($"单物品规则最多 {MaximumItemRules} 条。");
        var itemRules = new List<AuctionRestockItemRule>();
        var itemIds = new HashSet<int>();
        foreach (var rule in configuration.ItemRules)
        {
            if (rule is null || rule.ItemId <= 0) throw Invalid("单物品规则的物品 ID 必须为正整数。");
            if (!itemIds.Add(rule.ItemId)) throw Invalid($"单物品规则重复：{rule.ItemId}。");
            ValidatePair(rule.TargetRowsMin, rule.TargetRowsMax, 0, MaximumTargetRows, "目标行数");
            ValidatePair(rule.QuantityMin, rule.QuantityMax, 1, MaximumQuantity, "数量");
            if (rule.PriceMultiplierPercent is { } multiplier) ValidatePercent(multiplier, "价格基准");
            if (rule.PriceRandomMinPercent is { } minimum) ValidatePercent(minimum, "价格浮动下限");
            if (rule.PriceRandomMaxPercent is { } maximum) ValidatePercent(maximum, "价格浮动上限");
            if (rule.PriceRandomMinPercent is { } low && rule.PriceRandomMaxPercent is { } high && low > high)
                throw Invalid("单物品价格浮动下限不能高于上限。");
            itemRules.Add(rule);
        }

        return configuration with
        {
            Equipment = equipment,
            Material = material,
            Consumable = consumable,
            Gold = gold,
            RarityRules = rarityRules.OrderBy(rule => rule.Category).ThenBy(rule => rule.Rarity).ToArray(),
            PriceRules = priceRules.OrderBy(rule => rule.Category).ThenBy(rule => rule.Rarity).ToArray(),
            ItemRules = itemRules.OrderBy(rule => rule.ItemId).ToArray(),
        };
    }

    private static AuctionRestockEquipmentRule ValidateEquipment(AuctionRestockEquipmentRule rule)
    {
        ValidateRarityRange(rule.MinimumRarity, rule.MaximumRarity);
        ValidateLevelRange(rule.MinimumLevel, rule.MaximumLevel);
        if (rule.NormalToMagicPercent is < 0 or > 1000) throw Invalid("普通装备相对魔法封印装备比例必须在 0–1000%。");
        var families = (rule.Families ?? throw Invalid("装备类型列表缺失。")).Distinct().ToArray();
        if (families.Any(family => !Enum.IsDefined(family))) throw Invalid("装备类型列表含未知类型。");
        ValidatePair(rule.TargetRowsMin, rule.TargetRowsMax, 0, MaximumTargetRows, "目标行数");
        ValidatePrice(rule.PriceMultiplierPercent, rule.PriceRandomMinPercent, rule.PriceRandomMaxPercent);
        return rule with { Families = families };
    }

    private static AuctionRestockCategoryRule ValidateCategory(AuctionRestockCategoryRule rule, string label)
    {
        ValidateRarityRange(rule.MinimumRarity, rule.MaximumRarity);
        ValidateLevelRange(rule.MinimumLevel, rule.MaximumLevel);
        ValidatePair(rule.TargetRowsMin, rule.TargetRowsMax, 0, MaximumTargetRows, $"{label}目标行数");
        ValidatePair(rule.QuantityMin, rule.QuantityMax, 1, MaximumQuantity, $"{label}数量");
        ValidatePrice(rule.PriceMultiplierPercent, rule.PriceRandomMinPercent, rule.PriceRandomMaxPercent);
        return rule;
    }

    private static AuctionRestockGoldRule ValidateGold(AuctionRestockGoldRule rule)
    {
        if (rule.TargetRowsPerTier is < 0 or > 100_000) throw Invalid("金币寄售每档目标行数必须在 0–100000。");
        if (rule.ReferenceCeraPerMillion is < 1 or > 1_000_000) throw Invalid("金币寄售参考价必须在 1–1000000 点券/百万。");
        if (rule.PriceMinPercent is < 1 or > MaximumPricePercent || rule.PriceMaxPercent is < 1 or > MaximumPricePercent
            || rule.PriceMinPercent > rule.PriceMaxPercent) throw Invalid("金币寄售价格浮动区间必须有效。");
        return rule;
    }

    private static void ValidateRarityRange(byte minimum, byte maximum)
    {
        if (minimum > maximum || maximum > MaximumRarity) throw Invalid("稀有度范围必须为 0–6 且下限不大于上限。");
    }

    private static void ValidateLevelRange(int minimum, int maximum)
    {
        if (minimum < 0 || maximum < 0 || minimum > 255 || maximum > 255 || minimum > maximum)
            throw Invalid("等级范围必须为 0–255 且下限不大于上限。");
    }

    private static void ValidatePair(int? minimum, int? maximum, int low, int high, string label)
    {
        if ((minimum is null) != (maximum is null)) throw Invalid($"{label}上下限必须同时填写。");
        if (minimum is not { } min || maximum is not { } max) return;
        if (min < low || max > high || min > max) throw Invalid($"{label}必须在 {low}–{high} 且下限不大于上限。");
    }

    private static void ValidatePrice(int multiplier, int minimum, int maximum)
    {
        ValidatePercent(multiplier, "价格基准");
        ValidatePercent(minimum, "价格浮动下限");
        ValidatePercent(maximum, "价格浮动上限");
        if (minimum > maximum) throw Invalid("价格浮动下限不能高于上限。");
    }

    private static void ValidatePercent(int value, string label)
    {
        if (value is < 1 or > MaximumPricePercent) throw Invalid($"{label}必须在 1–{MaximumPricePercent}%。");
    }

    private static ArgumentException Invalid(string message) => new(message);
}
