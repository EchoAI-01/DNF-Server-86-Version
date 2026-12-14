using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Sessions;

/// <summary>Builds a one-shot current projection for a published, exact selected session.</summary>
public interface ISelectedCharacterCurrentViewDomainService
{
    ValueTask<SelectCharacterResult?> TryLoadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken);

    async ValueTask<DateTimeOffset?> TryReadCardTimeAsync(SelectedSessionIdentity session, CancellationToken token) =>
        (await TryLoadAsync(session, token).ConfigureAwait(false))?.World.PreparedAt;

    async ValueTask<TownReturnView?> TryLoadReturnAsync(SelectedSessionIdentity session, CancellationToken token) =>
        await TryLoadAsync(session, token).ConfigureAwait(false) is { } current ? TownReturnView.From(current) : null;

    async ValueTask<DungeonClearView?> TryLoadClearAsync(SelectedSessionIdentity session, CancellationToken token)
    {
        var view = await TryLoadAsync(session, token).ConfigureAwait(false);
        return view is null ? null : DungeonClearView.From(view);
    }

    async ValueTask<DungeonEntryView?> TryLoadDungeonAsync(SelectedSessionIdentity session, bool includeSupport,
        CancellationToken token)
    {
        var view = await TryLoadAsync(session, token).ConfigureAwait(false);
        return view is null ? null : DungeonEntryView.From(view, includeSupport);
    }

    /// <summary>Only the public display of an exact town occupant, at the captured position.</summary>
    async ValueTask<TownParticipantEntryState?> TryLoadTownAsync(TownAreaMember member, CancellationToken token)
    {
        var view = await TryLoadAsync(member.Session, token).ConfigureAwait(false);
        return view is null ? null : TownParticipantEntryState.From(view, member.Position);
    }
}
