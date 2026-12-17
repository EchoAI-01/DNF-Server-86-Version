using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Channel;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Characters;

internal sealed class CharacterCurrentStateQueryDomainService(
    ICharacterRosterDomainService rosters,
    ICharacterInventoryEntryDomainService inventories,
    IAccountInventoryEntryDomainService accountInventories,
    ICharacterEntryStateDomainService entries,
    IAccountEntryStateDomainService accounts,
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
    ITownDisguiseDomainService disguises,
    IStoredOwnerChanges ownerChanges) : ICharacterCurrentStateQueryDomainService
{
    /// <summary>Every in-town character's view as others are shown it, kept between arrivals; see
    /// <see cref="TownParticipantViews"/>.</summary>
    private readonly TownParticipantViews participants = new();

    public async ValueTask<SelectCharacterResult> ReadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        var seen = await ReadSeenAsync(session, whole: true, cancellationToken).ConfigureAwait(false);
        var (position, roster, character, channel, inventory, _, entry, _, _, readAt, channelPolicy) = seen;
        var characterInventory = inventory ?? throw new InvalidOperationException("The whole inventory was read.");
        var characterEntry = entry ?? throw new InvalidOperationException("The whole entry was read.");
        var accountInventory = await accountInventories.LoadAsync(
            session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
        var accountEntry = await accounts.LoadAsync(session.AccountId, cancellationToken).ConfigureAwait(false);
        accountEntry = await strikerSelections.CompleteEntryAsync(
            roster, session.CharacterId, accountEntry, readAt, cancellationToken).ConfigureAwait(false);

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
        characterEntry = await CharacterStateProjection.CompleteSkillProjectionAsync(
            character, characterEntry, rules, cancellationToken).ConfigureAwait(false);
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

    public async ValueTask<TownParticipantEntryState> ReadParticipantAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        (await ReadDrawnAsync(session, cancellationToken).ConfigureAwait(false)).Participant;

    /// <remarks>
    /// The character's own return draws it as others do, so it shares their kept view: a stamp that
    /// has not moved means nothing stored for it was written since, in this job either.
    /// </remarks>
    public async ValueTask<TownReturnView> ReadReturnAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        var (participant, channel, at) = await ReadDrawnAsync(session, cancellationToken).ConfigureAwait(false);
        return new TownReturnView(participant, channel.ChannelId, channel.CharacterSkillGroup, at, IncludeEvents: true);
    }

    /// <remarks>
    /// The same parts the whole view reads, read the same way, without the bag, the rewards or the
    /// rest of the account.
    /// </remarks>
    public async ValueTask<DungeonEntryView> ReadDungeonAsync(
        SelectedSessionIdentity session, bool includeSupport, CancellationToken cancellationToken)
    {
        var position = PositionOf(session);
        var stored = await ReadStoredAsync(session, inventory: false, entry: true, cancellationToken).ConfigureAwait(false);
        var entry = stored.Entry ?? throw new InvalidOperationException("The whole entry was read.");
        var character = stored.Character with { Position = position };
        var skills = (await CharacterStateProjection.CompleteSkillProjectionAsync(
            character, entry, rules, cancellationToken).ConfigureAwait(false)).Skills;
        IReadOnlyList<AccountCharacterRelationEntryState> relations = [];
        if (includeSupport)
        {
            var account = await accounts.LoadAsync(session.AccountId, cancellationToken).ConfigureAwait(false);
            account = await strikerSelections.CompleteEntryAsync(
                stored.Roster, session.CharacterId, account, stored.ReadAt, cancellationToken).ConfigureAwait(false);
            relations = account.Relations.CharacterRelations;
        }
        return new DungeonEntryView(character, WithRuntime(stored.Public, session, stored.ReadAt), skills,
            stored.Channel.CharacterSkillGroup, stored.Equipment, entry.Progression.Dungeons, relations, stored.ReadAt);
    }

    private async ValueTask<(TownParticipantEntryState Participant, ChannelEntryIdentity Channel, DateTimeOffset At)> ReadDrawnAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        var position = PositionOf(session);
        // Taken before reading, so a change made while the view is built leaves it to be built again.
        var stamp = ownerChanges.StampOf(session.CharacterId, session.AccountId);
        var now = timeProvider.GetUtcNow();
        var stored = stamp is { } current ? participants.Find(session, current, now) : null;
        if (stored is null)
        {
            var seen = await ReadStoredAsync(session, inventory: false, entry: false, cancellationToken).ConfigureAwait(false);
            stored = new TownParticipantViews.Stored(seen.Character, seen.Channel, seen.Public, seen.Equipment, seen.Pets);
            if (stamp is { } kept) participants.Keep(session, kept, seen.ReadAt, stored);
        }
        var publicState = WithRuntime(stored.Public, session, now);
        var spawn = await SpawnAsync(stored.Channel, position, cancellationToken).ConfigureAwait(false);
        return (new TownParticipantEntryState(
            stored.Character with { Position = position }, publicState, stored.Equipment, stored.Pets, spawn),
            stored.Channel, now);
    }

    /// <summary>Everything that decides how others see the character, which the whole view then builds on.</summary>
    /// <remarks>
    /// Both readings go through here so that what others are shown and what the character's own
    /// view carries cannot come apart. A step that changes the public state belongs in
    /// <see cref="ReadStoredAsync"/> when it follows from what is stored, or in <see cref="WithRuntime"/>
    /// when it follows from the live session.
    /// </remarks>
    private async ValueTask<SeenCharacter> ReadSeenAsync(
        SelectedSessionIdentity session, bool whole, CancellationToken cancellationToken)
    {
        var position = PositionOf(session);
        var stored = await ReadStoredAsync(session, whole, whole, cancellationToken).ConfigureAwait(false);
        var publicState = WithRuntime(stored.Public, session, stored.ReadAt);
        // Channel flags are independent of login placement. No arrival gate is needed to query
        // a character already standing in a declared town area, such as Time Gate (town 12).
        var channelPolicy = new ChannelEntryPolicyState(
            stored.Channel.ChannelId,
            await SpawnAsync(stored.Channel, position, cancellationToken).ConfigureAwait(false),
            PersistsPosition: !stored.Channel.IsTransient,
            SkillGroup: stored.Channel.CharacterSkillGroup);
        var entry = stored.Entry is { } loaded ? loaded with { Public = publicState } : null;
        return new SeenCharacter(position, stored.Roster, stored.Character with { Position = position }, stored.Channel,
            stored.Inventory, stored.Equipment, entry, publicState, stored.Pets, stored.ReadAt, channelPolicy);
    }

    private CharacterPositionState PositionOf(SelectedSessionIdentity session) =>
        onlineCharacters.PositionOf(session)
            ?? throw new InvalidDataException("The selected character has no live position.");

    /// <summary>What decides how others see the character that follows from what is stored, and from
    /// the time it was read.</summary>
    /// <remarks>
    /// Others see only what the character wears, its public state and its pets, so nothing else is
    /// read unless asked for: without <paramref name="inventory"/> <see cref="StoredSeen.Inventory"/>
    /// is absent, and without <paramref name="entry"/> <see cref="StoredSeen.Entry"/> is.
    /// </remarks>
    private async ValueTask<StoredSeen> ReadStoredAsync(
        SelectedSessionIdentity session, bool inventory, bool entry, CancellationToken cancellationToken)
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
        var channel = await channels.ResolveAsync(session.ListenerPort, cancellationToken).ConfigureAwait(false);
        var characterInventory = inventory
            ? await inventories.ReadCurrentAsync(session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false)
            : null;
        var equipment = characterInventory is null
            ? await inventories.ReadEquipmentAsync(session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false)
            : null;
        CharacterEntryState? characterEntry = null;
        CharacterPublicView seen;
        if (entry)
        {
            characterEntry = await entries.LoadAsync(
                session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
            seen = new(characterEntry.Public, characterEntry.Features.Pets);
        }
        else
        {
            seen = await entries.LoadPublicAsync(
                session.AccountId, session.CharacterId, cancellationToken).ConfigureAwait(false);
        }
        var readAt = timeProvider.GetUtcNow();
        if (characterInventory is not null)
        {
            characterInventory = await SupportCreatureMarkerProjection.CompleteAsync(
                characterInventory, rules, readAt, cancellationToken).ConfigureAwait(false);
            equipment = characterInventory.Containers
                .SingleOrDefault(value => value.ContainerType == InventoryContainerType.Equipment)?.Items ?? [];
        }
        else
        {
            equipment = await SupportCreatureMarkerProjection.CompleteEquipmentAsync(
                equipment!, rules, readAt, cancellationToken).ConfigureAwait(false);
        }

        var publicState = CharacterStateProjection.CompleteAppearanceProjection(appearanceRules, character, seen.Public, equipment);
        if (channel.CharacterSkillGroup != SkillGroup.Pve)
        {
            var profile = await skillState.ReadAsync(session.CharacterId, cancellationToken, channel.CharacterSkillGroup)
                .ConfigureAwait(false) ?? throw new InvalidDataException("Character skills are unavailable.");
            var builds = await skillState.BuildsAsync(session.CharacterId, cancellationToken, channel.CharacterSkillGroup)
                .ConfigureAwait(false);
            publicState = publicState with
            {
                Extras = publicState.Extras with { SkillTreeIndex = builds.SkillTreeIndex },
            };
            if (characterEntry is not null)
                characterEntry = characterEntry with { Skills = characterEntry.Skills with { Pages = profile.Pages } };
        }
        return new StoredSeen(roster, character, channel, characterInventory, equipment,
            characterEntry, publicState, seen.Pets, readAt);
    }

    /// <summary>The public state as the live session has it: in a dungeon or not, and disguised or not.</summary>
    /// <remarks>Neither is stored, so neither may be kept with what is.</remarks>
    private CharacterPublicEntryState WithRuntime(
        CharacterPublicEntryState stored, SelectedSessionIdentity session, DateTimeOffset at)
    {
        var state = CharacterStateProjection.CompleteRuntimeIdentityProjection(
            stored, dungeonParticipation.Find(session.CharacterId) is not null);
        var disguise = disguises.ActiveDisguiseOf(session, at);
        return Equals(state.TownDisguise, disguise) ? state : state with { TownDisguise = disguise };
    }

    private async ValueTask<EntrySpawnState> SpawnAsync(
        ChannelEntryIdentity channel, CharacterPositionState position, CancellationToken cancellationToken) =>
        new(position.TownId, position.AreaId, position.X, position.Y,
            position.Direction, EntrySpawnState.ArrivalAreaState, channel.IsTransient,
            await towns.SharesTownPresenceAsync(position.TownId, position.AreaId, cancellationToken)
                .ConfigureAwait(false));

    /// <param name="Character">The character as stored, before its live position.</param>
    /// <param name="Inventory">Read only when asked for.</param>
    /// <param name="Equipment">What the character wears, as both readings show it.</param>
    /// <param name="Entry">Read only when asked for; its public state is not yet <paramref name="Public"/>.</param>
    /// <param name="Public">What others are shown, before the live session's part.</param>
    /// <param name="ReadAt">When it was read; what wears off in time is as of this.</param>
    private sealed record StoredSeen(
        AccountCharacterRoster Roster,
        ActiveCharacterState Character,
        ChannelEntryIdentity Channel,
        CharacterInventoryEntryState? Inventory,
        IReadOnlyList<InventoryItemState> Equipment,
        CharacterEntryState? Entry,
        CharacterPublicEntryState Public,
        IReadOnlyList<CharacterPetRuntimeState> Pets,
        DateTimeOffset ReadAt);

    /// <param name="Inventory">Read only for the whole view.</param>
    /// <param name="Equipment">What the character wears, as both readings show it.</param>
    /// <param name="Entry">Read only for the whole view; its public state is <paramref name="Public"/>.</param>
    /// <param name="Public">What others are shown, as both readings show it.</param>
    /// <param name="Pets">The character's pets, as both readings show them.</param>
    private sealed record SeenCharacter(
        CharacterPositionState Position,
        AccountCharacterRoster Roster,
        ActiveCharacterState Character,
        ChannelEntryIdentity Channel,
        CharacterInventoryEntryState? Inventory,
        IReadOnlyList<InventoryItemState> Equipment,
        CharacterEntryState? Entry,
        CharacterPublicEntryState Public,
        IReadOnlyList<CharacterPetRuntimeState> Pets,
        DateTimeOffset ReadAt,
        ChannelEntryPolicyState Policy);
}
