using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Sessions;

internal sealed class SelectedCharacterCurrentViewDomainService(
    ISelectedSessionDomainService sessions,
    ICharacterCurrentStateQueryDomainService currentState,
    ITownDisplayDirectory locations,
    IDomainTransactionAccessor transactions,
    TimeProvider clock) : ISelectedCharacterCurrentViewDomainService
{
    public ValueTask<DateTimeOffset?> TryReadCardTimeAsync(SelectedSessionIdentity session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DateTimeOffset? at = sessions.IsInWorld(session) && locations.PositionOf(session) is not null
            ? clock.GetUtcNow() : null;
        return ValueTask.FromResult(at);
    }

    public async ValueTask<TownReturnView?> TryLoadReturnAsync(SelectedSessionIdentity session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!sessions.IsInWorld(session)) return null;
        var view = await currentState.ReadReturnAsync(session, token).ConfigureAwait(false);
        return sessions.IsInWorld(session) ? view : null;
    }

    public async ValueTask<DungeonClearView?> TryLoadClearAsync(SelectedSessionIdentity session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!sessions.IsInWorld(session)) return null;
        if (transactions.Current is null) locations.DisplayOf(session)?.Invalidate();
        var view = await currentState.ReadClearAsync(session, token).ConfigureAwait(false);
        return sessions.IsInWorld(session) ? view : null;
    }

    public async ValueTask<DungeonEntryView?> TryLoadDungeonAsync(SelectedSessionIdentity session, bool includeSupport,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!sessions.IsInWorld(session)) return null;
        var view = await currentState.ReadDungeonAsync(session, includeSupport, token).ConfigureAwait(false);
        return sessions.IsInWorld(session) ? view : null;
    }

    public async ValueTask<TownParticipantEntryState?> TryLoadTownAsync(TownAreaMember member, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var session = member.Session;
        if (!sessions.IsInWorld(session) || !StillHere()) return null;

        // An ambient unit can see tentative facts. Never consume or populate the
        // shared display from that transaction, even if it subsequently rolls back.
        var slot = transactions.Current is null ? locations.DisplayOf(session) : null;
        var view = slot is null
            ? await Load().ConfigureAwait(false)
            : await slot.ReadAsync(clock.GetUtcNow(), Load).ConfigureAwait(false);
        return sessions.IsInWorld(session) && StillHere() ? view.At(member.Position) : null;

        ValueTask<TownParticipantEntryState> Load() =>
            currentState.ReadTownAsync(session, member.Position, token);
        bool StillHere() => locations.StandingOf(session) is { } current
            && current.Area == member.Area && current.VisitId == member.VisitId
            && current.SharesTownPresence == member.SharesTownPresence;
    }

    public async ValueTask<SelectCharacterResult?> TryLoadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken)
    {
        if (!sessions.IsInWorld(session))
            return null;

        // A full refresh may also be requested for someone else's guild or
        // appearance change, with no owner command on this connection.
        if (transactions.Current is null) locations.DisplayOf(session)?.Invalidate();
        var result = await currentState.ReadAsync(session, cancellationToken)
            .ConfigureAwait(false);

        // A replacement can publish while the independently-owned facts are being read.
        return sessions.IsInWorld(session)
            ? result
            : null;
    }
}
