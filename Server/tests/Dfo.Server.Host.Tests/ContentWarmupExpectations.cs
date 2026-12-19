using System.Collections.Immutable;
using System.Reflection;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Host.Tests;

/// <summary>Independent of DI. A participant owns its name and any caches it warms, including downstream services.</summary>
internal static class ContentWarmupExpectations
{
    internal sealed record Item(string Name, Type Implementation, Type? Service, Cache[] Caches);
    internal sealed record Cache(Type Owner, Type Service, string? Field = null, Type? ExplicitType = null,
        Type? Through = null);
    internal sealed record Exemption(Type Owner, string Field, Type FieldType, string Reason);
    internal sealed record Startup(Type Service, string CompletionMessage, Cache[] Caches);

    private static Type Infra(string name) => Assembly.Load("Dfo.Server.Infrastructure")
        .GetType("Dfo.Server.Infrastructure.Content." + name, throwOnError: true)!;

    private static Type App(string name) => Assembly.Load("Dfo.Server.Application")
        .GetType("Dfo.Server.Application." + name, throwOnError: true)!;

    private static Cache For<T>(Type owner, string? field = null) => new(owner, typeof(T), field);

    // Direct requires at least one detected cache on the participant itself. Participant also covers
    // services that use hand-filled dictionaries or delegate all loading to other services.
    private static Item Direct<T>(string name, Type owner, params Cache[] downstream) =>
        new(name, owner, typeof(T), [For<T>(owner), .. downstream]);

    private static Item Participant<T>(string name, Type owner, params Cache[] caches) =>
        new(name, owner, typeof(T), caches);

    private static readonly Type Quests = Infra("PvfQuestDefinitionSource");
    private static readonly Type Packages = Infra("PvfPackageOpeningDefinitionSource");

