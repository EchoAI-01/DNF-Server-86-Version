using Dfo.Server.Application.PremiumContracts;
using System.Collections.Immutable;
using System.Text;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Mail;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Content;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Application.Characters;

namespace Dfo.Server.Application.Inventory;

internal sealed class CeraShopRuleService(ICeraShopDefinitionSource content,
    IItemPlacementRuleService placements, IItemArrivalRuleService arrivals, IAccountWalletRuleService wallets,
    IInventoryExpansionDefinitionSource expansionContent,
    IItemExpirationRuleService expirationRules, IServiceItemRewardRuleService services,
    CeraShopParticipants participants, ContractRegistry contracts,
    IPackageOpeningRuleService openingRules) : ICeraShopRuleService
{
    private readonly CeraShopParticipants purchaseGroupParticipants = participants;
    public CeraShopGiftMailPolicy GiftMailPolicy(ReadOnlySpan<byte> senderName) =>
        new($"是[{Encoding.UTF8.GetString(senderName)}]送来的礼物", TimeSpan.FromDays(30), 10);

    public async ValueTask<CeraShopQuoteResult> QuoteAsync(CeraShopPurchaseInput input, int characterLevel,
        DateTimeOffset now, int seed, CancellationToken cancellationToken, int characterJob = 0)
    {
        var gift = input.Header1 == 1;
        if (input.InvalidReason is not null || input.Header0 != 0 || input.Header1 > 1 || input.CouponIndicator != 0
            || gift && input.GiftRecipientName is not { Length: > 0 }
            || input.Entries.IsDefaultOrEmpty || input.Entries.Length > byte.MaxValue)
            return new(CeraShopRejection.InvalidRequest, null, input.InvalidReason ?? "Unsupported purchase header or cart size.");
        var random = new Random(seed);
        var products = ImmutableArray.CreateBuilder<int>();
        var coupons = ImmutableArray.CreateBuilder<int>();
        var charges = ImmutableArray.CreateBuilder<CeraShopCharge>();
        var grants = ImmutableArray.CreateBuilder<CeraShopGrant>();
        var expansions = ImmutableArray.CreateBuilder<InventoryExpansionGrant>();
        var subscriptions = ImmutableArray.CreateBuilder<CeraShopSubscriptionGrant>();
        var nameTags = ImmutableArray.CreateBuilder<Dfo.Server.Abstractions.Characters.NameTagPurchase>();
        var restrictions = ImmutableArray.CreateBuilder<CeraShopPurchaseRestrictionDeclaration>();
        var extraCharacterSlots = 0;
        var skillBuilds = ImmutableArray.CreateBuilder<Dfo.Server.Data.Characters.SkillBuildId>();
        var requiredClientEvents = ImmutableArray.CreateBuilder<int>();
        var purchaseGroups = ImmutableArray.CreateBuilder<int>();
        var reviveCoins = new List<int>();
        try
        {
            foreach (var entry in input.Entries)
            {
                if (entry is null || entry.Mode > 1 || entry.CouponItemId != 0 || entry.CouponSlot != 0
                    || entry.AvatarChoices.IsDefault || entry.Selections.IsDefault)
                    throw Refuse(CeraShopRejection.InvalidRequest, "Unsupported purchase entry or coupon.");
                var product = await content.GetProductAsync(entry.ProductId, cancellationToken).ConfigureAwait(false)
                    ?? throw Refuse(CeraShopRejection.UnknownProduct, $"Unknown product {entry.ProductId}.");
                if (!product.Diagnostics.IsEmpty || product.Price is not { } price)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: service or {Diagnostics(product.Diagnostics)}.");
                if (product.ItemId <= 0 || product.Count <= 0 || price.Cera < 0 || price.Gold < 0 || price.OtherPayment != 0)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: invalid quantity or price.");
                if (entry.Mode == 1 && (gift || product.IsService || product.Count != 1
                    || product.AvatarTier is < 1 or > 3 || entry.Variant != product.AvatarTier))
                    throw Refuse(CeraShopRejection.InvalidRequest, "Avatar coupons require a matching personal avatar tier.");
                if (gift && (product.GiftDisallowed || product.IsService))
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId} cannot be sent as a gift.");
                var skillBuild = SkillBuildExpansionRule.Sells(product);
                // Only the skill build ticket has a known one-per-purchase meaning; any other listed product stays refused.
                if (product.NotStackableBuy && !skillBuild)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: unrecognized [not stackable buy] product.");
                if (product.PurchaseRestriction is { } restriction)
                {
                    if (restriction.RestrictionId <= 0 || restriction.CooldownDays is < 0 or > byte.MaxValue || !restriction.HasSupportedLimit)
                        throw Refuse(CeraShopRejection.UnsupportedProduct, "Unsupported purchase restriction declaration.");
                    restrictions.Add(restriction);
                }
                if (product.EventTag is not (0 or 1 or 2 or 4 or 100))
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: unsupported event tag {product.EventTag}.");
                if (product.EventTag == 100 && product.PurchaseGroupId <= 0)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: event tag 100 requires a purchase group.");
                if (product.PurchaseGroupId != 0)
                {
                    if (product.PurchaseGroupId < 0)
                        throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: invalid purchase group {product.PurchaseGroupId}.");
                    if (!purchaseGroupParticipants.AdmitsPurchaseGroup(product, out var requiredClientEventId))
                        throw Refuse(CeraShopRejection.UnsupportedProduct, $"Purchase group {product.PurchaseGroupId} is not admitted for sale.");
                    if (product.EventTag == 100 && requiredClientEventId is not > 0)
                        throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId}: event tag 100 requires a client event gate.");
                    if (requiredClientEventId is > 0 && !requiredClientEvents.Contains(requiredClientEventId.Value))
                        requiredClientEvents.Add(requiredClientEventId.Value);
                    if (gift)
                        throw Refuse(CeraShopRejection.UnsupportedProduct, $"Product {entry.ProductId} cannot be sent as a gift.");
                    if (purchaseGroups.Contains(product.PurchaseGroupId))
                        throw Refuse(CeraShopRejection.PurchaseRestricted, "An account-limited product may occur only once in a cart.");
                    purchaseGroups.Add(product.PurchaseGroupId);
                }
                var characterRename = product is { ProductId: CharacterRenameRuleService.MallProduct,
                    ItemId: CharacterRenameRuleService.MallCard, Category: "[premium]", IsService: true, Count: 1 };
                if (product.IsService && !characterRename)
                {
                    if (!entry.AvatarChoices.IsEmpty || !entry.Selections.IsEmpty
                        || entry.Attribute is not (0 or 255) || entry.Variant is not (0 or 255))
                        throw Refuse(CeraShopRejection.InvalidChoice, "Unexpected subscription options.");
                    var expansion = await expansionContent.ProductAsync(
                        product.ProductId, product.ItemId, cancellationToken).ConfigureAwait(false);
                    if (expansion is not null && product.Count == 1 && price.Period == 0)
                        expansions.Add(expansion);
                    else if (product is { Category: "[premium]", ItemId: 2660239, Count: 1 } && price.Period == 0)
                        extraCharacterSlots++;
                    else if (skillBuild)
                    {
                        if (skillBuilds.Contains(SkillBuildExpansionRule.Unlocks))
                            throw Refuse(CeraShopRejection.PurchaseRestricted, "A skill build can be unlocked only once.");
                        skillBuilds.Add(SkillBuildExpansionRule.Unlocks);
                    }
                    else if (product.Category == "[visual]" && product.Count == 1 && product.ServiceDays > 0)
                    {
                        var item = await content.GetItemAsync(product.ItemId, cancellationToken).ConfigureAwait(false);
                        if (item is not { IsNameTag: true } || !item.Diagnostics.IsEmpty)
                            throw Refuse(CeraShopRejection.UnsupportedProduct, "Visual product must declare name tag equipment.");
                        if (item.MinimumPurchaseLevel > characterLevel)
                            throw Refuse(CeraShopRejection.PurchaseLevel, "Name tag purchase level is not met.");
                        nameTags.Add(new(product.ItemId, product.ServiceDays));
                    }
                    else if (product.Category == "[premium]" && product.Count == 1
                        && product.Premium is { } contract && SellsPremium(contract.PremiumType) && contract.Duration > TimeSpan.Zero)
                    {
                        subscriptions.Add(new((PremiumServiceType)contract.PremiumType, contract.Duration));
                    }
                    else if (product.Category == "[selectable character premium]" && product.ServiceSlot is >= 0 and < 8
                        && product.ServiceDays is 7 or 30 && product.Count == 1)
                    {
                        subscriptions.Add(new(CharacterService(product.ServiceSlot.Value), TimeSpan.FromDays(product.ServiceDays)));
                    }
                    else if (product.Category == "[charac premium package]" && product.Count == 1 && price.Period == 0
                        && product.ServiceDays is 30 or 60 && !product.ServiceSlots.IsDefaultOrEmpty
                        && product.ServiceSlots.Length <= 8 && product.ServiceSlots.All(slot => slot is >= 0 and < 8)
                        && product.ServiceSlots.Distinct().Count() == product.ServiceSlots.Length)
                    {
                        foreach (var slot in product.ServiceSlots)
                            subscriptions.Add(new(CharacterService(slot), TimeSpan.FromDays(product.ServiceDays)));
                    }
                    else throw Refuse(CeraShopRejection.UnsupportedProduct, "Unsupported subscription declaration.");
                    products.Add(product.ProductId);
                    charges.Add(new(product.ProductId, price.Gold, price.Cera,
                        product.BuyOnlyCera ? CeraShopPaymentMode.CeraOnly : product.BuyOnlyCeraPoint
                            ? CeraShopPaymentMode.PointsOnly : CeraShopPaymentMode.Ordinary));
                    continue;
                }
                var choices = new Choices(entry);
                var root = await content.GetItemAsync(product.ItemId, cancellationToken).ConfigureAwait(false)
                    ?? throw Refuse(CeraShopRejection.UnsupportedProduct, $"Missing item {product.ItemId}.");
                if (entry.Mode == 1)
                {
                    var tier = product.AvatarTier;
                    if (root.Kind != CeraShopItemKind.Avatar || root.AvatarGrade is < 1 or > 3
                        || root.AvatarGrade == 3 && tier != 3
                        || price.Period != (tier switch { 1 => 7, 2 => 30, _ => 0 }))
                        throw Refuse(CeraShopRejection.UnsupportedProduct, "Unsupported avatar coupon grade or duration.");
                    coupons.Add((root.AvatarGrade - 1) * 3 + tier);
                    price = price with { Gold = 0, Cera = 0 };
                }
                // Hold the purchased right as a card until the character confirms a new name.
                if (characterRename && root.Kind == CeraShopItemKind.Service)
                    root = root with { Kind = CeraShopItemKind.Stackable };
                if (root.Kind != CeraShopItemKind.Package && (!entry.AvatarChoices.IsEmpty || !entry.Selections.IsEmpty))
                    throw Refuse(CeraShopRejection.InvalidChoice, "Options lists require a package declaration.");
                await ExpandAsync(root, product.Count, Expiration(price.Period, now), entry.Attribute,
                    root.Kind == CeraShopItemKind.Package, gift, characterJob, choices, [], grants, subscriptions, reviveCoins, characterLevel, now, random, cancellationToken)
                    .ConfigureAwait(false);
                choices.RequireAllUsed();
                products.Add(product.ProductId);
                charges.Add(new(product.ProductId, price.Gold, price.Cera,
                    product.BuyOnlyCera ? CeraShopPaymentMode.CeraOnly : product.BuyOnlyCeraPoint
                        ? CeraShopPaymentMode.PointsOnly : CeraShopPaymentMode.Ordinary));
            }
            var totalReviveCoins = 0;
            foreach (var coinCount in reviveCoins)
                totalReviveCoins = checked(totalReviveCoins + coinCount);
            if (gift && grants.Any(grant => grant.Item.Kind == CeraShopItemKind.Avatar && !ItemLifetime.At(grant.ExpireDate).IsPermanent
                || grant.Placement.Destination.Space is BusinessInventorySpace.VirtualResource or BusinessInventorySpace.TowerQuickSlot))
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Cart contains items that cannot be delivered as gifts.");
            // Contracts, skill builds, and virtual revival coins belong to the buyer's own account and character.
            if (gift && (subscriptions.Count > 0 || skillBuilds.Count > 0 || totalReviveCoins > 0))
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Cart contains rights that cannot be delivered as gifts.");
            return new(CeraShopRejection.None, new(products.ToImmutable(), charges.ToImmutable(), grants.ToImmutable())
                { AvatarGiftTypes = coupons.ToImmutable(), QuotedAt = now, Expansions = expansions.ToImmutable(), Subscriptions = subscriptions.ToImmutable(), NameTags = nameTags.ToImmutable(), Restrictions = restrictions.ToImmutable(),
                    ExtraCharacterSlots = extraCharacterSlots, SkillBuilds = skillBuilds.ToImmutable(),
                    RequiredClientEvents = requiredClientEvents.ToImmutable(), PurchaseGroupIds = purchaseGroups.ToImmutable(),
                    ReviveCoins = totalReviveCoins }, null);
        }
        catch (QuoteRefusal failure) { return new(failure.Reason, null, failure.Message); }
        catch (OverflowException) { return new(CeraShopRejection.UnsupportedProduct, null, "Purchase quantity or expiration cannot be represented."); }
    }

    public CeraShopRestrictionPlanningResult PlanRestrictions(CeraShopQuote quote, CeraShopRestrictionSnapshot state, DateTimeOffset now)
    {
        var effects = new List<DomainEffect>();
        var nowUnix = now.ToUnixTimeSeconds();
        try
        {
            foreach (var group in quote.Restrictions.GroupBy(r => r.RestrictionId))
            {
                var declaration = group.First();
                var requested = group.Count();
                if (declaration.RestrictionId <= 0 || declaration.CooldownDays is < 0 or > byte.MaxValue
                    || !declaration.HasSupportedLimit || group.Any(r => r != declaration))
                    return new(CeraShopRejection.UnsupportedProduct, null, "Unsupported purchase restriction declaration.");
                var stored = state.Stored.SingleOrDefault(r => r.RestrictionId == declaration.RestrictionId);
                if (stored is null && state.Entries.SingleOrDefault(r => r.EntryId == declaration.RestrictionId) is { Flag: 0 } legacy)
                    return new(CeraShopRejection.PurchaseRestricted, null, $"Restriction {declaration.RestrictionId} remains active until {legacy.SentinelOrValue}.");
                var active = stored is not null && (stored.EndsAtUnixSeconds == CeraShopPurchaseRestrictionDomainService.PermanentEnd
                    || stored.EndsAtUnixSeconds > nowUnix);
                var currentRemaining = active ? Math.Min(stored!.RemainingCount, declaration.MaxCount) : declaration.MaxCount;
                if (requested > currentRemaining)
                    return new(CeraShopRejection.PurchaseRestricted, null,
                        $"Restriction {declaration.RestrictionId} has {currentRemaining} remaining purchase(s), requested {requested}.");
                var nextRemaining = currentRemaining - requested;
                var end = active && declaration.CooldownDays > 0 ? stored!.EndsAtUnixSeconds
                    : declaration.CooldownDays == 0 ? CeraShopPurchaseRestrictionDomainService.PermanentEnd
                    : checked((int)now.AddDays(declaration.CooldownDays).ToUnixTimeSeconds());
                if (end <= nowUnix || end > CeraShopPurchaseRestrictionDomainService.PermanentEnd)
                    return new(CeraShopRejection.UnsupportedProduct, null, "Restriction expiration cannot be represented.");
                effects.Add(new SetPurchaseRestrictionEffect(declaration.RestrictionId,
                    stored?.EndsAtUnixSeconds, stored?.RemainingCount, end, nextRemaining));
            }
            return new(CeraShopRejection.None, effects, null);
        }
        catch (Exception e) when (e is OverflowException or ArgumentOutOfRangeException)
        { return new(CeraShopRejection.UnsupportedProduct, null, "Restriction expiration cannot be represented."); }
    }

    public CeraShopRestrictionPlanningResult PlanPurchaseGroups(CeraShopQuote quote, IReadOnlyCollection<int> purchasedGroupIds)
    {
        var effects = new List<DomainEffect>();
        var seen = new HashSet<int>();
        foreach (var groupId in quote.PurchaseGroupIds)
        {
            if (groupId <= 0)
                return new(CeraShopRejection.UnsupportedProduct, null, $"Unsupported purchase group {groupId}.");
            if (!seen.Add(groupId))
                return new(CeraShopRejection.PurchaseRestricted, null, "Duplicate account-limited product in cart.");
            if (purchasedGroupIds.Contains(groupId))
                return new(CeraShopRejection.PurchaseRestricted, null, $"Purchase group {groupId} has already been purchased by this account.");
            effects.Add(new RecordCeraPurchaseGroupEffect(groupId));
        }
        return new(CeraShopRejection.None, effects, null);
    }

    public CeraShopPlanningResult Plan(CeraShopQuote quote,
        IReadOnlyDictionary<BusinessInventorySpace, IReadOnlyList<ItemReference>> held,
        int gold, AccountCeraBalances balances, int identitySeed)
    {
        if (balances.Cera < 0 || balances.TokenCera < 0 || balances.HappyTokenCera < 0 || gold < 0)
            return new(CeraShopRejection.StateChanged, null, "Invalid current balances.");
        long goldCost = 0;
        var after = balances;
        foreach (var charge in quote.Charges)
        {
            if (charge.Gold < 0 || charge.Cera < 0)
                return new(CeraShopRejection.UnsupportedProduct, null, "Negative quoted cost.");
            goldCost += charge.Gold;
            if (goldCost > gold || !TryPay(after, charge.Cera, charge.Mode, out after))
                return new(CeraShopRejection.InsufficientFunds, null, $"Insufficient funds for product {charge.ProductId}.");
        }

        var standing = held.ToDictionary(pair => pair.Key, pair => pair.Value.ToDictionary(item => item.SlotIndex, item => item.Snapshot));
        var debits = ImmutableArray.CreateBuilder<CeraShopCouponDebit>();
        if (!quote.AvatarGiftTypes.IsEmpty)
        {
            var needed = quote.AvatarGiftTypes.CountBy(type => type).ToDictionary();
            foreach (var space in new[] { BusinessInventorySpace.Consumable, BusinessInventorySpace.QuickSlot })
            {
                if (!held.TryGetValue(space, out var items)) continue;
                foreach (var item in items.OrderBy(item => item.SlotIndex))
                {
                    if (needed.Count == 0) break;
                    var pile = standing[space][item.SlotIndex];
                    if (!pile.IsPile || pile.Count <= 0 || pile.IsMirror || pile.EquipmentLockId != 0
                        || pile.SortLockFlag != 0 || pile.Lifetime.IsExpired(quote.QuotedAt)) continue;
                    var type = content.AvatarGiftType(item.ItemId);
                    if (!needed.TryGetValue(type, out var count)) continue;
                    var take = Math.Min(count, pile.Count);
                    debits.Add(new(new(space, item.SlotIndex), item, take));
                    if (take == count) needed.Remove(type);
                    else needed[type] = count - take;
                    if (take == pile.Count) standing[space].Remove(item.SlotIndex);
                    else standing[space][item.SlotIndex] = pile with { Count = pile.Count - take };
                }
            }
            if (needed.Count != 0)
                return new(CeraShopRejection.InsufficientAvatarCoupons, null, "Insufficient avatar coupons.");
        }
        var writes = new Dictionary<BusinessSlot, CeraShopSlotWrite>();
        var serial = 0L;
        foreach (var grant in quote.Grants)
        {
            var placement = grant.Placement;
            if (!standing.TryGetValue(placement.Destination.Space, out _))
                return new(CeraShopRejection.NoSession, null,
                    $"Container {placement.Destination.Space} is not bound.");
            var baseline = GrantBaseline(grant);
            var outstanding = grant.Count;
            while (outstanding > 0)
            {
                var candidates = CandidateSlots(placement).ToArray();
                if (candidates.Any(slot => !standing.ContainsKey(slot.Space)))
                    return new(CeraShopRejection.NoSession, null, "A candidate container is not bound.");
                var businessPiles = candidates
                    .Where(slot => standing[slot.Space].TryGetValue(slot.Index, out var item)
                        && item.IsPile
                        && item.ItemId == grant.Item.ItemId
                        && item.CanStackWith(baseline))
                    .Select(slot => new ItemPile(slot, standing[slot.Space][slot.Index].Count)).ToArray();
                var arrival = arrivals.ForGrant(businessPiles, outstanding, placement,
                    candidates.Where(slot => standing[slot.Space].ContainsKey(slot.Index))
                        .ToHashSet());
                BusinessSlot slot;
                int added;
                ItemSnapshot core;
                if (arrival is ItemArrival.OntoExistingPile pile)
                {
                    slot = pile.Slot;
                    added = pile.Added;
                    core = standing[slot.Space][slot.Index] with { Count = pile.Total };
                }
                else if (arrival is ItemArrival.IntoEmptySlot empty)
                {
                    slot = empty.Slot;
                    added = empty.Count;
                    var value = placement.WorldClass == ItemWorldClass.Interchangeable ? added
                        : (int)(((long)(uint)identitySeed + serial++) % (int.MaxValue - 1)) + 1;
                    core = CreateGrantSnapshot(grant, added, value);
                }
                else return new(CeraShopRejection.NoRoom, null,
                    $"No room in {placement.Destination.Space} for item {grant.Item.ItemId}.");
                if (added <= 0 || added > outstanding)
                    throw new InvalidOperationException("A CERA grant did not consume a positive bounded quantity.");
                outstanding -= added;
                standing[slot.Space][slot.Index] = core;
                writes[slot] = new(slot, core);
            }
        }
        return new(CeraShopRejection.None, new(after, checked((int)goldCost),
            writes.Values.OrderBy(value => value.Slot.Space).ThenBy(value => value.Slot.Index).ToImmutableArray())
            { CouponDebits = debits.ToImmutable() }, null);
    }

    private async ValueTask ExpandAsync(CeraShopItemDefinition item, int count, int expiration, byte directAbility,
        bool packageChoice, bool gift, int characterJob, Choices choices, HashSet<int> ancestors, ImmutableArray<CeraShopGrant>.Builder grants,
        ImmutableArray<CeraShopSubscriptionGrant>.Builder subscriptions, List<int> reviveCoins,
        int level, DateTimeOffset now, Random random, CancellationToken cancellationToken)
    {
        if (gift && (item.GiftDisallowed || item.ExpandsAsBooster))
            throw Refuse(CeraShopRejection.UnsupportedProduct, $"Item {item.ItemId} cannot be sent as a gift.");
        var serviceOnly = item.Kind == CeraShopItemKind.Service
            && !await services.GrantsAsItemAsync(item.ItemId, cancellationToken).ConfigureAwait(false);
        var contract = serviceOnly ? PackageContract(item, ancestors.Count > 0, expiration) : null;
        if (count <= 0 || !item.Diagnostics.IsEmpty || item.Kind is CeraShopItemKind.Unknown || serviceOnly && contract is null)
            throw Refuse(CeraShopRejection.UnsupportedProduct, $"Item {item.ItemId}: service or {Diagnostics(item.Diagnostics)}.");
        if (item.MinimumPurchaseLevel is { } minimum && level < minimum)
            throw Refuse(CeraShopRejection.PurchaseLevel, $"Item {item.ItemId} requires purchase level {minimum}.");
        if (contract is not null)
        {
            if (subscriptions.Count >= 1024)
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Too many expanded contracts.");
            subscriptions.Add(new((PremiumServiceType)contract.PremiumType,
                TimeSpan.FromTicks(checked(contract.Duration.Ticks * count))));
            return;
        }
        if (ancestors.Count >= 8 || !ancestors.Add(item.ItemId))
            throw Refuse(CeraShopRejection.UnsupportedProduct, "Cyclic or excessively nested package.");
        if (item.ExpandsAsBooster)
        {
            await ExpandCeraBoosterAsync(item, count, expiration, characterJob, grants, subscriptions, reviveCoins, now, random.Next(), cancellationToken)
                .ConfigureAwait(false);
            ancestors.Remove(item.ItemId);
            return;
        }
        if (item.Kind == CeraShopItemKind.Package)
        {
            var components = item.Components.ToBuilder();
            for (var group = 0; group < item.SelectionGroups.Length; group++)
                components.Add(choices.Select(item.ItemId, group, item.SelectionGroups[group]));
            if (components.Count == 0 || components.Count > 1024)
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Empty or excessive package declaration.");
            foreach (var component in components)
            {
                var child = await content.GetItemAsync(component.ItemId, cancellationToken).ConfigureAwait(false)
                    ?? throw Refuse(CeraShopRejection.UnsupportedProduct, $"Missing package item {component.ItemId}.");
                var ownExpiry = Expiration(component.UsablePeriod, now);
                var expiry = expiration == 0 ? ownExpiry : ownExpiry == 0 ? expiration : Math.Min(expiration, ownExpiry);
                await ExpandAsync(child, checked(count * component.Count), expiry, 0, true, gift, characterJob, choices,
                    ancestors, grants, subscriptions, reviveCoins, level, now, random, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var placement = await placements.PlacementForAsync(item.ItemId, cancellationToken).ConfigureAwait(false)
                ?? throw Refuse(CeraShopRejection.UnsupportedProduct, $"No placement for item {item.ItemId}.");
            var declared = expirationRules.Prepare(new ItemSnapshot(), placement.Lifetime, now).ExpireTime;
            if (declared > 0) expiration = expiration == 0 ? declared : Math.Min(expiration, declared);
            if (placement.Destination.Space == BusinessInventorySpace.VirtualResource)
            {
                if (item.ItemId != 1 || placement.Destination.FirstIndex != 1 || placement.Destination.LastIndex != 1
                    || expiration != 0)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Unsupported virtual item {item.ItemId}.");
                if (gift)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, "Cart contains items that cannot be delivered as gifts.");
                reviveCoins.Add(count);
                ancestors.Remove(item.ItemId);
                return;
            }
            if (grants.Count >= 1024)
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Too many expanded rewards.");
            byte ability = 0;
            if (item.Kind == CeraShopItemKind.Avatar)
            {
                if (item.Avatar is null || placement.WorldClass != ItemWorldClass.Avatar
                    || placement.ItemKind != 8 || placement.Destination.Space != BusinessInventorySpace.Avatar)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, "Missing avatar declaration.");
                ability = packageChoice ? choices.Ability(item.ItemId) : directAbility;
                if (item.Avatar.SelectableAbilities.IsEmpty ? ability != 0 : !item.Avatar.SelectableAbilities.Contains(ability))
                    throw Refuse(CeraShopRejection.InvalidChoice, $"Item {item.ItemId} has no ability {ability}.");
            }
            else if (item.Kind == CeraShopItemKind.Creature)
            {
                if (item.Creature is null || placement.WorldClass != ItemWorldClass.Creature
                    || placement.ItemKind != 5 || placement.Destination.Space != BusinessInventorySpace.CreatureInventory
                    || expiration != 0)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, "Missing creature declaration or unsupported creature duration.");
            }
            else if (item.Kind == CeraShopItemKind.CreatureEquipment)
            {
                if (placement.WorldClass != ItemWorldClass.Equipment || placement.ItemKind != 6
                    || placement.Destination.Space != BusinessInventorySpace.CreatureEquipment)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, "Creature equipment is not an equipment instance.");
            }
            else if (placement.ItemKind == 7
                && placement.Destination.Space != BusinessInventorySpace.CreatureConsumable)
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Creature feed placement disagrees with the item definition.");
            if (placement.ItemKind == 0 || item.Kind == CeraShopItemKind.Stackable && placement.WorldClass != ItemWorldClass.Interchangeable
                || item.Kind == CeraShopItemKind.Equipment && placement.WorldClass != ItemWorldClass.Equipment)
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Item declaration and placement disagree.");
            grants.Add(new(item, placement, count, ability, expiration));
        }
        ancestors.Remove(item.ItemId);
    }

    // 70 ProcessSpecialItem unpacks [cera booster] at purchase time instead of placing the wrapper item.
    private async ValueTask ExpandCeraBoosterAsync(CeraShopItemDefinition item, int count, int expiration,
        int characterJob, ImmutableArray<CeraShopGrant>.Builder grants,
        ImmutableArray<CeraShopSubscriptionGrant>.Builder subscriptions, List<int> reviveCoins,
        DateTimeOffset now, int seed, CancellationToken cancellationToken)
    {
        ImmutableArray<OpeningPreparedGrant> prepared;
        try
        {
            var drawn = await openingRules.ExpandAsync([new OpeningReward(item.ItemId, count, 0)],
                characterJob, seed, cancellationToken).ConfigureAwait(false);
            prepared = await openingRules.PrepareAsync(drawn, now, cancellationToken).ConfigureAwait(false);
        }
        catch (OpeningRejectedException ex)
        {
            throw Refuse(CeraShopRejection.UnsupportedProduct, $"Booster {item.ItemId}: {ex.Message}");
        }

        foreach (var entry in prepared)
        {
            if (entry.Reward.Upgrade != 0 || entry.Reward.Forging != 0 || entry.Reward.TradeRestriction != 0
                || entry.FixedInstanceValue is not null)
                throw Refuse(CeraShopRejection.UnsupportedProduct, $"Unsupported booster reward modifier for item {entry.Item.ItemId}.");
            if (entry.Item.PremiumType > 0)
            {
                if (expiration != 0 || entry.Expiration != 0 || !SellsPremium(entry.Item.PremiumType)
                    || entry.Item.PremiumDuration <= TimeSpan.Zero)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Unsupported booster contract {entry.Item.ItemId}.");
                if (subscriptions.Count >= 1024)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, "Too many expanded contracts.");
                subscriptions.Add(new((PremiumServiceType)entry.Item.PremiumType,
                    TimeSpan.FromTicks(checked(entry.Item.PremiumDuration.Ticks * entry.Reward.Count))));
                continue;
            }
            if (entry.Item.Placement.Destination.Space == BusinessInventorySpace.VirtualResource)
            {
                if (entry.Item.ItemId != 1 || entry.Item.Placement.Destination.FirstIndex != 1
                    || entry.Item.Placement.Destination.LastIndex != 1
                    || expiration != 0 || entry.Expiration != 0)
                    throw Refuse(CeraShopRejection.UnsupportedProduct, $"Unsupported virtual booster reward {entry.Item.ItemId}.");
                reviveCoins.Add(entry.Reward.Count);
                continue;
            }
            if (grants.Count >= 1024)
                throw Refuse(CeraShopRejection.UnsupportedProduct, "Too many expanded rewards.");
            var rewardKind = entry.Item.Placement.WorldClass switch
            {
                ItemWorldClass.Avatar => CeraShopItemKind.Avatar,
                ItemWorldClass.Creature => CeraShopItemKind.Creature,
                ItemWorldClass.Equipment => entry.Item.Placement.ItemKind == 6
                    ? CeraShopItemKind.CreatureEquipment : CeraShopItemKind.Equipment,
                _ => CeraShopItemKind.Stackable,
            };
            var rewardExpiry = expiration == 0 ? entry.Expiration : entry.Expiration == 0 ? expiration : Math.Min(expiration, entry.Expiration);
            var rewardItem = new CeraShopItemDefinition(entry.Item.ItemId, item.Source, rewardKind,
                entry.Item.Durability, entry.Item.Sealed, null, [], [],
                rewardKind == CeraShopItemKind.Avatar ? new("", [], entry.Item.Abilities) : null,
                rewardKind == CeraShopItemKind.Creature ? new(0, entry.Item.CreatureStartLevel!.Value) : null,
                []);
            grants.Add(new(rewardItem, entry.Item.Placement, entry.Reward.Count, entry.Reward.Ability, rewardExpiry));
        }
    }

    internal static ItemSnapshot CreateGrantSnapshot(CeraShopGrant grant, int count, int identitySeed)
    {
        var baseline = GrantBaseline(grant);
        var item = baseline with { Count = baseline.IsPile ? count : 1, InstanceValue = baseline.IsPile ? 0 : identitySeed };
        return grant.Item.Kind switch
        {
            CeraShopItemKind.Avatar => item with { AvatarDetail = new(grant.ExpireDate, 0, new byte[30], 0, 0, 0) },
            // Initial satiety and flags follow the reference creation policy; level is PVF data.
            CeraShopItemKind.Creature => item with { CreatureDetail = new(100, 0, 0, 0, 0, grant.Item.Creature!.StartLevel, [], 0) },
            _ => item,
        };
    }

    private static ItemSnapshot GrantBaseline(CeraShopGrant grant) => new()
    {
        ItemId = grant.Item.ItemId, Count = 0, Type = grant.Placement.Traits, LegacyKind = grant.Placement.ItemKind,
        IsPile = grant.Placement.WorldClass == ItemWorldClass.Interchangeable, Attribute = grant.Ability,
        Durability = grant.Item.Durability,
        SealFlag = grant.Item.Kind != CeraShopItemKind.Creature && grant.Item.Sealed ? (byte)1 : (byte)0,
        ExpireTime = grant.Item.Kind == CeraShopItemKind.Avatar ? 0 : grant.ExpireDate,
    };

    private static IEnumerable<BusinessSlot> CandidateSlots(ItemPlacement placement)
    {
        var own = Enumerable.Range(
                placement.Destination.FirstIndex,
                placement.Destination.LastIndex - placement.Destination.FirstIndex + 1)
            .Select(index => new BusinessSlot(placement.Destination.Space, index));
        return placement.Destination.Space != BusinessInventorySpace.SharedMaterial && ItemSlotRuleService.AllowsQuickSlot(placement)
            ? own.Concat(Enumerable.Range(0, 6)
                .Select(index => new BusinessSlot(BusinessInventorySpace.QuickSlot, index)))
            : own;
    }

    private bool TryPay(AccountCeraBalances before, int cost, CeraShopPaymentMode mode, out AccountCeraBalances after)
    {
        after = before;
        var remaining = cost;
        if (mode != CeraShopPaymentMode.CeraOnly)
        {
            var take = Math.Min(remaining, after.HappyTokenCera);
            if (take > 0) after = wallets.Spend(after, AccountCurrency.HappyTokenCera, take);
            remaining -= take;
            take = Math.Min(remaining, after.TokenCera);
            if (take > 0) after = wallets.Spend(after, AccountCurrency.TokenCera, take);
            remaining -= take;
        }
        if (mode != CeraShopPaymentMode.PointsOnly)
        {
            var take = Math.Min(remaining, after.Cera);
            if (take > 0) after = wallets.Spend(after, AccountCurrency.Cera, take);
            remaining -= take;
        }
        return remaining == 0;
    }

    private static int Expiration(int days, DateTimeOffset now)
    {
        if (days < 0) throw Refuse(CeraShopRejection.UnsupportedProduct, "Negative item duration.");
        return days == 0 ? 0 : checked((int)(now.ToUnixTimeSeconds() + (long)days * 86400));
    }

    // 70 _processItem applies a package component listed in the premium table at once instead of placing
    // it (Document/tasks/package-opening-328/refs/70-server.md). Its term comes only from premiumlist_new.etc,
    // so a package-declared period on a contract has no known meaning and stays refused.
    private CeraShopPremiumDeclaration? PackageContract(CeraShopItemDefinition item, bool inPackage, int expiration) =>
        inPackage && expiration == 0 && item.Premium is { } premium && SellsPremium(premium.PremiumType)
            && premium.Duration > TimeSpan.Zero ? premium : null;

    public bool SellsPremium(int premiumType) =>
        premiumType is (int)PremiumServiceType.PrivateStoreLicense or (int)PremiumServiceType.AuctionCoupon
        || contracts.ByExpiry.TryGetValue(premiumType, out var contract) && contract.SoldDirectly;

    private PremiumServiceType CharacterService(int slot) => contracts.ForSlot(slot).Service;

    private static string Diagnostics(ImmutableArray<CeraShopDiagnostic> values) =>
        string.Join("; ", values.Select(value => $"{value.Code}: {value.Source}: {value.Detail}"));
    private static QuoteRefusal Refuse(CeraShopRejection reason, string detail) => new(reason, detail);
    private sealed class QuoteRefusal(CeraShopRejection reason, string detail) : Exception(detail)
    { public CeraShopRejection Reason { get; } = reason; }

    private sealed class Choices
    {
        private readonly Dictionary<int, byte> avatars = [];
        private readonly Dictionary<(int, int), ushort> selections = [];
        private readonly HashSet<int> usedAvatars = [];
        private readonly HashSet<(int, int)> usedSelections = [];

        public Choices(CeraShopPurchaseEntry entry)
        {
            foreach (var choice in entry.AvatarChoices)
                if (choice.ItemId <= 0 || !avatars.TryAdd(choice.ItemId, choice.Ability))
                    throw Refuse(CeraShopRejection.InvalidChoice, "Invalid or duplicate avatar option.");
            foreach (var choice in entry.Selections)
                if (choice.PackageItemId <= 0 || !selections.TryAdd((choice.PackageItemId, choice.GroupIndex), choice.SelectionIndex))
                    throw Refuse(CeraShopRejection.InvalidChoice, "Invalid or duplicate package selection.");
        }

        public byte Ability(int itemId)
        {
            if (avatars.Count == 0) return 0;
            if (!avatars.TryGetValue(itemId, out var ability))
                throw Refuse(CeraShopRejection.InvalidChoice, $"Missing avatar option for item {itemId}.");
            usedAvatars.Add(itemId);
            return ability;
        }

        public CeraShopComponent Select(int packageId, int group, CeraShopSelectionGroup declaration)
        {
            if (!selections.TryGetValue((packageId, group), out var index) || index >= declaration.Choices.Length)
                throw Refuse(CeraShopRejection.InvalidChoice, $"Missing or invalid selection for package {packageId}, group {group}.");
            usedSelections.Add((packageId, group));
            return declaration.Choices[index];
        }

        public void RequireAllUsed()
        {
            if (usedAvatars.Count != avatars.Count || usedSelections.Count != selections.Count)
                throw Refuse(CeraShopRejection.InvalidChoice, "Purchase contains unrelated options.");
        }
    }
}
