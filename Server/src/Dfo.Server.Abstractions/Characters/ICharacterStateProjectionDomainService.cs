using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;
namespace Dfo.Server.Abstractions.Characters;

public interface ICharacterStateProjectionDomainService
{
    ValueTask<SelectCharacterResult> RefreshAsync(SelectCharacterResult result, CancellationToken cancellationToken);

    /// <summary>The same refresh as <see cref="RefreshAsync"/>, of the parts a dungeon entry view carries.</summary>
    ValueTask<DungeonEntryView> RefreshDungeonAsync(DungeonEntryView view, CancellationToken cancellationToken);
}
