using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Auction;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Dfo.Server.Application.Tests.Auction;

public sealed class AuctionRestockRuleServiceTests
{
    private static readonly DateTimeOffset Midday = DateTimeOffset.Parse("2026-12-19T12:00:00+08:00");
    private static readonly DateTimeOffset FullWindow = DateTimeOffset.Parse("2026-12-19T04:30:00+08:00");

    [Fact]
    public async Task Equipment_is_at_most_artifact_and_normal_rows_stay_under_magic_share()
    {
        var templates = new List<AuctionRestockItemTemplate>
        {
            Equip(101, 2, magic: true),
            Equip(102, 3, magic: true),
            Equip(201, 2), Equip(202, 2), Equip(203, 2), Equip(204, 2),
            Equip(205, 2), Equip(206, 2), Equip(207, 2),
            Equip(103, 4),
            Equip(104, 3, timed: true),
            Equip(105, 3, cash: 100),
            Equip(106, 3, packagable: false),
            Equip(107, 3, attach: MailItemAttachType.Trade),
        };
        var service = Service(templates, []);
        var configuration = Config() with { Gold = GoldRule(0) };

        var plan = await service.PlanAsync(Midday, configuration, false, Empty(), Empty(), Empty(), default);

        var equipment = plan.Listings.Where(x => x.Category == AuctionRestockItemCategory.Equipment).ToArray();
        Assert.Equal(20, equipment.Length); // magic 4 + 8 rows; normal budget 12*0.9 = 10 -> two 4-row normals
        Assert.All(equipment, draft =>
        {
            Assert.Equal(AuctionMarket.Items, draft.Market);
            Assert.NotNull(draft.Item);
            Assert.False(draft.Item!.IsPile);
            Assert.True(new[] { 999999993, 999999996, 999999999, 999999995, 999999998 }.Contains(draft.Item.InstanceValue));
            Assert.True(draft.ExpiresAt - draft.CreatedAt == TimeSpan.FromHours(48));
            Assert.True(draft.Pricing.BuyoutPrice > 0);
            Assert.Null(draft.Pricing.StartPrice);
        });
        Assert.Equal(12, equipment.Count(x => x.ItemId is 101 or 102));
        Assert.Equal(8, equipment.Count(x => x.ItemId is >= 201 and <= 207));
        Assert.DoesNotContain(equipment, x => x.ItemId is 103 or 104 or 105 or 106 or 107);
        Assert.True(equipment.Count(x => x.ItemId is >= 201 and <= 207) <= 12 * 9 / 10);
        Assert.DoesNotContain(plan.Listings, x => x.Market == AuctionMarket.GoldConsignment);
        Assert.Equal(Midday - TimeSpan.FromMinutes(1440), plan.ExpiredCutoff);
    }

