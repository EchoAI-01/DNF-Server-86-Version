using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Data.Characters;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Raids;

internal sealed partial class AntonRaidDomainService
{
    public bool IsPreparing(SelectedSessionIdentity session) => Of(session)?.Stage == AntonRaidStage.Preparing;

    public async ValueTask<IReadOnlyList<AntonRaidTicket>> TicketsAsync(SelectedSessionIdentity session, CancellationToken ct)
    {
        if (Of(session) is not { } raid)
            return [];
        var rules = raidRules.Current;
        var tickets = new List<AntonRaidTicket>(raid.Members.Count);
        foreach (var member in raid.Members)
        {
            var paid = raid.Attempt?.PaidTickets.Contains(member.Session.CharacterId) == true;
            if (paid || member.RejoinUntil.HasValue)
            {
                tickets.Add(new(member.RejoinUntil.HasValue ? null : member.Session.CharacterId, 0, paid));
                continue;
            }
            var store = inventory.GetStore(member.Session.CharacterId, BusinessInventoryStoreKind.Item);
            long count = 0;
            foreach (var space in new[] { BusinessInventorySpace.QuickSlot, BusinessInventorySpace.Consumable,
                         BusinessInventorySpace.Material, BusinessInventorySpace.Quest, BusinessInventorySpace.ExpertMaterial })
            {
                if (store.FindContainer(space) is not { } container)
                    continue;
                var items = await container.GetAllAsync(ct).ConfigureAwait(false);
                count += items.Where(item => materialRules.IsConsumable(item, rules.TicketItemId)).Sum(item => (long)item.Count);
            }
            tickets.Add(new(member.Session.CharacterId, count, count >= rules.TicketCount));
        }
        return tickets;
    }

