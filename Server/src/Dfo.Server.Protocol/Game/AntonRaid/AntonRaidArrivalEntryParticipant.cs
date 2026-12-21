using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Data.Channel;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.AntonRaid;

/// <summary>Restore a reservation on its own channel. Elsewhere the client needs a channel offer.</summary>
internal sealed class AntonRaidArrivalEntryParticipant(IAntonRaidDomainService raids,
    ILogger<AntonRaidArrivalEntryParticipant> logger) : ISessionEntryParticipant
{
    public SessionEntrySlot Slot => SessionEntrySlots.AntonArrival;

    public async ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken)
    {
        var session = context.Session;
        var offer = raids.RejoinOffer(session);
        var returning = offer.HasValue && context.Channel.Kind == ChannelEntryKind.Raid && raids.QueueRejoin(session);
        if (offer is { } reservation)
            logger.LogInformation("Anton arrival character={Character} connection={Connection} raid={Raid} port={Port} queued={Queued}",
                session.CharacterId, session.ConnectionId, reservation.Number, session.ListenerPort, returning);
        if (!context.SendsTrailingFrames) return;
        if (context.Channel.Kind == ChannelEntryKind.Raid)
            await context.Frames.NotifyAsync(new NotificationAudience.TheseSessions([session]),
                new AntonRaidTownArrived(session, returning ? offer?.Number : null), cancellationToken).ConfigureAwait(false);
        // Ordinary arrivals still publish the session event. Its projection emits
        // a channel offer only for a reservation that needs a channel change.
        if (returning) return;
        await context.Frames.NotifyAsync(new NotificationAudience.TheseSessions([session]),
            new AntonRaidSessionArrived(session), cancellationToken).ConfigureAwait(false);
    }
}
