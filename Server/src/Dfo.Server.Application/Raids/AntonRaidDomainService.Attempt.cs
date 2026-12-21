using System.Collections.Immutable;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.Raids;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Raids;

internal sealed partial class AntonRaidDomainService
{
    // One lease owner identifies both phases of this attempt. Neither a team
    // number nor a returning player's reservation is a settlement identity.
    private sealed record RaidAttempt(PartyLease Lease, AntonRaidStage Stage, DateTimeOffset? Deadline)
    {
        public StartPreparation? Preparation { get; private init; }
        public AntonRaidPhaseRuntime? Combat { get; private init; }
        public byte Phase => Combat?.Phase ?? 0;
        public ImmutableHashSet<CharacterId> PaidTickets { get; private init; } = [];
        public ImmutableDictionary<byte, AntonRaidPhaseOutcome> Outcomes { get; private init; }
            = ImmutableDictionary<byte, AntonRaidPhaseOutcome>.Empty;
        public ImmutableHashSet<DungeonRunId> Runs { get; private init; } = [];

        public static RaidAttempt Prepare(RaidTeam team, PartyLease lease, DateTimeOffset until, bool automatic,
            IReadOnlyList<AntonRaidMember> lineup)
        {
            var preparation = new StartPreparation(team.Stage, automatic ? null : team.Deadline,
                lineup);
            var attempt = team.Attempt ?? new RaidAttempt(lease, AntonRaidStage.Preparing, until);
            return attempt with { Stage = AntonRaidStage.Preparing, Deadline = until, Preparation = preparation };
        }

        public RaidAttempt? Cancel() => Preparation!.Previous == AntonRaidStage.Recruiting ? null
            : this with { Stage = AntonRaidStage.Break, Deadline = Preparation.PreviousDeadline, Preparation = null };

        public RaidAttempt Attack(AntonRaidPhaseRuntime combat, DateTimeOffset until, IEnumerable<CharacterId> paid) =>
            this with
            {
                Stage = AntonRaidStage.Attacking, Combat = combat, Deadline = until,
                Preparation = null, PaidTickets = PaidTickets.Union(paid),
            };

        public RaidAttempt Advance(AntonRaidPhaseRuntime combat, AntonRaidPhaseOutcome? outcome)
        {
            if (Stage != AntonRaidStage.Attacking || combat.Instance != Lease.Owner || combat.Phase != Phase)
                throw new InvalidOperationException("Combat update is not for the active phase.");
            var runs = Runs.Union(combat.Sorties.Values.Select(sortie => sortie.Run)).Union(combat.Ends);
            return this with
            {
                Combat = combat, Runs = runs,
                Stage = outcome is null ? Stage : AntonRaidStage.Settling,
                Outcomes = outcome is null ? Outcomes : Outcomes.Add(Phase, outcome),
                Deadline = combat.Deadlines.Where(timer => timer.Kind == AntonRaidCombatDeadlineKind.Attack)
                    .Select(timer => (DateTimeOffset?)timer.At).SingleOrDefault(),
            };
        }

        public RaidAttempt FinishSettlement(DateTimeOffset breakEnd)
        {
            var next = !Outcomes[Phase].Succeeded ? AntonRaidStage.Failed
                : Phase == 0 ? AntonRaidStage.Break : AntonRaidStage.Completed;
            return this with { Stage = next, Deadline = next == AntonRaidStage.Break ? breakEnd : null };
        }
    }

    // A prospective board can only leave the command after its work unit commits.
    // The team keeps its previous state on rollback, including the old deadline.
    private AttemptCommit EnlistAttempt(RaidTeam team)
    {
        var transaction = transactions.Current ?? throw new InvalidOperationException("Raid transition requires a transaction.");
        return transaction.Enlist((this, team.Id), static () => new AttemptCommit());
    }

    private void StageAttempt(RaidTeam team, RaidAttempt next, Action? onCommit = null)
    {
        var commit = EnlistAttempt(team);
        if (commit.Publish is not null)
            throw new InvalidOperationException("A raid can only publish one transition per work unit.");
        commit.Publish = () =>
        {
            team.Publish(next);
            onCommit?.Invoke();
            deadlines.Wake(DungeonDeadlineKind.AntonRaid);
        };
    }

    private AntonRaidRecruitmentChange StageChange(RaidTeam team, RaidAttempt next, Action? onCommit = null)
    {
        StageAttempt(team, next, onCommit);
        return Project(team, team.Board(parties, next, team.Revision + 1));
    }

    private sealed class AttemptCommit : ITransactionParticipant
    {
        public Action? Publish { get; set; }
        public Action? Rollback { get; set; }
        public bool CommitCanFail => false;
        public ValueTask PrepareAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask RollbackAsync(CancellationToken cancellationToken)
        {
            Rollback?.Invoke();
            return ValueTask.CompletedTask;
        }
        public ValueTask CommitAsync(CancellationToken cancellationToken)
        {
            Publish?.Invoke();
            return ValueTask.CompletedTask;
        }
    }
}