    internal static readonly IReadOnlyList<Item> Items =
    [
        Direct<Abstractions.Achievements.IAchievementDefinitionSource>("achievement-catalog", Infra("PvfAchievementDefinitionSource")),
        Participant<Abstractions.World.IAltarDungeonContentSource>("altar-dungeons", Infra("PvfAltarDungeonContentSource")),
        Direct<Abstractions.World.IAntonConquestContentSource>("anton-conquest", Infra("PvfAntonConquestContentSource")),
        Direct<Abstractions.Raids.IAntonRaidContentSource>("anton-raid", Infra("PvfAntonRaidContentSource")),
        Direct<Abstractions.Raids.IAntonRaidRewardContentSource>("anton-raid-rewards", Infra("PvfAntonRaidRewardContentSource")),
        Direct<Abstractions.Auction.IAuctionItemDefinitionSource>("auction-item-index", Infra("PvfAuctionItemDefinitionSource")),
        Direct<Abstractions.Auction.IAuctionRestockItemSource>("auction-restock-items", Infra("PvfAuctionRestockItemSource")),
        Direct<IAvatarCompoundDefinitionSource>("avatar-compound", Infra("PvfAvatarCompoundDefinitionSource")),
        Direct<IAvatarConversionDefinitionSource>("avatar-conversion", Infra("PvfAvatarConversionDefinitionSource")),
        Direct<IAvatarDisjointDefinitionSource>("avatar-disjoint", Infra("PvfAvatarDisjointDefinitionSource")),
        Direct<ICargoItemDefinitionSource>("cargo-item-index", Infra("PvfCargoItemDefinitionSource")),
        Direct<ICargoTransportStoneDefinitionSource>("cargo-transport", Infra("PvfCargoTransportStoneDefinitionSource")),
        Direct<ICeraShopDefinitionSource>("cera-shop", Infra("PvfCeraShopDefinitionSource")),
        Direct<ICharacterManageContentSource>("character-manage", Infra("PvfCharacterManageContentSource")),
        Direct<ICharacterMoodContentSource>("character-mood", Infra("PvfCharacterMoodContentSource")),
        new("character-skill-rules", App("Characters.CharacterSkillRuleWarmup"), null, [
            For<Abstractions.Characters.ICharacterSkillRuleService>(App("Characters.CharacterSkillRuleService")),
            new Cache(Infra("PvfSkillPointDefinitionSource"), typeof(ISkillRuleDefinitionSource),
                Through: typeof(Abstractions.Characters.ICharacterSkillRuleService))]),
        Direct<ICharacterSupportWeaponDefinitionSource>("character-support-weapons", Infra("PvfCharacterSupportWeaponDefinitionSource")),
        Participant<IClearRewardRateSource>("clear-reward-rates", Infra("PvfClearRewardRateSource")),
        Direct<ICollectionBoxDefinitionSource>("collection-boxes", Infra("PvfCollectionBoxDefinitionSource")),
        Direct<ICreatureCapsuleDefinitionSource>("creature-capsule-tables", Infra("PvfCreatureCapsuleDefinitionSource")),
        Direct<ICreatureEquipmentLifetimeSource>("creature-equipment-lifetimes", Infra("PvfCreatureEquipmentLifetimeSource")),
        Direct<ICreatureGrowthSource>("creature-growth", Infra("PvfCreatureGrowthSource")),
        Direct<Abstractions.Creatures.ICreatureRuleSource>("creature-rules", Infra("PvfCreatureRuleSource")),
        Direct<ICreatureDefinitionSource>("creatures", Infra("PvfCreatureDefinitionSource")),
        Direct<Abstractions.World.ICycleDungeonDefinitionSource>("cycle-dungeons", Infra("PvfCycleDungeonDefinitionSource")),
        Direct<IDailyActivityDefinitionSource>("daily-activities", Infra("PvfDailyActivityDefinitionSource")),
        Direct<Abstractions.World.IDarkElfRuinsContentSource>("dark-elf-ruins", Infra("PvfDarkElfRuinsContentSource")),
        Participant<Abstractions.World.IDespairTowerContentSource>("despair-tower", Infra("PvfDespairTowerContentSource")),
        Participant<IDropRateTableSource>("drop-rate-tables", Infra("PvfDropRateTableSource")),
        Participant<Abstractions.World.IDropRuleService>("drop-rules", App("World.DropRuleService"),
            For<IDropItemPoolSource>(Infra("PvfDropItemPoolSource"))),
        Participant<IDungeonDefinitionSource>("dungeon-index", Infra("PvfDungeonDefinitionSource")),
        Direct<IDungeonMapDefinitionSource>("dungeon-map-index", Infra("PvfDungeonMapDefinitionSource")),
        Participant<IDungeonRoomActorSource>("dungeon-room-actor-index", Infra("PvfDungeonRoomActorSource")),
        Participant<IDungeonRoomDropSource>("dungeon-room-object-index", Infra("PvfDungeonRoomDropSource")),
        Participant<IDungeonSecretShopContentSource>("dungeon-secret-shop", Infra("PvfDungeonSecretShopContentSource")),
        Direct<Abstractions.Inventory.IEpicBookRuleService>("epic-book-rules", App("Inventory.EpicBookRuleService"),
            For<Abstractions.Inventory.IEpicBookDefinitionSource>(Infra("PvfEpicBookDefinitionSource"))),
        Direct<Application.World.EpicPieceShopRuleService>("epic-piece-shop", App("World.EpicPieceShopRuleService"),
            For<IEpicPieceShopContentSource>(Infra("PvfEpicPieceShopContentSource"))),
        Direct<IEquipmentCompoundDefinitionSource>("equipment-compound", Infra("PvfEquipmentCompoundDefinitionSource")),
        Direct<IEquipmentDisjointDefinitionSource>("equipment-disjoint", Infra("PvfEquipmentDisjointDefinitionSource")),
        Direct<IEquipmentEmancipateDefinitionSource>("equipment-emancipate-index", Infra("PvfEquipmentEmancipateDefinitionSource")),
        Direct<IEquipmentEnchantContentSource>("equipment-enchant-index", Infra("PvfEquipmentEnchantContentSource")),
        Direct<IEquipmentForgingContentSource>("equipment-forging", Infra("PvfEquipmentForgingContentSource")),
        Direct<IEquipmentGrowthDefinitionSource>("equipment-growth", Infra("PvfEquipmentGrowthDefinitionSource")),
        Direct<IEquipmentMagicSealGradeDefinitionSource>("equipment-magic-seal-grades", Infra("PvfEquipmentMagicSealGradeDefinitionSource")),
        Direct<IEquipmentMagicSealContentSource>("equipment-magic-seal-index", Infra("PvfEquipmentMagicSealContentSource")),
        Participant<IEquipmentOutworldContentSource>("equipment-outworld", Infra("PvfEquipmentOutworldContentSource")),
        Direct<IEquipmentQualityDefinitionSource>("equipment-quality-index", Infra("PvfEquipmentQualityDefinitionSource")),
        Direct<IEquipmentReinforcementDefinitionSource>("equipment-reinforcement", Infra("PvfEquipmentReinforcementDefinitionSource")),
        Direct<IEquipmentRepairDefinitionSource>("equipment-repair", Infra("PvfEquipmentRepairDefinitionSource")),
        Direct<IEquipmentRequirementDefinitionSource>("equipment-requirement-index", Infra("PvfEquipmentRequirementDefinitionSource")),
        Participant<IEquipmentResealContentSource>("equipment-reseal", Infra("PvfEquipmentResealContentSource")),
        Participant<IEquipmentSlotDefinitionSource>("equipment-slot-index", Infra("PvfEquipmentSlotDefinitionSource")),
        Direct<IEquipmentSynthesizerDefinitionSource>("equipment-synthesizer", Infra("PvfEquipmentSynthesizerDefinitionSource")),
        Direct<IExperienceItemDefinitionSource>("experience-item-index", Infra("PvfExperienceItemDefinitionSource")),
        Direct<Abstractions.World.IExperienceRuleService>("experience-rules", App("World.ExperienceRuleService"),
            For<IExperienceParameterSource>(Infra("PvfExperienceParameterSource")),
            For<IDungeonRankGradeSource>(Infra("PvfDungeonRankGradeSource")),
            For<Abstractions.Channel.IChannelExperienceSource>(Infra("ChannelScriptExperienceSource"))),
        Direct<IGoldCarryLimitSource>("gold-carry-limits", Infra("PvfGoldCarryLimitSource")),
        Direct<Abstractions.World.IGoldSilverHornContentSource>("gold-silver-horn", Infra("PvfGoldSilverHornContentSource")),
        Direct<Abstractions.World.IGuardianAltarContentSource>("guardian-altar", Infra("PvfGuardianAltarContentSource")),
        Direct<Abstractions.Inventory.IGuildCompoundContentSource>("guild-compound", Infra("PvfGuildCompoundContentSource")),
        Direct<Abstractions.Guilds.IGuildDungeonContentSource>("guild-dungeons", Infra("PvfGuildDungeonContentSource")),
        Direct<Abstractions.Guilds.IGuildEconomySource>("guild-economy", Infra("PvfGuildEconomySource")),
        Direct<Abstractions.Guilds.IGuildRedPacketRuleSource>("guild-red-packets", Infra("PvfGuildRedPacketRuleSource")),
        Direct<Abstractions.World.IHellDungeonDefinitionSource>("hell-dungeons", Infra("PvfHellDungeonDefinitionSource")),
        Direct<Abstractions.World.IHellRewardDefinitionSource>("hell-reward", Infra("PvfHellRewardDefinitionSource")),
        Participant<Abstractions.World.IllusionTower.IIllusionTowerContentSource>("illusion-towers", Infra("PvfIllusionTowerContentSource")),
        Direct<IImageCommunicationContentSource>("image-communication", Infra("PvfImageCommunicationContentSource")),
        Participant<IInitialEquipmentDefinitionSource>("initial-equipment", Infra("PvfInitialEquipmentDefinitionSource")),
        Participant<IInitialSkillDefinitionSource>("initial-skills", Infra("PvfInitialSkillDefinitionSource")),
        Participant<IInventoryExpansionDefinitionSource>("inventory-expansion", Infra("PvfInventoryExpansionDefinitionSource")),
        Direct<Abstractions.Inventory.IInventorySortKeySource>("inventory-sort-index", Infra("PvfInventorySortKeySource")),
        Participant<IItemCatalogSource>("item-catalog-index", Infra("PvfItemCatalogSource")),
        Direct<IItemPlacementDefinitionSource>("item-placement-index", Infra("PvfItemPlacementDefinitionSource")),
        Direct<IItemSaleDefinitionSource>("item-sale-index", Infra("PvfItemSaleDefinitionSource")),
        Direct<IItemSocketDefinitionSource>("item-socket-index", Infra("PvfItemSocketDefinitionSource")),
        Direct<IItemUsageRuleSource>("item-usage-index", Infra("PvfItemUsageRuleSource")),
        Direct<IItemUseRuleDefinitionSource>("item-use-index", Infra("PvfItemUseRuleDefinitionSource")),
        Participant<ILimitedCubeDefinitionSource>("limited-cube", Infra("PvfLimitedCubeDefinitionSource")),
        Participant<Abstractions.Events.IJoustRuleService>("joust", App("Events.JoustRuleService"),
            new Cache(Packages, typeof(IPackageOpeningDefinitionSource), "premiums",
                Through: typeof(Abstractions.Events.IJoustDefinitionSource))),
        Direct<Abstractions.World.ILostLandConsumableDefinitionSource>("lost-land-consumable-index", Infra("PvfLostLandConsumableDefinitionSource")),
        Direct<Abstractions.World.ILostLandDropRuleService>("lost-land-drops", App("World.LostLandDropRuleService")),
        Direct<Abstractions.Rental.ILuckyStarRentalContentSource>("lucky-star-rental", Infra("PvfLuckyStarRentalContentSource")),
        Direct<IMailItemDefinitionSource>("mail-item-index", Infra("PvfMailItemDefinitionSource")),
        Direct<Abstractions.Marriage.IMarriageCapsuleContentSource>("marriage-capsule", Infra("PvfMarriageCapsuleContentSource")),
        Direct<Abstractions.Marriage.IMarriageCeremonyContentSource>("marriage-ceremony", Infra("PvfMarriageCeremonyContentSource")),
        Direct<IMarriageHousingContentSource>("marriage-housing", Infra("PvfMarriageHousingContentSource")),
        Direct<Abstractions.Marriage.IMarriageProposalContentSource>("marriage-proposal", Infra("PvfMarriageProposalContentSource")),
        Direct<Abstractions.World.IMirrorDungeonDefinitionSource>("mirror-dungeons", Infra("PvfMirrorDungeonDefinitionSource")),
        Direct<INpcFavorDefinitionSource>("npc-favor", Infra("PvfNpcFavorDefinitionSource")),
        Direct<INpcShopDefinitionSource>("npc-shop-index", Infra("PvfNpcShopDefinitionSource")),
        Direct<Abstractions.Accounts.IPremiumServiceRuleService>("premium-service-rules", App("Accounts.PremiumServiceRuleService")),
        Direct<Abstractions.Pvp.IPvpColosseumRuleSource>("pvp-colosseum", Infra("PvfPvpColosseumRuleSource")),
        Direct<Abstractions.Pvp.IPvpDailyMissionDefinitionSource>("pvp-daily-missions", Infra("PvfPvpDailyMissionDefinitionSource")),
        Direct<Abstractions.Pvp.IPvpGradeDefinitionSource>("pvp-grade", Infra("PvfPvpGradeDefinitionSource")),
        Direct<Abstractions.Pvp.IPvpMapDefinitionSource>("pvp-map", Infra("PvfPvpMapDefinitionSource")),
        Direct<Abstractions.Accounts.IQuestHelperPuppetRuleService>("quest-helper-puppets", App("Accounts.QuestHelperPuppetRuleService")),
        Direct<IQuestParameterSource>("quest-parameters", Infra("PvfQuestParameterSource")),
        Participant<IQuestDefinitionSource>("quests", Quests,
            new Cache(Quests, typeof(IQuestDefinitionSource), "_catalog", Infra("PvfQuestDefinitionSource+Catalog"))),
        Direct<Abstractions.Inventory.IRecipeContentSource>("recipe-index", Infra("PvfRecipeContentSource")),
        Direct<Abstractions.World.ISaoTowerContentSource>("sao-tower", Infra("PvfSaoTowerContentSource")),
        Direct<IStackableActionDefinitionSource>("stackable-action-index", Infra("PvfStackableActionDefinitionSource")),
        Direct<Abstractions.Inventory.ITeleportConsumableDefinitionSource>("teleport-consumable-index", Infra("PvfTeleportConsumableDefinitionSource")),
        Direct<Abstractions.Achievements.ITitleBookDefinitionSource>("title-book-catalog", Infra("PvfTitleBookDefinitionSource")),
        Participant<Abstractions.World.ITournamentDungeonRuleService>("tournament-dungeons", App("World.TournamentDungeonRuleService")),
        Direct<ITownDefinitionSource>("towns", Infra("PvfTownDefinitionSource")),
        Direct<ITutorialRewardDefinitionSource>("tutorial-rewards", Infra("PvfTutorialRewardDefinitionSource")),
    ];

