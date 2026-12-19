using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.Configuration;

namespace Dfo.Server.Application.Auction;

/// <summary>The auction house's terms. The one place PVF and auction configuration are read.</summary>
/// <remarks>
/// Market terms are the 70 server's (70Reference, df_auction_r / df_game_r, 2026-11-13): 24 hours
/// and a 10000 gold deposit for items. What an account may do there -- how many listings, the fee,
/// the durations it may choose, whether Cera-shop items may be listed -- is an entitlement, kept in
/// one table keyed by the account identity (premium service) that grants it.
/// </remarks>
internal sealed class AuctionRuleService : IAuctionRuleService
{
    /// <summary>
    /// Every identity's entitlement. A new identity is one more row; nothing else changes.
    /// </summary>
    /// <remarks>
    /// Ordinary: 70's 10 listings and 5% (consignment: 3 listings, 5% in the normal band).
    /// Auction coupon (premium 29, item 193 "拍卖行优惠券"), as its PVF explanation lists: 30 listings
    /// (70 premium 0x1d also 30), a 48-hour choice, 3% (70 VIP 3%), Cera-shop items listable; for
    /// consignment the official 1% normal band and, as 70's point-auction VIP, 10 listings.
    /// </remarks>
    private static readonly IReadOnlyList<AuctionEntitlement> Entitlements =
    [
        new(Identity: null, Priority: 0, ItemListingLimit: 10, ItemFeeRateBasisPoints: 500, ListingHours: [24],
            CashItemsListable: false, ConsignmentListingLimit: 3, ConsignmentFeeRateBasisPoints: 500),
        new(Identity: PremiumServiceType.AuctionCoupon, Priority: 10, ItemListingLimit: 30, ItemFeeRateBasisPoints: 300,
            ListingHours: [24, 48], CashItemsListable: true, ConsignmentListingLimit: 10, ConsignmentFeeRateBasisPoints: 100),
    ];

    private readonly IAuctionItemDefinitionSource definitions;
    private readonly IMailItemRuleService transfers;
    private readonly IGoldLimitRuleService goldLimits;
    private readonly AuctionMarketRule items;
    private readonly AuctionMarketRule gold;
    private readonly TimeSpan day;

