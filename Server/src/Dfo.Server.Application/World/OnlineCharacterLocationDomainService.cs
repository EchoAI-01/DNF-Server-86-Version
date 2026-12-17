using System.Runtime.InteropServices;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

/// <summary>
/// Where every character being played is: standing in a town area, or away from town with the
/// place it left. The one record of a played character's position.
/// </summary>
/// <remarks>
/// Each record belongs to the session generation that began it. A write naming another session is
/// ignored, so a replaced session cannot move its successor and nothing can re-create a record after
/// its session ended. Only <see cref="Characters.OnlineCharacterRuntimeDomainService"/> writes here;
/// everything else reads areas through <see cref="ITownAreaDomainService"/> and a character's own
/// position through the runtime.
/// <para>
/// The record also keeps the channel the session entered on, so <see cref="AreOnSameChannel"/> answers for a
/// session away from town too: leaving town clears the area, not the channel.
/// </para>
/// <para>
/// Away from town -- choosing or running a dungeon -- a character stands in no area and is in no
/// snapshot, but its record keeps where it left: the return lands it there and the session's
/// teardown stores it.
/// </para>
/// </remarks>
internal sealed class OnlineCharacterLocationDomainService : ITownAreaDomainService, ISameChannelDomainService
{
    private readonly object sync = new();
    private readonly Dictionary<TownAreaKey, TownArea> areas = [];
    private readonly Dictionary<CharacterId, Location> byCharacter = [];
    private long nextVisitId;