    [Fact]
    public async Task Zero_fill_refills_only_absent_items_while_full_window_fills_every_deficit_and_gold_always_does()
    {
        var templates = new List<AuctionRestockItemTemplate>
        {
            Equip(101, 2, magic: true),
            Stack(600, AuctionRestockItemCategory.Material, kind: 3, stackLimit: 1000),
            Stack(1000, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 1000),
        };
        var service = Service(templates, [new(2681725, 1_000_000)]);
        var configuration = Config(goldTarget: 2) with
        {
            Material = MaterialRule() with { TargetRowsMin = 8, TargetRowsMax = 8 },
            Consumable = ConsumableRule() with { TargetRowsMin = 4, TargetRowsMax = 4 },
        };

        var empty = await service.PlanAsync(Midday, configuration, false, Empty(), Empty(), Empty(), default);
        Assert.Equal(4 + 8 + 4 + 2, empty.Listings.Count);
        Assert.All(empty.Listings.GroupBy(x => x.Seller.Value), group =>
        {
            Assert.InRange(group.Key, AuctionBotSellers.FirstCharacterId, AuctionBotSellers.LastCharacterId);
            Assert.True(group.Count() <= AuctionBotSellers.MaximumActiveListings);
        });
        Assert.Equal(AuctionBotSellers.FirstCharacterId, empty.Listings[0].Seller.Value);
        Assert.Equal(AuctionBotSellers.MaximumActiveListings, empty.Listings.Count(x => x.Seller.Value == AuctionBotSellers.FirstCharacterId));
        Assert.All(empty.Listings, draft =>
        {
            Assert.Equal(0, draft.SellerAccount.Value);
            Assert.NotEmpty(draft.SellerName);
            Assert.True(draft.SellerName.Length <= 12);
        });

        var stockedItems = new Dictionary<int, int> { [101] = 4, [600] = 8, [1000] = 4 };
        var midday = await service.PlanAsync(Midday, configuration, false, stockedItems,
            new Dictionary<int, int> { [2681725] = 1 }, Empty(), default);
        var middayGold = Assert.Single(midday.Listings);
        Assert.Equal(AuctionMarket.GoldConsignment, middayGold.Market);
        Assert.Equal(2681725, middayGold.ItemId);
        Assert.Equal(1_000_000, middayGold.GoldAmount);

        var partial = new Dictionary<int, int> { [101] = 1, [600] = 2, [1000] = 3 };
        var full = await service.PlanAsync(FullWindow, configuration, true, partial,
            new Dictionary<int, int> { [2681725] = 2 }, Empty(), default);
        Assert.Equal(3 + 6 + 1, full.Listings.Count(x => x.Market == AuctionMarket.Items));
        Assert.DoesNotContain(full.Listings, x => x.Market == AuctionMarket.GoldConsignment);
        Assert.Equal(3, full.Listings.Count(x => x.ItemId == 101));

        // A GM-triggered restock fills every deficit even outside the configured full window.
        var forced = await service.PlanAsync(Midday, configuration, true, partial,
            new Dictionary<int, int> { [2681725] = 2 }, Empty(), default);
        Assert.Equal(3 + 6 + 1, forced.Listings.Count(x => x.Market == AuctionMarket.Items));
        Assert.DoesNotContain(forced.Listings, x => x.Market == AuctionMarket.GoldConsignment);

        var cappedConfiguration = configuration with { MaxInsertPerRun = 5 };
        Assert.Equal(5, (await service.PlanAsync(Midday, cappedConfiguration, false, Empty(), Empty(), Empty(), default)).Listings.Count);

        var occupied = new Dictionary<int, int> { [AuctionBotSellers.FirstCharacterId] = AuctionBotSellers.MaximumActiveListings };
        var afterOccupied = await service.PlanAsync(Midday, configuration with { MaxInsertPerRun = 0 }, false, Empty(), Empty(), occupied, default);
        Assert.All(afterOccupied.Listings, draft => Assert.True(draft.Seller.Value > AuctionBotSellers.FirstCharacterId));
    }

    [Fact]
    public async Task Stackables_keep_eligible_templates_with_configured_targets_quantities_and_attribute()
    {
        var templates = new List<AuctionRestockItemTemplate>
        {
            Stack(3037, AuctionRestockItemCategory.Material, kind: 11, stackLimit: int.MaxValue, attach: MailItemAttachType.Free),
            Stack(3038, AuctionRestockItemCategory.Material, kind: 3, stackLimit: 20, attach: MailItemAttachType.TradeLimit),
            Stack(36, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 1000, attach: MailItemAttachType.Free),
            Stack(1010, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 50, attach: MailItemAttachType.Sealing),
            Stack(200, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 1000,
                attach: MailItemAttachType.Free, stackableType: "booster"),
            Stack(201, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 1000, name: "设计图：测试"),
            Stack(2681725, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 1000),
            Stack(202, AuctionRestockItemCategory.Consumable, kind: 2, stackLimit: 1000, attach: MailItemAttachType.Account),
            Stack(203, AuctionRestockItemCategory.Material, kind: 3, stackLimit: 1000, cash: 50),
        };
        var service = Service(templates, [new(2681725, 1_000_000)]);
        var configuration = Config(goldTarget: 1) with
        {
            Material = MaterialRule() with { TargetRowsMin = 8, TargetRowsMax = 8 },
            Consumable = ConsumableRule() with { TargetRowsMin = 4, TargetRowsMax = 4 },
            ItemRules =
            [
                new(3037, true, 30, 30, 999, 999, null, null, null),
                new(3038, true, 16, 16, 20, 20, null, null, null),
                new(36, true, 8, 8, 10, 100, null, null, null),
                new(1010, true, 4, 4, 1, 50, null, null, null),
            ],
        };

        var plan = await service.PlanAsync(Midday, configuration, false, Empty(), Empty(), Empty(), default);

        Assert.Equal(30, plan.Listings.Count(x => x.ItemId == 3037));
        Assert.All(plan.Listings.Where(x => x.ItemId == 3037), draft =>
        {
            Assert.Equal(999, draft.Quantity);
            Assert.Equal(999, draft.Item!.Count);
            Assert.True(draft.Item.IsPile);
            Assert.Equal(draft.Pricing.UnitPrice * draft.Quantity, draft.Pricing.BuyoutPrice);
        });
        Assert.Equal(16, plan.Listings.Count(x => x.ItemId == 3038));
        Assert.All(plan.Listings.Where(x => x.ItemId == 3038), draft =>
        {
            Assert.Equal(20, draft.Quantity);
            Assert.Equal(32, draft.Item!.Attribute);
        });
        Assert.Equal(8, plan.Listings.Count(x => x.ItemId == 36));
        Assert.Equal(4, plan.Listings.Count(x => x.ItemId == 1010));
        Assert.All(plan.Listings.Where(x => x.ItemId == 1010), draft => Assert.Equal(1, draft.Item!.SealFlag));
        Assert.DoesNotContain(plan.Listings, x => x.Market == AuctionMarket.Items
            && x.ItemId is 200 or 201 or 202 or 203);
        Assert.Single(plan.Listings, x => x.Market == AuctionMarket.GoldConsignment && x.ItemId == 2681725);
    }

