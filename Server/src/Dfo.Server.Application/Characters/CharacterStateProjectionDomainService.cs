using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
namespace Dfo.Server.Application.Characters;

internal sealed class CharacterStateProjectionDomainService(
    ICharacterDomainService characters, ICharacterSkillStateDomainService skills,
    ICharacterSkillPointDomainService points, ICharacterAppearanceRuleService appearanceRules) : ICharacterStateProjectionDomainService
{
    public async ValueTask<SelectCharacterResult> RefreshAsync(SelectCharacterResult result, CancellationToken cancellationToken)
    {
        var equipment = result.CharacterInventory.Containers.SingleOrDefault(
            value => value.ContainerType == InventoryContainerType.Equipment)?.Items ?? [];
        var (character, state, refreshedSkills) = await RefreshCoreAsync(result.Character, result.CharacterEntry.Public,
            result.CharacterEntry.Skills, result.World.Channel.SkillGroup, equipment, cancellationToken).ConfigureAwait(false);
        return result with
        {
            Character = character,
            CharacterEntry = result.CharacterEntry with { Public = state, Skills = refreshedSkills },
        };
    }

    public async ValueTask<DungeonEntryView> RefreshDungeonAsync(DungeonEntryView view, CancellationToken cancellationToken)
    {
        var (character, state, refreshedSkills) = await RefreshCoreAsync(view.Character, view.Public, view.Skills,
            view.SkillGroup, view.Equipment, cancellationToken).ConfigureAwait(false);
        return view with { Character = character, Public = state, Skills = refreshedSkills };
    }

    private async ValueTask<(ActiveCharacterState, CharacterPublicEntryState, CharacterSkillsEntryState)> RefreshCoreAsync(
        ActiveCharacterState active, CharacterPublicEntryState state, CharacterSkillsEntryState pages,
        SkillGroup group, IReadOnlyList<InventoryItemState> equipment, CancellationToken cancellationToken)
    {
        var character = characters.Get(active.Identity.CharacterId);
        var identity = await character.IdentityAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character identity is unavailable.");
        var progress = await character.ProgressAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character progression is unavailable.");
        var stats = await character.BaseStatsAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character base stats are unavailable.");
        var facts = await skills.ReadAsync(character.Id, cancellationToken, group).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character skills are unavailable.");
        var ledger = await points.LedgerAsync(character.Id, cancellationToken, group).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character skill ledger is unavailable.");
        var builds = await skills.BuildsAsync(character.Id, cancellationToken, group).ConfigureAwait(false);
        active = active with { Identity = identity, Progression = progress };
        state = state with
        {
            DerivedStats = CharacterBaseStatProjection.Apply(state.DerivedStats, stats),
            Extras = state.Extras with { CharacterExperience = progress.Experience, SkillTreeIndex = builds.SkillTreeIndex },
        };
        pages = pages with
        {
            Pages = facts.Pages,
            SkillPointBasis = facts.PointBasis,
            ProtocolMirror = ledger.ToProtocolMirror(),
        };
        return (active, CharacterStateProjection.CompleteAppearanceProjection(appearanceRules, active, state, equipment), pages);
    }
}
