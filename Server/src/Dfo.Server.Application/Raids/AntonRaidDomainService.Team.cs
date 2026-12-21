using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Raids;

internal sealed partial class AntonRaidDomainService
{
    // Online membership outlives an attempt. Reservations end with it. A team without an attempt
    // is recruiting and has no leased parties, even if it has a planned lineup.
    private sealed class RaidTeam(uint number, int channel, ReadOnlyMemory<byte> title, AntonRaidMember leader)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public uint Number { get; } = number;
        public int Channel { get; } = channel;
        public ReadOnlyMemory<byte> Title { get; set; } = title;
        public List<AntonRaidMember> Members { get; } = [leader];
        public CharacterId LeaderId { get; set; } = leader.Session.CharacterId;
        public AntonRaidMember Leader => Members.First(member => member.Session.CharacterId == LeaderId);
        public RaidAttempt? Attempt { get; private set; }
        public Guid? AttemptId => Attempt?.Lease.Owner;
        public RaidAttempt Active => Attempt ?? throw new InvalidOperationException("No current raid attempt.");
        public PartyLease Lease => Active.Lease;
        public AntonRaidStage Stage => Attempt?.Stage ?? AntonRaidStage.Recruiting;
        public AntonRaidAccess Access => new(Stage);
        public byte Phase => Attempt?.Phase ?? 0;
        public DateTimeOffset? Deadline => Attempt?.Deadline;
        public StartPreparation? Preparation => Attempt?.Preparation;
        public long PreparationGeneration { get; private set; }
        public AntonRaidPhaseRuntime? Combat => Attempt?.Combat;
        public long Revision { get; private set; }
        public Dictionary<(SelectedSessionIdentity Inviter, SelectedSessionIdentity Invitee), PendingSquadInvite> SquadInvites { get; } = [];

        public void Publish(RaidAttempt? next)
        {
            if (next?.Stage == AntonRaidStage.Preparing && Stage != AntonRaidStage.Preparing)
                PreparationGeneration++;
            if (Stage == AntonRaidStage.Preparing && next?.Stage == AntonRaidStage.Attacking)
                ClearPlan();
            Attempt = next;
            Changed();
        }

        public void Changed() => Revision++;

        public void ClearPlan()
        {
            SquadInvites.Clear();
            for (var i = 0; i < Members.Count; i++)
                Members[i] = Members[i] with { Squad = 0 };
        }

        // The team stores a plan only before the first attack. In combat or
        // intermission every move starts from the actual leased parties.
        public byte CurrentSquad(IPartyService parties, AntonRaidMember member) =>
            SquadOf(parties, member, Attempt);

        private static byte SquadOf(IPartyService parties, AntonRaidMember member, RaidAttempt? state)
        {
            if (member.RejoinUntil.HasValue)
                return 0;
            if (state is null)
                return member.Squad;
            if (state.Preparation is { } frozen)
                return frozen.Roster.First(item => item.Session == member.Session).Squad;
            return checked((byte)(state.Lease.Keys.IndexOf(parties.KeyOf(member.Session.CharacterId)) + 1));
        }

        public AntonRaidMember[] Lineup(IPartyService parties) => Lineup(parties, Attempt);

        private AntonRaidMember[] Lineup(IPartyService parties, RaidAttempt? state) =>
            Members.Select(member =>
            {
                var squad = SquadOf(parties, member, state);
                return squad == member.Squad ? member : member with { Squad = squad };
            }).ToArray();

        public AntonRaidRecruitmentSnapshot Snapshot(IPartyService parties) => Board(parties, Attempt, Revision);

        public AntonRaidRecruitmentSnapshot Board(IPartyService parties, RaidAttempt? state, long revision)
        {
            var members = Lineup(parties, state);
            return new(Number, Title, Array.AsReadOnly(members))
            {
                TeamId = Id,
                AttemptId = state?.Lease.Owner,
                Revision = revision,
                Stage = state?.Stage ?? AntonRaidStage.Recruiting,
                Phase = state?.Phase ?? 0,
                Deadline = state?.Deadline,
                LeaderCharacterId = LeaderId,
                PreparingFromIntermission = state?.Preparation?.Previous == AntonRaidStage.Break,
            };
        }
    }

    private AntonRaidRecruitmentChange Change(RaidTeam raid, bool canceled = false)
    {
        if (!canceled)
            raid.Changed();
        var change = Project(raid, raid.Members.Count == 0 ? null : raid.Snapshot(parties));
        return change with
        {
            PreparationCanceled = canceled,
            Battle = change.Raid is { Stage: AntonRaidStage.Attacking } ? raid.Combat?.Snapshot() : null,
        };
    }

    private AntonRaidRecruitmentChange Project(RaidTeam raid, AntonRaidRecruitmentSnapshot? board) =>
        new(raid.Number, board, raids.Values.Where(item => item.Channel == raid.Channel)
                .OrderBy(item => item.Number).Select(item => item == raid ? board! : item.Snapshot(parties)).ToArray(),
            towns.Query(new(raid.Channel, checked((byte)channelOptions.RaidTownId)))
                .SelectMany(area => area.Members)
                .Select(member => member.Session)
                .Concat(Audience(raid))
                .Where(sessions.IsInWorld)
                .Distinct()
                .ToArray());
}
