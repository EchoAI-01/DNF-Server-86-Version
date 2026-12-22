using System.Collections.Frozen;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Guilds;

namespace Dfo.Server.Application.Inventory;

internal sealed class ItemUseEffectRuleService(IItemUseRuleService judgement, IStackableActionDefinitionSource stackableActions,
    Dfo.Server.Abstractions.Configuration.IDailyResetRuleService days) : IItemUseEffectRuleService
{
    /// <summary>
    /// Every prevent-weakness potion settles the same way: a 30-minute immunity and nothing else. The PVF
    /// ships three templates that differ only in how they were distributed, and players hold whichever one
    /// an event handed out, so the ordinary-use path has to accept all of them -- not just one ID.
    /// </summary>
    private static readonly FrozenSet<int> WeaknessPotions = new[] { 490003164, 10005376, 10087825 }.ToFrozenSet();
    internal const string RentPointAction = "[rent point]";

    private static readonly FrozenSet<string> OrdinaryItemTags = new[]
    {
        "[name]", "[name2]", "[explain]", "[flavor text]", "[grade]", "[attach type]", "[rarity]",
        "[weight]", "[usable job]", "[minimum level]", "[stack limit]", "[icon]", "[field image]", "[icon mark]",
        "[stackable type]", "[item group name]", "[item category]", "[price]", "[value]", "[creation rate]",
        "[move wav]", "[use wav]", "[cool time]", "[cooltime group]", "[cooltime maintenance]",
        "[effect maintenance]", "[stat change duration]", "[action usable place]", "[action usable dungeon]",
        "[impossible contents]", "[sub type]", "[expert type]", "[need material]", "[usable period]",
        "[daily purchase limit]", "[npc gift disallowance]", "[finish point price]",
        // Enforced by the judgement and Build below.
        "[maximum level]", "[total usable count]", "[usable dungeon]", "[limit dungeon]",
        // Settled when the item is issued: the pile already carries its end-of-day expiry.
        "[daily delete item]",
        // Tooltip text and client analytics keys; nothing for the server to settle.
        "[use effect explain]", "[APID string]",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> ClientPotionEffectTags = new[]
    {
        "[hp recovery]", "[mp recovery]", "[active status recovery]", "[except status recovery]",
        "[stat change]", "[my status]", "[buff]", "[appendage group]", "[element attack posion]", "[summon apc]",
        "[change ultimate skill cutscene]",
    }.ToFrozenSet(StringComparer.Ordinal);

    public async ValueTask<ItemUseRule?> RuleForAsync(int itemId, CancellationToken ct)
    {
        var rule = await judgement.RuleForAsync(itemId, ct).ConfigureAwait(false);
        if (rule?.Action is "[love point coupon]" or "[upgrade wedding ring]" or "[repair coupon]" or "[repair equipment]"
            or "[class change]" or StackableActionDefinition.PartnerTeleportAction)
            rule = rule with { HasUnreadableDeclaration = true };
        // These tickets have dedicated settlement; ordinary use would only spend them.
        if (rule is not null && (itemId is 490002848 or AuraSkinSlotRuleService.ActionTicketItemId
            || QuestClearCouponRuleService.IsSideCoupon(itemId) || ListedQuestClearTicketRuleService.IsTicket(itemId)))
            rule = rule with { HasUnreadableDeclaration = true };
        return rule;
    }

    // The client maps the action type name to its 0x0204 action, so every [rent point] template shares action 105.
    public async ValueTask<ItemUseRule?> LuckyStarActionRuleAsync(int itemId, CancellationToken ct) =>
        await RuleForAsync(itemId, ct).ConfigureAwait(false) is { Action: RentPointAction, IsReadable: true } rule
            ? rule : null;

    public async ValueTask<ItemUseRule?> OrdinaryUseRuleAsync(int itemId, CancellationToken ct)
    {
        if (itemId is GuildDungeonExtensionTicket.ItemId or CharacterRenameRuleService.MallCard)
            return null;
        if (await RuleForAsync(itemId, ct).ConfigureAwait(false) is not { IsReadable: true } rule)
            return null;
        if (itemId == 24 || rule.Action == RentPointAction)
            return rule;
        if (rule.Action is not null || rule.SharedEffectSelector is not null)
            return null;
        if (rule.RootTags.Contains("[consume item]"))
            return rule is { StackableType: "[unlimited waste]", IsConsumedOnUse: false, CooltimeGroup: 101,
                    CooldownMaintenance.PersistOnServer: true, CooldownMilliseconds: > 0, ConsumeItems.Count: > 0 }
                && (rule.SummonsApc || rule.RootTags.Contains("[monster summons]"))
                && rule.ConsumeItems.All(cost => AccountMaterialCatalog.ContainsItem(cost.ItemId))
                && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag)
                    || tag is "[consume item]" or "[summon apc]" or "[monster summons]")
                ? rule : null;
        if (rule.StackableType is "[disguise]" or "[random disguise]")
            return IsTownDisguise(rule) ? rule : null;
        if (rule.ReinforcementPotion is not null)
            return rule;
        if (rule.PreventsStreetAssault)
            return rule.IsConsumedOnUse && rule.CooldownMaintenance.PersistOnServer
                && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || tag == "[expert type]") ? rule : null;
        if (rule.CountedPotion is not null)
            return rule.IsConsumedOnUse && rule.RootTags.All(OrdinaryItemTags.Contains) ? rule : null;
        if (rule.PotionBuff is not null)
            return rule is { IsConsumedOnUse: true, EffectDurationMilliseconds: > 0 }
                && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || tag == "[usable event]") ? rule : null;
        // A21 handles placement and throws locally. The exclusive dungeon tag does not gate the debit.
        if (rule.StackableType == "[throw]" || (rule.StackableType == "[set]" && rule.IsConsumedOnUse))
            return rule.RootTags.Contains("[int data]") && rule.RootTags.All(tag =>
                OrdinaryItemTags.Contains(tag) || tag is "[int data]" or "[string data]" or "[exclusive dungeon]") ? rule : null;
        if (rule.StackableType is not ("[waste]" or "[unlimited waste]" or "[waste instant item]"
            or "[town and dungeon]" or "[unlimited town and dungeon]" or "[expert town potion]"))
            return null;
        if (rule.RootTags.Contains("[exclusive dungeon]"))
            return IsClientDragonPotion(itemId, rule) ? rule : null;
        // A21 applies protection locally. CooldownFor reads the usual maintenance flags.
        if (rule.RootTags.Contains("[is protection of god]"))
            return rule is { StackableType: "[waste]", IsConsumedOnUse: true }
                && rule.RootTags.Contains("[int data]")
                && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || tag is "[is protection of god]" or "[int data]")
                ? rule : null;
        // A21 rolls the coins and plays the rose effects locally. These tags also occur on unrelated items.
        var clientEffectTag = itemId switch
        {
            1238 or 2600011 => "[int data]",
            >= 10008894 and <= 10008898 => "[passive object in stackable]",
            _ => null
        };
        if (clientEffectTag is not null && rule is { StackableType: "[waste]", IsConsumedOnUse: true }
            && rule.RootTags.Contains(clientEffectTag))
            return rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || tag == clientEffectTag) ? rule : null;
        // The daily purchase reset is shop metadata. None of these templates carries an explicit immunity tag;
        // the duration alone is what the client reads, and the server settles it as the benefit below.
        if (WeaknessPotions.Contains(itemId))
            return rule is { StackableType: "[waste]", IsConsumedOnUse: true, EffectDurationMilliseconds: > 0 }
                && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || tag == "[reset daily purchase item]")
                ? rule : null;
        // Additional declarations can change which server settlement is needed, even on a potion.
        var hasExperienceEffect = rule.ExpBonusRate > 0 && rule.EffectDurationMilliseconds > 0;
        var isConsumable = rule is { StackableType: "[waste]", IsConsumedOnUse: true };
        // A21 resolves the summon target from its PVF. Debit the consumable independently of the spawn result.
        if (rule.RootTags.Contains("[monster summons]") || rule.RootTags.Contains("[event monster summons]"))
            return isConsumable && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag)
                || tag is "[monster summons]" or "[event monster summons]" or "[hp recovery]" or "[mp recovery]") ? rule : null;
        // A21 applies these two potion effects locally even though their PVF declares no server
        // effect tags. 8 (Remi's Touch) is recorded in Document/tasks/consumable-use-374/effect-matrix.md;
        // 1085 is the mana juice this change fixes. The server settles only the debit and cooldown;
        // other client-only potions stay refused until their client evidence is recorded.
        var isLegacyClientPotion = itemId is (8 or 1085) && isConsumable;
        if (!hasExperienceEffect && rule.OneMatchBuff is null && !isLegacyClientPotion && !rule.RootTags.Any(ClientPotionEffectTags.Contains))
            return null;
        // A21 applies recovery locally on foods carrying [medal].
        var isRecoveryFood = isConsumable
            && (rule.RootTags.Contains("[hp recovery]") || rule.RootTags.Contains("[mp recovery]"));
        // Only the local stat changes were observed. Party propagation is unverified.
        var statModifier = isConsumable && rule.RootTags.Contains("[stat change]") ? itemId switch
        {
            10003789 => "[purchase limit belmaias grade]",
            10004111 => "[appendage stackable buff index]",
            _ => null
        } : null;
        return rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || ClientPotionEffectTags.Contains(tag)
            || tag == statModifier
            || isRecoveryFood && tag == "[medal]"
            || isConsumable && tag == "[buff additional value]" && rule.RootTags.Contains("[buff]")
            || hasExperienceEffect && tag is "[exp bonus rate]" or "[usable expired item]" or "[reset daily purchase item]") ? rule : null;
    }

    // A21 applies these potions before the reply. Only the protection potion uses raw [int data].
    private static bool IsClientDragonPotion(int itemId, ItemUseRule rule)
    {
        if (rule is not { StackableType: "[waste]", IsConsumedOnUse: true })
            return false;
        var tags = rule.RootTags;
        var matches = itemId switch
        {
            10002835 => tags.Contains("[int data]"),
            10002836 => tags.Contains("[stat change]") && tags.Contains("[my status]"),
            10002837 => tags.Contains("[buff]"),
            _ => false
        };
        return matches && tags.All(tag => OrdinaryItemTags.Contains(tag) || ClientPotionEffectTags.Contains(tag)
            || tag == "[exclusive dungeon]" || itemId == 10002835 && tag == "[int data]");
    }

    private static bool IsTownDisguise(ItemUseRule rule) =>
        rule is { IsConsumedOnUse: true, Action: null, SharedEffectSelector: null }
        && (rule.StackableType switch
        {
            "[disguise]" => rule.Disguise is { Appearance.ModelId: >= 0, DurationSeconds: > 0 },
            "[random disguise]" => rule.DisguiseChoices.Count > 0
                && rule.DisguiseChoices.All(x => x is { Appearance.ModelId: >= 0, DurationSeconds: > 0 }),
            _ => false,
        })
        && rule.RootTags.All(tag => tag is "[int data]" or "[string data]" or "[disguise appendage]" ||
            OrdinaryItemTags.Contains(tag) && tag is not ("[effect maintenance]" or "[stat change duration]"));

    private const string TownMonsterAction = "[celebrate big transition]";

    public async ValueTask<ItemUseRule?> TownMonsterActionRuleAsync(int itemId, CancellationToken ct) =>
        await RuleForAsync(itemId, ct).ConfigureAwait(false) is
            { IsReadable: true, IsConsumedOnUse: true, StackableType: "[etc]", Action: TownMonsterAction,
              SharedEffectSelector: null, DisguiseChoices.Count: > 0, AllowedDungeonIds.Count: 0,
              Places: { IsUnrestricted: false, Places.Count: > 0 } } rule
        && rule.Places.Places.All(place => place is ItemUsePlace.Village or ItemUsePlace.SeriaRoom)
        && rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag)
            || tag is "[action type]" or "[int data]" or "[usable game server type]" or "[levelup range]")
            ? rule : null;

    public async ValueTask<ItemUseRule?> RidableActionRuleAsync(int itemId, CancellationToken ct)
    {
        const string action = "[ridable item]";
        if (await RuleForAsync(itemId, ct).ConfigureAwait(false) is not
            { IsReadable: true, IsConsumedOnUse: true, StackableType: "[waste]", Action: action,
              Places: { IsUnrestricted: false, Places: [ItemUsePlace.Dungeon] }, AllowedDungeonIds.Count: 0 } rule
            || !rule.RootTags.All(tag => OrdinaryItemTags.Contains(tag) || tag == "[action type]"))
            return null;
        // A21 uses the first PVF operand locally after the ACK. No model is supplied by the request.
        return await stackableActions.GetAsync(itemId, ct).ConfigureAwait(false) is
            { IsReadable: true, Action: action, ActionOperands: [> 0] } ? rule : null;
    }

    public async ValueTask<ItemUseRule?> GuildExtensionActionRuleAsync(int itemId, CancellationToken ct) =>
        itemId == GuildDungeonExtensionTicket.ItemId
        && await RuleForAsync(itemId, ct).ConfigureAwait(false) is { Action: GuildDungeonExtensionTicket.Action } rule
            ? rule : null;

    public async ValueTask<int?> GuildExtensionCostAsync(int itemId, BusinessSlot source, ItemUsePlan plan, CancellationToken ct)
    {
        var action = await stackableActions.GetAsync(itemId, ct).ConfigureAwait(false);
        return action is { Action: GuildDungeonExtensionTicket.Action, IsReadable: true, GuildDungeonExtensionCost: > 0 }
            && plan.Effects.Any(effect => effect is ConsumeFromContainerEffect { Count: 1 } consume
                && consume.Slot == source && consume.ExpectedItemId == itemId)
            ? action.GuildDungeonExtensionCost : null;
    }

    public ItemCooldownPolicy? CooldownFor(int itemId, ItemUseRule rule, bool useSessionCooldown = false) =>
        rule.StackableType is "[disguise]" or "[random disguise]" ? null : judgement.CooldownFor(itemId, rule, useSessionCooldown);
    public ItemUsePlan Build(ItemUseRule? rule, BusinessSlot source, ItemReference item,
        ItemUseCandidate? character, int? currentPetUid, DateTimeOffset at, bool useSessionCooldown = false,
        ItemUseSituation? situation = null, int? seed = null)
    {
        if (rule is null || !rule.IsReadable || item.Count <= 0 || !item.IsPile || source.Index != item.SlotIndex
            || item.Snapshot.Lifetime.IsExpired(at)
            || source.Space == BusinessInventorySpace.CreatureConsumable && item.ItemId != 24)
            return new(ItemUsability.NotAUsableItem, []);
        if (character is null) return new(ItemUsability.CharacterStateUnavailable, []);
        if (rule.PreventsStreetAssault && character.Place is not (ItemUsePlace.Village or ItemUsePlace.SeriaRoom))
            return new(ItemUsability.PlaceNotAllowed, []);
        var ordinaryDisguise = rule.StackableType is "[disguise]" or "[random disguise]";
        var monsterAction = rule.Action == TownMonsterAction;
        if ((ordinaryDisguise && !IsTownDisguise(rule)) || (monsterAction && rule.DisguiseChoices.Count == 0))
            return new(ItemUsability.NotAUsableItem, []);
        if ((ordinaryDisguise || monsterAction) && character.Place is not (ItemUsePlace.Village or ItemUsePlace.SeriaRoom))
            return new(ItemUsability.PlaceNotAllowed, []);
        var verdict = judgement.Judge(rule, character);
        if (verdict != ItemUsability.Allowed) return new(verdict, []);
        if (item.ItemId == 24 && currentPetUid is null) return new(ItemUsability.PlaceNotAllowed, []);
        // [action usable dungeon] stays with the repair coupons that settle it; these two are the ordinary use's own.
        var restrictsDungeon = rule.UsableDungeonIds.Count > 0 || rule.ProhibitedDungeonIds.Count > 0;
        // A caller that cannot say where the character is or what it spent cannot settle these declarations.
        if (situation is null && (rule.DailyLimit is not null || restrictsDungeon))
            return new(ItemUsability.NotAUsableItem, []);
        if (restrictsDungeon && character.Place == ItemUsePlace.Dungeon && !DungeonAllows(rule, situation!.DungeonId))
            return new(ItemUsability.PlaceNotAllowed, []);
        var usedToday = 0;
        if (rule.DailyLimit is { } limit)
        {
            if (situation!.Usage is { UsedCount: < 0 })
                throw new InvalidDataException("Invalid item usage count.");
            usedToday = situation.Usage is { LastUsedAt: { } last } usage && days.IsCurrentPeriod(last, at) ? usage.UsedCount : 0;
            if (usedToday >= limit) return new(ItemUsability.DailyLimitReached, []);
        }
        // Deterministic callers (e.g. entry tickets) do not supply randomness.
        var needsDraw = rule.PotionBuff is not null || monsterAction || rule.StackableType == "[random disguise]";
        if (needsDraw && seed is null) return new(ItemUsability.NotAUsableItem, []);
        var random = needsDraw ? new Random(seed!.Value) : null;
        var effects = new List<DomainEffect>();
        if (rule.IsConsumedOnUse || item.ItemId == 24) effects.Add(new ConsumeFromContainerEffect(source, item.ItemId, 1));
        if (CooldownFor(item.ItemId, rule, useSessionCooldown) is { } cooldown)
            effects.Add(new StartItemCooldownEffect(item.ItemId, cooldown));
        if (rule.CountedPotion is { } counted)
            effects.Add(new GrantSessionBenefitEffect(PotionBenefits.Counted(counted)));
        if (rule.OneMatchBuff is { } match)
            effects.Add(new GrantSessionBenefitEffect(PotionBenefits.UntilClear(match)));
        if (rule.PotionBuff is { } buff)
        {
            if (buff.Options.Any(x => x.Weight < 0) || buff.Options.Sum(x => x.Weight) != 100)
                return new(ItemUsability.NotAUsableItem, []);
            var selected = buff.Pick(random!.Next(100));
            effects.Add(new GrantPotionBuffEffect(item.ItemId, buff.Kind, selected.BuffId,
                TimeSpan.FromMilliseconds(rule.EffectDurationMilliseconds)));
        }
        if (WeaknessPotions.Contains(item.ItemId))
            effects.Add(new GrantSessionBenefitEffect(PotionBenefits.Protection(TimeSpan.FromMilliseconds(rule.EffectDurationMilliseconds))));
        if (rule.ExpBonusRate > 0 && rule.EffectDurationMilliseconds > 0)
            effects.Add(new GrantSessionBenefitEffect(PotionBenefits.Experience(rule.ExpBonusRate,
                TimeSpan.FromMilliseconds(rule.EffectDurationMilliseconds))));
        if (rule.PreventsStreetAssault || rule.ReinforcementPotion is not null)
            effects.Add(new StartTimedPotionEffect(item.ItemId, TimeSpan.FromMilliseconds(rule.EffectDurationMilliseconds)));
        if (ordinaryDisguise || monsterAction)
        {
            var disguise = rule.StackableType == "[disguise]" ? rule.Disguise!
                : rule.DisguiseChoices[random!.Next(rule.DisguiseChoices.Count)];
            effects.Add(new StartTownDisguiseEffect(disguise.Appearance, TimeSpan.FromSeconds(disguise.DurationSeconds)));
        }
        if (item.ItemId == 24) effects.Add(new AddPetStomachEffect(currentPetUid!.Value, 30));
        if (rule.DailyLimit is not null)
            effects.Add(new SetItemUsageStateEffect(item.ItemId, situation!.Usage, new(checked(usedToday + 1), at)));
        return new(ItemUsability.Allowed, effects.AsReadOnly());
    }

    // A run whose dungeon is unknown (the towers) cannot be shown to be one the archive permits.
    private static bool DungeonAllows(ItemUseRule rule, int? dungeonId) =>
        dungeonId is { } id
        && (rule.UsableDungeonIds.Count == 0 || rule.UsableDungeonIds.Contains(id))
        && !rule.ProhibitedDungeonIds.Contains(id);
}