    // These services are called directly in GameServerStartupService.StartingAsync, outside RunAsync.
    internal static readonly IReadOnlyList<Startup> Initializers =
    [
        new(typeof(IEquipmentDefinitionSource), "Equipment content index initialized:", [
            For<IEquipmentDefinitionSource>(Infra("PvfEquipmentDefinitionSource"))]),
        new(typeof(IIndependentDropRuleService), " independent drop rows", [
            For<IIndependentDropRuleService>(App("World.IndependentDropRuleService"))]),
        new(typeof(IExtraDropRuleService), "Extra drop content initialized:", [
            For<IExtraDropRuleService>(App("World.ExtraDropRuleService")),
            For<IExtraDropContentSource>(Infra("PvfExtraDropContentSource"))]),
        new(typeof(Abstractions.World.IDimensionDungeonRuleService), "Dimension dungeon content initialized:", [
            For<Abstractions.World.IDimensionDungeonRuleService>(App("World.DimensionDungeonRuleService")),
            For<Abstractions.World.IDimensionDungeonContentSource>(Infra("PvfDimensionDungeonContentSource"))]),
        new(typeof(ILotteryDefinitionCache), "Lottery definitions initialized:", [
            For<IPackageOpeningDefinitionSource>(Packages, "paths")]),
    ];

