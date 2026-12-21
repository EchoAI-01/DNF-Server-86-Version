using Dfo.Server.Data.Characters;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Raids;

internal sealed partial class AntonRaidDomainService
{
    public PartyOperationResult RequestSquadInvite(SelectedSessionIdentity inviter, SelectedSessionIdentity invitee,
        PartyInviteDisplayState display)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(RequestSquadInvite));
        if (PlanSquadInvite(inviter, invitee) is not { } plan)
            return PartyOperationResult.Reject(PartyFailureReason.RaidRecruiting);

        var now = clock.GetUtcNow();
        var invites = plan.Raid.SquadInvites;
        foreach (var expired in invites.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
            invites.Remove(expired);
        invites[(inviter, invitee)] = new(plan.Inviter.Squad, plan.Invitee.Squad, plan.Raid.PreparationGeneration, now + AntonRaidRuleService.ApprovalLifetime);
        return PartyOperationResult.Success(new([], Invitation: new(invitee.CharacterId, inviter.WireUserId, display)));
    }

    public AntonRaidRecruitmentResult RespondSquadInvite(SelectedSessionIdentity invitee, SelectedSessionIdentity inviter, bool accepted)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(RespondSquadInvite));
        if (Of(invitee) is not { } raid || !raid.SquadInvites.Remove((inviter, invitee), out var pending)
            || pending.ExpiresAt <= clock.GetUtcNow() || pending.PreparationGeneration != raid.PreparationGeneration)
            return AntonRaidRecruitmentResult.Refused;
        if (!accepted)
            return AntonRaidRecruitmentResult.Declined;
        if (PlanSquadInvite(inviter, invitee) is not { } plan
            || pending.InviterSquad != plan.Inviter.Squad || pending.InviteeSquad != plan.Invitee.Squad)
            return AntonRaidRecruitmentResult.Refused;

        var lineup = raid.Lineup(parties);
        for (var index = 0; index < lineup.Length; index++)
        {
            var member = lineup[index];
            if (member.Squad == 0 && (member.Session == inviter || member.Session == invitee))
            {
                lineup[index] = member with { Squad = plan.Squad };
            }
        }
        CharacterId? preferredLeader = plan.Inviter.Squad == 0 && plan.Invitee.Squad == 0 ? inviter.CharacterId : null;
        var key = raid.Lease.Keys[plan.Squad - 1];
        var joining = plan.Invitee.Squad == 0 ? invitee.CharacterId : inviter.CharacterId;
        var acceptance = new PartyAcceptanceNotification(inviter.CharacterId, invitee.CharacterId,
            inviter.WireUserId, invitee.WireUserId, joining);
        var changes = ReplaceSquads(raid, preferredLeader, lineup).Select(change => change.Snapshot?.Key == key
            ? change with { SettingsChange = null, Acceptance = acceptance }
            : change).ToArray();
        InvalidateSquadInvites(raid, inviter);
        InvalidateSquadInvites(raid, invitee);
        return new(true, raid.Number, [Change(raid) with { Squads = changes }], PartyNotificationPlan.Empty);
    }

    private SquadInvitePlan? PlanSquadInvite(SelectedSessionIdentity inviter, SelectedSessionIdentity invitee)
    {
        if (inviter == invitee || Of(inviter) is not { } raid || Of(invitee) != raid || !raid.Access.CanMoveSquads
            || RecruitmentChannel(inviter) != raid.Channel || RecruitmentChannel(invitee) != raid.Channel
            || dungeonRuns.Find(inviter.CharacterId) is not null || dungeonRuns.Find(invitee.CharacterId) is not null)
            return null;

        var lineup = raid.Lineup(parties);
        var from = lineup.First(member => member.Session == inviter);
        var to = lineup.First(member => member.Session == invitee);
        if (from.Squad != 0 && to.Squad != 0)
            return null;

        var existingSquad = Math.Max(from.Squad, to.Squad);
        var destination = existingSquad != 0 ? existingSquad : (byte)Enumerable.Range(1, raid.Lease.Keys.Length)
            .FirstOrDefault(number => lineup.All(member => member.Squad != number));
        if (destination == 0 || !SquadIdle(raid, destination)
            || !raidRules.HasSquadSpace(lineup.Count(member => member.Squad == destination)))
            return null;
        return new(raid, from, to, destination);
    }

    private sealed record SquadInvitePlan(RaidTeam Raid, AntonRaidMember Inviter, AntonRaidMember Invitee, byte Squad);
    private sealed record PendingSquadInvite(byte InviterSquad, byte InviteeSquad, long PreparationGeneration, DateTimeOffset ExpiresAt);

    public AntonRaidRecruitmentResult LeaveSquad(SelectedSessionIdentity sender)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(LeaveSquad));
        if (Of(sender) is not { } raid || !raid.Access.CanMoveSquads)
            return AntonRaidRecruitmentResult.Refused;
        var index = raid.Members.FindIndex(member => member.Session == sender);
        return CanMoveIdleMember(raid, raid.Members[index], 0) ? MoveMember(raid, index, 0) : AntonRaidRecruitmentResult.Refused;
    }

    // A member returning alone leaves the lease before the run releases their state.
    // The actual squad leader returns the whole run and keeps the party intact.
    public AntonRaidRecruitmentResult LeaveSortieSquad(SelectedSessionIdentity sender, DungeonRunId expectedRun)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(LeaveSortieSquad));
        if (Of(sender) is not { } raid || !sessions.IsInWorld(sender)
            || dungeonRuns.Find(sender.CharacterId) is not { Layout.Mode: DungeonRunMode.AntonRaid mode } run
            || run.RunId != expectedRun || CurrentCombat(mode.Identity) != raid
            || run.PartyKey != raid.Lease.Keys[mode.Identity.Squad - 1]
            || parties.KeyOf(sender.CharacterId) != run.PartyKey
            || parties.FindByKey(run.PartyKey) is not { } party || party.LeaderCharacterId == sender.CharacterId)
            return AntonRaidRecruitmentResult.Refused;
        var index = raid.Members.FindIndex(member => member.Session == sender);
        return raid.CurrentSquad(parties, raid.Members[index]) == mode.Identity.Squad
            ? MoveMember(raid, index, 0) : AntonRaidRecruitmentResult.Refused;
    }

    public AntonRaidRecruitmentResult SetSquadLeader(SelectedSessionIdentity sender, SelectedSessionIdentity target)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(SetSquadLeader));
        if (Of(sender) is not { } raid || Of(target) != raid || raid.Leader.Session != sender
            || !raid.Access.CanMoveSquads || RecruitmentChannel(sender) != raid.Channel
            || raid.Lineup(parties).FirstOrDefault(member => member.Session == target) is not { Squad: > 0 } candidate
            || !SquadIdle(raid, candidate.Squad))
        {
            return AntonRaidRecruitmentResult.Refused;
        }
        var changes = ReplaceSquads(raid, target.CharacterId);
        return new(true, raid.Number, [Change(raid) with { Squads = changes }], PartyNotificationPlan.Empty);
    }

    private bool CanMoveIdleMember(RaidTeam raid, AntonRaidMember member, byte destination) =>
        RecruitmentChannel(member.Session) == raid.Channel && SquadIdle(raid, raid.CurrentSquad(parties, member))
        && SquadIdle(raid, destination);

    private bool SquadIdle(RaidTeam raid, byte squad) => squad == 0 || raid.Lineup(parties)
        .Where(member => member.Squad == squad && member.RejoinUntil is null)
        .All(member => RecruitmentChannel(member.Session) == raid.Channel
            && dungeonRuns?.Find(member.Session.CharacterId) is null);

    private AntonRaidRecruitmentResult MoveMember(RaidTeam raid, int index, byte squad)
    {
        var lineup = raid.Lineup(parties);
        var member = lineup[index];
        if (member.Squad == squad)
            return new(true, raid.Number, [], PartyNotificationPlan.Empty);
        if (squad != 0 && !raidRules.HasSquadSpace(lineup.Count(candidate => candidate.Squad == squad)))
            return AntonRaidRecruitmentResult.Refused;
        lineup[index] = member with { Squad = squad };
        if (raid.Access.CanPlanSquads)
            raid.Members[index] = lineup[index];
        var changes = ReplaceSquads(raid, lineup: lineup);
        InvalidateSquadInvites(raid, member.Session);
        return new(true, raid.Number, [Change(raid) with { Squads = changes }], PartyNotificationPlan.Empty);
    }

    private static void InvalidateSquadInvites(RaidTeam raid, SelectedSessionIdentity session)
    {
        foreach (var invite in raid.SquadInvites.Keys.Where(pair => pair.Inviter == session || pair.Invitee == session).ToArray())
            raid.SquadInvites.Remove(invite);
    }

    // A requested leader only applies to the current replacement. From then on
    // the leased party owns both leadership and slot order.
    private IEnumerable<AntonRaidMember> SquadOrder(RaidTeam raid, byte squad, IEnumerable<AntonRaidMember> members,
        CharacterId? preferredLeader = null)
    {
        var current = squad == 0 ? null : parties.FindByKey(raid.Lease.Keys[squad - 1]);
        var leader = preferredLeader is { } requested && members.Any(m => m.Session.CharacterId == requested)
            ? requested : current?.LeaderCharacterId;
        return members.OrderByDescending(m => m.Session.CharacterId == leader)
            .ThenBy(m => current?.Members.FirstOrDefault(peer => peer.CharacterId == m.Session.CharacterId)?.Slot ?? int.MaxValue);
    }
}
