using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Data.World;

/// <summary>What opening the dungeon selection or entering a dungeon needs of a member's view.</summary>
/// <remarks>
/// Both draw the member's stat block, skills and dungeon permissions, and entry its support
/// characters. Its bag, quests, rewards and the rest of its account are no part of that, so they
/// are not read for it; admission still checks live resources in its own transaction.
/// </remarks>
/// <param name="Equipment">What the character wears.</param>
/// <param name="SupportRelations">The account's character relations, read only when asked for.</param>
public sealed record DungeonEntryView(
    ActiveCharacterState Character,
    CharacterPublicEntryState Public,
    CharacterSkillsEntryState Skills,
    SkillGroup SkillGroup,
    IReadOnlyList<InventoryItemState> Equipment,
    IReadOnlyList<CharacterDungeonProgressState> Dungeons,
    IReadOnlyList<AccountCharacterRelationEntryState> SupportRelations,
    DateTimeOffset PreparedAt)
{
    public static DungeonEntryView From(SelectCharacterResult view, bool includeSupport)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new(view.Character, view.CharacterEntry.Public, view.CharacterEntry.Skills, view.World.Channel.SkillGroup,
            view.CharacterInventory.Containers.SingleOrDefault(c => c.ContainerType == InventoryContainerType.Equipment)?.Items ?? [],
            view.CharacterEntry.Progression.Dungeons,
            includeSupport ? view.Account?.Relations.CharacterRelations ?? [] : [],
            view.World.PreparedAt);
    }
}
