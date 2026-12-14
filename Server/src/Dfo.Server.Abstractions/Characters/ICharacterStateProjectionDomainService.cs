using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;
namespace Dfo.Server.Abstractions.Characters;

public interface ICharacterStateProjectionDomainService
{
    ValueTask<DungeonEntryView> RefreshDungeonAsync(DungeonEntryView view, CancellationToken cancellationToken);

    ValueTask<SelectCharacterResult> RefreshAsync(SelectCharacterResult result, CancellationToken cancellationToken);
}
