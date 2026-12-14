using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

/// <summary>Read-only access to a visit. Display consumers cannot change town membership.</summary>
internal interface ITownDisplayDirectory
{
    TownDisplaySlot? DisplayOf(SelectedSessionIdentity session);
    TownAreaMember? StandingOf(SelectedSessionIdentity session);
}

/// <summary>Disposable public projection only. Never consulted by a gameplay decision.</summary>
internal sealed class TownDisplaySlot
{
    // Bound staleness for out-of-band changes (e.g. administrative changes
    // without a selected participant). Ordinary writes invalidate at commit.
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);
    private sealed record Version(TownParticipantEntryState? View, DateTimeOffset Until);
    private Version version = new(null, default);

    public void Invalidate() => Volatile.Write(ref version, new(null, default));

    public void InvalidateOnCommit(IDomainTransaction transaction)
    {
        // The same actor may also be a declared participant or footprint owner.
        transaction.RegisterAfterCommit(this, _ =>
        {
            Invalidate();
            return ValueTask.CompletedTask;
        });
    }

    public async ValueTask<TownParticipantEntryState> ReadAsync(DateTimeOffset now,
        Func<ValueTask<TownParticipantEntryState>> load)
    {
        var observed = Volatile.Read(ref version);
        if (observed.View is { } hit && now < observed.Until) return hit;
        var view = await load().ConfigureAwait(false);
        // Black diamond is configuration. Expiring grants and name tags must be
        // rechecked at their own deadlines. Never freeze a live countdown.
        var until = now + MaxAge;
        if (view.Public.HasPrivateStorePermission)
            Limit(view.Public.PrivateStorePermissionRecheckAt);
        if (view.Public.Extras.NameTagExpireTime > 0)
            Limit(view.Public.Extras.NameTagExpireTime);
        if (until > now && view.Public.TownDisguise is null
            && !view.Equipment.Any(item => item.Noti2CreatureMarker is not null
                || !ItemLifetime.Of(item.Core.ItemKind, item.Core.ExpireTime, item.AvatarDetail?.ExpireDate).IsPermanent))
            Interlocked.CompareExchange(ref version, new(view, until), observed);

        void Limit(long seconds)
        {
            if (seconds <= now.ToUnixTimeSeconds()) until = now;
            else if (seconds <= until.ToUnixTimeSeconds()) until = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        return view;
    }
}

/// <summary>Conservatively expire the public display of each writer, never of movement recipients.</summary>
internal sealed class TownDisplayInvalidation(ITownDisplayDirectory locations,
    ISelectedSessionDomainService sessions) : ICommandWriteObserver
{
    public void Register(IDomainTransaction transaction, CommandRequestContext request,
        CommandWorkUnitDeclaration declaration)
    {
        var dispatch = request switch
        {
            CommandRequestContext.ProtocolNonEffect plain => plain.Dispatch,
            CommandRequestContext.ProtocolEffectSelected effect => effect.Dispatch,
            CommandRequestContext.ProtocolEffectRejected rejected => rejected.Dispatch,
            _ => null,
        };
        if (dispatch is not null && sessions.FindByConnection(dispatch.Connection.ConnectionId) is { } actor)
            locations.DisplayOf(actor)?.InvalidateOnCommit(transaction);
        foreach (var participant in declaration.Participants)
            locations.DisplayOf(participant.Session)?.InvalidateOnCommit(transaction);
        if (declaration.FootprintOwners is { } owners)
            foreach (var owner in owners)
                locations.DisplayOf(owner)?.InvalidateOnCommit(transaction);
    }
}
