using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public enum TransformationKind { DungeonRidable, TownMonster }

public readonly record struct ItemCooldownKey(bool IsShared, int Value)
{
    public static ItemCooldownKey ForGroup(int cooltimeGroup) => new(true, cooltimeGroup);
    public static ItemCooldownKey ForItem(int itemId) => new(false, itemId);
}

public sealed record ConsumeFromContainerEffect(BusinessSlot Slot, int ExpectedItemId, int Count,
    byte ExpectedEquipmentLockId = 0) : InventoryEffect;
public enum ItemCooldownScope
{
    Persistent,
    SelectedSession,
}

public readonly record struct ItemCooldownPolicy(ItemCooldownKey Key, ItemCooldownScope Scope, TimeSpan Duration);

public sealed record StartItemCooldownEffect(int ItemId, ItemCooldownPolicy Policy) : DomainEffect;
/// <summary>Trigger the selected client's PVF effect once. Inventory placement and consumption are separate effects.</summary>
public sealed record GrantAutoUseSpecialBuffEffect(int ItemId) : DomainEffect;
public sealed record AutoUseSpecialBuffQueued(int ItemId) : EffectChange;

public interface IAutoUseSpecialBuffEligibility
{
    ValueTask<bool> AllowsAsync(int itemId, CancellationToken ct);
}

public sealed record GrantPotionBuffEffect(int ItemId, PotionBuffKind Kind, int BuffId, TimeSpan Duration) : DomainEffect;
public sealed record PotionBuffChange(SelectedSessionIdentity Session, int BuffId, IReadOnlyList<int> Removed,
    IReadOnlyList<Persistence.PotionBuffRow> Active) : EffectChange;
public sealed record PotionBuffOutcome(PotionBuffChange Change) : ItemUseOutcome;
public sealed record GrantSessionBenefitEffect(Benefits.SessionGrant Grant) : DomainEffect;
public sealed record StartTimedPotionEffect(int ItemId, TimeSpan Duration) : DomainEffect;
public sealed record StartTownDisguiseEffect(TownDisguiseAppearance Appearance, TimeSpan Duration) : DomainEffect;
public sealed record AddPetStomachEffect(int ItemUid, int Amount) : DomainEffect;

public sealed record ContainerConsumptionChange(BusinessSlot Slot, int ItemId, int Consumed, int RemainingCount) : EffectChange;
public sealed record ItemCooldownChange(ItemCooldownKey Key, TimeSpan Duration) : EffectChange;
public sealed record OneMatchBuffOutcome(int BuffId, int? Replaced, int Remaining = 0) : ItemUseOutcome;
public sealed record TransformationReceipt(OpeningInventoryReceipt Inventory, OneMatchBuffOutcome? Buff);
public sealed record SessionBenefitChange(string Key, OneMatchBuffOutcome? Buff = null) : EffectChange;
public sealed record TimedPotionChange(int ItemId, DateTimeOffset ExpiresAt) : EffectChange;
public sealed record TownDisguiseChange : EffectChange;
public sealed record PetStomachChange(Dfo.Server.Abstractions.Creatures.CreatureRuntimeChange Change) : EffectChange;

/// <summary>
/// Where the use happens and what the character already spent today, for declarations that need them.
/// </summary>
/// <param name="DungeonId">The dungeon of the character's run; null outside one or when no run names it.</param>
/// <param name="Usage">The character's usage record for this item, required when the item has a daily limit.</param>
public sealed record ItemUseSituation(int? DungeonId, Dfo.Server.Abstractions.Persistence.ConsumableUsageRow? Usage);

public sealed record ItemUsePlan(ItemUsability Status, IReadOnlyList<DomainEffect> Effects);

/// <summary>What an item's registered owner settled beyond the generic receipt, for its own frames to present.</summary>
/// <remarks>The trunk carries it without reading it; each owner derives its own record and registers the frames that present it.</remarks>
public abstract record ItemUseOutcome;

public sealed record ItemUseApplication(ItemUsability Status, int ItemId, int RemainingCount, ApplyEffectsResult? Applied = null)
{
    public ItemUseOutcome? Outcome { get; init; }
    public IReadOnlyList<MaterialDebit> MaterialDebits { get; init; } = [];
    public OpeningInventoryReceipt? OpeningReceipt { get; init; }
    public Dfo.Server.Abstractions.World.ExperienceAward? ExperienceAward { get; init; }
    public CharacterSkillProtocolMirrorState? SkillPoints { get; init; }
}

public interface IItemUseEffectRuleService
{
    ValueTask<ItemUseRule?> RuleForAsync(int itemId, CancellationToken cancellationToken);
    ValueTask<ItemUseRule?> OrdinaryUseRuleAsync(int itemId, CancellationToken ct);
    ValueTask<ItemUseRule?> GuildExtensionActionRuleAsync(int itemId, CancellationToken ct);
    ValueTask<int?> GuildExtensionCostAsync(int itemId, BusinessSlot source, ItemUsePlan plan, CancellationToken ct);
    ValueTask<ItemUseRule?> TownMonsterActionRuleAsync(int itemId, CancellationToken cancellationToken);
    ValueTask<ItemUseRule?> RidableActionRuleAsync(int itemId, CancellationToken cancellationToken);
    ValueTask<ItemUseRule?> LuckyStarActionRuleAsync(int itemId, CancellationToken cancellationToken);
    ItemCooldownPolicy? CooldownFor(int itemId, ItemUseRule rule, bool useSessionCooldown = false);
    ItemUsePlan Build(ItemUseRule? rule, BusinessSlot source, ItemReference item,
        ItemUseCandidate? character, int? currentPetUid, DateTimeOffset at, bool useSessionCooldown = false,
        ItemUseSituation? situation = null, int? seed = null);
}

public interface IItemUseEffectDomainService
{
    ValueTask<ItemUseApplication> UseAsync(SelectedSessionIdentity session, BusinessSlot source,
        ItemReference item, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
    ValueTask<(ItemUseApplication Use, byte Selector)?> UseSharedEffectAsync(SelectedSessionIdentity session,
        BusinessSlot source, ItemReference item, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
    ValueTask<TransformationReceipt> UseTransformationAsync(SelectedSessionIdentity session, BusinessSlot source, TransformationKind kind,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
    ValueTask<OpeningInventoryReceipt> UseLuckyStarActionAsync(SelectedSessionIdentity session, BusinessSlot source,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);
    ValueTask<OpeningInventoryReceipt> UseGuildDungeonExtensionActionAsync(SelectedSessionIdentity session, BusinessSlot source,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken cancellationToken);

    /// <summary>The activity that refuses the session using a stackable item at all; null when none does.</summary>
    /// <remarks>
    /// Only a practice duel room seat refuses it; an ordinary duel room seat does not. Asked before
    /// the slot is read, so it refuses whatever the slot holds.
    /// </remarks>
    CharacterActivity? StackableUseConflict(SelectedSessionIdentity session);
}
