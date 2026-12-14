using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Characters;

/// <summary>Reads current character facts and live position, without login preparation or placement.</summary>
public interface ICharacterCurrentStateQueryDomainService
{
    async ValueTask<TownReturnView> ReadReturnAsync(SelectedSessionIdentity session, CancellationToken token) =>
        TownReturnView.From(await ReadAsync(session, token).ConfigureAwait(false));

    async ValueTask<DungeonClearView> ReadClearAsync(SelectedSessionIdentity session, CancellationToken token) =>
        DungeonClearView.From(await ReadAsync(session, token).ConfigureAwait(false));

    async ValueTask<DungeonEntryView> ReadDungeonAsync(SelectedSessionIdentity session, bool includeSupport,
        CancellationToken token) =>
        DungeonEntryView.From(await ReadAsync(session, token).ConfigureAwait(false), includeSupport);

    async ValueTask<TownParticipantEntryState> ReadTownAsync(SelectedSessionIdentity session,
        Dfo.Server.Data.Characters.CharacterPositionState position, CancellationToken token) =>
        TownParticipantEntryState.From(await ReadAsync(session, token).ConfigureAwait(false), position);

    ValueTask<SelectCharacterResult> ReadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken);
}
