using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Protocol.Game.ManagedEvents;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Dfo.Server.Protocol.Game.UseStackable;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.CharacterBuffs;

internal sealed class OneMatchBuffFrames : IStackableUseOutcomeFrames
{
    public Type OutcomeType => typeof(OneMatchBuffOutcome);

    internal static IReadOnlyList<IGameServerMessage> For(OneMatchBuffOutcome buff) =>
        buff.Replaced is { } old
            ? [new CharacterBuffRemoved(old), new CharacterBuffAdded(buff.BuffId, 0)]
            : [new CharacterBuffAdded(buff.BuffId, buff.Remaining)];

    public IEnumerable<IGameServerMessage> Compose(ItemUseOutcome outcome, UseStackableResponse response,
        IReadOnlyList<IGameServerMessage> standard) => [.. standard, .. For((OneMatchBuffOutcome)outcome)];
}

internal sealed class PotionBuffUseFrames(IPotionBuffDomainService potions) : IStackableUseOutcomeFrames
{
    public Type OutcomeType => typeof(PotionBuffOutcome);

    public IEnumerable<IGameServerMessage> Compose(ItemUseOutcome outcome, UseStackableResponse response,
        IReadOnlyList<IGameServerMessage> standard)
    {
        var change = ((PotionBuffOutcome)outcome).Change;
        potions.Track(change.Session, change.Active);
        return [.. standard, .. change.Removed.Select(id => new CharacterBuffRemoved(id)),
            new CharacterBuffAdded(change.BuffId, State1: 0)];
    }
}

internal sealed class PotionBuffEntry(IPotionBuffDomainService potions) : ISessionEntryParticipant
{
    public SessionEntrySlot Slot => SessionEntrySlots.BatchTail;
    public async ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken)
    {
        var active = await potions.RestoreAsync(context.Session, context.Snapshot.World.PreparedAt, cancellationToken)
            .ConfigureAwait(false);
        foreach (var id in active)
            await context.Frames.RegisterAsync(new CharacterBuffAdded(id, State1: 0), cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class PotionBuffExpiry(IPotionBuffDomainService potions) : IManagedEventClientParticipant
{
    public ValueTask<IReadOnlyList<ManagedEventClientContribution>> ComposeAsync(ManagedEventClientContext context, CancellationToken ct)
    {
        if (context is ManagedEventClientContext.TownReturn { OwnState: false })
            return ValueTask.FromResult<IReadOnlyList<ManagedEventClientContribution>>([]);
        var expired = potions.TakeExpired(context.Session, context.At);
        return ValueTask.FromResult<IReadOnlyList<ManagedEventClientContribution>>(expired.Count == 0 ? [] :
            [new([.. expired.Select(id => new CharacterBuffRemoved(id))])]);
    }
}

internal static class PotionBuffRegistration
{
    internal static void AddPotionBuffs(this IServiceCollection services)
    {
        services.AddStackableUseOutcomeFrames<PotionBuffUseFrames>();
        services.AddStackableUseOutcomeFrames<OneMatchBuffFrames>();
        services.AddSessionEntryParticipant<PotionBuffEntry>();
        services.AddManagedEventClientParticipant<PotionBuffExpiry>(
            new(ManagedEventClientAnchor.AfterTownReturn, 551), new(ManagedEventClientAnchor.AfterFatigue, 551),
            new(ManagedEventClientAnchor.AfterTownAreaArrival, 551), new(ManagedEventClientAnchor.AfterCarriedItemsChanged, 551));
    }
}
