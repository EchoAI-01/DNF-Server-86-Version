using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Raids;

internal sealed partial class AntonRaidDomainService
{
    private readonly HashSet<AntonRaidReturn> pendingRejoins = [];

    public AntonRaidRecruitmentChange? Disconnected(SelectedSessionIdentity session)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(Disconnected));
        InvalidateApprovals(session);
        pendingRejoins.RemoveWhere(item => item.Session == session);
        if (Of(session) is not { } raid)
            return null;

        // Renting a lease for first preparation does not start the paid attempt.
        // Combat is published with ticket consumption and survives intermission preparation.
        if (raid.Combat is null)
            return RemoveMember(raid, session);

        var now = clock.GetUtcNow();
        if (raid.Stage == AntonRaidStage.Settling)
            settlements.ObserveMovie(raid.Lease.Owner, raid.Phase, session.CharacterId, AntonRaidMovieEvent.Disconnected, now);
        var index = raid.Members.FindIndex(member => member.Session == session);
        raid.Members[index] = raid.Members[index] with { Squad = 0, DisconnectedAt = now, RejoinUntil = now + raidRules.Current.RejoinTime };
        Track([session]);
        InvalidateSquadInvites(raid, session);
        var canceled = raid.Preparation is not null;
        var changes = canceled ? RestoreFromPreparation(raid) : ReplaceSquads(raid);
        deadlines.Wake(DungeonDeadlineKind.AntonRaid);
        return Change(raid, canceled) with { Squads = changes, PresenceChanged = session };
    }

    public AntonRaidRejoinOffer? RejoinOffer(SelectedSessionIdentity session)
    {
        if (!sessions.IsInWorld(session) || !memberships.TryGetValue(session.CharacterId, out var raid)
            || !raid.Members.Any(member => MatchesReservation(member, session, clock.GetUtcNow())))
        {
            return null;
        }
        return new(raid.Number, checked((ushort)raid.Channel));
    }

    public bool QueueRejoin(SelectedSessionIdentity session)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(QueueRejoin));
        if (RejoinOffer(session) is not { } offer || RecruitmentChannel(session) != offer.Channel)
            return false;
        if (pendingRejoins.Add(new(session, offer.Number)))
            deadlines.Wake(DungeonDeadlineKind.AntonRaid);
        return true;
    }

    public IReadOnlyList<AntonRaidReturn> PendingRejoins() => pendingRejoins.ToArray();

    public AntonRaidRecruitmentResult Rejoin(SelectedSessionIdentity session, uint number)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(Rejoin));
        pendingRejoins.Remove(new(session, number));
        // The client may acknowledge the offer after server-side restoration already ran.
        if (Of(session) is { } current && current.Number == number && sessions.IsInWorld(session))
            return new(true, number, [], PartyNotificationPlan.Empty);
        if (RejoinOffer(session) is not { } offer || offer.Number != number
            || RecruitmentChannel(session) != offer.Channel
            || !raids.TryGetValue(number, out var raid))
        {
            return AntonRaidRecruitmentResult.Refused;
        }
        var index = raid.Members.FindIndex(member => MatchesReservation(member, session, clock.GetUtcNow()));
        if (index < 0)
            return AntonRaidRecruitmentResult.Refused;
        var oldParty = ExitOrdinaryParty(session);
        if (!oldParty.Succeeded)
            return AntonRaidRecruitmentResult.Refused;
        var held = raid.Members[index].Session;
        var returning = raid.Members[index] with { Session = session, DisconnectedAt = null, RejoinUntil = null };
        raid.Members[index] = returning;
        if (raid.Stage == AntonRaidStage.Settling)
            settlements.ObserveMovie(raid.Lease.Owner, raid.Phase, session.CharacterId,
                AntonRaidMovieEvent.Replaying, clock.GetUtcNow());
        Track([held, session]);
        return new(true, number, [Change(raid) with { PresenceChanged = session }], oldParty.Notifications);
    }

    public IReadOnlyList<AntonRaidRejoinExpiry> RejoinExpirations() =>
        raids.Values.SelectMany(raid => raid.Members.Where(member => member.RejoinUntil is not null)
            .Select(member => new AntonRaidRejoinExpiry(raid.Id, raid.Number, member.Session, member.RejoinUntil!.Value)))
            .ToArray();

    public AntonRaidRecruitmentChange? ExpireRejoin(AntonRaidRejoinExpiry expiry)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(ExpireRejoin));
        if (expiry.At > clock.GetUtcNow() || !raids.TryGetValue(expiry.Number, out var raid)
            || raid.Id != expiry.Instance
            || !raid.Members.Any(member => member.Session == expiry.DepartedSession && member.RejoinUntil == expiry.At))
        {
            return null;
        }
        return RemoveMember(raid, expiry.DepartedSession);
    }

    public AntonRaidRecruitmentResult TransferLeadership(SelectedSessionIdentity sender, ushort target)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(TransferLeadership));
        if (Of(sender) is not { } raid || !raid.Access.CanManageTeam || raid.Leader.Session != sender
            || raid.Members.Find(member => member.Session.WireUserId == target && member.RejoinUntil is null) is not { } candidate
            || !sessions.IsInWorld(candidate.Session))
        {
            return AntonRaidRecruitmentResult.Refused;
        }
        InvalidateApprovals(sender);
        raid.LeaderId = candidate.Session.CharacterId;
        return new(true, raid.Number, [Change(raid)], PartyNotificationPlan.Empty);
    }

    public AntonRaidRecruitmentResult ChangeTitle(SelectedSessionIdentity sender, ReadOnlyMemory<byte> title)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(ChangeTitle));
        if (Of(sender) is not { } raid || raid.Leader.Session != sender || !raid.Access.CanManageTeam
            || title.Length > byte.MaxValue)
        {
            return AntonRaidRecruitmentResult.Refused;
        }
        raid.Title = title.ToArray();
        return new(true, raid.Number, [Change(raid)], PartyNotificationPlan.Empty);
    }

    private static bool MatchesReservation(AntonRaidMember member, SelectedSessionIdentity session, DateTimeOffset now) =>
        member.RejoinUntil > now && member.Session.CharacterId == session.CharacterId
        && member.Session.AccountId == session.AccountId && member.Session != session;
}
