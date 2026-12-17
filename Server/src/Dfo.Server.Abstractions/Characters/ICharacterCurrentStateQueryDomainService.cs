using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Characters;

/// <summary>Reads current character facts and live position, without login preparation or placement.</summary>
public interface ICharacterCurrentStateQueryDomainService
{
    ValueTask<SelectCharacterResult> ReadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken);

    /// <summary>
    /// The part of <see cref="ReadAsync"/> others see: the character drawn at its live position, read
    /// the same way and without the rest of the view.
    /// </summary>
    async ValueTask<TownParticipantEntryState> ReadParticipantAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        (await ReadAsync(session, cancellationToken).ConfigureAwait(false)).ToParticipant();

    /// <summary>
    /// The part of <see cref="ReadAsync"/> a return to town uses: the character as others see it, its
    /// channel and the time it was read, without the rest of the view.
    /// </summary>
    async ValueTask<TownReturnView> ReadReturnAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        TownReturnView.From(await ReadAsync(session, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// The part of <see cref="ReadAsync"/> the dungeon selection and entry use: the character's stat
    /// block, skills, equipment and permissions, and on request its support characters.
    /// </summary>
    async ValueTask<DungeonEntryView> ReadDungeonAsync(
        SelectedSessionIdentity session, bool includeSupport, CancellationToken cancellationToken) =>
        DungeonEntryView.From(await ReadAsync(session, cancellationToken).ConfigureAwait(false), includeSupport);
}
