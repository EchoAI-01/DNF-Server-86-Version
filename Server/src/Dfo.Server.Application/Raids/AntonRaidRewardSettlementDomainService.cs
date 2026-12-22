using System.Collections.Immutable;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Raids;

internal sealed class AntonRaidRewardSettlementDomainService(
    AntonRaidRewardRuleService rules, IDungeonDeadlineWake deadlines) : IAntonRaidRewardSettlementDomainService
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, Round> active = [];

    public AntonRaidRewardSnapshot? Begin(AntonRaidRewardSettlementSeed seed, DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(Begin));
        Validate(seed);
        lock (gate)
        {
            if (active.TryGetValue(seed.Instance, out var previous)
                && (previous.Seed.Phase >= seed.Phase || previous.Stage != AntonRaidRewardStage.Complete))
                return null;

            var definition = rules.Current;
            var round = new Round(seed with { Eligible = seed.Eligible.ToArray(), Audience = seed.Audience.ToArray(),
                MovieViewers = seed.MovieViewers?.ToArray() },
                definition.Phases[seed.Phase], definition.RetryCertificate, now);
            active[seed.Instance] = round;
            Wake();
            return round.Snapshot();
        }
    }

    public AntonRaidRewardSnapshot? Find(Guid instance, byte phase)
    {
        lock (gate)
            return FindRound(instance, phase)?.Snapshot();
    }

    public AntonRaidMovieResult? FinishMovie(Guid instance, byte phase, CharacterId character, byte flag,
        DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(FinishMovie));
        lock (gate)
        {
            var round = FindRound(instance, phase);
            if (round is null || flag > 1 || !round.Seed.Succeeded
                || (!round.Seed.Audience.Contains(character) && !round.Participants.ContainsKey(character))
                || round.Stage == AntonRaidRewardStage.Complete)
                return null;

            // 00 asks for the native confirmation. A window close and a confirmed skip both use 01.
            var waiting = round.Stage == AntonRaidRewardStage.Result && round.PendingMovies.Contains(character);
            var prompt = waiting && flag == 0 && round.Prompted.Add(character);
            var opened = waiting && flag == 1 && round.PendingMovies.Remove(character) && round.PendingMovies.Count == 0;
            if (opened)
            {
                OpenCards(round, now);
                Wake();
            }
            return new(round.Snapshot(), opened, round.PendingMovies.Count, prompt);
        }
    }

    public void ObserveMovie(Guid instance, byte phase, CharacterId character, AntonRaidMovieEvent signal, DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(ObserveMovie));
        lock (gate)
        {
            if (FindRound(instance, phase) is not { Stage: AntonRaidRewardStage.Result } round
                || !round.Seed.Audience.Contains(character))
                return;

            if (signal == AntonRaidMovieEvent.Replaying)
            {
                round.Prompted.Remove(character);
                round.Windows.Remove(character);
                round.PendingMovies.Add(character);
                var renewed = now + AntonRaidRewardRuleService.MovieWatchdog;
                round.Deadline = renewed < round.LastMovieDeadline ? renewed : round.LastMovieDeadline;
                Wake();
                return;
            }
            if (!round.PendingMovies.Contains(character))
                return;

            switch (signal)
            {
                case AntonRaidMovieEvent.WindowOpened:
                    round.Windows.Add(character);
                    return;
                case AntonRaidMovieEvent.WindowClosed:
                    // Dismissing the confirmation can clear the A21 flag for 0294(01).
                    // Only accept a matched type-1 window after that viewer asked to skip.
                    if (!round.Windows.Remove(character) || !round.Prompted.Contains(character))
                        return;
                    break;
                case AntonRaidMovieEvent.Disconnected:
                    round.Windows.Remove(character);
                    round.Prompted.Remove(character);
                    break;
                default:
                    return;
            }
            round.PendingMovies.Remove(character);
            if (round.PendingMovies.Count == 0)
            {
                // The reward command owns card projection, including when the last viewer left.
                round.Deadline = now;
                Wake();
            }
        }
    }

    public AntonRaidRewardSelection Select(Guid instance, byte phase, CharacterId character, byte type, byte slot,
        DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(Select));
        lock (gate)
        {
            var round = FindRound(instance, phase);
            if (round is null || slot > 3 || type > 2 || !round.Seed.Succeeded
                || round.Stage is AntonRaidRewardStage.Result or AntonRaidRewardStage.Complete
                || !round.Participants.TryGetValue(character, out var participant))
                return new(false);

            if (type == 2)
                return new(true);

            var kind = (AntonRaidRewardKind)type;
            if (participant.Cards.TryGetValue(kind, out var old))
                return new(true, round.Snapshot(), Grant: round.Grant(old));
            if (round.Stage != AntonRaidRewardStage.Cards)
                return new(false);

            var card = round.Reveal(participant, kind, slot);
            if (round.AllSelected)
            {
                round.Stage = AntonRaidRewardStage.SquadDelay;
                round.Deadline = now + AntonRaidRewardRuleService.SquadDelay;
                Wake();
            }
            return new(true, round.Snapshot(), card, round.Grant(card));
        }
    }

    public IReadOnlyList<AntonRaidRewardDeadline> Deadlines()
    {
        lock (gate)
            return active.Values.Where(round => round.Deadline.HasValue)
                .Select(round => new AntonRaidRewardDeadline(round.Seed.Instance, round.Seed.Phase, round.Deadline!.Value))
                .OrderBy(deadline => deadline.At).ToArray();
    }

    public AntonRaidRewardAdvance? Advance(AntonRaidRewardDeadline expected, DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(Advance));
        lock (gate)
        {
            var round = FindRound(expected.Instance, expected.Phase);
            if (round?.Deadline != expected.At || expected.At > now)
                return null;

            switch (round.Stage)
            {
                case AntonRaidRewardStage.Result:
                    var missing = round.PendingMovies.Count;
                    OpenCards(round, now);
                    return new(AntonRaidRewardAdvanceKind.CardsOpened, round.Snapshot(), [], [], missing);

                case AntonRaidRewardStage.Cards:
                    var opened = round.RevealUnselected();
                    round.Stage = AntonRaidRewardStage.SquadDelay;
                    round.Deadline = now + AntonRaidRewardRuleService.SquadDelay;
                    return new(AntonRaidRewardAdvanceKind.CardsAutoSelected, round.Snapshot(),
                        opened, opened.Select(round.Grant).ToArray());

                case AntonRaidRewardStage.SquadDelay:
                    round.Stage = AntonRaidRewardStage.SquadItems;
                    // Fallback if the broadcast fails before recording its completion.
                    round.DisplayUntil = now + AntonRaidRewardRuleService.FinalDisplayDuration;
                    round.Deadline = now + AntonRaidRewardRuleService.DeliveryDelay;
                    return new(AntonRaidRewardAdvanceKind.SquadItemsShown, round.Snapshot(), round.SquadCards, []);

                case AntonRaidRewardStage.SquadItems:
                case AntonRaidRewardStage.Delivering:
                    round.Stage = AntonRaidRewardStage.Delivering;
                    round.Deadline = now + AntonRaidRewardRuleService.DeliveryRetryDelay;
                    return new(AntonRaidRewardAdvanceKind.Deliver, round.Snapshot(), [], round.Grants());

                case AntonRaidRewardStage.Displaying:
                case AntonRaidRewardStage.Finishing:
                    round.Stage = AntonRaidRewardStage.Finishing;
                    round.Deadline = now + AntonRaidRewardRuleService.DeliveryRetryDelay;
                    return new(AntonRaidRewardAdvanceKind.Finish, round.Snapshot(), [], []);

                default:
                    return null;
            }
        }
    }

    public void RecordSquadReveal(Guid instance, byte phase, DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(RecordSquadReveal));
        lock (gate)
        {
            if (FindRound(instance, phase) is { Stage: AntonRaidRewardStage.SquadItems } round)
                round.DisplayUntil = now + AntonRaidRewardRuleService.FinalDisplayDuration;
        }
    }

    public void MarkDelivered(Guid instance, byte phase, DateTimeOffset now)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(MarkDelivered));
        lock (gate)
        {
            if (FindRound(instance, phase) is not { Stage: AntonRaidRewardStage.Delivering } round)
                return;
            round.Stage = AntonRaidRewardStage.Displaying;
            round.Deadline = round.DisplayUntil is { } until && until > now ? until : now;
            Wake();
        }
    }

    public bool Complete(Guid instance, byte phase)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(Complete));
        lock (gate)
        {
            var round = FindRound(instance, phase);
            if (round?.Stage != AntonRaidRewardStage.Finishing)
                return false;
            round.Stage = AntonRaidRewardStage.Complete;
            round.Deadline = null;
            return true;
        }
    }

    public void Forget(Guid instance)
    {
        GameplayWriteAssertion.Writing(nameof(AntonRaidRewardSettlementDomainService) + "." + nameof(Forget));
        lock (gate)
            active.Remove(instance);
    }

    private Round? FindRound(Guid instance, byte phase) =>
        active.TryGetValue(instance, out var round) && round.Seed.Phase == phase ? round : null;

    private void Wake() => deadlines.Wake(DungeonDeadlineKind.AntonRaidRewards);

    private static void OpenCards(Round round, DateTimeOffset now)
    {
        round.PendingMovies.Clear();
        round.Stage = AntonRaidRewardStage.Cards;
        round.Deadline = now + AntonRaidRewardRuleService.SelectionLimit;
    }

    private static void Validate(AntonRaidRewardSettlementSeed seed)
    {
        if (seed.Instance == Guid.Empty || seed.Phase > 1 || seed.DeathCount < 0 || seed.EndedAt < seed.StartedAt
            || seed.Eligible.Count > 20 || seed.Audience.Count > 20
            || seed.Eligible.DistinctBy(member => member.Character).Count() != seed.Eligible.Count
            || seed.Eligible.Any(member => member.Role > 2 || member.Squad > 10)
            || seed.Eligible.Where(member => member.Squad != 0).GroupBy(member => member.Squad).Any(squad => squad.Count() > 4))
            throw new ArgumentException("Invalid Anton raid reward settlement.", nameof(seed));
    }

    private sealed class Round
    {
        private static readonly ImmutableArray<AntonRaidRewardKind> SelectableKinds = [AntonRaidRewardKind.PartyCard, AntonRaidRewardKind.Gold];
        private readonly AntonRaidRewardItem retry;
        internal AntonRaidRewardSettlementSeed Seed { get; }
        internal Dictionary<CharacterId, Participant> Participants { get; } = [];
        internal byte Rank { get; }
        internal AntonRaidRewardStage Stage { get; set; }
        internal DateTimeOffset LastMovieDeadline { get; }
        internal HashSet<CharacterId> PendingMovies { get; }
        internal DateTimeOffset? Deadline { get; set; }
        internal DateTimeOffset? DisplayUntil { get; set; }
        internal HashSet<CharacterId> Prompted { get; } = [];
        internal HashSet<CharacterId> Windows { get; } = [];
        internal IReadOnlyList<AntonRaidRewardCard> SquadCards { get; }
        internal bool AllSelected => Participants.Values.All(member => member.Cards.Count == SelectableKinds.Length);

        internal Round(AntonRaidRewardSettlementSeed seed, AntonRaidPhaseRewardDefinition phase,
            AntonRaidRewardItem retry, DateTimeOffset now)
        {
            Seed = seed;
            this.retry = retry;
            Rank = AntonRaidRewardRuleService.Rank(phase, seed.DeathCount);
            var guard = AntonRaidRewardRuleService.MovieWatchdog;
            LastMovieDeadline = now + guard + guard;
            PendingMovies = (seed.MovieViewers ?? seed.Audience).ToHashSet();

            var groups = new Dictionary<byte, Squad>();
            foreach (var recipient in seed.Eligible.OrderBy(member => member.Character.Value))
            {
                Squad? squad = null;
                if (seed.Succeeded)
                {
                    if (recipient.Squad == 0)
                        squad = new(phase, Rank);
                    else if (!groups.TryGetValue(recipient.Squad, out squad))
                    {
                        squad = new(phase, Rank);
                        groups.Add(recipient.Squad, squad);
                    }
                }
                Participants.Add(recipient.Character, new(recipient, squad));
            }

            if (seed.Succeeded && Participants.Count > 0)
            {
                Stage = AntonRaidRewardStage.Result;
                Deadline = PendingMovies.Count == 0 ? now : now + guard;
                SquadCards = Participants.Values.Select(participant =>
                {
                    var (item, flags) = AntonRaidRewardRuleService.Draw(phase, AntonRaidRewardKind.SquadItem, Rank, Random.Shared.Next());
                    return new AntonRaidRewardCard(participant.Recipient.Character,
                        AntonRaidRewardKind.SquadItem, 1, flags, item);
                }).ToArray();
            }
            else
            {
                Stage = AntonRaidRewardStage.Delivering;
                Deadline = now;
                SquadCards = [];
            }
        }

        internal AntonRaidRewardSnapshot Snapshot() => new(Seed, Rank, Stage,
            Participants.Values.SelectMany(member => member.Cards.Values).ToArray())
        {
            FinalCards = DisplayUntil.HasValue ? SquadCards : [],
        };

        internal AntonRaidRewardCard Reveal(Participant participant, AntonRaidRewardKind kind, byte requestedSlot)
        {
            var squad = participant.Squad!;
            if (participant.Slot is null)
            {
                var slot = squad.Occupied[requestedSlot] ? Array.IndexOf(squad.Occupied, false) : requestedSlot;
                if (slot < 0)
                    throw new InvalidOperationException("Anton raid squad has no free card.");
                squad.Occupied[slot] = true;
                participant.Slot = (byte)slot;
            }
            var chosen = participant.Slot.Value;
            var (item, flags) = squad.Cards[kind][chosen];
            var card = new AntonRaidRewardCard(participant.Recipient.Character, kind, chosen, flags, item);
            participant.Cards.Add(kind, card);
            return card;
        }

        internal AntonRaidRewardCard[] RevealUnselected()
        {
            var revealed = new List<AntonRaidRewardCard>();
            foreach (var participant in Participants.Values)
            foreach (var kind in SelectableKinds)
                if (!participant.Cards.ContainsKey(kind))
                    revealed.Add(Reveal(participant, kind, 0));
            return revealed.ToArray();
        }

        internal AntonRaidRewardGrant Grant(AntonRaidRewardCard card) =>
            Grant(Participants[card.Character].Recipient, card.Kind, card.Item);

        internal IReadOnlyList<AntonRaidRewardGrant> Grants() => Seed.Succeeded
            ? Participants.Values.SelectMany(member => member.Cards.Values).Select(Grant)
                .Concat(SquadCards.Select(Grant))
                .Concat(Participants.Values.Select(member => Grant(member.Recipient, AntonRaidRewardKind.Quest, null))).ToArray()
            : Participants.Values.Select(member => Grant(member.Recipient, AntonRaidRewardKind.RetryCertificate, retry)).ToArray();

        private AntonRaidRewardGrant Grant(AntonRaidRewardParticipant recipient, AntonRaidRewardKind kind, AntonRaidRewardItem? item) =>
            new(Seed.Instance, Seed.Phase, recipient, kind, item, Seed.EndedAt);
    }

    private sealed class Participant(AntonRaidRewardParticipant recipient, Squad? squad)
    {
        internal AntonRaidRewardParticipant Recipient { get; } = recipient;
        internal Squad? Squad { get; } = squad;
        internal byte? Slot { get; set; }
        internal Dictionary<AntonRaidRewardKind, AntonRaidRewardCard> Cards { get; } = [];
    }

    private sealed class Squad(AntonRaidPhaseRewardDefinition phase, byte rank)
    {
        internal bool[] Occupied { get; } = new bool[4];
        internal Dictionary<AntonRaidRewardKind, (AntonRaidRewardItem Item, byte Flags)[]> Cards { get; } =
            new[] { AntonRaidRewardKind.PartyCard, AntonRaidRewardKind.Gold }.ToDictionary(kind => kind,
                kind => Enumerable.Range(0, 4)
                    .Select(_ => AntonRaidRewardRuleService.Draw(phase, kind, rank, Random.Shared.Next())).ToArray());
    }
}
