using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Channel;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Activities;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Raids;
using Dfo.Server.Application.Sessions;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.Users;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Raids;

[Trait("Category", "Unit")]
public sealed class AntonRaidRecruitmentTests
{
    [Fact]
    public void Raid_dungeon_ownership_uses_the_configured_phase_maps()
    {
        var fixture = new Fixture(phaseDungeonId: 301);
        Assert.True(fixture.Raids.SupportsDungeon(301));
        Assert.False(fixture.Raids.SupportsDungeon(210));
    }

    [Fact]
    public void Only_the_current_leader_can_approve_a_live_application()
    {
        TestGameplay.Run(() =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var applicant = fixture.Admit(2);
            var observer = fixture.Admit(3);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());

            Assert.True(raid.Succeeded);
            Assert.Equal(raid.Number, fixture.Raids.CheckApplicantTarget(applicant.Session, leader.Session));
            Assert.NotNull(fixture.Raids.Request(applicant, leader));
            Assert.Null(fixture.Raids.Request(applicant, leader));
            Assert.False(fixture.Raids.Respond(observer.Session, applicant.Session, true).Succeeded);
            Assert.True(fixture.Raids.Respond(leader.Session, applicant.Session, false).Succeeded);
            Assert.Single(fixture.Raids.Find(200, raid.Number)!.Members);

            Assert.NotNull(fixture.Raids.Request(applicant, leader));
            Assert.True(fixture.Raids.Respond(leader.Session, applicant.Session, true).Succeeded);
            Assert.False(fixture.Raids.Respond(leader.Session, applicant.Session, true).Succeeded);
            Assert.Equal([leader.Session, applicant.Session],
                fixture.Raids.Find(200, raid.Number)!.Members.Select(member => member.Session));
        });
    }

    [Fact]
    public Task Recruitment_rechecks_the_pvf_maximum_at_approval_and_can_start_at_capacity() =>
        TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture(maximumMembers: 2) { TicketAvailable = true };
            var leader = fixture.Admit(1);
            var accepted = fixture.Admit(2);
            var overflow = fixture.Admit(3);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());

            Assert.NotNull(fixture.Raids.Request(accepted, leader));
            Assert.NotNull(fixture.Raids.Request(overflow, leader));
            Assert.True(fixture.Raids.Respond(leader.Session, accepted.Session, true).Succeeded);
            Assert.False(fixture.Raids.Respond(leader.Session, overflow.Session, true).Succeeded);
            Assert.Null(fixture.Raids.CheckApplicantTarget(overflow.Session, leader.Session));
            Assert.Null(fixture.Raids.Request(overflow, leader));
            Assert.Equal(2, fixture.Raids.Find(200, raid.Number)!.Members.Count);

            await using var start = fixture.Transactions.Begin();
            Assert.True((await fixture.Raids.StartAsync(leader.Session, default)).Started);
            await start.CommitAsync(default);
        });

    [Fact]
    public void Cross_channel_and_expired_applications_do_not_add_members()
    {
        TestGameplay.Run(() =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var applicant = fixture.Admit(2);
            var outsider = fixture.Admit(3, 201);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());

            Assert.Null(fixture.Raids.CheckApplicantTarget(outsider.Session, leader.Session));
            Assert.Null(fixture.Raids.Request(outsider, leader));
            Assert.NotNull(fixture.Raids.Request(applicant, leader));
            fixture.Clock.Now += TimeSpan.FromMinutes(1);
            Assert.False(fixture.Raids.Respond(leader.Session, applicant.Session, true).Succeeded);
            Assert.Single(fixture.Raids.Find(200, raid.Number)!.Members);
        });
    }

    [Fact]
    public void Recruitment_squads_preserve_capacity_and_authority_without_a_regular_party()
    {
        TestGameplay.Run(() =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());
            var members = new List<AntonRaidMember>();
            for (var id = 2; id <= 6; id++)
            {
                var applicant = fixture.Admit(id);
                members.Add(applicant);
                Assert.NotNull(fixture.Raids.Request(applicant, leader));
                Assert.True(fixture.Raids.Respond(leader.Session, applicant.Session, true).Succeeded);
            }

            Assert.False(fixture.Raids.Assign(members[0].Session, members[1].Session.WireUserId, 1).Succeeded);
            foreach (var member in members.Take(4))
                Assert.True(fixture.Raids.Assign(leader.Session, member.Session.WireUserId, 1).Succeeded);
            Assert.False(fixture.Raids.Assign(leader.Session, members[4].Session.WireUserId, 1).Succeeded);
            Assert.True(fixture.Raids.Assign(members[4].Session, members[4].Session.WireUserId, 2).Succeeded);

            var leave = fixture.Raids.Disconnected(leader.Session);
            Assert.Equal(members[0].Session, leave!.Raid!.Leader.Session);
            Assert.Empty(fixture.Raids.RejoinExpirations());
            Assert.False(Recruiting(fixture, leader.Session));
            Assert.Equal(5, fixture.Raids.Find(200, raid.Number)!.Members.Count);
        });
    }

    [Fact]
    public async Task A_replacement_session_must_match_the_reserved_raid_and_lives_past_the_old_expiry()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());
            var peer = fixture.Admit(2);
            Assert.NotNull(fixture.Raids.Request(peer, leader));
            Assert.True(fixture.Raids.Respond(leader.Session, peer.Session, true).Succeeded);
            await fixture.BeginAttackAsync(leader.Session);
            fixture.Raids.Disconnected(leader.Session);
            var expiry = Assert.Single(fixture.Raids.RejoinExpirations());
            fixture.End(leader.Session);
            var wrongChannel = fixture.Admit(1, 201, "alternate");
            Assert.Equal(raid.Number, fixture.Raids.RejoinOffer(wrongChannel.Session)?.Number);
            Assert.False(fixture.Raids.QueueRejoin(wrongChannel.Session));
            Assert.Empty(fixture.Raids.PendingRejoins());
            Assert.False(fixture.Raids.Rejoin(wrongChannel.Session, raid.Number).Succeeded);
            fixture.End(wrongChannel.Session);

            var returning = fixture.Admit(1, suffix: "returning");
            Assert.False(fixture.Raids.Create(returning, "blocked"u8.ToArray()).Succeeded);
            Assert.Single(fixture.Raids.Directory(200));
            Assert.True(fixture.Raids.QueueRejoin(returning.Session));
            Assert.True(fixture.Raids.QueueRejoin(returning.Session));
            Assert.Equal(new AntonRaidReturn(returning.Session, raid.Number), Assert.Single(fixture.Raids.PendingRejoins()));
            Assert.False(fixture.Raids.Rejoin(returning.Session, raid.Number + 1).Succeeded);
            Assert.Single(fixture.Raids.Rejoin(returning.Session, raid.Number).Changes);
            Assert.Empty(fixture.Raids.PendingRejoins());
            var duplicate = fixture.Raids.Rejoin(returning.Session, raid.Number);
            Assert.True(duplicate.Succeeded);
            Assert.Empty(duplicate.Changes);
            fixture.Clock.Now += TimeSpan.FromMinutes(5);
            Assert.Null(fixture.Raids.ExpireRejoin(expiry));
            Assert.Null(fixture.Raids.Disconnected(leader.Session));
            Assert.Equal(returning.Session, fixture.Raids.Find(200, raid.Number)!.Leader.Session);
        });
    }

    [Fact]
    public async Task Stale_arrival_cannot_replace_the_next_session_or_extend_an_expired_place()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var raids = fixture.Raids;
            var raid = raids.Create(leader, "test"u8.ToArray());
            var peer = fixture.Admit(2);
            Assert.NotNull(fixture.Raids.Request(peer, leader));
            Assert.True(fixture.Raids.Respond(leader.Session, peer.Session, true).Succeeded);
            await fixture.BeginAttackAsync(leader.Session);
            raids.Disconnected(leader.Session);
            var expiry = Assert.Single(raids.RejoinExpirations());
            fixture.End(leader.Session);
            var early = fixture.Admit(1, suffix: "early").Session;
            Assert.True(raids.QueueRejoin(early));
            raids.Disconnected(early);
            fixture.End(early);
            Assert.Empty(raids.PendingRejoins());
            var current = fixture.Admit(1, suffix: "current").Session;
            Assert.True(raids.QueueRejoin(current));
            Assert.False(raids.Rejoin(early, raid.Number).Succeeded);
            Assert.Equal(current, Assert.Single(raids.PendingRejoins()).Session);
            fixture.Clock.Now = expiry.At;
            Assert.False(raids.Rejoin(current, raid.Number).Succeeded);
            Assert.Empty(raids.PendingRejoins());
            Assert.NotNull(raids.ExpireRejoin(expiry));
        });
    }

    [Fact]
    public void Raid_chat_follows_current_membership_and_leadership_across_squads()
    {
        TestGameplay.Run(() =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var partner = fixture.Admit(2);
            var outsider = fixture.Admit(3);
            var raids = fixture.Raids;
            var raid = raids.Create(leader, "test"u8.ToArray());
            Assert.NotNull(raids.Request(partner, leader));
            Assert.True(raids.Respond(leader.Session, partner.Session, true).Succeeded);
            Assert.True(raids.Assign(leader.Session, leader.Session.WireUserId, 1).Succeeded);
            Assert.True(raids.Assign(leader.Session, partner.Session.WireUserId, 2).Succeeded);
            Assert.Equal([leader.Session, partner.Session], raids.ChatRecipients(partner.Session, false));
            Assert.Empty(raids.ChatRecipients(outsider.Session, false));
            Assert.Empty(raids.ChatRecipients(partner.Session, true));
            Assert.True(raids.TransferLeadership(leader.Session, partner.Session.WireUserId).Succeeded);
            Assert.Empty(raids.ChatRecipients(leader.Session, true));
            raids.Disconnected(leader.Session);
            Assert.Empty(raids.ChatRecipients(leader.Session, false));
            Assert.Equal([partner.Session], raids.ChatRecipients(partner.Session, true));
            fixture.End(leader.Session);
            var replacement = fixture.Admit(1, suffix: "back");
            Assert.Empty(raids.ChatRecipients(replacement.Session, false));
            Assert.Null(raids.RejoinOffer(replacement.Session));
            Assert.False(raids.QueueRejoin(replacement.Session));
            Assert.False(raids.Rejoin(replacement.Session, raid.Number).Succeeded);
            Assert.NotNull(raids.Request(replacement, partner));
            Assert.True(raids.Respond(partner.Session, replacement.Session, true).Succeeded);
            Assert.Equal([partner.Session, replacement.Session], raids.ChatRecipients(partner.Session, true));
        });
    }

    [Fact]
    public async Task A_member_is_recruiting_until_it_leaves_or_holds_a_place_and_a_returning_session_takes_it_back()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture(expectedPaid: 3);
            var leader = fixture.Admit(1);
            var applicant = fixture.Admit(2);
            var other = fixture.Admit(3);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());
            Assert.True(Recruiting(fixture, leader.Session));

            foreach (var member in new[] { applicant, other })
            {
                Assert.False(Recruiting(fixture, member.Session));
                Assert.NotNull(fixture.Raids.Request(member, leader));
                Assert.True(fixture.Raids.Respond(leader.Session, member.Session, true).Succeeded);
                Assert.True(Recruiting(fixture, member.Session));
            }

            await fixture.BeginAttackAsync(leader.Session);
            // A held place is not recruiting; the session that comes back for it is, and the one that held it is not.
            fixture.Raids.Disconnected(applicant.Session);
            Assert.False(Recruiting(fixture, applicant.Session));
            fixture.End(applicant.Session);
            var returning = fixture.Admit(2, suffix: "returning");
            Assert.False(Recruiting(fixture, returning.Session));
            Assert.True(fixture.Raids.Rejoin(returning.Session, raid.Number).Succeeded);
            Assert.True(Recruiting(fixture, returning.Session));
            Assert.False(Recruiting(fixture, applicant.Session));

            Assert.True(fixture.Raids.Leave(returning.Session, returning.Session.WireUserId).Succeeded);
            Assert.False(Recruiting(fixture, returning.Session));
            Assert.True(Recruiting(fixture, leader.Session));

            // The leader's place lapsing passes the lead on; the member it passes to stays recruiting.
            fixture.Raids.Disconnected(leader.Session);
            Assert.False(Recruiting(fixture, leader.Session));
            fixture.Clock.Now += TimeSpan.FromMinutes(5);
            Assert.NotNull(fixture.Raids.ExpireRejoin(Assert.Single(fixture.Raids.RejoinExpirations())));
            Assert.False(Recruiting(fixture, leader.Session));
            Assert.True(Recruiting(fixture, other.Session));
        });
    }

    [Fact]
    public async Task A_leader_leaving_with_only_held_places_behind_ends_every_membership()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var applicant = fixture.Admit(2);
            fixture.Raids.Create(leader, "test"u8.ToArray());
            Assert.NotNull(fixture.Raids.Request(applicant, leader));
            Assert.True(fixture.Raids.Respond(leader.Session, applicant.Session, true).Succeeded);
            await fixture.BeginAttackAsync(leader.Session);
            fixture.Raids.Disconnected(applicant.Session);

            Assert.True(fixture.Raids.Leave(leader.Session, leader.Session.WireUserId).Succeeded);

            Assert.False(Recruiting(fixture, leader.Session));
            Assert.False(Recruiting(fixture, applicant.Session));
            Assert.Null(fixture.Raids.RejoinOffer(fixture.Admit(2, suffix: "late").Session));
        });
    }

    /// <summary>Whether <paramref name="session"/> is recruiting, once the store is checked to answer as the raid does.</summary>
    private static bool Recruiting(Fixture fixture, SelectedSessionIdentity session)
    {
        var held = fixture.Activities.Read(session, CharacterActivity.RaidRecruitment) == CharacterActivity.RaidRecruitment;
        Assert.Equal(fixture.Raids.IsRecruitingMember(session), held);
        return held;
    }

    [Fact]
    public async Task Squad_preparation_requires_the_frozen_members_and_publishes_attack_once_after_payment_commits()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture();
            var leader = fixture.Admit(1);
            var partner = fixture.Admit(2);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());
            Assert.NotNull(fixture.Raids.Request(partner, leader));
            Assert.True(fixture.Raids.Respond(leader.Session, partner.Session, true).Succeeded);
            Assert.True(fixture.Raids.Assign(leader.Session, leader.Session.WireUserId, 6).Succeeded);
            Assert.True(fixture.Raids.Assign(partner.Session, partner.Session.WireUserId, 6).Succeeded);
            Assert.Equal(PartyKeyKind.Virtual, fixture.Parties.KeyOf(leader.Session.CharacterId).Kind);
            await using (var refused = fixture.Transactions.Begin())
            {
                Assert.False((await fixture.Raids.StartAsync(partner.Session, default)).Started);
                Assert.False((await fixture.Raids.StartAsync(leader.Session, default)).Started);
            }

            fixture.TicketAvailable = true;
            await using (var start = fixture.Transactions.Begin())
            {
                Assert.True((await fixture.Raids.StartAsync(leader.Session, default)).Started);
                Assert.Equal(AntonRaidStage.Recruiting, fixture.Raids.Find(200, raid.Number)!.Stage);
                await start.CommitAsync(default);
            }
            var canceledDeadline = Assert.Single(fixture.Raids.PreparationDeadlines());
            Assert.False(fixture.Raids.Assign(partner.Session, partner.Session.WireUserId, 7).Succeeded);
            Assert.False(fixture.Raids.PrepareSquad(partner.Session, AntonRaidSquadSignal.Settings).Succeeded);
            Assert.False(fixture.Raids.PrepareSquad(partner.Session, AntonRaidSquadSignal.Invite, leader.Session).Succeeded);
            Assert.False(fixture.Raids.PrepareSquad(leader.Session, AntonRaidSquadSignal.Accept, partner.Session).Succeeded);
            Assert.True(fixture.Raids.PrepareSquad(partner.Session, AntonRaidSquadSignal.Accept, leader.Session).Succeeded);
            var key = fixture.Parties.KeyOf(leader.Session.CharacterId);
            Assert.Equal(key, fixture.Parties.KeyOf(partner.Session.CharacterId));
            Assert.Equal(leader.Session.CharacterId, fixture.Parties.FindByKey(key)!.LeaderCharacterId);

            Assert.Equal(AntonRaidStage.Recruiting, fixture.Raids.CancelPreparationFor(partner.Session).Change!.Raid!.Stage);
            Assert.Equal(PartyKeyKind.Virtual, fixture.Parties.KeyOf(partner.Session.CharacterId).Kind);
            Assert.Null((await fixture.Raids.FinishPreparationAsync(canceledDeadline, default)).AttackDeadline);
            await using (var restarted = fixture.Transactions.Begin())
            {
                Assert.True((await fixture.Raids.StartAsync(leader.Session, default)).Started);
                await restarted.CommitAsync(default);
            }
            var deadline = Assert.Single(fixture.Raids.PreparationDeadlines());
            Assert.NotEqual(canceledDeadline.Generation, deadline.Generation);
            Assert.True(fixture.Raids.PrepareSquad(leader.Session, AntonRaidSquadSignal.Settings).Succeeded);
            Assert.Null(fixture.Parties.FindByKey(key));
            Assert.NotEqual(canceledDeadline.Instance, deadline.Instance);
            key = fixture.Parties.KeyOf(leader.Session.CharacterId);
            Assert.Equal(PartyKeyKind.Real, key.Kind);
            fixture.Clock.Now = deadline.At;
            await using (var failed = fixture.Transactions.Begin())
            {
                Assert.NotNull((await fixture.Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
            }
            Assert.Equal(AntonRaidStage.Preparing, fixture.Raids.Find(200, raid.Number)!.Stage);
            await using (var paid = fixture.Transactions.Begin())
            {
                Assert.NotNull((await fixture.Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
                await paid.CommitAsync(default);
            }
            Assert.Equal(AntonRaidStage.Attacking, fixture.Raids.Find(200, raid.Number)!.Stage);
            Assert.Null((await fixture.Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
            Assert.True(fixture.Raids.PrepareSquad(leader.Session, AntonRaidSquadSignal.Settings).Succeeded);
            Assert.True(fixture.Raids.LeaveSquad(partner.Session).Succeeded);
            Assert.Equal(PartyKeyKind.Virtual, fixture.Parties.KeyOf(partner.Session.CharacterId).Kind);
            Assert.True(fixture.Raids.RequestSquadInvite(leader.Session, partner.Session, new(10, 156, 100, 0)).Succeeded);
            Assert.Equal(PartyKeyKind.Virtual, fixture.Parties.KeyOf(partner.Session.CharacterId).Kind);
            Assert.True(fixture.Raids.RespondSquadInvite(partner.Session, leader.Session, accepted: true).Succeeded);
            Assert.Equal(key, fixture.Parties.KeyOf(partner.Session.CharacterId));
            Assert.Equal(2, fixture.MaterialAttempts);
        });
    }

    [Fact]
    public async Task Disconnect_releases_the_squad_immediately_but_rejoining_retains_raid_leadership_only()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture { TicketAvailable = true };
            var leader = f.Admit(1);
            var peer = f.Admit(2);
            var raid = f.Raids.Create(leader, "test"u8.ToArray());
            Assert.NotNull(f.Raids.Request(peer, leader));
            Assert.True(f.Raids.Respond(leader.Session, peer.Session, true).Succeeded);
            foreach (var member in new[] { leader, peer })
                Assert.True(f.Raids.Assign(leader.Session, member.Session.WireUserId, 1).Succeeded);
            await using (var tx = f.Transactions.Begin())
            {
                Assert.True((await f.Raids.StartAsync(leader.Session, default)).Started);
                await tx.CommitAsync(default);
            }
            Assert.True(f.Raids.PrepareSquad(leader.Session, AntonRaidSquadSignal.Settings).Succeeded);
            var deadline = Assert.Single(f.Raids.PreparationDeadlines());
            f.Clock.Now = deadline.At;
            await using (var tx = f.Transactions.Begin())
            {
                Assert.NotNull((await f.Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
                await tx.CommitAsync(default);
            }
            var key = f.Parties.KeyOf(peer.Session.CharacterId);
            var change = f.Raids.Disconnected(leader.Session)!;
            Assert.Equal(leader.Session, change.PresenceChanged);
            var remaining = f.Raids.CombatSnapshot(peer.Session)!;
            Assert.DoesNotContain(remaining.Lineup, member => member.Character == leader.Session.CharacterId);
            Assert.Equal(0, change.Raid!.Leader.Squad);
            Assert.Equal(0, Assert.Single(change.Directory).Leader.Squad);
            Assert.Equal(peer.Session.WireUserId, Assert.Single(change.Squads).Snapshot!.LeaderWireUserId);
            var expiry = Assert.Single(f.Raids.RejoinExpirations());
            f.End(leader.Session);
            var back = f.Admit(1, suffix: "back").Session;
            var resumed = Assert.Single(f.Raids.Rejoin(back, raid.Number).Changes);
            Assert.Equal(back, resumed.PresenceChanged);
            Assert.True(f.Raids.IsInCombatPhase(back, remaining.Instance, remaining.Phase));
            Assert.False(f.Raids.IsInCombatPhase(leader.Session, remaining.Instance, remaining.Phase));
            Assert.False(f.Raids.IsInCombatPhase(back, remaining.Instance, 1));
            Assert.False(f.Raids.IsInCombatPhase(back, Guid.NewGuid(), remaining.Phase));
            Assert.Contains(f.Raids.CombatSnapshot(peer.Session)!.Lineup,
                member => member.Character == back.CharacterId && member.Squad == 0);
            Assert.Empty(resumed.Squads);
            Assert.Equal(back, resumed.Raid!.Leader.Session);
            Assert.Equal(0, resumed.Raid.Leader.Squad);
            Assert.Equal(PartyKeyKind.Virtual, f.Parties.KeyOf(back.CharacterId).Kind);
            Assert.Equal(peer.Session.CharacterId, f.Parties.FindByKey(key)!.LeaderCharacterId);
            Assert.Null(f.Raids.Selection(back, 0));
            Assert.True(f.Raids.Assign(back, back.WireUserId, 1).Succeeded);
            Assert.Equal(peer.Session.CharacterId, f.Parties.FindByKey(key)!.LeaderCharacterId);
            f.Clock.Now = expiry.At;
            Assert.Null(f.Raids.ExpireRejoin(expiry));
            Assert.Equal(1, f.Raids.Find(200, raid.Number)!.Leader.Squad);
        });
    }

    [Fact]
    public async Task Raid_members_can_form_another_squad_after_leaving_the_original_one()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture(expectedPaid: 4) { TicketAvailable = true };
            var leader = fixture.Admit(1).Session;
            var other = fixture.Admit(2);
            var inviter = fixture.Admit(3);
            var invitee = fixture.Admit(4);
            var outsider = fixture.Admit(5);
            var raid = fixture.Raids.Create(new(leader, "leader"u8.ToArray(), 0, 0, 0), "test"u8.ToArray());

            foreach (var applicant in new[] { other, inviter, invitee })
            {
                Assert.NotNull(fixture.Raids.Request(applicant, raid.Changes.Single().Raid!.Leader));
                Assert.True(fixture.Raids.Respond(leader, applicant.Session, true).Succeeded);
            }
            foreach (var member in fixture.Raids.Find(200, raid.Number)!.Members)
                Assert.True(fixture.Raids.Assign(leader, member.Session.WireUserId, 6).Succeeded);
            await using (var start = fixture.Transactions.Begin())
            {
                Assert.True((await fixture.Raids.StartAsync(leader, default)).Started);
                await start.CommitAsync(default);
            }
            Assert.True(fixture.Raids.PrepareSquad(leader, AntonRaidSquadSignal.Settings).Succeeded);
            var deadline = Assert.Single(fixture.Raids.PreparationDeadlines());
            fixture.Clock.Now = deadline.At;
            await using (var finish = fixture.Transactions.Begin())
            {
                Assert.NotNull((await fixture.Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
                await finish.CommitAsync(default);
            }
            var originalParty = fixture.Parties.KeyOf(leader.CharacterId);
            Assert.Equal(originalParty, fixture.Parties.KeyOf(inviter.Session.CharacterId));

            foreach (var member in new[] { other, inviter, invitee })
                Assert.True(fixture.Raids.LeaveSquad(member.Session).Succeeded);

            var display = new PartyInviteDisplayState(10, 156, 100, 0);
            Assert.False(fixture.Raids.RequestSquadInvite(inviter.Session, outsider.Session, display).Succeeded);
            Assert.False(fixture.Raids.RespondSquadInvite(invitee.Session, inviter.Session, accepted: true).Succeeded);
            Assert.True(fixture.Raids.RequestSquadInvite(inviter.Session, invitee.Session, display).Succeeded);
            Assert.True(fixture.Raids.RespondSquadInvite(invitee.Session, inviter.Session, accepted: false).Succeeded);
            Assert.False(fixture.Raids.RespondSquadInvite(invitee.Session, inviter.Session, accepted: true).Succeeded);

            Assert.True(fixture.Raids.RequestSquadInvite(inviter.Session, invitee.Session, display).Succeeded);
            Assert.Equal(PartyKeyKind.Virtual, fixture.Parties.KeyOf(inviter.Session.CharacterId).Kind);
            var accepted = fixture.Raids.RespondSquadInvite(invitee.Session, inviter.Session, accepted: true);
            Assert.True(accepted.Succeeded);
            var squadChange = Assert.Single(accepted.Changes);
            var squad = Assert.Single(squadChange.Squads);
            Assert.Equal(inviter.Session.WireUserId, squad.Snapshot!.LeaderWireUserId);
            Assert.Equal(invitee.Session.CharacterId, squad.Acceptance!.JoiningCharacterId);
            Assert.Equal(squad.Snapshot.Key, fixture.Parties.KeyOf(invitee.Session.CharacterId));
            Assert.Equal(new byte[] { 6, 0, 1, 1 }, squadChange.Raid!.Members.Select(member => member.Squad));

            Assert.True(fixture.Raids.RequestSquadInvite(other.Session, leader, display).Succeeded);
            Assert.True(fixture.Raids.RespondSquadInvite(leader, other.Session, accepted: true).Succeeded);
            Assert.Equal(originalParty, fixture.Parties.KeyOf(other.Session.CharacterId));

            Assert.True(fixture.Raids.LeaveSquad(leader).Succeeded);
            var remaining = fixture.Parties.FindByKey(originalParty)!;
            Assert.Equal(other.Session.CharacterId, remaining.LeaderCharacterId);
            Assert.True(fixture.Raids.RequestSquadInvite(leader, other.Session, display).Succeeded);
            var rejoined = fixture.Raids.RespondSquadInvite(other.Session, leader, accepted: true);
            Assert.True(rejoined.Succeeded);
            var rejoinedSquad = Assert.Single(Assert.Single(rejoined.Changes).Squads);
            Assert.Equal(other.Session.WireUserId, rejoinedSquad.Snapshot!.LeaderWireUserId);
            Assert.Equal(leader.CharacterId, rejoinedSquad.Acceptance!.JoiningCharacterId);
            Assert.Empty(rejoinedSquad.ClearAudience);
            Assert.Equal(1, fixture.MaterialAttempts);
        });
    }

    [Fact]
    public async Task Phase_settlement_keeps_members_who_can_still_rejoin()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var fixture = new Fixture(expectedPaid: 3) { TicketAvailable = true };
            var leader = fixture.Admit(1);
            var reserved = fixture.Admit(2);
            var expiring = fixture.Admit(3);
            var raid = fixture.Raids.Create(leader, "test"u8.ToArray());
            foreach (var member in new[] { reserved, expiring })
            {
                Assert.NotNull(fixture.Raids.Request(member, leader));
                Assert.True(fixture.Raids.Respond(leader.Session, member.Session, true).Succeeded);
            }
            await using (var start = fixture.Transactions.Begin())
            {
                Assert.True((await fixture.Raids.StartAsync(leader.Session, default)).Started);
                await start.CommitAsync(default);
            }
            var opening = Assert.Single(fixture.Raids.PreparationDeadlines());
            fixture.Clock.Now = opening.At;
            await using (var finish = fixture.Transactions.Begin())
            {
                Assert.NotNull((await fixture.Raids.FinishPreparationAsync(opening, default)).AttackDeadline);
                await finish.CommitAsync(default);
            }
            var deadline = Assert.Single(fixture.Raids.CombatDeadlines());
            fixture.Clock.Now = deadline.At.AddMinutes(-5);
            fixture.Raids.Disconnected(expiring.Session);
            fixture.End(expiring.Session);
            fixture.Clock.Now = deadline.At.AddMinutes(-1);
            fixture.Raids.Disconnected(reserved.Session);
            fixture.End(reserved.Session);

            fixture.Clock.Now = deadline.At;
            await using (var settle = fixture.Transactions.Begin())
            {
                Assert.True(await fixture.Raids.AdvanceCombatAsync(deadline, default));
                await settle.CommitAsync(default);
            }
            var outcome = fixture.Raids.PhaseOutcome(deadline.Instance, deadline.Phase)!;
            Assert.Equal([leader.Session.CharacterId, reserved.Session.CharacterId], outcome.Audience);
            Assert.Empty(outcome.Eligible);
            var returning = fixture.Admit(2, suffix: "returning").Session;
            Assert.True(fixture.Raids.Rejoin(returning, raid.Number).Succeeded);
            Assert.Equal((deadline.Instance, deadline.Phase), fixture.Raids.SettlementOf(returning));
            Assert.False(fixture.Raids.Rejoin(fixture.Admit(3, suffix: "expired").Session, raid.Number).Succeeded);
        });
    }

    [Fact]
    public Task Rolled_back_start_returns_its_lease_and_preserves_the_planned_team() =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture { TicketAvailable = true };
            var leader = f.Admit(1);
            var peer = f.Admit(2);
            var raids = f.Raids;
            var number = raids.Create(leader, "rollback"u8.ToArray()).Number;
            Assert.NotNull(raids.Request(peer, leader));
            Assert.True(raids.Respond(leader.Session, peer.Session, true).Succeeded);
            Assert.True(raids.Assign(leader.Session, leader.Session.WireUserId, 1).Succeeded);
            var initial = raids.Find(200, number)!;
            Assert.Null(initial.AttemptId);
            Guid aborted;
            await using (var tx = f.Transactions.Begin())
            {
                var pending = (await raids.StartAsync(leader.Session, default)).Change!;
                aborted = pending.Raid!.AttemptId!.Value;
                Assert.Same(pending.Raid, Assert.Single(pending.Directory));
                Assert.Equal(initial.Revision + 1, pending.Raid.Revision);
                Assert.False((await raids.StartAsync(leader.Session, default)).Started);
            }

            // An existing lease cannot be rented again with a different size.
            Assert.True(f.Parties.Return(f.Parties.Rent(aborted, 1)));
            var restored = raids.Find(200, number)!;
            Assert.Equal(initial.Revision, restored.Revision);
            Assert.Equal(initial.TeamId, restored.TeamId);
            Assert.Equal(1, restored.Leader.Squad);
            Assert.Null(restored.AttemptId);
            Assert.Empty(raids.PreparationDeadlines());
            Assert.Equal(0, f.MaterialAttempts);
            await using var retry = f.Transactions.Begin();
            var change = (await raids.StartAsync(leader.Session, default)).Change!;
            await retry.CommitAsync(default);
            Assert.NotEqual(aborted, change.Raid!.AttemptId);
            var canceled = raids.Disconnected(peer.Session)!;
            Assert.True(canceled.PreparationCanceled);
            Assert.Equal(AntonRaidStage.Recruiting, canceled.Raid!.Stage);
            Assert.Equal(leader.Session, Assert.Single(canceled.Raid.Members).Session);
            Assert.Empty(raids.RejoinExpirations());
            Assert.Empty(raids.PreparationDeadlines());
            Assert.Equal(0, f.MaterialAttempts);
            Assert.Equal(1, canceled.Raid.Leader.Squad);
            Assert.Equal(change.Raid.Revision + 1, canceled.Raid.Revision);
        });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public Task Final_settlement_reopens_the_same_team_with_a_fresh_attempt(bool firstClear, bool secondClear, bool offlineLeader) =>
        TestGameplay.RunAsync(async () =>
        {
            var f = new Fixture(firstClear: firstClear, secondClear: secondClear) { TicketAvailable = true };
            var leader = f.Admit(1);
            var member = f.Admit(2);
            var raids = f.Raids;
            var number = raids.Create(leader, "again"u8.ToArray()).Number;
            Assert.NotNull(raids.Request(member, leader));
            Assert.True(raids.Respond(leader.Session, member.Session, true).Succeeded);
            var team = raids.Find(200, number)!;
            void Assign()
            {
                foreach (var player in team.Members)
                    Assert.True(raids.Assign(leader.Session, player.Session.WireUserId, 1).Succeeded);
            }

            async Task<AntonRaidDeadline> Open()
            {
                await using (var tx = f.Transactions.Begin())
                {
                    Assert.True((await raids.StartAsync(leader.Session, default)).Started);
                    await tx.CommitAsync(default);
                }
                var due = Assert.Single(raids.PreparationDeadlines());
                Assert.True(raids.PrepareSquad(leader.Session, AntonRaidSquadSignal.Settings).Succeeded);
                f.Clock.Now = due.At;
                await using var payment = f.Transactions.Begin();
                Assert.NotNull((await raids.FinishPreparationAsync(due, default)).AttackDeadline);
                await payment.CommitAsync(default);
                return due;
            }

            async Task<AntonRaidCombatDeadline> Finish(bool success)
            {
                var due = raids.CombatDeadlines().MinBy(timer => timer.At)!;
                f.Clock.Now = due.At;
                await using (var tx = f.Transactions.Begin())
                {
                    Assert.True(await raids.AdvanceCombatAsync(due, default));
                    await tx.CommitAsync(default);
                }
                Assert.Equal(success, raids.PhaseOutcome(due.Instance, due.Phase)!.Succeeded);
                await using var result = f.Transactions.Begin();
                Assert.NotNull(raids.CompletePhaseSettlement(due.Instance, due.Phase));
                await result.CommitAsync(default);
                return due;
            }

            Assign();
            var first = await Open();
            var key = f.Parties.KeyOf(member.Session.CharacterId);
            var oldTimer = await Finish(firstClear);
            if (firstClear)
            {
                var intermission = raids.Find(200, number)!;
                Assert.Equal(AntonRaidStage.Break, intermission.Stage);
                Assert.Empty(raids.CleanTerminalRaids());
                f.TicketAvailable = false;
                await using (var tx = f.Transactions.Begin())
                {
                    Assert.True((await raids.StartAsync(leader.Session, default)).Started);
                    await tx.CommitAsync(default);
                }
                var canceled = raids.CancelPreparationFor(member.Session).Change!;
                Assert.True(canceled.PreparationCanceled);
                Assert.Equal(first.Instance, canceled.Raid!.AttemptId);
                Assert.Equal(intermission.Deadline, canceled.Raid.Deadline);
                Assert.Equal(AntonRaidStage.Break, canceled.Raid.Stage);
                Assert.Equal(key, f.Parties.KeyOf(member.Session.CharacterId));
                Assert.All(canceled.Raid.Members, m => Assert.Equal(1, m.Squad));
                // A lone phase-two settings message cannot evict another live party.
                Assert.True(raids.Assign(leader.Session, member.Session.WireUserId, 2).Succeeded);
                var otherParty = f.Parties.KeyOf(member.Session.CharacterId);
                Assert.NotEqual(key, otherParty);
                var second = await Open();
                Assert.Equal(first.Instance, second.Instance);
                Assert.Equal(otherParty, f.Parties.KeyOf(member.Session.CharacterId));
                Assert.Equal(2, raids.Find(200, number)!.Members.Single(m => m.Session == member.Session).Squad);
                await Finish(secondClear);
            }
            Assert.False(raids.Assign(leader.Session, member.Session.WireUserId, 2).Succeeded);
            if (offlineLeader)
            {
                Assert.NotNull(raids.Disconnected(leader.Session));
                f.End(leader.Session);
                f.Clock.Now += TimeSpan.FromMinutes(1);
            }
            var terminal = raids.Find(200, number)!;
            Assert.True(terminal.Access.Closing);
            Assert.Equal(first.Instance, terminal.AttemptId);
            var change = Assert.Single(raids.CleanTerminalRaids());
            Assert.Equal(number, change.Number);
            Assert.Same(change.Raid, Assert.Single(change.Directory));
            Assert.Equal(team.TeamId, change.Raid!.TeamId);
            Assert.Equal(terminal.Revision + 1, change.Raid.Revision);
            Assert.Null(change.Raid.AttemptId);
            Assert.Null(change.Raid.Deadline);
            Assert.True(change.Raid.Access.CanPlanSquads);
            Assert.True(change.Raid.Access.CanPrepare);
            Assert.NotNull(change.Raid);
            Assert.Equal(AntonRaidStage.Recruiting, change.Raid.Stage);
            Assert.Equal(offlineLeader ? member.Session : leader.Session, change.Raid.Leader.Session);
            Assert.Equal(team.Members.Where(m => !offlineLeader || m.Session != leader.Session).Select(m => m.Session),
                change.Raid.Members.Select(m => m.Session));
            Assert.All(change.Raid.Members, m => Assert.Equal(0, m.Squad));
            Assert.Null(f.Parties.FindByKey(key));
            Assert.Empty(raids.CleanTerminalRaids());
            Assert.Null(raids.PhaseOutcome(first.Instance, 0));
            Assert.Null(raids.CombatSnapshot(leader.Session));
            Assert.Empty(raids.CombatDeadlines());
            if (offlineLeader)
            {
                Assert.Empty(raids.RejoinExpirations());
                var returning = f.Admit(1, suffix: "back");
                Assert.Null(raids.RejoinOffer(returning.Session));
                Assert.False(raids.Rejoin(returning.Session, number).Succeeded);
                leader = member;
                Assert.NotNull(raids.Request(returning, leader));
                Assert.True(raids.Respond(leader.Session, returning.Session, true).Succeeded);
                team = raids.Find(200, number)!;
            }
            Assign();
            f.TicketAvailable = false;
            Assert.False((await raids.StartAsync(leader.Session, default)).Started);
            f.TicketAvailable = true;
            var reopened = await Open();
            Assert.NotEqual(first.Instance, reopened.Instance);
            Assert.NotEqual(key, f.Parties.KeyOf(member.Session.CharacterId));
            Assert.Empty(raids.CombatParticipants(oldTimer));
            Assert.False(await raids.AdvanceCombatAsync(oldTimer, default));
            Assert.Null(raids.CompletePhaseSettlement(first.Instance, 0));
            Assert.Null(raids.CancelPreparation(first).Change);
            Assert.Equal(AntonRaidStage.Attacking, raids.Find(200, number)!.Stage);
        });

    private sealed class Fixture
    {
        private readonly SelectedSessionDomainService sessions;
        private readonly OnlineStateRegistry registry;
        private readonly OnlineCharacterRuntimeDomainService runtime;

        public Fixture(int expectedPaid = 2, int maximumMembers = 20, int? phaseDungeonId = null,
            bool firstClear = false, bool secondClear = false)
        {
            sessions = TestSessions.Directory(out registry);
            var locations = new OnlineCharacterLocationDomainService();
            runtime = new OnlineCharacterRuntimeDomainService(Clock, locations);
            Parties = TestParties.Create();
            var item = new ItemReference(new object(), default, 0, 1, new ItemSnapshot { ItemId = 10096296, Count = 1 });
            var container = TestRequired.Absent<IBusinessItemContainer>((method, _) => method.Name == "GetAllAsync"
                ? ValueTask.FromResult<IReadOnlyList<ItemReference>>(TicketAvailable ? [item] : []) : null);
            var store = TestRequired.Absent<IBusinessInventoryStore>((method, args) =>
                method.Name == "FindContainer" && Equals(args![0], BusinessInventorySpace.Material) ? container : null);
            var inventory = TestRequired.Absent<ICharacterBusinessInventoryDomainService>((method, _) =>
                method.Name == "GetStore" ? store : null);
            var materialRules = TestRequired.Absent<IMaterialConsumptionRuleService>((method, _) =>
                method.Name == "IsConsumable" ? true : null);
            var materials = new TestMaterials(expectedPaid, () => MaterialAttempts++, firstClear);
            Raids = new AntonRaidDomainService(sessions, locations, locations, Parties, ChannelEntryOptions.Legacy, Clock,
                Parties, new AntonRaidRuleService(new TestContent(maximumMembers, phaseDungeonId, firstClear, secondClear), new Dfo.Server.Application.Parties.PartyModeRuleService()),
                materials, inventory, materialRules, TestRequired.Absent<IDungeonDeadlineWake>(), Transactions,
                TestRequired.Absent<IChannelEntryDomainService>(), TestRequired.Absent<IDungeonAdmissionDomainService>(),
                TestRequired.Absent<IDungeonVisitDomainService>(), TestRequired.Absent<IDungeonStructureRuleService>(),
                TestRequired.Absent<IDungeonRunQueryDomainService>(), TestRequired.Absent<IEventService>(), Activities,
                TestRequired.Absent<IAntonRaidRewardSettlementDomainService>());
        }

        public TestClock Clock { get; } = new();
        public DomainTransactionScope Transactions { get; } = TestRequired.TransactionScope();
        public CharacterActivityStore Activities => activities ??= new(Transactions, sessions);
        private CharacterActivityStore? activities;
        public Dfo.Server.Application.Parties.PartyService Parties { get; }
        public AntonRaidDomainService Raids { get; }
        public bool TicketAvailable { get; set; }
        public int MaterialAttempts { get; private set; }

        public AntonRaidMember Admit(int id, int channel = 200, string suffix = "")
        {
            var session = sessions.InWorld(registry, new AccountId(id), new CharacterId(id), $"raid-{id}-{suffix}", 10000 + channel);
            runtime.Begin(session, new TownAreaKey(channel, 19, 2), new CharacterPositionState(19, 2, 10, 20, 0), true, 100);
            return new(session, new byte[] { (byte)id }, 0, 0, 0);
        }

        public async Task BeginAttackAsync(SelectedSessionIdentity leader)
        {
            TicketAvailable = true;
            await using (var start = Transactions.Begin())
            {
                Assert.True((await Raids.StartAsync(leader, default)).Started);
                await start.CommitAsync(default);
            }
            var deadline = Assert.Single(Raids.PreparationDeadlines());
            Clock.Now = deadline.At;
            await using var finish = Transactions.Begin();
            Assert.NotNull((await Raids.FinishPreparationAsync(deadline, default)).AttackDeadline);
            await finish.CommitAsync(default);
        }

        public void End(SelectedSessionIdentity session)
        {
            runtime.EndExact(session);
            sessions.ReleaseExact(session);
        }
    }

    private sealed class TestContent(int maximumMembers, int? phaseDungeonId, bool firstClear, bool secondClear) : IAntonRaidContentSource
    {
        public AntonRaidRules Load() => new(2, maximumMembers, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5),
            10096296, 1, 10099897, 1, [TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(40)])
        {
            Phases =
            [
                new([], Triggers(firstClear)),
                new(phaseDungeonId is { } dungeon
                    ? [new(dungeon, AntonRaidMapStatus.Open, 0, 1, 1, 1, DungeonDifficulty.Normal)] : [], Triggers(secondClear)),
            ],
        };
    }

    private static AntonRaidTrigger[] Triggers(bool clear) => clear
        ? [new([], [new(AntonRaidActionKind.SetTimer, 210, 1, 5)]),
           new([new(AntonRaidConditionKind.TimerEnded, 210, 1)], [new(AntonRaidActionKind.ClearPhase)])]
        : [];

    private sealed class TestMaterials(int expectedPaid, Action consume, bool secondPhase) : IDungeonEntryMaterialsDomainService, IDungeonEntryMaterialPlan
    {
        private int calls;
        public ValueTask<DungeonEntryMaterialPreparation> PrepareAsync(IReadOnlyList<DungeonRunParticipant> participants,
            IReadOnlyList<Dfo.Server.Abstractions.Content.DungeonRequiredItem> requirements, CancellationToken ct)
        {
            Assert.Equal(secondPhase && ++calls == 2 ? 0 : expectedPaid, participants.Count);
            Assert.False(Assert.Single(requirements).AllowSharedMaterial);
            return ValueTask.FromResult(new DungeonEntryMaterialPreparation(this));
        }

        public ValueTask<IReadOnlyList<DungeonEntryInventoryChange>> ConsumeAsync(CancellationToken cancellationToken)
        {
            consume();
            return ValueTask.FromResult<IReadOnlyList<DungeonEntryInventoryChange>>([]);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 19, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