    /// <summary>
    /// Starts the record of a session entering the world, standing in its first area. Any earlier
    /// record of the character is replaced.
    /// </summary>
    public TownAreaMembershipChange Begin(
        SelectedSessionIdentity session,
        TownAreaKey area,
        CharacterPositionState position,
        bool sharesTownPresence)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(Begin));
        var member = new TownAreaMember(session, area, position, sharesTownPresence);
        RequireRoomInstance(area);
        lock (sync)
        {
            byCharacter.TryGetValue(session.CharacterId, out var previous);
            var before = previous?.Standing;
            var kind = before is null
                ? TownAreaMembershipChangeKind.Joined
                : previous!.Session != session
                    ? TownAreaMembershipChangeKind.Replaced
                    : before.Area == area
                        ? TownAreaMembershipChangeKind.Joined
                        : TownAreaMembershipChangeKind.Transferred;
            return StandAs(previous, member, kind, crossingOnly: true, area.ChannelId);
        }
    }

    /// <summary>Ends exactly this session's record. False when it does not own one.</summary>
    public bool End(SelectedSessionIdentity session)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(End));
        ArgumentNullException.ThrowIfNull(session);
        lock (sync)
        {
            if (Owned(session) is not { } current)
                return false;
            if (current.Standing is { } standing)
                Unstand(standing);

            byCharacter.Remove(session.CharacterId);
            return true;
        }
    }

    /// <summary>Takes the session's character out of town, keeping where it stood.</summary>
    /// <returns>The departure, or null when the session does not own a record standing in town.</returns>
    public TownAreaMembershipChange? Depart(SelectedSessionIdentity session, TownAreaDepartureReason reason)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(Depart));
        ArgumentNullException.ThrowIfNull(session);
        lock (sync)
        {
            if (Owned(session) is not { Standing: { } standing } current)
                return null;
            var previous = Unstand(standing);
            byCharacter[session.CharacterId] = current.Away();
            return new TownAreaMembershipChange(
                TownAreaMembershipChangeKind.Left, session.CharacterId, previous, null, reason);
        }
    }

    /// <summary>Stands the session's character in an area, from town or from away.</summary>
    /// <returns>The arrival, or null when the session does not own a record.</returns>
    public TownAreaMembershipChange? Arrive(
        SelectedSessionIdentity session,
        TownAreaKey area,
        CharacterPositionState position,
        bool sharesTownPresence)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(Arrive));
        var member = new TownAreaMember(session, area, position, sharesTownPresence);
        RequireRoomInstance(area);
        lock (sync)
        {
            if (Owned(session) is not { } current)
                return null;
            var kind = current.Standing is { } before && before.Area != area
                ? TownAreaMembershipChangeKind.Transferred
                : TownAreaMembershipChangeKind.Joined;
            return StandAs(current, member, kind, crossingOnly: true, current.ChannelId);
        }
    }

    /// <summary>Moves a character standing in town into another area, or re-places it in its own.</summary>
    /// <returns>
    /// The transfer, or null when the session does not own a record standing in town, the
    /// destination is a couple room without its instance, or nothing would change.
    /// </returns>
    public TownAreaMembershipChange? Transfer(
        SelectedSessionIdentity session,
        TownAreaKey destination,
        CharacterPositionState position,
        bool sharesTownPresence)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(Transfer));
        ArgumentNullException.ThrowIfNull(position);
        if (CoupleRoomTown.Is(destination.TownId) && destination.Instance == 0) return null;
        if (position.TownId != destination.TownId || position.AreaId != destination.AreaId)
            throw new ArgumentException("The destination and position do not match.", nameof(position));
        var member = new TownAreaMember(session, destination, position, sharesTownPresence);
        lock (sync)
        {
            if (Owned(session) is not { Standing: { } before } current
                || before == (member with { VisitId = before.VisitId }))
                return null;
            return StandAs(current, member, TownAreaMembershipChangeKind.Transferred, crossingOnly: false, current.ChannelId);
        }
    }

    /// <summary>Moves a character within the area it stands in.</summary>
    /// <returns>
    /// The movement, or null when the session does not own a record standing in that area or the
    /// character is already there.
    /// </returns>
    public TownAreaMovement? Step(SelectedSessionIdentity session, CharacterPositionState position)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(Step));
        ArgumentNullException.ThrowIfNull(position);
        lock (sync)
        {
            if (Owned(session) is not { Standing: { } before } current
                || before.Area.TownId != position.TownId
                || before.Area.AreaId != position.AreaId
                || before.Position == position)
            {
                return null;
            }

            byCharacter[session.CharacterId] = current.MovedTo(position);
            var area = AreaRequired(before.Area);
            area.Moved();
            return new TownAreaMovement(session.CharacterId, position, Snapshot(area));
        }
    }

    /// <summary>
    /// The town step lane's move, off the executor: moves the character within the area it stands in and, still
    /// holding every area, hands <paramref name="send"/> the peers it is shown to.
    /// </summary>
    /// <remarks>
    /// Sending inside the lock is what orders the step against membership: a member leaving after it, and so
    /// everything that member's job sends, comes after the step's submission. A peer whose own arrival is still
    /// in its job (its roster not yet with the sender) is left out, and a mover in that state is refused, so no
    /// client hears of a step before it has the area the step is in. Only short, non-blocking work belongs in
    /// <paramref name="send"/>: it holds the lock the executor reads every position under.
    /// </remarks>
    internal TownLaneStep StepFromLane<TState>(SelectedSessionIdentity session, short x, short y, byte direction,
        TState state, TownLaneSend<TState> send)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(send);
        lock (sync)
        {
            if (Owned(session) is not { Standing: { } before } current)
                return TownLaneStep.NotStanding;
            if (!Settled(current))
                return TownLaneStep.Arriving;
            var area = AreaRequired(before.Area);
            var position = current.Position;
            if (position.X != x || position.Y != y || position.Direction != direction)
            {
                position = position with { X = x, Y = y, Direction = direction };
                byCharacter[session.CharacterId] = current = current.MovedTo(position);
                area.Moved();
            }

            if (!current.SharesTownPresence)
            {
                send(state, current.Standing!, []);
                return TownLaneStep.Moved;
            }

            var audience = Audience(area);
            var peers = laneBuffer is { } buffer && buffer.Length >= audience.Length
                ? buffer
                : laneBuffer = new SelectedSessionIdentity[Math.Max(audience.Length, 64)];
            var count = 0;
            foreach (var id in audience)
            {
                if (id == session.CharacterId) continue;
                var peer = byCharacter[id];
                if (Settled(peer)) peers[count++] = peer.Session;
            }
            try
            {
                send(state, current.Standing!, peers.AsSpan(0, count));
            }
            finally
            {
                // The buffer outlives the call; it must not keep ended sessions alive.
                Array.Clear(peers, 0, count);
            }
            return TownLaneStep.Moved;
        }
    }

    // A record stood by a job counts once that job has handed its outbox to the sender; the job is then forgotten.
    private static bool Settled(Location location)
    {
        if (location.StoodBy is not { } job) return true;
        if (!GameplayJob.HasEnded(job)) return false;
        location.StoodBy = null;
        return true;
    }

    // One per thread: the lane's sends run on receive threads, one step at a time each, and never re-enter.
    [ThreadStatic] private static SelectedSessionIdentity[]? laneBuffer;

    // Members sharing town presence, kept until the membership changes: a step does not change who sees it.
    private CharacterId[] Audience(TownArea area)
    {
        if (area.Audience is { } kept) return kept;
        var ids = new List<CharacterId>(area.Count);
        foreach (var id in area)
            if (byCharacter[id].SharesTownPresence) ids.Add(id);
        return area.Audience = [.. ids];
    }

    /// <summary>Where this session's character is, in town or away, or null when it owns no record.</summary>
    public CharacterPositionState? PositionOf(SelectedSessionIdentity session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (sync)
            return Owned(session)?.Position;
    }

    /// <summary>Where a character being played is, in town or away, or null when it is not being played.</summary>
    public CharacterPositionState? PositionOf(CharacterId characterId)
    {
        lock (sync)
            return byCharacter.TryGetValue(characterId, out var location) ? location.Position : null;
    }

    /// <summary>Where this session's character stands in town, or null when it does not.</summary>
    public TownAreaMember? StandingOf(SelectedSessionIdentity session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (sync)
            return Owned(session)?.Standing;
    }

    public bool AreOnSameChannel(SelectedSessionIdentity first, SelectedSessionIdentity second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        lock (sync)
            return Owned(first) is { } a && Owned(second) is { } b && a.ChannelId == b.ChannelId;
    }

    public TownAreaMember? Find(CharacterId characterId)
    {
        lock (sync)
            return byCharacter.TryGetValue(characterId, out var location) ? location.Standing : null;
    }

    public TownAreaSnapshot? Find(TownAreaKey key)
    {
        lock (sync)
            return areas.TryGetValue(key, out var area) ? Snapshot(area) : null;
    }

    public IReadOnlyList<TownAreaSnapshot> Query(TownAreaFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        lock (sync)
        {
            return [.. areas
                .Where(pair => (!filter.ChannelId.HasValue || pair.Key.ChannelId == filter.ChannelId)
                    && (!filter.TownId.HasValue || pair.Key.TownId == filter.TownId)
                    && (!filter.AreaId.HasValue || pair.Key.AreaId == filter.AreaId))
                .OrderBy(pair => pair.Key.ChannelId)
                .ThenBy(pair => pair.Key.TownId)
                .ThenBy(pair => pair.Key.AreaId)
                .Select(pair => Snapshot(pair.Value))];
        }
    }

    private static void RequireRoomInstance(TownAreaKey area)
    {
        if (CoupleRoomTown.Is(area.TownId) && area.Instance == 0)
            throw new InvalidOperationException("A couple room requires a private instance.");
    }

    private Location? Owned(SelectedSessionIdentity session) =>
        byCharacter.TryGetValue(session.CharacterId, out var location) && location.Session == session
            ? location
            : null;

    /// <summary>
    /// Replaces the character's record with one standing as <paramref name="member"/>. A crossing
    /// names <see cref="TownAreaDepartureReason.AreaTransfer"/>; a re-placement in the same area
    /// does too unless <paramref name="crossingOnly"/>. <paramref name="channelId"/> is the session's
    /// channel: the entered area's on a beginning, the record's own afterwards.
    /// </summary>
    private TownAreaMembershipChange StandAs(
        Location? previous, TownAreaMember member, TownAreaMembershipChangeKind kind, bool crossingOnly,
        int channelId)
    {
        var before = previous?.Standing;
        TownAreaMembershipChange change;
        if (before == (member with { VisitId = before?.VisitId ?? 0 }))
        {
            var unchanged = Snapshot(AreaRequired(member.Area));
            return new(TownAreaMembershipChangeKind.Unchanged, member.CharacterId, unchanged, unchanged);
        }

        var visitId = before is not null && before.Session == member.Session && before.Area == member.Area
            && before.SharesTownPresence == member.SharesTownPresence ? before.VisitId : ++nextVisitId;
        var next = new Location(member.Session, member.Position, member.Area, member.SharesTownPresence, visitId,
            channelId, GameplayJob.RunningJob);

        if (before is not null && before.Area == member.Area)
        {
            var area = AreaRequired(member.Area);
            byCharacter[member.CharacterId] = next;
            area.Replace();
            var current = Snapshot(area);
            change = new(kind, member.CharacterId, current, current,
                crossingOnly ? null : TownAreaDepartureReason.AreaTransfer);
        }
        else
        {
            var left = before is null ? null : Unstand(before);
            byCharacter[member.CharacterId] = next;
            change = new(kind, member.CharacterId, left, StandIn(member),
                before is null ? null : TownAreaDepartureReason.AreaTransfer);
        }

        return change;
    }

    private TownAreaSnapshot StandIn(TownAreaMember member)
    {
        if (!areas.TryGetValue(member.Area, out var area))
        {
            area = new TownArea(member.Area);
            areas.Add(member.Area, area);
        }

        area.Add(member.CharacterId);
        return Snapshot(area);
    }

    /// <summary>Takes the member out of its area and answers the area as it is left.</summary>
    private TownAreaSnapshot Unstand(TownAreaMember member)
    {
        var area = AreaRequired(member.Area);
        area.Remove(member.CharacterId);
        var snapshot = Snapshot(area);
        if (area.Count == 0)
            areas.Remove(member.Area);
        return snapshot;
    }

    private TownArea AreaRequired(TownAreaKey key) =>
        areas.TryGetValue(key, out var area)
            ? area
            : throw new InvalidDataException("The character index points to a missing town area.");

    /// <remarks>
    /// Kept on the area until one of its members moves or the membership changes: arrivals and
    /// the party directory read an area far more often than it changes. Being shared, it hands out
    /// its members read-only.
    /// </remarks>
    private TownAreaSnapshot Snapshot(TownArea area)
    {
        if (area.Kept is { } kept)
            return kept;
        var members = new TownAreaMember[area.Count];
        var at = 0;
        foreach (var id in area)
            members[at++] = byCharacter[id].Standing!;
        Array.Sort(members, static (left, right) => left.CharacterId.Value.CompareTo(right.CharacterId.Value));
        return area.Kept = new(area.Key, area.MembershipRevision, ImmutableCollectionsMarshal.AsImmutableArray(members));
    }

    /// <summary>
    /// One played character's position; it stands in <see cref="Area"/>, or in none while away.
    /// <see cref="ChannelId"/> is the channel the session entered on and outlives <see cref="Area"/>.
    /// </summary>
    private sealed class Location
    {
        public Location(SelectedSessionIdentity session, CharacterPositionState position, TownAreaKey? area,
            bool sharesTownPresence, long visitId, int channelId, object? stoodBy)
        {
            StoodBy = stoodBy;
            Session = session;
            Position = position;
            Area = area;
            SharesTownPresence = sharesTownPresence;
            VisitId = visitId;
            ChannelId = channelId;
            // Every snapshot of the area carries this member, so each record makes it once.
            Standing = area is { } key
                ? new TownAreaMember(session, key, position, sharesTownPresence) { VisitId = visitId }
                : null;
        }

        public SelectedSessionIdentity Session { get; }
        public CharacterPositionState Position { get; }
        public TownAreaKey? Area { get; }
        public bool SharesTownPresence { get; }
        public long VisitId { get; }
        public int ChannelId { get; }
        public TownAreaMember? Standing { get; }

        /// <summary>The job that stood the record in its area, until the lane sees it ended; written under the lock.</summary>
        public object? StoodBy { get; set; }

        public Location MovedTo(CharacterPositionState position) =>
            new(Session, position, Area, SharesTownPresence, VisitId, ChannelId, StoodBy);

        public Location Away() => new(Session, Position, null, SharesTownPresence, VisitId, ChannelId, null);
    }

    /// <summary>Which characters stand in one area; their positions stay on their records.</summary>
    private sealed class TownArea(TownAreaKey key)
    {
        private readonly HashSet<CharacterId> members = [];

        public TownAreaKey Key { get; } = key;
        public long MembershipRevision { get; private set; }
        public int Count => members.Count;
        public HashSet<CharacterId>.Enumerator GetEnumerator() => members.GetEnumerator();

        /// <summary>The snapshot of the area as it stands, until anything in it changes.</summary>
        public TownAreaSnapshot? Kept { get; set; }

        /// <summary>The members sharing town presence, until the membership changes.</summary>
        public CharacterId[]? Audience { get; set; }

        public void Add(CharacterId characterId)
        {
            members.Add(characterId);
            MembershipRevision++;
            Kept = null;
            Audience = null;
        }

        public void Replace()
        {
            MembershipRevision++;
            Kept = null;
            Audience = null;
        }

        /// <summary>A member moved within the area: the membership stands, the snapshot does not.</summary>
        public void Moved() => Kept = null;

        public void Remove(CharacterId characterId)
        {
            if (!members.Remove(characterId))
                throw new InvalidDataException("The character index points to a missing area member.");
            MembershipRevision++;
            Kept = null;
            Audience = null;
        }
    }
}

/// <summary>Sends a lane step: the mover as it now stands, and the peers settled in its area.</summary>
internal delegate void TownLaneSend<in TState>(TState state, TownAreaMember own, ReadOnlySpan<SelectedSessionIdentity> peers);

internal enum TownLaneStep
{
    Moved,
    NotStanding,
    /// <summary>The mover's own arrival is still in the job that made it.</summary>
    Arriving,
}
