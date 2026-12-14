using Dfo.Server.Data.Characters;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

/// <summary>Read-only access to an exact online selection. Display consumers cannot change town membership.</summary>
internal interface ITownDisplayDirectory
{
    TownDisplaySlot? DisplayOf(SelectedSessionIdentity session);
    CharacterPositionState? PositionOf(SelectedSessionIdentity session);
    TownAreaMember? StandingOf(SelectedSessionIdentity session);
}

/// <summary>Disposable public projection only. Never consulted by a gameplay decision.</summary>
internal sealed class TownDisplaySlot
{
    // Bound staleness for out-of-band changes (e.g. administrative changes
    // without a selected participant). Ordinary writes invalidate at commit.
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);
    private readonly Fragment<TownParticipantEntryState> visit = new();

    internal sealed record Profile(ActiveCharacterState Character, CharacterPublicEntryState Public,
        CharacterSkillsEntryState Skills);

    // The three fragments outlive area visits. The composed view below belongs to just one visit.
    internal Fragment<Profile> Appearance { get; } = new();
    internal Fragment<IReadOnlyList<InventoryItemState>> Equipment { get; } = new();
    internal Fragment<IReadOnlyList<CharacterPetRuntimeState>> Pets { get; } = new();

    internal sealed class Fragment<T> where T : class
    {
        private sealed record State(T Value, DateTimeOffset Until, long Generation);
        private State? state;
        private long generation;

        // No allocation or timer on invalidation. A delayed reader cannot republish an older generation.
        internal void Invalidate() => Interlocked.Increment(ref generation);

        internal DateTimeOffset? Deadline => Volatile.Read(ref state) is { } current
            && current.Generation == Volatile.Read(ref generation) ? current.Until : null;

        internal ValueTask<T> ReadAsync(DateTimeOffset now, Func<ValueTask<T>> load,
            Func<T, DateTimeOffset, DateTimeOffset>? limit = null)
        {
            var observed = Volatile.Read(ref state);
            var stamp = Volatile.Read(ref generation);
            return observed is not null && observed.Generation == stamp && now < observed.Until
                ? ValueTask.FromResult(observed.Value) : LoadAsync(now, load, limit, observed, stamp);
        }

        private async ValueTask<T> LoadAsync(DateTimeOffset now, Func<ValueTask<T>> load,
            Func<T, DateTimeOffset, DateTimeOffset>? limit, State? observed, long stamp)
        {
            var value = await load().ConfigureAwait(false);
            var until = limit is null ? now + MaxAge : limit(value, now);
            if (until > now && stamp == Volatile.Read(ref generation))
                Interlocked.CompareExchange(ref state, new(value, until, stamp), observed);
            return value;
        }
    }

    internal void LeaveVisit() => visit.Invalidate();

    public void Invalidate(DisplayChanges changes = DisplayChanges.All)
    {
        if ((changes & DisplayChanges.Profile) != 0) Appearance.Invalidate();
        if ((changes & DisplayChanges.Equipment) != 0) Equipment.Invalidate();
        if ((changes & DisplayChanges.Pets) != 0) Pets.Invalidate();
        LeaveVisit();
    }

    public void InvalidateOnCommit(IDomainTransaction transaction, DisplayChanges changes = DisplayChanges.All)
    {
        transaction.RegisterAfterCommit((this, changes), _ =>
        {
            Invalidate(changes);
            return ValueTask.CompletedTask;
        });
    }

    internal static DateTimeOffset Deadline(CharacterPublicEntryState state, DateTimeOffset now)
    {
        var until = now + MaxAge;
        if (state.HasPrivateStorePermission) Limit(state.PrivateStorePermissionRecheckAt);
        if (state.Extras.NameTagExpireTime > 0) Limit(state.Extras.NameTagExpireTime);
        return until;

        void Limit(long seconds)
        {
            if (seconds <= now.ToUnixTimeSeconds()) until = now;
            else if (seconds <= until.ToUnixTimeSeconds()) until = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
    }

    internal static bool Permanent(IReadOnlyList<InventoryItemState> equipment) =>
        !equipment.Any(item => item.Noti2CreatureMarker is not null
            || !ItemLifetime.Of(item.Core.ItemKind, item.Core.ExpireTime, item.AvatarDetail?.ExpireDate).IsPermanent);

    internal static DateTimeOffset EquipmentDeadline(IReadOnlyList<InventoryItemState> equipment, DateTimeOffset now) =>
        Permanent(equipment) ? now + MaxAge : now;

    public ValueTask<TownParticipantEntryState> ReadAsync(DateTimeOffset now,
        Func<ValueTask<TownParticipantEntryState>> load) => visit.ReadAsync(now, load, VisitDeadline);

    private DateTimeOffset VisitDeadline(TownParticipantEntryState view, DateTimeOffset now)
    {
        var until = Deadline(view.Public, now);
        // An assembly must not give an older fragment another five seconds.
        if (Appearance.Deadline is { } profile && profile < until) until = profile;
        if (Equipment.Deadline is { } gear && gear < until) until = gear;
        if (Pets.Deadline is { } pets && pets < until) until = pets;
        return view.Public.TownDisguise is null && Permanent(view.Equipment) ? until : now;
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
            locations.DisplayOf(actor)?.InvalidateOnCommit(transaction, declaration.DisplayChanges);
        foreach (var participant in declaration.Participants)
            locations.DisplayOf(participant.Session)?.InvalidateOnCommit(transaction, declaration.DisplayChanges);
        if (declaration.FootprintOwners is { } owners)
            foreach (var owner in owners)
                locations.DisplayOf(owner)?.InvalidateOnCommit(transaction, declaration.DisplayChanges);
    }
}
