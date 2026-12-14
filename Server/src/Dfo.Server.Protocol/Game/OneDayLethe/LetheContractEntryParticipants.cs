using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;

namespace Dfo.Server.Protocol.Game.OneDayLethe;

/// <summary>
/// Reconciles the character's Lethe contract skill snapshots before the entry snapshot is read:
/// restores offline-expired skills or captures initial pre-contract PvE builds on first active login.
/// </summary>
internal sealed class LetheContractEntryParticipant(ILetheContractDomainService lethe) : ISessionEntryParticipant
{
    public SessionEntrySlot Slot => SessionEntrySlots.LetheContractReconciliation;

    public ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken) =>
        lethe.ReconcileOnEntryAsync(context.Account, context.Character, cancellationToken);
}

/// <summary>
/// Delivers a persisted post-entry NOTI 0x00B4 popup when offline expiry restored skills or first active entry captured a snapshot.
/// </summary>
internal sealed class LetheContractNoticeEntryParticipant(ILetheContractDomainService lethe) : ISessionEntryParticipant
{
    public SessionEntrySlot Slot => SessionEntrySlots.AfterTownSteps;

    public async ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken)
    {
        if (!context.SendsTrailingFrames)
            return;
        if (await lethe.HasPendingNoticeAsync(context.Session.CharacterId, cancellationToken).ConfigureAwait(false))
            context.Then(new Deliver(lethe));
    }

    private sealed class Deliver(ILetheContractDomainService lethe) : ISessionEntryStep
    {
        public string UnitName => "DeliverLetheContractNotice";

        public async ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken)
        {
            var notice = await lethe.ConsumePendingNoticeAsync(context.Session.CharacterId, cancellationToken)
                .ConfigureAwait(false);
            if (notice is null)
                return;

            await context.Frames.RegisterExplicitAsync(
                new GameExplicitMessageDelivery([OneDayLetheInitNotification.FromDomain(notice)], []),
                cancellationToken).ConfigureAwait(false);
        }
    }
}