    private static readonly Type Standing = App("Effects.InventoryEffectPreflightDomainService+Standing");
    private static readonly Type Refill = Infra("PvfEntryLifecycleContentSource");
    private static readonly Type Tooltip = Infra("PvfItemTooltipSource");

    internal static readonly IReadOnlyList<Exemption> Exemptions =
    [
        new(App("Scheduling.ScheduledTaskHostedService"), "completionWait", typeof(Task<bool>),
            "Pending channel read reused until a completion arrives, then cleared. No content is read."),
        new(App("Events.CardGameRuleService"), "definition", typeof(Lazy<Data.Events.CardGameDefinition>),
            "Optional card event checks its script, stackable and NPC lists when the event is configured."),
        new(App("World.AntonConquestRuleService"), "index", typeof(Lazy<>).MakeGenericType(App("World.AntonConquestRuleService+CatalogIndex")),
            "Reverse lookup over the warmed conquest catalog, without further archive reads."),
        new(App("World.TreasureCityRuleService"), "definition", typeof(Abstractions.World.TreasureCityDefinition),
            "Optional event validates its dungeon, map, NPC and shop lists only when its definition is requested."),
        new(Infra("PvfAccountStrikerDefinitionSource"), "definition", typeof(Lazy<AccountStrikerDefinition>),
            "Account support selection reads the character link and striker settings."),
        new(Infra("PvfBingoNativeDefinitionSource"), "definition", typeof(Lazy<Data.Events.BingoNativeContent>),
            "Optional bingo board and reward scripts are checked when configuring the event."),
        new(Infra("PvfCraneMinigameDefinitionSource"), "definition", typeof(Lazy<Abstractions.Inventory.CraneDefinition>),
            "Only the crane minigame uses the machine settings."),
        new(Infra("PvfFarmContentSource"), "feedSeconds", typeof(Lazy<int?>),
            "One feeding interval from the optional farm script."),
        new(Infra("PvfFatigueBurningDungeonContentSource"), "prohibited", typeof(Lazy<IReadOnlySet<int>>),
            "One exclusion list for the optional fatigue burning feature."),
        new(Infra("PvfHotTimeNativeContentSource"), "tables", typeof(Lazy<IReadOnlyList<Pvf.Tokens.PvfToken>[]>),
            "Native event tables used to validate scheduled hot time periods."),
        new(Infra("PvfKnightShieldDefinitionSource"), "definitions", typeof(IReadOnlyDictionary<int, KnightShieldDefinition>),
            "Knight shield settings are specific to one class and do not build a global item index."),
        new(Infra("PvfLuckyPickProgressContentSource"), "compatible", typeof(Lazy<bool>),
            "Compatibility flag read from the optional lucky pick event script."),
        new(Infra("PvfMercenaryExpeditionContentSource"), "content", typeof(Lazy<MercenaryContent>),
            "Only expeditions read the mercenary configuration."),
        new(Infra("PvfPaidCareerChangeContentSource"), "table", typeof(Lazy<PaidCareerChangeTable>),
            "The growup price table is only consulted for paid career changes."),
        new(Infra("PvfPcRoomTimePointDefinitionSource"), "definition", typeof(Lazy<Abstractions.Events.PcRoomTimePointDefinition>),
            "Only eligible sessions need the PC room time reward settings."),
        new(Infra("PvfPhantomAnvilContentSource"), "catalog", typeof(Abstractions.Events.PhantomAnvilCatalog),
            "Optional anvil availability validates rental and upgrade data and looks up its NPC in the NPC list."),
        new(Infra("PvfArchiveProvider"), "_archive", typeof(Pvf.PvfArchive),
            "The archive itself is opened by content readers, not a separate index."),
        new(Standing, "gold", typeof(int?), "Gold snapshot scoped to a single inventory preflight."),
        new(Standing, "luck", typeof(int?), "Luck snapshot scoped to a single inventory preflight."),
        new(App("World.DungeonRunStore+DungeonCellAggregate"), "snapshot", typeof(Abstractions.World.DungeonCellState),
            "Published room snapshot invalidated on room changes."),
        new(App("World.DungeonRunStore+DungeonRunAggregate"), "killsView", typeof(ImmutableArray<Abstractions.World.DungeonKillRecord>?),
            "Published kill list invalidated on every kill within a run."),
        // Existing cold path. ReadRules builds both indexes even if no declaration is active.
        new(Refill, "declarations", typeof(IReadOnlyList<>).MakeGenericType(Infra("PvfEntryLifecycleContentSource+RefillDeclaration")),
            "Daily refill parses declarations on first character entry or GM configuration access."),
        new(Refill, "refillStackables", typeof(IReadOnlyDictionary<int, (int, string)>),
            "Daily refill resolves declaration metadata from the stackable list on first use."),
        new(Refill, "refillEquipment", typeof(IReadOnlyDictionary<int, string>),
            "Daily refill indexes equipment paths on first use to classify individual pieces."),
        new(Tooltip, "_jobs", typeof(Dictionary<string, string>), "Job labels for the GM tooltip route only."),
        new(Tooltip, "_paths", typeof(Dictionary<int, (string, bool)>), "Item paths for the GM tooltip route only."),
    ];
}
