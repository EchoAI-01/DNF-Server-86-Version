using System.Security.Cryptography;
using System.Text;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Auction;

internal sealed record AuctionRestockSettings(
    bool Enabled,
    int GoldTargetPerTicket,
    int MaxInsertPerRun,
    TimeSpan ListingDuration,
    TimeSpan ExpiredCleanupGrace);

internal sealed record AuctionRestockDraft(
    AuctionMarket Market,
    CharacterId Seller,
    AccountId SellerAccount,
    byte[] SellerName,
    int ItemId,
    int Quantity,
    int GoldAmount,
    AuctionPricing Pricing,
    int Deposit,
    int FeeRateBasisPoints,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    ItemSnapshot? Item,
    AuctionRestockItemCategory Category);

internal sealed record AuctionRestockPlan(IReadOnlyList<AuctionRestockDraft> Listings, DateTimeOffset ExpiredCutoff);

internal sealed record AuctionRestockResult(int Removed, int Inserted, int Equipment, int Material, int Consumable, int Gold);

internal interface IAuctionRestockRuleService
{
    ValueTask<AuctionRestockPlan> PlanAsync(DateTimeOffset now, AuctionRestockConfiguration configuration,
        bool forceFullWindow,
        IReadOnlyDictionary<int, int> activeItems,
        IReadOnlyDictionary<int, int> activeGold,
        IReadOnlyDictionary<int, int> botSellerOccupancy,
        CancellationToken cancellationToken);

    ValueTask<AuctionRestockCatalog> CatalogAsync(CancellationToken cancellationToken);
}

internal readonly record struct RestockEquipment(AuctionRestockEquipmentItem Item, int TargetRows);

internal sealed record AuctionRestockEquipmentItem(
    int ItemId, string Name, byte Rarity, byte MinimumLevel, ushort Durability, string EquipmentType,
    AuctionItemFamily Family, bool MagicSealed, bool Sealed, AuctionItemCategory Category);

internal sealed record AuctionRestockStackableItem(
    int ItemId, string Name, byte Rarity, byte MinimumLevel, int StackLimit, bool Sealed, MailItemAttachType AttachType,
    bool IsMaterial, byte ItemKind, ItemTraits Traits, byte Attribute, int BasePrice);

internal sealed record AuctionRestockGoldItem(int ItemId, int FaceGold);

internal sealed record AuctionRestockCatalog(
    IReadOnlyList<AuctionRestockEquipmentItem> Equipment,
    IReadOnlyList<AuctionRestockStackableItem> Stackables,
    IReadOnlyList<AuctionRestockGoldItem> Gold);