    [Fact]
    public async Task Quantity_ranges_are_randomized_within_the_configured_band()
    {
        var templates = new List<AuctionRestockItemTemplate>
        {
            Stack(600, AuctionRestockItemCategory.Material, kind: 3, stackLimit: 1000),
        };
        var service = Service(templates, []);
        var configuration = Config() with
        {
            Material = MaterialRule() with
            {
                TargetRowsMin = 20,
                TargetRowsMax = 20,
                QuantityMin = 2,
                QuantityMax = 5,
            },
        };

        var plan = await service.PlanAsync(Midday, configuration, false, Empty(), Empty(), Empty(), default);

        Assert.Equal(20, plan.Listings.Count(x => x.ItemId == 600));
        Assert.All(plan.Listings.Where(x => x.ItemId == 600), draft => Assert.InRange(draft.Quantity, 2, 5));
        Assert.True(plan.Listings.Where(x => x.ItemId == 600).Select(x => x.Quantity).Distinct().Count() > 1);
    }

    [Fact]
    public async Task Price_rules_override_category_and_item_terms()
    {
        var templates = new List<AuctionRestockItemTemplate>
        {
            Equip(101, 2, magic: true),
            Stack(600, AuctionRestockItemCategory.Material, kind: 3, stackLimit: 1000),
        };
        var service = Service(templates, []);
        var configuration = Config() with
        {
            Gold = GoldRule(0),
            PriceRules =
            [
                new(AuctionRestockCategory.Equipment, 2, 250, 100, 100),
                new(AuctionRestockCategory.Material, null, 400, 100, 100),
            ],
            ItemRules = [new(600, null, null, null, null, null, 50, 100, 100)],
        };

        var plan = await service.PlanAsync(Midday, configuration, false, Empty(), Empty(), Empty(), default);

        var equipment = plan.Listings.Where(x => x.ItemId == 101).ToArray();
        Assert.NotEmpty(equipment);
        Assert.All(equipment, draft => Assert.True(draft.Pricing.BuyoutPrice > 0));
        var materials = plan.Listings.Where(x => x.ItemId == 600).ToArray();
        Assert.NotEmpty(materials);
        Assert.All(materials, draft => Assert.Equal(draft.Pricing.UnitPrice * draft.Quantity, draft.Pricing.BuyoutPrice));
    }

    [Fact]
    public async Task Gold_consignment_is_priced_around_the_reference_and_uses_the_normal_fee_band()
    {
        var service = Service([], [new(2681725, 1_000_000), new(2681736, 30_000_000)]);
        var configuration = Config(goldTarget: 3);

        var plan = await service.PlanAsync(Midday, configuration, false, Empty(), Empty(), Empty(), default);

        Assert.Equal(6, plan.Listings.Count);
        foreach (var tier in new[] { (ItemId: 2681725, Face: 1_000_000), (ItemId: 2681736, Face: 30_000_000) })
        {
            var rows = plan.Listings.Where(x => x.ItemId == tier.ItemId).ToArray();
            Assert.Equal(3, rows.Length);
            Assert.All(rows, draft =>
            {
                Assert.Equal(AuctionMarket.GoldConsignment, draft.Market);
                Assert.Equal(tier.Face, draft.GoldAmount);
                Assert.Null(draft.Item);
                Assert.Null(draft.Pricing.StartPrice);
                Assert.Equal(500, draft.FeeRateBasisPoints);
                var expected = (double)tier.Face / 1_000_000 * 100;
                Assert.InRange(draft.Pricing.BuyoutPrice!.Value, (long)Math.Floor(expected * 0.94), (long)Math.Ceiling(expected * 1.08));
            });
        }
    }