    public AuctionRuleService(IAuctionItemDefinitionSource definitions, IMailItemRuleService transfers,
        IGoldLimitRuleService goldLimits, IConfiguration configuration)
    {
        this.definitions = definitions;
        this.transfers = transfers;
        this.goldLimits = goldLimits;
        // A listing day is 24 hours; the minutes setting exists to test expiry and scales every duration.
        day = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("Auction:ListingMinutes", 24 * 60)));
        items = new(AuctionMarket.Items, configuration.GetValue("Auction:Items:Enabled", true), day, Deposit: 10_000);
        gold = new(AuctionMarket.GoldConsignment, configuration.GetValue("Auction:GoldConsignment:Enabled", true), day, Deposit: 0);
        referenceCeraPerMillion = configuration.GetValue("Auction:GoldConsignment:ReferenceCeraPerMillion", 100);
    }

    public AuctionEntitlement EntitlementFor(IReadOnlyCollection<PremiumServiceType> activeServices) =>
        Entitlements.Where(entitlement => entitlement.Identity is not { } identity || activeServices.Contains(identity))
            .MaxBy(entitlement => entitlement.Priority)!;

    private readonly int referenceCeraPerMillion;

    /// <summary>
    /// The 17 consignment tier items and the gold each stands for. The PVF tier items
    /// (<c>stackable/cash/chn_trade_gold/</c>) carry no amount, so this table is the rule (#322).
    /// </summary>
    private static readonly IReadOnlyDictionary<int, int> Tiers = new Dictionary<int, int>
    {
        [2681725] = 1_000_000, [2681726] = 2_000_000, [2681727] = 3_000_000, [2681728] = 4_000_000,
        [2681729] = 5_000_000, [2681730] = 6_000_000, [2681731] = 7_000_000, [2681732] = 8_000_000,
        [2681733] = 9_000_000, [2681734] = 10_000_000, [2681735] = 20_000_000, [2681736] = 30_000_000,
        [2683069] = 40_000_000, [2683070] = 50_000_000, [2683071] = 100_000_000, [2683072] = 150_000_000,
        [2683073] = 200_000_000,
    };

    public int? ConsignmentTierGold(int tierItemId) => Tiers.TryGetValue(tierItemId, out var amount) ? amount : null;

    /// <remarks>
    /// A server policy, not an original value: with no trade of the tier in the last seven days the
    /// price is measured against <c>Auction:GoldConsignment:ReferenceCeraPerMillion</c> Cera per
    /// million gold (default 100).
    /// </remarks>
    public long ConsignmentReferencePrice(int gold) => Math.Max(1, (long)gold / 1_000_000 * referenceCeraPerMillion);

    /// <remarks>
    /// The official tiers (#322 D3): below 40% of the recent average cannot be listed; up to 150%
    /// costs the entitlement's rate (5%, 1% with the coupon), then 30%, 40%, 50% up to 160%, 170%, 180%, and 95% above.
    /// Compared in integers, so 180.1% is above 180%.
    /// </remarks>
    public int? ConsignmentFeeRate(long price, long average, AuctionEntitlement entitlement)
    {
        if (price <= 0 || average <= 0) return null;
        var scaled = price * 100;
        if (scaled < average * 40) return null;
        if (scaled <= average * 150) return entitlement.ConsignmentFeeRateBasisPoints;
        if (scaled <= average * 160) return 3000;
        if (scaled <= average * 170) return 4000;
        if (scaled <= average * 180) return 5000;
        return 9500;
    }

    public AuctionMarketRule For(AuctionMarket market) => market switch
    {
        AuctionMarket.Items => items,
        AuctionMarket.GoldConsignment => gold,
        _ => throw new ArgumentOutOfRangeException(nameof(market), market, "Not an auction market."),
    };

    /// <remarks>
    /// The client sends 24 or 48. Hours the entitlement does not list fall back to its first. The test
    /// setting <c>Auction:ListingMinutes</c> scales the day, so "48" is two of those.
    /// </remarks>
    public TimeSpan ListingDuration(uint requestedHours, AuctionEntitlement entitlement)
    {
        var hours = entitlement.ListingHours.Contains(requestedHours) ? requestedHours : entitlement.ListingHours[0];
        return day * (hours / 24.0);
    }

    /// <remarks>
    /// 70 refuses locked items, unpackagable templates, attach types 1/2/5 and unsealed 3, timed
    /// items and temporary avatars, and Cera items without a coupon. The transfer checks are the mail
    /// rule's, asked as for another account. Items with avatar or creature details are not taken yet.
    /// </remarks>
    public async ValueTask<AuctionRefusal> CheckEligibilityAsync(ItemSnapshot item, AuctionEntitlement entitlement, CancellationToken cancellationToken)
    {
        if (item.IsMirror || item.AvatarDetail is not null || item.CreatureDetail is not null || !item.Lifetime.IsPermanent
            || item.EquipmentLockId != 0 || item.SortLockFlag != 0)
            return AuctionRefusal.NotEligible;
        if (!(await transfers.CanSendAsync(item, sameAccount: false, cancellationToken).ConfigureAwait(false)).Allowed)
            return AuctionRefusal.NotEligible;
        var definition = await definitions.GetAsync(item.ItemId, cancellationToken).ConfigureAwait(false);
        if (definition is null || !definition.Packagable || definition.Timed || definition.Family == AuctionItemFamily.Avatar)
            return AuctionRefusal.NotEligible;
        if (definition.CashPrice != 0 && !entitlement.CashItemsListable) return AuctionRefusal.NeedsCoupon;
        return AuctionRefusal.None;
    }

    public AuctionRefusal CheckPricing(AuctionMarket market, AuctionPricing pricing, int quantity, bool pile,
        InventoryGoldLimitState? limits = null)
    {
        if (quantity <= 0 || !pile && quantity != 1) return AuctionRefusal.ExceedsHolding;
        if (pricing.StartPrice is null && pricing.BuyoutPrice is null) return AuctionRefusal.InvalidPrice;
        if (!Valid(pricing.StartPrice) || !Valid(pricing.BuyoutPrice) || !Valid(pricing.UnitPrice)) return AuctionRefusal.InvalidPrice;
        if (market == AuctionMarket.Items)
        {
            var maximum = goldLimits.AuctionListingLimitFor(limits?.CarryLimit ?? 0, limits?.AuctionLimit ?? 0);
            if (pricing.StartPrice > maximum || pricing.BuyoutPrice > maximum) return AuctionRefusal.InvalidPrice;
        }
        if (pricing.StartPrice is { } start && pricing.BuyoutPrice is { } buyout && start >= buyout) return AuctionRefusal.InvalidPrice;
        if (market == AuctionMarket.GoldConsignment && (pricing.StartPrice is not null || pricing.BuyoutPrice is null))
            return AuctionRefusal.InvalidPrice;
        if (pricing.UnitPrice is { } unit
            && (!pile || pricing.StartPrice is not null || pricing.BuyoutPrice != unit * quantity))
            return AuctionRefusal.InvalidPrice;
        return AuctionRefusal.None;

        static bool Valid(long? price) => price is null or (> 0 and <= int.MaxValue);
    }

    /// <remarks>
    /// 70 <c>AuctionDictionary::Bidding</c>: <c>(int)(price * 1.05)</c>, plus one when that equals the
    /// price, capped at the buyout. The client checks first with a float slightly under 0.05, so the
    /// server's bound is one lower to never refuse what the client offered.
    /// </remarks>
    public long MinimumNextBid(long current, long? buyout)
    {
        var minimum = current + current * 5 / 100 - 1;
        if (minimum <= current) minimum = current + 1;
        return buyout is { } cap && minimum > cap ? cap : minimum;
    }

    public long Fee(long amount, int feeRateBasisPoints) => amount * feeRateBasisPoints / 10_000;

    public ValueTask<AuctionItemDefinition?> DescribeAsync(int itemId, CancellationToken cancellationToken) =>
        definitions.GetAsync(itemId, cancellationToken);

    /// <remarks>
    /// The client's tree (node ids from the reference server's A21 evidence): 40119 is everything,
    /// 10xxx weapons, 11xxx armor, 12001-12003 accessories, 12004 title names, 12000 both, 13xxx
    /// stackables, 32xxx special equipment. Leaves below a family are not told apart yet; a node
    /// that is none of these filters nothing.
    /// </remarks>
    public IReadOnlyList<AuctionConsignmentTier> ConsignmentTiers { get; } =
        Tiers.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key)
            .Select(pair => new AuctionConsignmentTier(pair.Key, pair.Value)).ToArray();

    public bool InCategory(ushort category, AuctionItemDefinition definition)
    {
        var family = definition.Family;
        if (category is 0 or 40119) return true;
        if (category == 10000) return family == AuctionItemFamily.Weapon;
        if (category is >= 10000 and <= 10999)
        {
            if (WeaponLeaves.TryGetValue(category, out var weapon))
                return family == AuctionItemFamily.Weapon && definition.Category.Weapon == weapon.Kind
                    && JobMatches(definition.Category.Jobs, weapon.Job);
            var job = WeaponParentJob(category);
            return family == AuctionItemFamily.Weapon && (job is null || JobMatches(definition.Category.Jobs, job.Value));
        }
        if (category == 11000) return family == AuctionItemFamily.Armor;
        if (ArmorMaterials.TryGetValue(category, out var material))
            return family == AuctionItemFamily.Armor && definition.Category.Material == material;
        if (ArmorLeaves.TryGetValue(category, out var armor))
            return family == AuctionItemFamily.Armor && definition.Category.Material == armor.Material
                && definition.Category.Slot == armor.Slot;
        if (category == 12000) return family is AuctionItemFamily.Accessory or AuctionItemFamily.TitleName;
        if (AccessorySlots.TryGetValue(category, out var accessory))
            return family == AuctionItemFamily.Accessory && definition.Category.Slot == accessory;
        if (category is 12004 or >= 12005 and <= 12016) return family == AuctionItemFamily.TitleName;
        if (category is >= 13000 and <= 13999 or >= 31000 and <= 31999) return family == AuctionItemFamily.Stackable;
        if (category == 32000) return family == AuctionItemFamily.SpecialEquipment;
        if (SpecialSlots.TryGetValue(category, out var special))
            return family == AuctionItemFamily.SpecialEquipment && definition.Category.Slot == special;
        if (category is >= 32002 and <= 32017)
            return family == AuctionItemFamily.SpecialEquipment && definition.Category.Slot == AuctionEquipmentSlot.Support;
        if (category is >= 32101 and <= 32116)
            return family == AuctionItemFamily.SpecialEquipment && definition.Category.Slot == AuctionEquipmentSlot.MagicStone;
        return true;
    }

    private static bool JobMatches(AuctionJobGroup actual, AuctionJobGroup expected) =>
        actual == AuctionJobGroup.None || (actual & expected) != 0;

    private static AuctionJobGroup? WeaponParentJob(ushort category) => (category / 100) switch
    {
        101 => AuctionJobGroup.Swordman, 102 => AuctionJobGroup.Fighter, 103 => AuctionJobGroup.Gunner,
        104 => AuctionJobGroup.Mage, 105 => AuctionJobGroup.Priest, 106 => AuctionJobGroup.Thief,
        108 => AuctionJobGroup.Lancer, _ => null,
    };

    private static readonly Dictionary<ushort, (AuctionJobGroup Job, AuctionWeaponKind Kind)> WeaponLeaves = new()
    {
        [10102] = (AuctionJobGroup.Swordman, AuctionWeaponKind.ShortSword), [10103] = (AuctionJobGroup.Swordman, AuctionWeaponKind.Katana),
        [10104] = (AuctionJobGroup.Swordman, AuctionWeaponKind.Club), [10105] = (AuctionJobGroup.Swordman, AuctionWeaponKind.Greatsword),
        [10106] = (AuctionJobGroup.Swordman, AuctionWeaponKind.BeamSword), [10202] = (AuctionJobGroup.Fighter, AuctionWeaponKind.Knuckle),
        [10203] = (AuctionJobGroup.Fighter, AuctionWeaponKind.Gauntlet), [10204] = (AuctionJobGroup.Fighter, AuctionWeaponKind.Claw),
        [10205] = (AuctionJobGroup.Fighter, AuctionWeaponKind.BoxGlove), [10206] = (AuctionJobGroup.Fighter, AuctionWeaponKind.Tonfa),
        [10302] = (AuctionJobGroup.Gunner, AuctionWeaponKind.Revolver), [10303] = (AuctionJobGroup.Gunner, AuctionWeaponKind.Automatic),
        [10304] = (AuctionJobGroup.Gunner, AuctionWeaponKind.Musket), [10305] = (AuctionJobGroup.Gunner, AuctionWeaponKind.Cannon),
        [10306] = (AuctionJobGroup.Gunner, AuctionWeaponKind.Bowgun), [10402] = (AuctionJobGroup.Mage, AuctionWeaponKind.Spear),
        [10403] = (AuctionJobGroup.Mage, AuctionWeaponKind.Pole), [10404] = (AuctionJobGroup.Mage, AuctionWeaponKind.Rod),
        [10405] = (AuctionJobGroup.Mage, AuctionWeaponKind.Staff), [10406] = (AuctionJobGroup.Mage, AuctionWeaponKind.Broom),
        [10502] = (AuctionJobGroup.Priest, AuctionWeaponKind.Cross), [10503] = (AuctionJobGroup.Priest, AuctionWeaponKind.Rosary),
        [10504] = (AuctionJobGroup.Priest, AuctionWeaponKind.Totem), [10505] = (AuctionJobGroup.Priest, AuctionWeaponKind.Scythe),
        [10506] = (AuctionJobGroup.Priest, AuctionWeaponKind.Axe), [10602] = (AuctionJobGroup.Thief, AuctionWeaponKind.Dagger),
        [10603] = (AuctionJobGroup.Thief, AuctionWeaponKind.TwinSword), [10604] = (AuctionJobGroup.Thief, AuctionWeaponKind.Wand),
        [10605] = (AuctionJobGroup.Thief, AuctionWeaponKind.ChakraWeapon), [10606] = (AuctionJobGroup.Thief, AuctionWeaponKind.Chakram),
        [10607] = (AuctionJobGroup.Thief, AuctionWeaponKind.Vajra), [10802] = (AuctionJobGroup.Lancer, AuctionWeaponKind.Pike),
        [10803] = (AuctionJobGroup.Lancer, AuctionWeaponKind.Halberd), [10804] = (AuctionJobGroup.Lancer, AuctionWeaponKind.BeamSpear),
        [10805] = (AuctionJobGroup.Lancer, AuctionWeaponKind.Javelin),
    };

    private static readonly Dictionary<ushort, AuctionArmorMaterial> ArmorMaterials = new()
    {
        [11001] = AuctionArmorMaterial.Cloth, [11100] = AuctionArmorMaterial.Leather,
        [11200] = AuctionArmorMaterial.Light, [11300] = AuctionArmorMaterial.Heavy, [11400] = AuctionArmorMaterial.Plate,
    };

    private static readonly Dictionary<ushort, (AuctionArmorMaterial Material, AuctionEquipmentSlot Slot)> ArmorLeaves = new()
    {
        [11002]=(AuctionArmorMaterial.Cloth,AuctionEquipmentSlot.Jacket), [11003]=(AuctionArmorMaterial.Cloth,AuctionEquipmentSlot.Shoulder),
        [11004]=(AuctionArmorMaterial.Cloth,AuctionEquipmentSlot.Pants), [11005]=(AuctionArmorMaterial.Cloth,AuctionEquipmentSlot.Shoes), [11006]=(AuctionArmorMaterial.Cloth,AuctionEquipmentSlot.Belt),
        [11101]=(AuctionArmorMaterial.Leather,AuctionEquipmentSlot.Jacket), [11102]=(AuctionArmorMaterial.Leather,AuctionEquipmentSlot.Shoulder), [11103]=(AuctionArmorMaterial.Leather,AuctionEquipmentSlot.Pants), [11104]=(AuctionArmorMaterial.Leather,AuctionEquipmentSlot.Shoes), [11105]=(AuctionArmorMaterial.Leather,AuctionEquipmentSlot.Belt),
        [11201]=(AuctionArmorMaterial.Light,AuctionEquipmentSlot.Jacket), [11202]=(AuctionArmorMaterial.Light,AuctionEquipmentSlot.Shoulder), [11203]=(AuctionArmorMaterial.Light,AuctionEquipmentSlot.Pants), [11204]=(AuctionArmorMaterial.Light,AuctionEquipmentSlot.Shoes), [11205]=(AuctionArmorMaterial.Light,AuctionEquipmentSlot.Belt),
        [11301]=(AuctionArmorMaterial.Heavy,AuctionEquipmentSlot.Jacket), [11302]=(AuctionArmorMaterial.Heavy,AuctionEquipmentSlot.Shoulder), [11303]=(AuctionArmorMaterial.Heavy,AuctionEquipmentSlot.Pants), [11304]=(AuctionArmorMaterial.Heavy,AuctionEquipmentSlot.Shoes), [11305]=(AuctionArmorMaterial.Heavy,AuctionEquipmentSlot.Belt),
        [11401]=(AuctionArmorMaterial.Plate,AuctionEquipmentSlot.Jacket), [11402]=(AuctionArmorMaterial.Plate,AuctionEquipmentSlot.Shoulder), [11403]=(AuctionArmorMaterial.Plate,AuctionEquipmentSlot.Pants), [11404]=(AuctionArmorMaterial.Plate,AuctionEquipmentSlot.Shoes), [11405]=(AuctionArmorMaterial.Plate,AuctionEquipmentSlot.Belt),
    };

    private static readonly Dictionary<ushort, AuctionEquipmentSlot> AccessorySlots = new()
    { [12001]=AuctionEquipmentSlot.Amulet, [12002]=AuctionEquipmentSlot.Ring, [12003]=AuctionEquipmentSlot.Wrist };

    private static readonly Dictionary<ushort, AuctionEquipmentSlot> SpecialSlots = new()
    { [32001]=AuctionEquipmentSlot.Support, [32100]=AuctionEquipmentSlot.MagicStone, [32200]=AuctionEquipmentSlot.Earring };
}
