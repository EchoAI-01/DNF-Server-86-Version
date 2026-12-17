using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Sessions;

internal sealed class SelectedCharacterCurrentViewDomainService(
    ISelectedSessionDomainService sessions,
    ICharacterCurrentStateQueryDomainService currentState,
    TimeProvider clock) : ISelectedCharacterCurrentViewDomainService
{
    public async ValueTask<SelectCharacterResult?> TryLoadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        if (!sessions.IsInWorld(session))
            return null;

        var result = await currentState.ReadAsync(session, cancellationToken)
            .ConfigureAwait(false);

        // A replacement can publish while the independently-owned facts are being read.
        return sessions.IsInWorld(session)
            ? result
            : null;
    }

    public async ValueTask<TownParticipantEntryState?> TryReadParticipantAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        if (!sessions.IsInWorld(session))
            return null;

        var participant = await currentState.ReadParticipantAsync(session, cancellationToken)
            .ConfigureAwait(false);

        // A replacement can publish while the independently-owned facts are being read.
        return sessions.IsInWorld(session)
            ? participant
            : null;
    }

    public async ValueTask<TownReturnView?> TryLoadReturnAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        if (!sessions.IsInWorld(session))
            return null;

        var view = await currentState.ReadReturnAsync(session, cancellationToken).ConfigureAwait(false);

        // A replacement can publish while the independently-owned facts are being read.
        return sessions.IsInWorld(session) ? view : null;
    }

    public async ValueTask<DungeonEntryView?> TryLoadDungeonAsync(
        SelectedSessionIdentity session, bool includeSupport, CancellationToken cancellationToken)
    {
        if (!sessions.IsInWorld(session))
            return null;

        var view = await currentState.ReadDungeonAsync(session, includeSupport, cancellationToken).ConfigureAwait(false);

        // A replacement can publish while the independently-owned facts are being read.
        return sessions.IsInWorld(session) ? view : null;
    }

    /// <remarks>A whole view is stamped with the time it is read at.</remarks>
    public ValueTask<DateTimeOffset?> TryReadPreparedAtAsync(SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<DateTimeOffset?>(sessions.IsInWorld(session) ? clock.GetUtcNow() : null);
    }

    /// <remarks>The current state query places every in-world character at the arrival area state.</remarks>
    public ValueTask<byte?> TryReadAreaStateAsync(SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        ValueTask.FromResult<byte?>(sessions.IsInWorld(session) ? EntrySpawnState.ArrivalAreaState : null);
}
