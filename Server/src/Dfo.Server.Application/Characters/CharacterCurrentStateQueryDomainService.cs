using Dfo.Server.Data.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.World;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Characters;

internal sealed class CharacterCurrentStateQueryDomainService(
    ICharacterRosterDomainService rosters,
    ICharacterInventoryEntryDomainService inventories,
    IAccountInventoryEntryDomainService accountInventories,
    ICharacterEntryStateDomainService entries,
    IAccountEntryStateDomainService accounts,
    IAccountHonorDomainService honor,
    ICharacterAppearanceRuleService appearanceRules,
    IEquippedCreatureQuery equippedCreature,
    IWorldContentEntryDomainService worldContent,
    ICharacterEntryPreparationRuleService rules,
    ICharacterSkillStateDomainService skillState,
    IChannelEntryDomainService channels,
    ITownMovementDomainService towns,
    ISessionAdjacentEntryDomainService adjacent,
    IOnlineCharacterRuntimeDomainService onlineCharacters,
    TimeProvider timeProvider,
    IEventPlayerProjectionDomainService events,
    IEpicBookDomainService epicBook,
    Dfo.Server.Abstractions.Achievements.ITitleBookDomainService titles,
    Dfo.Server.Abstractions.Achievements.IAchievementDomainService achievements, ICollectionBoxDomainService collections,
    ISouthernDaleQuestDomainService southern,
    Dfo.Server.Abstractions.Quests.IGiantDragonCrystalExchangeDomainService crystalExchange,
    IDungeonParticipationDomainService dungeonParticipation,
    IAccountStrikerSelectionDomainService strikerSelections,
    ITownDisguiseDomainService disguises, ITownDisplayDirectory displays, IDomainTransactionAccessor transactions) : ICharacterCurrentStateQueryDomainService
{
    private async ValueTask<(AccountCharacterRoster, ActiveCharacterState)> SelectedAsync(
        SelectedSessionIdentity session, CharacterPositionState position, CancellationToken cancellationToken)
    {
        var roster = await rosters.GetAccountRosterAsync(session.AccountId, cancellationToken)
            .ConfigureAwait(false);
        if (roster.AccountId != session.AccountId)
            throw new InvalidDataException("The account roster belongs to another account.");
        var member = roster.Characters.SingleOrDefault(value => value.CharacterId == session.CharacterId)
            ?? throw new InvalidDataException("Selected character is absent from the account roster.");
        var character = await rosters.LoadForSelectionAsync(
            session.AccountId, member.SlotIndex, cancellationToken).ConfigureAwait(false);
        if (character.Identity.CharacterId != session.CharacterId)
            throw new InvalidDataException("The selected character no longer occupies its roster slot.");
        character = character with { Position = position };
        return (roster, character);
    }

    public async ValueTask<DungeonClearView> ReadClearAsync(SelectedSessionIdentity session, CancellationToken token)
    {
        _ = onlineCharacters.PositionOf(session)
            ?? throw new InvalidDataException("The selected character has no live position.");
        var currentHonor = await honor.ReadAsync(session.AccountId, token).ConfigureAwait(false);
        return new(timeProvider.GetUtcNow(), currentHonor);
    }

    public async ValueTask<DungeonEntryView> ReadDungeonAsync(SelectedSessionIdentity session, bool includeSupport,
        CancellationToken token)
    {
        var position = onlineCharacters.PositionOf(session)
            ?? throw new InvalidDataException("The selected character has no live position.");
        var (roster, character) = await SelectedAsync(session, position, token).ConfigureAwait(false);
        var channel = await channels.ResolveAsync(session.ListenerPort, token).ConfigureAwait(false);
        var equipment = await inventories.ReadEquipmentAsync(session.AccountId, session.CharacterId, token)
            .ConfigureAwait(false);
        var entry = await entries.LoadAsync(session.AccountId, session.CharacterId, token).ConfigureAwait(false);
        entry = CharacterStateProjection.CompleteRuntimeIdentityProjection(entry,
            dungeonParticipation.Find(session.CharacterId) is not null);
        var now = timeProvider.GetUtcNow();
        equipment = await SupportCreatureMarkerProjection.CompleteEquipmentAsync(equipment, rules, now, token)
            .ConfigureAwait(false);
        entry = CharacterStateProjection.CompleteAppearanceProjection(appearanceRules, character, entry, equipment);
        entry = await CompleteSkillsAsync(session, character, entry, channel.CharacterSkillGroup, token).ConfigureAwait(false);

        IReadOnlyList<AccountCharacterRelationEntryState> relations = [];
        if (includeSupport)
        {
            var account = await accounts.LoadAsync(session.AccountId, token).ConfigureAwait(false);
            account = await strikerSelections.CompleteEntryAsync(roster, session.CharacterId, account, now, token)
                .ConfigureAwait(false);
            relations = account.Relations.CharacterRelations.Where(x => x.OwnerCharacterId == session.CharacterId).ToArray();
        }
        return new(character, entry.Public with { TownDisguise = disguises.ActiveDisguiseOf(session, now) },
            entry.Skills, channel.CharacterSkillGroup, equipment, entry.Progression.Dungeons, relations, now);
    }

    public async ValueTask<TownParticipantEntryState> ReadTownAsync(SelectedSessionIdentity session,
        CharacterPositionState position, CancellationToken token) =>
        (await DisplayAsync(session, position, returning: false, token).ConfigureAwait(false)).Display;

    public ValueTask<TownReturnView> ReadReturnAsync(SelectedSessionIdentity session, CancellationToken token) =>
        DisplayAsync(session, onlineCharacters.PositionOf(session)
            ?? throw new InvalidDataException("The selected character has no live position."), returning: true, token);

    private async ValueTask<TownReturnView> DisplayAsync(SelectedSessionIdentity session,
        CharacterPositionState position, bool returning, CancellationToken token)
    {
        // Non-PvE channels overlay skill builds in the full projection.
        var channel = await channels.ResolveAsync(session.ListenerPort, token).ConfigureAwait(false);
        if (channel.CharacterSkillGroup != SkillGroup.Pve)
        {
            var full = TownReturnView.From(await ReadAsync(session, token).ConfigureAwait(false));
            return full with { Display = full.Display.At(position) };
        }

        var slot = transactions.Current is null ? displays.DisplayOf(session) : null;
        var at = timeProvider.GetUtcNow();
        var profile = slot is null ? await Profile().ConfigureAwait(false)
            : slot.Details.Current(at)?.Value ??
                await slot.Details.ReadAsync(at, Profile, static (value, now) => TownDisplaySlot.Deadline(value.Public, now))
                .ConfigureAwait(false);
        var equipment = slot is null ? await Equipment().ConfigureAwait(false)
            : slot.Equipment.Current(at)?.Value ??
                await slot.Equipment.ReadAsync(at, Equipment, TownDisplaySlot.EquipmentDeadline).ConfigureAwait(false);
        var pets = slot is null ? await Pets().ConfigureAwait(false)
            : slot.Pets.Current(at)?.Value ?? await slot.Pets.ReadAsync(at, Pets).ConfigureAwait(false);

        var now = timeProvider.GetUtcNow();
        var character = profile.Character.Position == position
            ? profile.Character : profile.Character with { Position = position };
        equipment = await SupportCreatureMarkerProjection.CompleteEquipmentAsync(equipment, rules, now, token)
            .ConfigureAwait(false);
        var state = slot is null
            ? CharacterStateProjection.CompleteAppearanceProjection(appearanceRules, character, profile.Public, equipment)
            : slot.ProjectAppearance(appearanceRules, profile, equipment, now);
        if (dungeonParticipation.Find(session.CharacterId) is not null)
        {
            var identity = state.Identity ?? throw new InvalidDataException("The selected character has no public identity.");
            state = state with { Identity = identity with { UserState = 1 } };
        }
        var disguise = disguises.ActiveDisguiseOf(session, now);
        if (state.TownDisguise != disguise) state = state with { TownDisguise = disguise };
        var spawn = new EntrySpawnState(position.TownId, position.AreaId, position.X, position.Y,
            position.Direction, 3, channel.IsTransient,
            await towns.SharesTownPresenceAsync(position.TownId, position.AreaId, token).ConfigureAwait(false));
        var skills = returning
            ? await CharacterStateProjection.CompleteSkillProjectionAsync(character, profile.Skills, rules, token)
                .ConfigureAwait(false)
            : profile.Skills;
        return new(new(character, state, equipment, pets, spawn), channel.ChannelId, channel.CharacterSkillGroup,
            skills, now, IncludeEvents: true);

        async ValueTask<TownDisplaySlot.Profile> Profile()
        {
            var (_, active) = await SelectedAsync(session, position, token).ConfigureAwait(false);
            var entry = await entries.LoadDisplayAsync(session.AccountId, session.CharacterId, token).ConfigureAwait(false);
            return new(active, entry.Public, entry.Skills);
        }
        ValueTask<IReadOnlyList<InventoryItemState>> Equipment() =>
            inventories.ReadEquipmentAsync(session.AccountId, session.CharacterId, token);
        ValueTask<IReadOnlyList<CharacterPetRuntimeState>> Pets() =>
            entries.LoadPetsAsync(session.AccountId, session.CharacterId, token);
    }

    public async ValueTask<SelectCharacterResult> ReadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        var position = onlineCharacters.PositionOf(session)
            ?? throw new InvalidDataException("The selected character has no live position.");
        var (roster, character) = await SelectedAsync(session, position, cancellationToken).ConfigureAwait(false);
        var channel = await channels.ResolveAsync(session.ListenerPort, cancellationToken).ConfigureAwait(false);
        var characterInventory = await inventories.ReadCurrentAsync(
            session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
        var accountInventory = await accountInventories.LoadAsync(
            session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
        var characterEntry = await entries.LoadAsync(
            session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
        characterEntry = CharacterStateProjection.CompleteRuntimeIdentityProjection(
            characterEntry, dungeonParticipation.Find(session.CharacterId) is not null);
        var accountEntry = await accounts.LoadAsync(session.AccountId, cancellationToken).ConfigureAwait(false);
        var readAt = timeProvider.GetUtcNow();
        characterInventory = await SupportCreatureMarkerProjection.CompleteAsync(
            characterInventory, rules, readAt, cancellationToken).ConfigureAwait(false);
        accountEntry = await strikerSelections.CompleteEntryAsync(
            roster, session.CharacterId, accountEntry, readAt, cancellationToken).ConfigureAwait(false);

        characterEntry = CharacterStateProjection.CompleteAppearanceProjection(appearanceRules, character, characterEntry, characterInventory);
        characterEntry = characterEntry with { Public = characterEntry.Public with { TownDisguise = disguises.ActiveDisguiseOf(session, readAt) } };
        characterEntry = characterEntry with { Features = characterEntry.Features with
            { Collections = characterEntry.Features.Collections with
            { Achievements = await achievements.GetAsync(session.CharacterId, cancellationToken).ConfigureAwait(false) } } };
        characterEntry = characterEntry with { Features = characterEntry.Features with
            { Collections = characterEntry.Features.Collections with
            { TitleBooks = await titles.GetAsync(session.CharacterId, cancellationToken).ConfigureAwait(false) } } };
        var contentSubject = CharacterStateProjection.BuildContentSubject(
            equippedCreature, character, characterEntry, characterInventory);
        contentSubject = contentSubject with { SouthernDaleQuestAvailable = await southern.CanAcceptAsync(session.CharacterId, cancellationToken).ConfigureAwait(false) };
        contentSubject = contentSubject with { GiantDragonCrystalExchangeAvailable =
            await crystalExchange.CanAcceptAsync(session.CharacterId, cancellationToken).ConfigureAwait(false) };
        var content = await worldContent.LoadAsync(contentSubject, cancellationToken).ConfigureAwait(false);
        // Channel flags are independent of login placement. No arrival gate is needed to query
        // a character already standing in a declared town area, such as Time Gate (town 12).
        var channelPolicy = new ChannelEntryPolicyState(
            channel.ChannelId,
            new EntrySpawnState(position.TownId, position.AreaId, position.X, position.Y,
                position.Direction, 3, channel.IsTransient,
                await towns.SharesTownPresenceAsync(position.TownId, position.AreaId, cancellationToken)
                    .ConfigureAwait(false)),
            PersistsPosition: !channel.IsTransient,
            SkillGroup: channel.CharacterSkillGroup);
        characterEntry = await CompleteSkillsAsync(session, character, characterEntry, channelPolicy.SkillGroup,
            cancellationToken).ConfigureAwait(false);
        var adjacentState = await adjacent.LoadAsync(
            new SessionAdjacentSubject(session.CharacterId, session.AccountId, channel,
                position.TownId, position.AreaId), cancellationToken).ConfigureAwait(false);
        characterEntry = CharacterStateProjection.CompleteCollectionBoxProjection(characterEntry, content, readAt);
        var drawnRoster = await rosters.GetAccountRosterWithAppearanceAsync(
            session.AccountId, cancellationToken).ConfigureAwait(false);
        var rosterEntry = await CharacterStateProjection.BuildRosterEntryAsync(
            session.AccountId, drawnRoster, session.CharacterId, characterEntry, entries, cancellationToken)
            .ConfigureAwait(false);

        return new SelectCharacterResult(
            character, characterEntry, characterInventory, accountInventory, accountEntry,
            new GameWorldEntryState(readAt, content, channelPolicy, contentSubject),
            new CharacterSessionEntryState(session.AccountId, session.CharacterId, adjacentState),
            roster, rosterEntry,
            await events.ReadAtAsync(session.AccountId, readAt, cancellationToken).ConfigureAwait(false),
            await epicBook.GetBalancesAsync(session.AccountId, cancellationToken).ConfigureAwait(false))
        { CollectionBoxes = await collections.ReadAsync(session.CharacterId, cancellationToken).ConfigureAwait(false) };
    }

    private async ValueTask<CharacterEntryState> CompleteSkillsAsync(SelectedSessionIdentity session,
        ActiveCharacterState character, CharacterEntryState characterEntry, SkillGroup group, CancellationToken cancellationToken)
    {
        if (group != SkillGroup.Pve)
        {
            var profile = await skillState.ReadAsync(session.CharacterId, cancellationToken, group)
                .ConfigureAwait(false) ?? throw new InvalidDataException("Character skills are unavailable.");
            var builds = await skillState.BuildsAsync(session.CharacterId, cancellationToken, group)
                .ConfigureAwait(false);
            characterEntry = characterEntry with
            {
                Public = characterEntry.Public with
                {
                    Extras = characterEntry.Public.Extras with { SkillTreeIndex = builds.SkillTreeIndex },
                },
                Skills = characterEntry.Skills with { Pages = profile.Pages },
            };
        }
        return await CharacterStateProjection.CompleteSkillProjectionAsync(
            character, characterEntry, rules, cancellationToken).ConfigureAwait(false);
    }
}