    [Fact]
    public async Task Scarce_normal_rows_go_to_the_thinnest_slot_before_any_others()
    {
        // Two magic-sealed weapons fund a 14-row normal budget, while the archive offers thirty more
        // weapon templates against three wrist templates. Filling in template order spent the whole
        // budget on weapons and the auction house never had a bracelet to sell.
        var templates = new List<AuctionRestockItemTemplate>();
        for (var id = 1; id <= 2; id++)
            templates.Add(Equip(id, 3, magic: true, category: Facets(AuctionEquipmentSlot.Weapon, AuctionJobGroup.Swordman)));
        for (var id = 10; id < 40; id++)
            templates.Add(Equip(id, 2, category: Facets(AuctionEquipmentSlot.Weapon, AuctionJobGroup.Swordman)));
        for (var id = 100; id < 103; id++)
            templates.Add(Equip(id, 2, family: AuctionItemFamily.Accessory, category: Facets(AuctionEquipmentSlot.Wrist)));

        var plan = await Service(templates, []).PlanAsync(Midday, Config() with { Gold = GoldRule(0) }, false,
            Empty(), Empty(), Empty(), default);

        var equipment = plan.Listings.Where(x => x.Category == AuctionRestockItemCategory.Equipment).ToArray();
        var stocked = equipment.Select(x => x.ItemId).Distinct().ToArray();
        Assert.All(Enumerable.Range(100, 3), id => Assert.Contains(id, stocked));
        Assert.DoesNotContain(stocked, id => id is >= 10 and < 40);
        Assert.True(equipment.Length <= 2 * 8 + 2 * 8 * 9 / 10, $"the shelf holds {equipment.Length} rows");
    }

    [Fact]
    public async Task Normal_rows_rotate_over_job_groups_instead_of_filling_one_bucket()
    {
        var templates = new List<AuctionRestockItemTemplate>
        {
            Equip(1, 3, magic: true, category: Facets(AuctionEquipmentSlot.Weapon, AuctionJobGroup.Swordman)),
            Equip(2, 3, magic: true, category: Facets(AuctionEquipmentSlot.Weapon, AuctionJobGroup.Mage)),
        };
        for (var id = 10; id < 20; id++)
            templates.Add(Equip(id, 2, category: Facets(AuctionEquipmentSlot.Weapon, AuctionJobGroup.Swordman)));
        for (var id = 20; id < 30; id++)
            templates.Add(Equip(id, 2, category: Facets(AuctionEquipmentSlot.Weapon, AuctionJobGroup.Mage)));

        var plan = await Service(templates, []).PlanAsync(Midday, Config() with { Gold = GoldRule(0) }, false,
            Empty(), Empty(), Empty(), default);

        var normalWeapons = plan.Listings.Where(x => x.Category == AuctionRestockItemCategory.Equipment && x.ItemId >= 10)
            .Select(x => x.ItemId).Distinct().ToArray();
        Assert.Contains(normalWeapons, id => id is >= 10 and < 20);
        Assert.Contains(normalWeapons, id => id is >= 20 and < 30);
        Assert.True(normalWeapons.Length * 4 <= 2 * 8 * 9 / 10);
    }

    private static AuctionItemCategory Facets(AuctionEquipmentSlot slot, AuctionJobGroup jobs = AuctionJobGroup.None,
        AuctionArmorMaterial material = AuctionArmorMaterial.None) =>
        new(jobs, AuctionWeaponKind.None, material, slot);

    private static AuctionRestockRuleService Service(IReadOnlyList<AuctionRestockItemTemplate> templates,
        IReadOnlyList<AuctionConsignmentTier> tiers) =>
        new(new Source(templates), new Rules(tiers), new Transfers(),
            NullLogger<AuctionRestockRuleService>.Instance);

    private static AuctionRestockConfiguration Config(int goldTarget = 100) =>
        AuctionRestockConfiguration.Default with
        {
            Enabled = true,
            Material = MaterialRule(),
            Consumable = ConsumableRule(),
            Gold = GoldRule(goldTarget),
        };

