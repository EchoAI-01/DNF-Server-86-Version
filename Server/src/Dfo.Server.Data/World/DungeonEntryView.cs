using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Data.World;

/// <summary>One command's player projection. Admission still checks live resources in its own transaction.</summary>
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
    public static DungeonEntryView From(SelectCharacterResult view, bool includeSupport) =>
        new(view.Character, view.CharacterEntry.Public, view.CharacterEntry.Skills, view.World.Channel.SkillGroup,
            view.CharacterInventory.Containers.SingleOrDefault(c => c.ContainerType == InventoryContainerType.Equipment)?.Items ?? [],
            view.CharacterEntry.Progression.Dungeons,
            includeSupport ? view.Account?.Relations.CharacterRelations ?? [] : [], view.World.PreparedAt);
}
