using Dfo.Server.Data.Game;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Sessions;

/// <summary>Builds a one-shot current projection for a published, exact selected session.</summary>
public interface ISelectedCharacterCurrentViewDomainService
{
    ValueTask<SelectCharacterResult?> TryLoadAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken);

    /// <summary>The area state the view's spawn would carry, or null when there would be no view.</summary>
    /// <remarks>
    /// A town roster redraw needs only this byte for every occupant of an area; assembling each
    /// occupant's whole view for it made every departure cost a full character read per occupant.
    /// </remarks>
    async ValueTask<byte?> TryReadAreaStateAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        (await TryLoadAsync(session, cancellationToken).ConfigureAwait(false))?.World?.Channel?.Spawn?.AreaState;

    /// <summary>The time a view would be prepared at now, or null when there would be no view.</summary>
    /// <remarks>
    /// A flip or a clear settles in its own transaction and needs of the view only the time its
    /// reward frames are stamped with; assembling the whole view for that was most of their cost.
    /// </remarks>
    async ValueTask<DateTimeOffset?> TryReadPreparedAtAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        (await TryLoadAsync(session, cancellationToken).ConfigureAwait(false))?.World.PreparedAt;

    /// <summary>What a return to town needs of the view, or null when there would be no view.</summary>
    /// <remarks>
    /// Returning from a dungeon draws the character for itself and for the town. Its bag, quests,
    /// rewards and account are no part of that, and assembling them was most of what a return cost.
    /// </remarks>
    async ValueTask<TownReturnView?> TryLoadReturnAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        await TryLoadAsync(session, cancellationToken).ConfigureAwait(false) is { } view ? TownReturnView.From(view) : null;

    /// <summary>What opening the selection or entering a dungeon needs of the view, or null when there would be no view.</summary>
    /// <remarks>
    /// Both draw the member's stat block, skills and permissions for every member of the party.
    /// Its bag, quests and rewards are no part of that, and assembling them was most of their cost.
    /// </remarks>
    /// <param name="includeSupport">Whether to read the account's support characters, which only entry sends.</param>
    async ValueTask<DungeonEntryView?> TryLoadDungeonAsync(
        SelectedSessionIdentity session, bool includeSupport, CancellationToken cancellationToken) =>
        await TryLoadAsync(session, cancellationToken).ConfigureAwait(false) is { } view
            ? DungeonEntryView.From(view, includeSupport) : null;

    /// <summary>The character as others draw it, or null when there would be no view.</summary>
    /// <remarks>
    /// Everyone already in a town is drawn for each arrival. The quests, rewards and account state
    /// of a whole view are of no use for that, and assembling them for every occupant was the
    /// larger part of what an arrival cost.
    /// </remarks>
    async ValueTask<TownParticipantEntryState?> TryReadParticipantAsync(
        SelectedSessionIdentity session, CancellationToken cancellationToken) =>
        (await TryLoadAsync(session, cancellationToken).ConfigureAwait(false))?.ToParticipant();
}