    public ValueTask<AntonRaidStart> StartAsync(SelectedSessionIdentity leader, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(StartAsync));
        return StartAsync(leader, automatic: false, ct);
    }

    private async ValueTask<AntonRaidStart> StartAsync(SelectedSessionIdentity leader, bool automatic, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(StartAsync));
        if (Of(leader) is not { Access.CanPrepare: true } raid || raid.Leader.Session != leader
            || raid.Members.Any(member => member.RejoinUntil.HasValue || RecruitmentChannel(member.Session) != raid.Channel))
        {
            return AntonRaidStart.Refused;
        }
        var rules = raidRules.Current;
        if (!AntonRaidRuleService.CanStartWith(rules, raid.Members.Count))
            return AntonRaidStart.Refused;

        var tickets = await TicketsAsync(leader, ct).ConfigureAwait(false);
        if (tickets.Any(ticket => !ticket.Ready))
            return new(false, Tickets: tickets);

        var commit = EnlistAttempt(raid);
        if (commit.Publish is not null)
            return AntonRaidStart.Refused;
        var deadline = clock.GetUtcNow() + rules.PreparationTime;
        var lease = raid.Attempt?.Lease;
        if (lease is null)
        {
            lease = leases.Rent(Guid.NewGuid(), AntonRaidRuleService.SquadCount);
            commit.Rollback = () => ReturnLease(lease);
        }
        var next = RaidAttempt.Prepare(raid, lease, deadline, automatic, raid.Lineup(parties));
        var change = StageChange(raid, next, () =>
        {
            raid.SquadInvites.Clear();
            foreach (var member in raid.Members)
                InvalidateApprovals(member.Session);
        });
        return new(true, change, deadline, tickets);
    }

    public PartyOperationResult PrepareSquad(SelectedSessionIdentity sender, AntonRaidSquadSignal signal, SelectedSessionIdentity? peer = null)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(PrepareSquad));
        if (signal == AntonRaidSquadSignal.Settings && Of(sender) is { Stage: AntonRaidStage.Attacking or AntonRaidStage.Break } active
            && active.Lease.Keys.Contains(parties.KeyOf(sender.CharacterId)))
        {
            return PartyOperationResult.Success();
        }
        if (Of(sender) is not { Stage: AntonRaidStage.Preparing, Preparation: { } preparation } raid
            || raid.Deadline <= clock.GetUtcNow())
        {
            return PartyOperationResult.Reject(PartyFailureReason.RaidRecruiting);
        }
        var member = preparation.Roster.First(item => item.Session == sender);
        var squad = SquadOrder(raid, member.Squad, preparation.Roster.Where(item => item.Squad == member.Squad)).ToArray();
        var leader = squad[0].Session;
        var validSignal = signal switch
        {
            AntonRaidSquadSignal.Settings => sender == leader && peer is null,
            AntonRaidSquadSignal.Invite => sender == leader && peer != leader && squad.Any(item => item.Session == peer),
            AntonRaidSquadSignal.Accept => sender != leader && peer == leader,
            _ => false,
        };
        if (member.Squad == 0 || !validSignal || squad.Any(item => RecruitmentChannel(item.Session) != raid.Channel))
        {
            return PartyOperationResult.Reject(PartyFailureReason.RaidRecruiting);
        }
        var changes = preparation.Ready.Add(member.Squad) ? ReplaceSquads(raid) : [];
        var change = changes.SingleOrDefault();
        if (signal != AntonRaidSquadSignal.Accept)
            return PartyOperationResult.Success(change);
        change ??= new PartyNotificationPlan([], parties.FindParty(
            new(sender.AccountId, sender.CharacterId, sender.WireUserId, null)));
        return PartyOperationResult.Success(change with
        {
            SettingsChange = null,
            Acceptance = new(leader.CharacterId, sender.CharacterId, leader.WireUserId, sender.WireUserId, sender.CharacterId),
        });
    }

    public IReadOnlyList<AntonRaidDeadline> PreparationDeadlines() => raids.Values
        .Where(raid => raid.Stage == AntonRaidStage.Preparing && raid.Deadline.HasValue)
        .Select(raid => new AntonRaidDeadline(raid.Lease.Owner, raid.Number, raid.PreparationGeneration, raid.Deadline!.Value))
        .ToArray();

    public IReadOnlyList<SelectedSessionIdentity> PreparationParticipants(AntonRaidDeadline deadline) =>
        CurrentPreparation(deadline)?.Preparation?.Roster.Select(member => member.Session).ToArray() ?? [];

    public async ValueTask<AntonRaidPreparationOutcome> FinishPreparationAsync(AntonRaidDeadline deadline, CancellationToken ct)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(FinishPreparationAsync));
        if (CurrentPreparation(deadline) is not { Preparation: { } preparation } raid || deadline.At > clock.GetUtcNow())
            return new();
        if (!raid.Lineup(parties).SequenceEqual(preparation.Roster)
            || preparation.Roster.Any(member => RecruitmentChannel(member.Session) != raid.Channel)
            || preparation.Roster.Where(member => member.Squad != 0).GroupBy(member => member.Squad)
                .Any(squad => !HasFrozenSquad(raid, squad)))
        {
            var ticketStatus = await TicketsAsync(raid.Leader.Session, ct).ConfigureAwait(false);
            return CancelPreparation(deadline) with { Tickets = ticketStatus };
        }

        var rules = raidRules.Current;
        var unpaid = preparation.Roster.Where(member => !raid.Active.PaidTickets.Contains(member.Session.CharacterId))
            .Select((member, slot) => new DungeonRunParticipant(member.Session.AccountId, member.Session.CharacterId,
                checked((byte)slot), member == raid.Leader)).ToArray();
        var payment = await materials.PrepareAsync(unpaid,
            [new DungeonRequiredItem(rules.TicketItemId, rules.TicketCount, true) { AllowSharedMaterial = false }],
            ct).ConfigureAwait(false);
        if (payment.Plan is null)
        {
            var ticketStatus = await TicketsAsync(raid.Leader.Session, ct).ConfigureAwait(false);
            return CancelPreparation(deadline) with { Tickets = ticketStatus };
        }

        var phase = preparation.Previous == AntonRaidStage.Break ? (byte)1 : (byte)0;
        var started = clock.GetUtcNow();
        var attackDeadline = started + rules.PhaseLimits[phase];
        var combat = new AntonRaidPhaseRuntime(raid.Lease.Owner, raid.Number, phase, raid.PreparationGeneration,
            rules, AntonRaidRuleService.ShieldFor(rules, phase), started, attackDeadline, Random.Shared.Next());
        var debits = await payment.Plan.ConsumeAsync(ct).ConfigureAwait(false);
        var next = raid.Active.Attack(combat, attackDeadline, unpaid.Select(member => member.CharacterId));
        return new(StageChange(raid, next) with { Battle = combat.Snapshot() }, attackDeadline, Debits: debits);
    }

    public AntonRaidPreparationOutcome CancelPreparation(AntonRaidDeadline deadline)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(CancelPreparation));
        if (CurrentPreparation(deadline) is not { } raid)
            return new();
        var changes = RestoreFromPreparation(raid);
        return new(Change(raid, canceled: true) with { Squads = changes });
    }

    public AntonRaidPreparationOutcome CancelPreparationFor(SelectedSessionIdentity session)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidDomainService) + "." + nameof(CancelPreparationFor));
        return Of(session) is { Stage: AntonRaidStage.Preparing, Deadline: { } until } raid
            ? CancelPreparation(new(raid.Lease.Owner, raid.Number, raid.PreparationGeneration, until))
            : new();
    }

    private RaidTeam? CurrentPreparation(AntonRaidDeadline deadline) =>
        raids.TryGetValue(deadline.Number, out var raid) && raid.AttemptId == deadline.Instance
        && raid.Stage == AntonRaidStage.Preparing && raid.PreparationGeneration == deadline.Generation
        && raid.Deadline == deadline.At ? raid : null;

    private bool HasFrozenSquad(RaidTeam raid, IGrouping<byte, AntonRaidMember> squad) =>
        parties.FindByKey(raid.Lease.Keys[squad.Key - 1]) is { } party
        && party.LeaderCharacterId == SquadOrder(raid, squad.Key, squad).First().Session.CharacterId
        && party.Members.Length == squad.Count()
        && party.Members.Select(member => member.CharacterId).ToHashSet()
            .SetEquals(squad.Select(member => member.Session.CharacterId));

    private IReadOnlyList<PartyNotificationPlan> RestoreFromPreparation(RaidTeam raid)
    {
        var previous = raid.Active;
        var restored = previous.Cancel();
        // First preparation created these parties. Intermission preparation
        // already had live parties, so keep the survivors in those parties.
        var changes = restored is null
            ? EmptyLease(previous.Lease)
            : ReplaceSquads(raid);
        if (restored is null)
            ReturnLease(previous.Lease);
        raid.Publish(restored);
        return changes;
    }

    private IReadOnlyList<PartyNotificationPlan> EmptyLease(PartyLease lease) =>
        (leases.Replace(lease, []) ?? throw new InvalidOperationException("Cannot release a foreign raid lease.")).Notifications;

    private IReadOnlyList<PartyNotificationPlan> ReplaceSquads(RaidTeam raid, CharacterId? preferredLeader = null,
        IReadOnlyList<AntonRaidMember>? lineup = null)
    {
        if (raid.Attempt is null)
            return [];
        // Intermission parties are already live. A settings message from one
        // leader must not evict other squads while waiting for their messages.
        var forming = raid.Preparation is { Previous: AntonRaidStage.Recruiting } first ? first.Ready : null;
        var squads = (lineup ?? raid.Lineup(parties)).Where(member => member.RejoinUntil is null && member.Squad != 0
                && (forming is null || forming.Contains(member.Squad)))
            .GroupBy(member => member.Squad).Select(squad => new PartyLeaseSquad(squad.Key,
                SquadOrder(raid, squad.Key, squad, preferredLeader).Select(member => new PartyCharacterSnapshot(member.Session.AccountId,
                    member.Session.CharacterId, member.Session.WireUserId, null)).ToArray())).ToArray();
        return (leases.Replace(raid.Lease, squads)
            ?? throw new InvalidOperationException("The raid roster no longer owns its party lease.")).Notifications;
    }

    private sealed record StartPreparation(AntonRaidStage Previous, DateTimeOffset? PreviousDeadline,
        IReadOnlyList<AntonRaidMember> Roster)
    {
        public HashSet<byte> Ready { get; } = [];
    }
}
