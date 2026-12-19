using Dfo.Server.Abstractions.Events;
using Dfo.Server.Application.Events.Features.Amplification;
using Dfo.Server.Protocol.Game.CharacterBuffs;
using Dfo.Server.Protocol.Game.ManagedEvents;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.Amplification;

internal static class AmplificationRegistration
{
    internal static void AddAmplificationSlice(this IServiceCollection services)
    {
        var order = AmplificationEvent.Definition.EventId;
        services.AddManagedEventClientParticipant<AmplificationClientProjection>(
            new(ManagedEventClientAnchor.EntryAfterInformation, order),
            new(ManagedEventClientAnchor.RefreshTail, order),
            new(ManagedEventClientAnchor.AfterFatigue, order),
            new(ManagedEventClientAnchor.AfterTownReturn, order));
    }
}

internal sealed class AmplificationClientProjection(IEventManagementDomainService events) : IManagedEventClientParticipant
{
    // PvfAmplificationPatch defines the icon and static text. Live percentages belong to the calendar.
    private const int BuffId = 29056;

    public async ValueTask<IReadOnlyList<ManagedEventClientContribution>> ComposeAsync(
        ManagedEventClientContext context, CancellationToken ct)
    {
        var id = AmplificationEvent.Definition.EventId;
        bool active;
        switch (context)
        {
            case ManagedEventClientContext.Entry entry:
                active = entry.Snapshot.Events?.Information.Any(row => row.EventId == id) == true;
                break;
            case ManagedEventClientContext.Refresh { Reason: EventRefreshReason.ManagedEventChanged change }
                when change.EventId == id:
            case ManagedEventClientContext.TownReturn { OwnState: true }:
            case ManagedEventClientContext.FatigueProjected { DungeonEntry: true }:
                active = await events.IsOpenAsync<AmplificationEvent>(context.At, ct).ConfigureAwait(false);
                break;
            default:
                return [];
        }
        if (active) return [new([new CharacterBuffAdded(BuffId, 0)])];
        return context is ManagedEventClientContext.Refresh ? [new([new CharacterBuffRemoved(BuffId)])] : [];
    }
}
