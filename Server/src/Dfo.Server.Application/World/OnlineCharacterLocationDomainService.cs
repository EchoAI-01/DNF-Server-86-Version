using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.World;

/// <summary>
/// Secondary index over shared town occupants. The party service updates leadership under
/// its own lock, then takes the location lock. Location changes never call back into parties.
/// </summary>
internal interface ITownPartyLeaderIndex
{
    void SetLeader(CharacterId characterId, bool leader);
    CharacterId[] LeadersIn(TownAreaKey area);
}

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
internal sealed class OnlineCharacterLocationDomainService : ITownAreaDomainService, ISameChannelDomainService, ITownDisplayDirectory, ITownPartyLeaderIndex
{
    private readonly object sync = new();
    private readonly Dictionary<TownAreaKey, TownArea> areas = [];
    private readonly Dictionary<CharacterId, Location> byCharacter = [];
    // Leadership survives a dungeon visit. Only the shared, standing subset is in each area.
    private readonly HashSet<CharacterId> partyLeaders = [];
    private long nextVisitId;

    void ITownPartyLeaderIndex.SetLeader(CharacterId characterId, bool leader)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(ITownPartyLeaderIndex.SetLeader));
        lock (sync)
        {
            if (leader) partyLeaders.Add(characterId);
            else partyLeaders.Remove(characterId);
            if (byCharacter.TryGetValue(characterId, out var location)
                && location.Standing is { SharesTownPresence: true } member)
                AreaRequired(member.Area).IndexLeader(characterId, leader);
        }
    }

    CharacterId[] ITownPartyLeaderIndex.LeadersIn(TownAreaKey area)
    {
        lock (sync)
            return areas.TryGetValue(area, out var current) ? current.Leaders() : [];
    }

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
            byCharacter[session.CharacterId] = current with { Standing = null };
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
                return null;
            var area = AreaRequired(before.Area);
            Move(current, position, area);
            return new TownAreaMovement(session.CharacterId, position, area.Snapshot());
        }
    }

    // Moving does not change the audience. Capture only its stable session list, even
    // when the client reports the same coordinates with a different animation.
    public TownStep? StepForBroadcast(SelectedSessionIdentity session, short x, short y, byte direction)
    {
        GameplayWriteAssertion.Writing(nameof(OnlineCharacterLocationDomainService) + "." + nameof(StepForBroadcast));
        lock (sync)
        {
            if (Owned(session) is not { Standing: { } own } current) return null;
            var area = AreaRequired(own.Area);
            if (own.Position.X != x || own.Position.Y != y || own.Position.Direction != direction)
                own = Move(current, own.Position with { X = x, Y = y, Direction = direction }, area);
            return new(own, own.SharesTownPresence ? area.Audience : []);
        }
    }

    private TownAreaMember Move(Location current, CharacterPositionState position, TownArea area)
    {
        var before = current.Standing!;
        var member = new TownAreaMember(current.Session, before.Area, position, before.SharesTownPresence)
            { VisitId = before.VisitId };
        byCharacter[current.Session.CharacterId] = current with { Position = position, Standing = member };
        area.Replace(member, movement: true);
        return member;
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
            return areas.TryGetValue(key, out var area) ? area.Snapshot() : null;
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
                .Select(pair => pair.Value.Snapshot())];
        }
    }

    private static void RequireRoomInstance(TownAreaKey area)
    {
        if (CoupleRoomTown.Is(area.TownId) && area.Instance == 0)
            throw new InvalidOperationException("A couple room requires a private instance.");
    }

    // Only the exact selection owns the read-only fragments, including while away from town.
    public TownDisplaySlot? DisplayOf(SelectedSessionIdentity session)
    {
        lock (sync) return Owned(session)?.Display;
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
            var unchanged = AreaRequired(member.Area).Snapshot();
            return new(TownAreaMembershipChangeKind.Unchanged, member.CharacterId, unchanged, unchanged);
        }

        var visitId = before is not null && before.Session == member.Session && before.Area == member.Area
            && before.SharesTownPresence == member.SharesTownPresence ? before.VisitId : ++nextVisitId;
        var display = previous?.Session == member.Session ? previous.Display : new TownDisplaySlot();
        var next = new Location(member.Session, member.Position, member with { VisitId = visitId }, channelId, display);

        if (before is not null && before.Area == member.Area)
        {
            var area = AreaRequired(member.Area);
            byCharacter[member.CharacterId] = next;
            area.Replace(next.Standing!, movement: false);
            if (partyLeaders.Contains(member.CharacterId))
                area.IndexLeader(member.CharacterId, member.SharesTownPresence);
            var current = area.Snapshot();
            change = new(kind, member.CharacterId, current, current,
                crossingOnly ? null : TownAreaDepartureReason.AreaTransfer);
        }
        else
        {
            var left = before is null ? null : Unstand(before);
            byCharacter[member.CharacterId] = next;
            change = new(kind, member.CharacterId, left, StandIn(next.Standing!),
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

        area.Add(member);
        if (member.SharesTownPresence && partyLeaders.Contains(member.CharacterId))
            area.IndexLeader(member.CharacterId, true);
        return area.Snapshot();
    }

    /// <summary>Takes the member out of its area and answers the area as it is left.</summary>
    private TownAreaSnapshot Unstand(TownAreaMember member)
    {
        var area = AreaRequired(member.Area);
        area.Remove(member.CharacterId);
        var snapshot = area.Snapshot();
        if (area.Count == 0)
            areas.Remove(member.Area);
        return snapshot;
    }

    private TownArea AreaRequired(TownAreaKey key) =>
        areas.TryGetValue(key, out var area)
            ? area
            : throw new InvalidDataException("The character index points to a missing town area.");

    /// <summary>
    /// One played character's position; it stands in <see cref="Area"/>, or in none while away.
    /// <see cref="ChannelId"/> is the channel the session entered on and outlives <see cref="Area"/>.
    /// </summary>
    private sealed record Location(
        SelectedSessionIdentity Session,
        CharacterPositionState Position,
        TownAreaMember? Standing,
        int ChannelId,
        TownDisplaySlot Display);

    // The list is a sorted, growable array of references to immutable positions.
    // Membership changes pay for ordering once. A step replaces just one slot.
    private sealed class TownArea(TownAreaKey key)
    {
        private readonly List<TownAreaMember> members = new(16);
        private TownAreaSnapshot? snapshot;
        private IReadOnlyList<SelectedSessionIdentity>? audience;
        private long revision;
        private HashSet<CharacterId>? leaders;

        public CharacterId[] Leaders() => leaders is null ? [] : [.. leaders];

        public void IndexLeader(CharacterId id, bool leader)
        {
            if (leader) (leaders ??= []).Add(id);
            else leaders?.Remove(id);
        }

        public int Count => members.Count;
        public IReadOnlyList<SelectedSessionIdentity> Audience => audience ??=
            Array.AsReadOnly(members.Where(m => m.SharesTownPresence).Select(m => m.Session).ToArray());
        public TownAreaSnapshot Snapshot() => snapshot ??=
            new(key, revision, Array.AsReadOnly(members.ToArray()));

        private int Index(CharacterId id)
        {
            int first = 0, last = Count - 1;
            while (first <= last)
            {
                int mid = first + (last - first) / 2;
                int comparison = members[mid].CharacterId.Value.CompareTo(id.Value);
                if (comparison == 0) return mid;
                if (comparison < 0) first = mid + 1;
                else last = mid - 1;
            }
            return ~first;
        }

        private void MembershipChanged()
        {
            snapshot = null;
            audience = null;
            revision++;
        }

        public void Add(TownAreaMember member)
        {
            int index = Index(member.CharacterId);
            if (index >= 0) throw new InvalidDataException("Duplicate character in town area.");
            members.Insert(~index, member);
            MembershipChanged();
        }

        public void Replace(TownAreaMember member, bool movement)
        {
            members[Index(member.CharacterId)] = member;
            if (movement) snapshot = null;
            else MembershipChanged();
        }

        public void Remove(CharacterId id)
        {
            leaders?.Remove(id);
            members.RemoveAt(Index(id));
            MembershipChanged();
        }
    }
}