/// <summary>
/// The editable house-owned auction restock, modelled on DNF95's auction-bot script.
/// </summary>
/// <remarks>
/// The catalog contains every template this archive can offer after the same eligibility checks a
/// player listing uses. The saved preset then decides which templates, rarities, rows, quantities
/// and prices are used for each plan; no eligibility rule is reimplemented from scratch here.
/// </remarks>
internal sealed class AuctionRestockRuleService(
    IAuctionRestockItemSource source,
    IAuctionRuleService auctions,
    IMailItemRuleService transfers,
    ILogger<AuctionRestockRuleService> logger) : IAuctionRestockRuleService
{
    private const int OrdinaryFeeBasisPoints = 500;

    private static readonly string[] NameFirst =
    [
        "疾风", "暗夜", "烈焰", "寒冰", "苍穹", "银月", "赤霄", "流云", "狂澜", "碎星", "破晓", "霜华", "雷霆", "幻影", "血色", "紫电",
        "傲天", "凌云", "冷月", "苍狼", "扫地", "搬砖", "摸鱼", "翻滚", "躺平", "熬夜", "爆肝", "氪金", "白嫖", "钓鱼", "撸猫", "干饭",
        "修仙", "渡劫", "斩妖", "屠龙", "驭风", "踏雪", "追日", "逐月", "摘星", "揽月", "探海", "挖矿", "炼丹", "铸剑", "煮酒", "劈柴",
        "漫步", "狂奔", "潜水", "冲浪", "登山", "露营", "烧烤", "养花", "种田", "放牛", "牧星", "猎风", "捕月", "吟游", "浪迹", "漂泊",
        "独行", "结庐", "隐居", "归隐", "出山", "下山", "守塔", "巡山", "护林", "看门", "守夜", "晨曦", "暮色", "晚风", "夜雨", "朝露",
        "夏蝉", "冬雪", "秋叶", "春花", "落霞", "孤鹜", "秋水", "长天", "沧海", "桑田", "巫山", "云雨", "昆仑", "蓬莱", "瀛洲", "方丈",
        "桃源", "武陵", "竹林", "梅庄", "菊苑", "兰亭",
    ];
    private static readonly string[] NameSecond =
    [
        "剑客", "刀客", "商人", "小贩", "贩子", "行商", "坐商", "货郎", "掌柜", "老板", "伙计", "学徒", "大师", "宗师", "高手", "新手",
        "菜鸟", "老鸟", "达人", "专家", "玩家", "散人", "平民", "贵族", "骑士", "勇士", "斗士", "战士", "法师", "术士", "道士", "僧侣",
        "忍者", "刺客", "游侠", "浪人", "侠客", "义士", "豪杰", "英雄", "枭雄", "霸主", "盟主", "会长", "队长", "队员", "后勤", "打手",
        "保镖", "护卫", "哨兵", "斥候", "侦察", "猎手", "农夫", "园丁", "工匠", "铁匠", "木匠", "石匠", "裁缝", "厨师", "酒保", "店主",
        "掌门", "长老", "执事", "管家", "门客", "食客", "房客", "邻居", "路人", "过客", "访客", "游客", "旅客", "乘客", "行者", "隐士",
        "居士", "道长", "真人", "天师", "少侠", "大侠", "女侠", "豪侠",
    ];

    private static readonly Dictionary<int, int> CrystalPrice = new()
    {
        [3033] = 80, [3034] = 80, [3035] = 80, [3036] = 80, [3037] = 100,
    };
    private static readonly Dictionary<int, int> BigCrystalPrice = new()
    {
        [3038] = 10000, [3039] = 10000, [3040] = 10000, [3041] = 10000, [3042] = 12000,
    };
    private static readonly Dictionary<int, int> OrePrice = new()
    {
        [3019] = 500, [3020] = 600, [3021] = 700, [3022] = 800, [3023] = 900,
        [3123] = 800, [3124] = 800, [3125] = 800, [3044] = 1500, [3045] = 1500,
    };
    private static readonly Dictionary<int, int> IngotPrice = new() { [3031] = 8000, [3056] = 40000 };
    private static readonly Dictionary<int, int> EtcPrice = new()
    {
        [3032] = 5000, [3043] = 8000, [3050] = 1000, [3051] = 1500, [3052] = 1200,
        [3053] = 1300, [3016] = 3000,
    };
    private static readonly Dictionary<int, int> HornPrice = new() { [36] = 30000, [37] = 10000, [898] = 20000 };

    private readonly SemaphoreSlim catalogGate = new(1, 1);
    private AuctionRestockCatalog? catalog;

    public async ValueTask<AuctionRestockCatalog> CatalogAsync(CancellationToken cancellationToken)
    {
        if (catalog is { } ready) return ready;
        await catalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (catalog is null)
                catalog = await BuildCatalogAsync(cancellationToken).ConfigureAwait(false);
            return catalog;
        }
        finally
        {
            catalogGate.Release();
        }
    }

    public async ValueTask<AuctionRestockPlan> PlanAsync(DateTimeOffset now, AuctionRestockConfiguration configuration,
        bool forceFullWindow,
        IReadOnlyDictionary<int, int> activeItems,
        IReadOnlyDictionary<int, int> activeGold,
        IReadOnlyDictionary<int, int> botSellerOccupancy,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var catalog = await CatalogAsync(cancellationToken).ConfigureAwait(false);
        var localHour = now.ToOffset(IDailyResetRuleService.BusinessOffset).Hour;
        var windowEnd = configuration.FullWindowStartHour + configuration.FullWindowHours;
        var inWindow = windowEnd <= 24
            ? localHour >= configuration.FullWindowStartHour && localHour < windowEnd
            : localHour >= configuration.FullWindowStartHour || localHour < windowEnd - 24;
        var fullWindow = forceFullWindow || inWindow;
        var remaining = configuration.MaxInsertPerRun > 0 ? configuration.MaxInsertPerRun : int.MaxValue;
        var occupancy = new Dictionary<int, int>(botSellerOccupancy);
        var sellerCursor = 0;
        var rng = new Random(unchecked((int)(now.ToUnixTimeSeconds() ^ 0x5A5A95)));
        var drafts = new List<AuctionRestockDraft>();
        var expires = now + TimeSpan.FromHours(configuration.ListingHours);
        var itemRules = configuration.ItemRules.ToDictionary(rule => rule.ItemId);
        var rarityRules = configuration.RarityRules.ToDictionary(rule => (rule.Category, rule.Rarity));
        var priceRules = configuration.PriceRules.ToArray();

        var equipment = SelectEquipment(catalog.Equipment, configuration, itemRules, rarityRules, rng);
        var plan = new List<(AuctionRestockItemCategory Category, bool Gold, int ItemId, int Count, int QuantityMin, int QuantityMax)>();
        foreach (var (item, targetRows) in equipment)
        {
            var current = activeItems.GetValueOrDefault(item.ItemId, 0);
            var deficit = forceFullWindow ? Math.Max(0, targetRows - current) : current == 0 ? targetRows : 0;
            var take = Math.Min(deficit, remaining);
            if (take > 0)
            {
                plan.Add((AuctionRestockItemCategory.Equipment, false, item.ItemId, take, 1, 1));
                remaining -= take;
            }
        }
        foreach (var item in catalog.Stackables)
        {
            var category = item.IsMaterial ? AuctionRestockCategory.Material : AuctionRestockCategory.Consumable;
            var rule = item.IsMaterial ? configuration.Material : configuration.Consumable;
            var itemRule = itemRules.GetValueOrDefault(item.ItemId);
            if (!Included(category, item.Rarity, item.MinimumLevel, itemRule, rule.Enabled, rule.MinimumRarity,
                    rule.MaximumRarity, rule.MinimumLevel, rule.MaximumLevel, rarityRules))
                continue;
            var target = TargetRange(category, item.Rarity, itemRule, rarityRules,
                rule.TargetRowsMin, rule.TargetRowsMax);
            var targetRows = target.Min >= target.Max ? target.Min : rng.Next(target.Min, target.Max + 1);
            var quantity = QuantityRange(category, item.Rarity, itemRule, rarityRules,
                rule.QuantityMin, rule.QuantityMax);
            var current = activeItems.GetValueOrDefault(item.ItemId, 0);
            var deficit = forceFullWindow ? Math.Max(0, targetRows - current) : current == 0 ? targetRows : 0;
            var take = Math.Min(deficit, remaining);
            if (take > 0)
            {
                plan.Add((item.IsMaterial ? AuctionRestockItemCategory.Material : AuctionRestockItemCategory.Consumable,
                    false, item.ItemId, take, quantity.Min, Math.Min(quantity.Max, item.StackLimit)));
                remaining -= take;
            }
        }
        if (configuration.Gold.Enabled)
        {
            foreach (var tier in catalog.Gold)
            {
                var current = activeGold.GetValueOrDefault(tier.ItemId, 0);
                var deficit = Math.Min(Math.Max(0, configuration.Gold.TargetRowsPerTier - current), remaining);
                if (deficit > 0)
                {
                    plan.Add((AuctionRestockItemCategory.Material, true, tier.ItemId, deficit, 1, 1));
                    remaining -= deficit;
                }
            }
        }

        var equipmentById = catalog.Equipment.ToDictionary(item => item.ItemId);
        var stackableById = catalog.Stackables.ToDictionary(item => item.ItemId);
        var goldById = catalog.Gold.ToDictionary(item => item.ItemId);
        foreach (var entry in plan)
        {
            for (var index = 0; index < entry.Count; index++)
            {
                var sellerId = NextSeller(occupancy, ref sellerCursor, configuration.MaxListingsPerSeller);
                var seller = new CharacterId(sellerId);
                var sellerAccount = new AccountId(0);
                var sellerName = Encoding.UTF8.GetBytes(SellerName(sellerId));
                if (entry.Gold)
                {
                    var gold = goldById[entry.ItemId];
                    var price = GoldPrice(gold.FaceGold, configuration.Gold, rng);
                    drafts.Add(new(AuctionMarket.GoldConsignment, seller, sellerAccount, sellerName, gold.ItemId, 1,
                        gold.FaceGold, new AuctionPricing(null, price), 0, OrdinaryFeeBasisPoints, now, expires, null,
                        AuctionRestockItemCategory.Material));
                }
                else if (equipmentById.TryGetValue(entry.ItemId, out var equipmentItem))
                {
                    var quality = rng.Next(EquipmentQualityTiers.Lowest, EquipmentQualityTiers.Highest + 1);
                    var price = EquipmentPrice(equipmentItem, configuration.Equipment, itemRules, priceRules, rng);
                    var snapshot = new ItemSnapshot
                    {
                        ItemId = equipmentItem.ItemId, LegacyKind = 1, Type = ItemTraits.Equipment,
                        IsPile = false, Count = 1, Durability = equipmentItem.Durability,
                        SealFlag = equipmentItem.Sealed ? (byte)1 : (byte)0,
                        InstanceValue = EquipmentQualitySeeds.FixedFor(quality),
                        Marker16 = -1, RandomOptionChangedIndex = byte.MaxValue,
                    };
                    drafts.Add(new(AuctionMarket.Items, seller, sellerAccount, sellerName, equipmentItem.ItemId, 1, 0,
                        new AuctionPricing(null, price), 0, OrdinaryFeeBasisPoints, now, expires, snapshot,
                        AuctionRestockItemCategory.Equipment));
                }
                else if (stackableById.TryGetValue(entry.ItemId, out var stackable))
                {
                    var quantity = entry.QuantityMin >= entry.QuantityMax
                        ? entry.QuantityMin
                        : rng.Next(entry.QuantityMin, entry.QuantityMax + 1);
                    quantity = Math.Min(quantity, stackable.StackLimit);
                    var price = StackableUnitPrice(stackable, configuration, itemRules, priceRules, rng);
                    if (price <= 0 || price > int.MaxValue / Math.Max(1, quantity))
                        throw new InvalidDataException($"Auction restock price overflow for item {stackable.ItemId}.");
                    var snapshot = new ItemSnapshot
                    {
                        ItemId = stackable.ItemId, LegacyKind = stackable.ItemKind, Type = stackable.Traits,
                        IsPile = true, Count = quantity,
                        SealFlag = stackable.Sealed ? (byte)1 : (byte)0,
                        Attribute = stackable.Attribute,
                        Marker16 = -1, RandomOptionChangedIndex = byte.MaxValue,
                    };
                    drafts.Add(new(AuctionMarket.Items, seller, sellerAccount, sellerName, stackable.ItemId, quantity, 0,
                        new AuctionPricing(null, (long)price * quantity, price), 0, OrdinaryFeeBasisPoints, now, expires,
                        snapshot, stackable.IsMaterial ? AuctionRestockItemCategory.Material : AuctionRestockItemCategory.Consumable));
                }
            }
        }
        return new AuctionRestockPlan(drafts, now - TimeSpan.FromMinutes(configuration.ExpiredCleanupMinutes));
    }

    private static IReadOnlyList<(AuctionRestockEquipmentItem Item, int TargetRows)> SelectEquipment(
        IReadOnlyList<AuctionRestockEquipmentItem> source, AuctionRestockConfiguration configuration,
        IReadOnlyDictionary<int, AuctionRestockItemRule> itemRules,
        IReadOnlyDictionary<(AuctionRestockCategory, byte), AuctionRestockRarityRule> rarityRules, Random rng)
    {
        var admitted = new List<(AuctionRestockEquipmentItem Item, int TargetRows, bool Magic, bool Forced)>();
        foreach (var item in source)
        {
            var rule = configuration.Equipment;
            var itemRule = itemRules.GetValueOrDefault(item.ItemId);
            var forced = itemRule?.Enabled == true;
            if (!forced)
            {
                if (!rule.Enabled || itemRule?.Enabled == false) continue;
                if (item.Rarity < rule.MinimumRarity || item.Rarity > rule.MaximumRarity) continue;
                if (item.MinimumLevel < rule.MinimumLevel || item.MinimumLevel > rule.MaximumLevel) continue;
                if (item.MagicSealed && !rule.IncludeMagicSealed) continue;
                var priceFamily = FamilyOf(item.Family);
                if (priceFamily is null || !rule.Families.Contains(priceFamily.Value)) continue;
                if (rarityRules.TryGetValue((AuctionRestockCategory.Equipment, item.Rarity), out var rarity)
                    && !rarity.Enabled && itemRule?.Enabled != true) continue;
            }
            var target = TargetRange(AuctionRestockCategory.Equipment, item.Rarity, itemRule, rarityRules,
                rule.TargetRowsMin, rule.TargetRowsMax);
            var rows = target.Min >= target.Max ? target.Min : rng.Next(target.Min, target.Max + 1);
            if (rows > 0) admitted.Add((item, rows, item.MagicSealed, forced));
        }

        var magicRows = admitted.Where(row => row.Magic).Sum(row => row.TargetRows);
        var normalBudget = magicRows == 0 ? int.MaxValue : magicRows * configuration.Equipment.NormalToMagicPercent / 100;
        var chosen = new List<(AuctionRestockEquipmentItem Item, int TargetRows)>();
        var filled = new Dictionary<AuctionEquipmentSlot, int>();
        var normalRows = 0;

        // A pinned item is an operator's explicit choice, so it stocks whatever the mix budget says.
        foreach (var row in admitted.Where(row => row.Forced))
        {
            chosen.Add((row.Item, row.TargetRows));
            filled[row.Item.Category.Slot] = filled.GetValueOrDefault(row.Item.Category.Slot) + row.TargetRows;
            if (!row.Magic) normalRows += row.TargetRows;
        }

        // Magic-sealed equipment is outside the mix budget, so it all goes on the shelf and decides
        // how deep each slot starts.
        foreach (var row in admitted.Where(row => row.Magic && !row.Forced))
        {
            chosen.Add((row.Item, row.TargetRows));
            filled[row.Item.Category.Slot] = filled.GetValueOrDefault(row.Item.Category.Slot) + row.TargetRows;
        }

        var slots = GroupBySlot(admitted.Where(row => !row.Magic && !row.Forced));
        var cursors = slots.Keys.ToDictionary(slot => slot, _ => 0);
        while (normalRows < normalBudget)
        {
            // Always serve the thinnest slot: the archive holds twenty times more weapon templates
            // than wrist templates, and filling in template order let that ratio decide the shelf.
            AuctionEquipmentSlot? thinnest = null;
            var thinnestRows = 0;
            foreach (var candidate in slots.Keys)
            {
                if (slots[candidate].All(bucket => bucket.Count == 0)) continue;
                var rows = filled.GetValueOrDefault(candidate);
                if (thinnest is null || rows < thinnestRows)
                {
                    thinnest = candidate;
                    thinnestRows = rows;
                }
            }
            if (thinnest is not { } served) break;
            var cursor = cursors[served];
            var row = Take(slots[served], ref cursor);
            cursors[served] = cursor;
            if (normalRows + row.TargetRows > normalBudget) continue;
            normalRows += row.TargetRows;
            chosen.Add((row.Item, row.TargetRows));
            filled[served] = thinnestRows + row.TargetRows;
        }
        return chosen;
    }

    /// <summary>
    /// One queue per (job group or armour material, rarity) inside one slot, in a stable order.
    /// </summary>
    /// <remarks>
    /// Rotating over the queues is what keeps every job, material and rarity on the shelf even when
    /// a slot's budget runs out. The order is a hash rather than item id so that a truncated queue is
    /// an arbitrary slice of the archive instead of its lowest ids, and it must stay stable across
    /// plans: a rotating selection would let successive runs stock every template the budget meant to
    /// leave out.
    /// </remarks>
    private static SortedDictionary<AuctionEquipmentSlot, List<Queue<RestockEquipment>>> GroupBySlot(
        IEnumerable<(AuctionRestockEquipmentItem Item, int TargetRows, bool Magic, bool Forced)> admitted)
    {
        var buckets = new Dictionary<AuctionEquipmentSlot, Dictionary<int, List<RestockEquipment>>>();
        foreach (var row in admitted)
        {
            var slot = row.Item.Category.Slot;
            if (!buckets.TryGetValue(slot, out var groups)) buckets[slot] = groups = [];
            var key = BucketOf(row.Item);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
            group.Add(new(row.Item, row.TargetRows));
        }
        var slots = new SortedDictionary<AuctionEquipmentSlot, List<Queue<RestockEquipment>>>();
        foreach (var (slot, groups) in buckets)
            slots[slot] = groups.OrderBy(group => group.Key)
                .Select(group => new Queue<RestockEquipment>(
                    group.Value.OrderBy(row => StableOrder(row.Item.ItemId))))
                .ToList();
        return slots;
    }

    private static RestockEquipment Take(List<Queue<RestockEquipment>> buckets, ref int cursor)
    {
        while (buckets[cursor].Count == 0) cursor = (cursor + 1) % buckets.Count;
        var row = buckets[cursor].Dequeue();
        cursor = (cursor + 1) % buckets.Count;
        return row;
    }

    /// <summary>Weapons spread over job groups and armour over materials, which is how the client splits them.</summary>
    private static int BucketOf(AuctionRestockEquipmentItem item)
    {
        var group = item.Family switch
        {
            AuctionItemFamily.Weapon => 0x1_0000 | (int)item.Category.Jobs,
            AuctionItemFamily.Armor => 0x2_0000 | (int)item.Category.Material,
            _ => 0,
        };
        return group << 8 | item.Rarity;
    }

    private static bool Included(AuctionRestockCategory category, byte rarity, byte minimumLevel,
        AuctionRestockItemRule? itemRule, bool categoryEnabled, byte minimumRarity, byte maximumRarity,
        int minimumLevelLimit, int maximumLevelLimit,
        IReadOnlyDictionary<(AuctionRestockCategory, byte), AuctionRestockRarityRule> rarityRules)
    {
        if (itemRule?.Enabled == true) return true;
        if (itemRule?.Enabled == false || !categoryEnabled) return false;
        if (rarity < minimumRarity || rarity > maximumRarity) return false;
        if (minimumLevel < minimumLevelLimit || minimumLevel > maximumLevelLimit) return false;
        return !rarityRules.TryGetValue((category, rarity), out var rule) || rule.Enabled;
    }

    private static (int Min, int Max) TargetRange(AuctionRestockCategory category, byte rarity,
        AuctionRestockItemRule? itemRule,
        IReadOnlyDictionary<(AuctionRestockCategory, byte), AuctionRestockRarityRule> rarityRules,
        int defaultMin, int defaultMax)
    {
        if (itemRule?.TargetRowsMin is { } itemMin && itemRule.TargetRowsMax is { } itemMax) return (itemMin, itemMax);
        if (rarityRules.TryGetValue((category, rarity), out var rule)
            && rule.TargetRowsMin is { } rarityMin && rule.TargetRowsMax is { } rarityMax) return (rarityMin, rarityMax);
        return (defaultMin, defaultMax);
    }

    private static (int Min, int Max) QuantityRange(AuctionRestockCategory category, byte rarity,
        AuctionRestockItemRule? itemRule,
        IReadOnlyDictionary<(AuctionRestockCategory, byte), AuctionRestockRarityRule> rarityRules,
        int defaultMin, int defaultMax)
    {
        if (itemRule?.QuantityMin is { } itemMin && itemRule.QuantityMax is { } itemMax) return (itemMin, itemMax);
        if (rarityRules.TryGetValue((category, rarity), out var rule)
            && rule.QuantityMin is { } rarityMin && rule.QuantityMax is { } rarityMax) return (rarityMin, rarityMax);
        return (defaultMin, defaultMax);
    }

    private static int EquipmentPrice(AuctionRestockEquipmentItem item, AuctionRestockEquipmentRule rule,
        IReadOnlyDictionary<int, AuctionRestockItemRule> itemRules, IReadOnlyList<AuctionRestockPriceRule> priceRules,
        Random rng)
    {
        var (multiplier, minimum, maximum) = Price(
            AuctionRestockCategory.Equipment, item.Rarity, itemRules.GetValueOrDefault(item.ItemId),
            rule.PriceMultiplierPercent, rule.PriceRandomMinPercent, rule.PriceRandomMaxPercent, priceRules);
        var level = Math.Clamp((int)item.MinimumLevel, 1, 86);
        var position = Math.Min(1.0, (level - 1) / 85.0);
        var (low, high) = item.Rarity switch
        {
            <= 1 => (20_000.0, 100_000.0),
            2 => (80_000.0, 500_000.0),
            3 => (600_000.0, 4_500_000.0),
            4 => (5_000_000.0, 15_000_000.0),
            5 => (10_000_000.0, 30_000_000.0),
            _ => (20_000_000.0, 60_000_000.0),
        };
        var basePrice = low * Math.Pow(high / low, position);
        var familyMultiplier = item.Family switch
        {
            AuctionItemFamily.Weapon => 1.35,
            AuctionItemFamily.Accessory => 1.20,
            AuctionItemFamily.SpecialEquipment => 1.30,
            _ => 1.0,
        };
        var random = (minimum + rng.NextDouble() * (maximum - minimum)) / 100.0;
        var price = basePrice * familyMultiplier * (multiplier / 100.0) * random;
        return checked((int)Math.Min(int.MaxValue, RoundPrice(price)));
    }

    private static int StackableUnitPrice(AuctionRestockStackableItem item, AuctionRestockConfiguration configuration,
        IReadOnlyDictionary<int, AuctionRestockItemRule> itemRules, IReadOnlyList<AuctionRestockPriceRule> priceRules,
        Random rng)
    {
        var category = item.IsMaterial ? AuctionRestockCategory.Material : AuctionRestockCategory.Consumable;
        var rule = item.IsMaterial ? configuration.Material : configuration.Consumable;
        var (multiplier, minimum, maximum) = Price(category, item.Rarity, itemRules.GetValueOrDefault(item.ItemId),
            rule.PriceMultiplierPercent, rule.PriceRandomMinPercent, rule.PriceRandomMaxPercent, priceRules);
        var basePrice = BasePrice(item);
        var random = (minimum + rng.NextDouble() * (maximum - minimum)) / 100.0;
        return Math.Max(1, (int)Math.Round(basePrice * (multiplier / 100.0) * random));
    }

    private static (int Multiplier, int Minimum, int Maximum) Price(AuctionRestockCategory category, byte rarity,
        AuctionRestockItemRule? itemRule, int multiplier, int minimum, int maximum,
        IReadOnlyList<AuctionRestockPriceRule> priceRules)
    {
        var selected = priceRules.FirstOrDefault(rule => rule.Category == category && rule.Rarity == rarity)
            ?? priceRules.FirstOrDefault(rule => rule.Category is null && rule.Rarity == rarity)
            ?? priceRules.FirstOrDefault(rule => rule.Category == category && rule.Rarity is null)
            ?? priceRules.FirstOrDefault(rule => rule.Category is null && rule.Rarity is null);
        if (selected is not null)
            (multiplier, minimum, maximum) = (selected.PriceMultiplierPercent, selected.PriceRandomMinPercent, selected.PriceRandomMaxPercent);
        if (itemRule?.PriceMultiplierPercent is { } itemMultiplier) multiplier = itemMultiplier;
        if (itemRule?.PriceRandomMinPercent is { } itemMinimum) minimum = itemMinimum;
        if (itemRule?.PriceRandomMaxPercent is { } itemMaximum) maximum = itemMaximum;
        return (multiplier, Math.Min(minimum, maximum), Math.Max(minimum, maximum));
    }

    private static int BasePrice(AuctionRestockStackableItem item)
    {
        if (item.IsMaterial)
        {
            if (CrystalPrice.TryGetValue(item.ItemId, out var crystal)) return crystal;
            if (BigCrystalPrice.TryGetValue(item.ItemId, out var big)) return big;
            if (OrePrice.TryGetValue(item.ItemId, out var ore)) return ore;
            if (IngotPrice.TryGetValue(item.ItemId, out var ingot)) return ingot;
            if (EtcPrice.TryGetValue(item.ItemId, out var etc)) return etc;
            return item.BasePrice is > 0 and < 3000 ? Math.Max(item.BasePrice * 2, 300) : 500;
        }
        if (HornPrice.TryGetValue(item.ItemId, out var horn)) return horn;
        return item.BasePrice is > 0 and < 3000 ? Math.Max(item.BasePrice * 2, 600) : 600;
    }

    private static int GoldPrice(int faceGold, AuctionRestockGoldRule rule, Random rng)
    {
        var basePrice = (double)faceGold / 1_000_000 * rule.ReferenceCeraPerMillion;
        var percent = rule.PriceMinPercent + rng.NextDouble() * (rule.PriceMaxPercent - rule.PriceMinPercent);
        return Math.Max(1, Math.Min(int.MaxValue, (int)Math.Round(basePrice * percent / 100.0)));
    }

    private static long RoundPrice(double value)
    {
        if (value >= 1_000_000) return Math.Max(1_000, (long)Math.Round(value / 10_000) * 10_000);
        return Math.Max(1_000, (long)Math.Round(value / 1_000) * 1_000);
    }

    private static int NextSeller(Dictionary<int, int> occupancy, ref int cursor, int maximumListings)
    {
        while (true)
        {
            var seller = AuctionBotSellers.FirstCharacterId + cursor;
            if (seller > AuctionBotSellers.LastCharacterId)
                throw new InvalidOperationException("Auction restock exhausted the bot seller band.");
            var active = occupancy.GetValueOrDefault(seller);
            if (active < maximumListings)
            {
                occupancy[seller] = active + 1;
                return seller;
            }
            cursor++;
        }
    }

    private static string SellerName(int sellerId)
    {
        var index = sellerId - AuctionBotSellers.FirstCharacterId;
        var poolSize = NameFirst.Length * NameSecond.Length;
        if (index >= 0 && index < poolSize)
            return NameFirst[index / NameSecond.Length] + NameSecond[index % NameSecond.Length];
        return $"阿拉德商人{Math.Max(1, index + 1):0000}";
    }

    private static string StableOrder(int itemId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("restock:" + itemId)));

    private static AuctionRestockEquipmentFamily? FamilyOf(AuctionItemFamily family) => family switch
    {
        AuctionItemFamily.Weapon => AuctionRestockEquipmentFamily.Weapon,
        AuctionItemFamily.Armor => AuctionRestockEquipmentFamily.Armor,
        AuctionItemFamily.Accessory => AuctionRestockEquipmentFamily.Accessory,
        AuctionItemFamily.TitleName => AuctionRestockEquipmentFamily.Title,
        AuctionItemFamily.SpecialEquipment => AuctionRestockEquipmentFamily.SpecialEquipment,
        _ => null,
    };

    private static bool IsUntitled(string name) =>
        string.IsNullOrWhiteSpace(name) || name.StartsWith("name_", StringComparison.OrdinalIgnoreCase);

    private static bool IsDesign(string name) =>
        name.Contains("设计图", StringComparison.Ordinal) || name.Contains("制作图", StringComparison.Ordinal)
            || name.Contains("图纸", StringComparison.Ordinal);

    private static bool IsPackLike(AuctionRestockItemTemplate template)
    {
        var type = template.StackableType ?? string.Empty;
        if (type.Contains("booster", StringComparison.OrdinalIgnoreCase)
            || type.Contains("package", StringComparison.OrdinalIgnoreCase)
            || type.Contains("cera", StringComparison.OrdinalIgnoreCase))
            return true;
        return template.Name.Contains("礼包", StringComparison.Ordinal) || template.Name.Contains("礼盒", StringComparison.Ordinal)
            || template.Name.Contains("袖珍罐", StringComparison.Ordinal) || template.Name.Contains("箱子", StringComparison.Ordinal);
    }

    private async ValueTask<AuctionRestockCatalog> BuildCatalogAsync(CancellationToken cancellationToken)
    {
        var templates = await source.GetCandidatesAsync(cancellationToken).ConfigureAwait(false);
        var entitlement = auctions.EntitlementFor([]);
        var equipment = new List<AuctionRestockEquipmentItem>();
        var stackables = new List<AuctionRestockStackableItem>();
        var tiers = auctions.ConsignmentTiers.ToDictionary(tier => tier.ItemId);

        foreach (var template in templates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!template.Packagable || template.Timed || template.CashPrice != 0) continue;
            if (template.Category == AuctionRestockItemCategory.Equipment)
            {
                // Rarity is the preset's gate, not the catalog's: the archive keeps sealed epic
                // templates that only an operator-raised MaximumRarity may put on the shelf.
                if (template.Family is AuctionItemFamily.Avatar
                        or AuctionItemFamily.Stackable or AuctionItemFamily.Other
                    || template.WorldClass != ItemWorldClass.Equipment || template.ItemKind != 1
                    || !template.Traits.HasFlag(ItemTraits.Equipment) || template.EquipmentType is null
                    || template.AttachType is not (MailItemAttachType.Free or MailItemAttachType.Sealing))
                    continue;
                var probe = new ItemSnapshot
                {
                    ItemId = template.ItemId, LegacyKind = template.ItemKind, Type = template.Traits,
                    IsPile = false, Count = 1, Durability = template.Durability,
                    SealFlag = template.AttachType == MailItemAttachType.Sealing ? (byte)1 : (byte)0,
                    InstanceValue = EquipmentQualitySeeds.FixedFor(EquipmentQualityTiers.Lowest),
                    Marker16 = -1, RandomOptionChangedIndex = byte.MaxValue,
                };
                if (!await EligibleAsync(probe, entitlement, cancellationToken).ConfigureAwait(false)) continue;
                equipment.Add(new(template.ItemId, template.Name, template.Rarity, template.MinimumLevel,
                    template.Durability, template.EquipmentType, template.Family, template.MagicSealed,
                    template.AttachType == MailItemAttachType.Sealing, template.Facets));
                continue;
            }

            if (template.Rarity >= 5 || template.WorldClass != ItemWorldClass.Interchangeable
                || template.StackLimit <= 0 || template.StackableType is null
                || template.AttachType is not (MailItemAttachType.Free or MailItemAttachType.Sealing or MailItemAttachType.TradeLimit))
                continue;
            if (template.Category == AuctionRestockItemCategory.Material
                ? !template.Traits.HasFlag(ItemTraits.Material)
                : !template.Traits.HasFlag(ItemTraits.Consumable))
                continue;
            if (IsUntitled(template.Name) || IsPackLike(template) || IsDesign(template.Name)) continue;
            if (tiers.ContainsKey(template.ItemId)) continue;
            var attribute = (byte)0;
            if (template.AttachType == MailItemAttachType.TradeLimit)
            {
                attribute = await transfers.InitialTradeLimitAttributeAsync(template.ItemId, cancellationToken).ConfigureAwait(false);
                if (attribute == 0) continue;
            }
            var stackProbe = new ItemSnapshot
            {
                ItemId = template.ItemId, LegacyKind = template.ItemKind, Type = template.Traits,
                IsPile = true, Count = 1, SealFlag = template.AttachType == MailItemAttachType.Sealing ? (byte)1 : (byte)0,
                Attribute = attribute, Marker16 = -1, RandomOptionChangedIndex = byte.MaxValue,
            };
            if (!await EligibleAsync(stackProbe, entitlement, cancellationToken).ConfigureAwait(false)) continue;
            stackables.Add(new(template.ItemId, template.Name, template.Rarity, template.MinimumLevel,
                template.StackLimit, template.AttachType == MailItemAttachType.Sealing, template.AttachType,
                template.Category == AuctionRestockItemCategory.Material, template.ItemKind, template.Traits,
                attribute, template.BasePrice));
        }

        var result = new AuctionRestockCatalog(equipment, stackables,
            auctions.ConsignmentTiers.OrderBy(tier => tier.Gold).ThenBy(tier => tier.ItemId)
                .Select(tier => new AuctionRestockGoldItem(tier.ItemId, tier.Gold)).ToArray());
        logger.LogInformation(
            "Auction restock catalog: equipment={Equipment} (magic={Magic}), stackables={Stackables}, goldTiers={GoldTiers}",
            result.Equipment.Count, result.Equipment.Count(item => item.MagicSealed), result.Stackables.Count, result.Gold.Count);
        return result;
    }

    private async ValueTask<bool> EligibleAsync(ItemSnapshot snapshot, AuctionEntitlement entitlement,
        CancellationToken cancellationToken)
    {
        try
        {
            return await auctions.CheckEligibilityAsync(snapshot, entitlement, cancellationToken).ConfigureAwait(false)
                == AuctionRefusal.None;
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or KeyNotFoundException)
        {
            logger.LogDebug(error, "Auction restock skips malformed template {ItemId}.", snapshot.ItemId);
            return false;
        }
    }
}