    private static AuctionRestockCategoryRule MaterialRule() =>
        AuctionRestockConfiguration.Default.Material with
        {
            TargetRowsMin = 8,
            TargetRowsMax = 8,
            QuantityMin = 100,
            QuantityMax = 999,
        };

    private static AuctionRestockCategoryRule ConsumableRule() =>
        AuctionRestockConfiguration.Default.Consumable with
        {
            TargetRowsMin = 4,
            TargetRowsMax = 4,
            QuantityMin = 10,
            QuantityMax = 100,
        };

    private static AuctionRestockGoldRule GoldRule(int target) =>
        AuctionRestockConfiguration.Default.Gold with { TargetRowsPerTier = target };

    private static Dictionary<int, int> Empty() => [];

    private static AuctionRestockItemTemplate Equip(int id, byte rarity, bool magic = false, bool timed = false,
        int cash = 0, bool packagable = true, MailItemAttachType attach = MailItemAttachType.Sealing,
        AuctionItemFamily family = AuctionItemFamily.Weapon, AuctionItemCategory category = default) =>
        new(id, "装备" + id, AuctionRestockItemCategory.Equipment, 1, ItemTraits.Equipment, ItemWorldClass.Equipment,
            family, rarity, 20, "weapon", null, 30, 1, magic, 0, packagable, timed, cash, attach, null, category);

    private static AuctionRestockItemTemplate Stack(int id, AuctionRestockItemCategory category, byte kind,
        int stackLimit, MailItemAttachType attach = MailItemAttachType.Free, string? stackableType = null,
        string? name = null, int cash = 0, byte rarity = 2) =>
        new(id, name ?? "材料" + id, category, kind, ItemTraitClassification.For(kind, id),
            ItemWorldClass.Interchangeable, AuctionItemFamily.Stackable, rarity, 1, null,
            stackableType ?? (category == AuctionRestockItemCategory.Material ? "material" : "waste"),
            0, stackLimit, false, 0, true, false, cash, attach, null);

    private sealed class Source(IReadOnlyList<AuctionRestockItemTemplate> templates) : IAuctionRestockItemSource
    {
        public ValueTask<IReadOnlyList<AuctionRestockItemTemplate>> GetCandidatesAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(templates);
    }

    private sealed class Transfers : IMailItemRuleService
    {
        public ValueTask<MailItemSendDecision> CanSendAsync(ItemSnapshot core, bool sameAccount, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MailItemSendDecision(MailItemSendRefusal.None));

        public ValueTask<byte> InitialTradeLimitAttributeAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult((byte)32);
    }

    private sealed class Rules(IReadOnlyList<AuctionConsignmentTier> tiers) : IAuctionRuleService
    {
        public IReadOnlyList<AuctionConsignmentTier> ConsignmentTiers { get; } = tiers;

        public AuctionMarketRule For(AuctionMarket market) => new(market, true, TimeSpan.FromHours(24), 0);

        public AuctionEntitlement EntitlementFor(IReadOnlyCollection<PremiumServiceType> activeServices) =>
            new(null, 0, 10, 500, [24], false, 3, 500);

        public TimeSpan ListingDuration(uint requestedHours, AuctionEntitlement entitlement) => TimeSpan.FromHours(24);

        public ValueTask<AuctionRefusal> CheckEligibilityAsync(ItemSnapshot item, AuctionEntitlement entitlement,
            CancellationToken cancellationToken) => ValueTask.FromResult(AuctionRefusal.None);

        public AuctionRefusal CheckPricing(AuctionMarket market, AuctionPricing pricing, int quantity, bool pile,
            InventoryGoldLimitState? goldLimits = null) => AuctionRefusal.None;

        public long MinimumNextBid(long current, long? buyout) => current;

        public long Fee(long amount, int feeRateBasisPoints) => amount * feeRateBasisPoints / 10_000;

        public ValueTask<AuctionItemDefinition?> DescribeAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<AuctionItemDefinition?>(null);

        public bool InCategory(ushort category, AuctionItemDefinition definition) => true;

        public int? ConsignmentTierGold(int tierItemId) =>
            ConsignmentTiers.FirstOrDefault(tier => tier.ItemId == tierItemId)?.Gold;

        public long ConsignmentReferencePrice(int gold) => Math.Max(1, (long)gold / 1_000_000 * 100);

        public int? ConsignmentFeeRate(long price, long average, AuctionEntitlement entitlement) => 500;
    }
}
