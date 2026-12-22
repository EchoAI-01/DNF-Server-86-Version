using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Raids;
using Dfo.Server.Data.Characters;
using Dfo.Server.Testing;
using Xunit;

namespace Dfo.Server.Application.Tests.Raids;

[Trait("Category", "Unit")]
public sealed class AntonRaidRewardSettlementTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly DateTimeOffset End = Start.AddMinutes(1);

    [Fact]
    public void ManualAndAutomaticSelectionShareSlotsAndOnlyGrantSupportedRewardTypes() => TestGameplay.Run(() =>
    {
        var service = Create();
        var seed = Seed(true);
        Assert.NotNull(service.Begin(seed, End));
        Assert.Null(service.Begin(seed, End));
        var p = seed.Eligible;
        Assert.False(service.Select(seed.Instance, 0, p[0].Character, 1, 0, End).Accepted);
        Assert.False(service.FinishMovie(seed.Instance, 0, p[0].Character, 0, End)!.OpenedNow);
        Assert.Equal(AntonRaidRewardStage.Result, service.Find(seed.Instance, 0)!.Stage);
        Assert.False(service.FinishMovie(seed.Instance, 0, p[0].Character, 1, End)!.OpenedNow);
        Assert.False(service.FinishMovie(seed.Instance, 0, p[1].Character, 1, End)!.OpenedNow);
        Assert.True(service.FinishMovie(seed.Instance, 0, p[2].Character, 1, End)!.OpenedNow);
        Assert.False(service.FinishMovie(seed.Instance, 0, p[1].Character, 1, End)!.OpenedNow);

        var first = service.Select(seed.Instance, 0, p[0].Character, 1, 1, End);
        Assert.Equal(1, first.Reveal!.Slot);
        var second = service.Select(seed.Instance, 0, p[1].Character, 1, 1, End);
        Assert.Equal(0, second.Reveal!.Slot);
        var sameSlot = service.Select(seed.Instance, 0, p[0].Character, 0, 2, End);
        Assert.Equal(1, sameSlot.Reveal!.Slot);
        Assert.Equal(160000, sameSlot.Grant!.Item!.Quantity);
        var retry = service.Select(seed.Instance, 0, p[0].Character, 0, 0, End);
        Assert.Null(retry.Reveal);
        Assert.Equal(sameSlot.Grant, retry.Grant);
        var pcroom = service.Select(seed.Instance, 0, p[0].Character, 2, 0, End);
        Assert.True(pcroom.Accepted);
        Assert.Null(pcroom.Grant);

        var auto = Advance(service, AntonRaidRewardAdvanceKind.CardsAutoSelected);
        Assert.Equal(3, auto.Revealed.Count);
        Assert.Equal(0, auto.Revealed.Single(card => card.Character == p[1].Character).Slot);
        Assert.All(auto.Revealed.Where(card => card.Character == p[2].Character), card => Assert.Equal(0, card.Slot));
        var squad = Advance(service, AntonRaidRewardAdvanceKind.SquadItemsShown);
        Assert.Equal(3, squad.Revealed.Count);
        var delivery = Advance(service, AntonRaidRewardAdvanceKind.Deliver);
        Assert.Equal(12, delivery.Grants.Count);
        var repeated = Advance(service, AntonRaidRewardAdvanceKind.Deliver);
        Assert.Equal(delivery.Grants, repeated.Grants);
        Assert.False(service.Complete(seed.Instance, 0));
        service.MarkDelivered(seed.Instance, 0, End.AddSeconds(19));
        Assert.Equal(End.AddSeconds(22), Assert.Single(service.Deadlines()).At);
        Assert.Empty(Advance(service, AntonRaidRewardAdvanceKind.Finish).Grants);
        Assert.True(service.Complete(seed.Instance, 0));
        Assert.Empty(service.Deadlines());
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void EarlyWindowCloseDoesNotInterruptOtherViewers(byte phase) => TestGameplay.Run(() =>
    {
        var service = Create();
        var seed = Seed(true) with { Phase = phase };
        var viewer = new CharacterId(14);
        seed = seed with { Audience = [.. seed.Audience, viewer] };
        Assert.NotNull(service.Begin(seed, End));
        var timeout = Assert.Single(service.Deadlines());
        var early = End.AddSeconds(8);
        Assert.Null(service.FinishMovie(seed.Instance, phase, new(99), 1, early));
        foreach (var member in seed.Eligible)
        {
            Assert.False(service.FinishMovie(seed.Instance, phase, member.Character, 1, early)!.OpenedNow);
            Assert.False(service.FinishMovie(seed.Instance, phase, member.Character, 1, early)!.OpenedNow);
            Assert.False(service.Select(seed.Instance, phase, member.Character, 1, 0, early).Accepted);
        }
        Assert.False(service.FinishMovie(seed.Instance, phase, viewer, 0, early)!.OpenedNow);
        Assert.Equal(timeout, Assert.Single(service.Deadlines()));
        var finished = End.AddSeconds(34);
        Assert.Null(service.Advance(timeout, finished));
        Assert.True(service.FinishMovie(seed.Instance, phase, viewer, 1, finished)!.OpenedNow);
        Assert.False(service.Select(seed.Instance, phase, viewer, 1, 0, finished).Accepted);
        Assert.False(service.FinishMovie(seed.Instance, phase, viewer, 1, finished)!.OpenedNow);
        Assert.Null(service.Advance(timeout, timeout.At));
        Assert.Equal(finished.AddSeconds(10), Assert.Single(service.Deadlines()).At);
    });

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 6)]
    public void Final_list_grants_at_five_seconds_but_holds_the_phase_until_display_and_delivery_finish(byte phase, int retries) =>
        TestGameplay.Run(() =>
        {
            var service = Create();
            var seed = Seed(true) with { Phase = phase, MovieViewers = [] };
            service.Begin(seed, End);
            Advance(service, AntonRaidRewardAdvanceKind.CardsOpened);
            Advance(service, AntonRaidRewardAdvanceKind.CardsAutoSelected);
            var reveal = Assert.Single(service.Deadlines()).At;
            Assert.Empty(service.Find(seed.Instance, phase)!.FinalCards);
            var list = Advance(service, AntonRaidRewardAdvanceKind.SquadItemsShown).Revealed;
            Assert.NotEmpty(list);
            var projected = reveal.AddMilliseconds(300);
            service.RecordSquadReveal(seed.Instance, phase, projected);
            Assert.Equal(reveal.AddSeconds(5), Assert.Single(service.Deadlines()).At);
            var delivery = Advance(service, AntonRaidRewardAdvanceKind.Deliver);
            for (var i = 0; i < retries; i++)
                Assert.Equal(delivery.Grants, Advance(service, AntonRaidRewardAdvanceKind.Deliver).Grants);
            var stale = Assert.Single(service.Deadlines());
            var delivered = reveal.AddSeconds(5 + retries * 2);
            service.MarkDelivered(seed.Instance, phase, delivered);
            Assert.Equal(list, service.Find(seed.Instance, phase)!.FinalCards);
            var finish = Assert.Single(service.Deadlines());
            Assert.Equal(retries == 0 ? projected.AddSeconds(10) : delivered, finish.At);
            Assert.Null(service.Advance(stale, stale.At));
            Assert.Null(service.Advance(finish, finish.At.AddMilliseconds(-1)));
            Assert.False(service.Complete(seed.Instance, phase));
            Assert.Empty(Advance(service, AntonRaidRewardAdvanceKind.Finish).Grants);
            Assert.True(service.Complete(seed.Instance, phase));
            Assert.Empty(service.Deadlines());
        });

    [Fact]
    public void Skip_requests_are_private_once_per_viewer_and_a_cancel_can_finish_on_paired_close() => TestGameplay.Run(() =>
    {
        var service = Create();
        var seed = Seed(true);
        var viewer = seed.Audience[0];
        Assert.NotNull(service.Begin(seed with { MovieViewers = [viewer] }, End));
        var guard = Assert.Single(service.Deadlines());
        void Observe(AntonRaidMovieEvent signal) =>
            service.ObserveMovie(seed.Instance, 0, viewer, signal, End.AddSeconds(20));
        Observe(AntonRaidMovieEvent.WindowClosed);
        Assert.Equal(guard, Assert.Single(service.Deadlines()));
        Observe(AntonRaidMovieEvent.WindowOpened);
        Observe(AntonRaidMovieEvent.WindowClosed);
        Assert.Equal(guard, Assert.Single(service.Deadlines()));
        Observe(AntonRaidMovieEvent.WindowOpened);
        Assert.Null(service.FinishMovie(seed.Instance, 0, viewer, 2, End.AddSeconds(21)));
        var prompt = service.FinishMovie(seed.Instance, 0, viewer, 0, End.AddSeconds(21))!;
        Assert.True(prompt.Prompt);
        Assert.Equal(1, prompt.Pending);
        Assert.False(service.FinishMovie(seed.Instance, 0, viewer, 0, End.AddSeconds(21))!.Prompt);
        Assert.Equal(guard, Assert.Single(service.Deadlines()));
        service.ObserveMovie(seed.Instance, 0, viewer, AntonRaidMovieEvent.WindowClosed, End.AddSeconds(30));
        Assert.Equal(End.AddSeconds(30), Assert.Single(service.Deadlines()).At);
        Advance(service, AntonRaidRewardAdvanceKind.CardsOpened);
        Assert.False(service.FinishMovie(seed.Instance, 0, viewer, 0, End.AddSeconds(30))!.Prompt);
        Assert.False(service.FinishMovie(seed.Instance, 0, viewer, 1, End.AddSeconds(30))!.OpenedNow);
        Assert.Null(service.Advance(guard, guard.At));
    });

    [Fact]
    public void Offline_rewards_do_not_block_and_a_replay_can_only_extend_the_watchdog_within_its_cap() => TestGameplay.Run(() =>
    {
        var service = Create();
        var seed = Seed(true);
        var viewer = seed.Audience[0];
        Assert.NotNull(service.Begin(seed with { MovieViewers = [viewer] }, End));
        var original = Assert.Single(service.Deadlines());
        service.ObserveMovie(seed.Instance, 0, viewer, AntonRaidMovieEvent.Disconnected, End.AddSeconds(20));
        var due = Assert.Single(service.Deadlines());
        Assert.Equal(End.AddSeconds(20), due.At);
        service.ObserveMovie(seed.Instance, 0, viewer, AntonRaidMovieEvent.Replaying, End.AddSeconds(20));
        Assert.Null(service.Advance(due, due.At));
        var renewed = Assert.Single(service.Deadlines());
        Assert.True(renewed.At > original.At);
        Assert.Null(service.Advance(original, original.At));
        service.ObserveMovie(seed.Instance, 0, viewer, AntonRaidMovieEvent.Replaying, renewed.At.AddSeconds(-1));
        Assert.True(Assert.Single(service.Deadlines()).At <= original.At + (original.At - End));
        var result = service.FinishMovie(seed.Instance, 0, viewer, 1, renewed.At)!;
        Assert.True(result.OpenedNow);
        Assert.Equal(3, result.Snapshot.Seed.Eligible.Count);
    });

    [Fact]
    public void No_online_viewers_still_auto_selects_for_every_eligible_character() => TestGameplay.Run(() =>
    {
        var service = Create();
        var seed = Seed(true) with { MovieViewers = [] };
        Assert.NotNull(service.Begin(seed, End));
        Assert.Equal(End, Assert.Single(service.Deadlines()).At);
        Assert.Equal(0, Advance(service, AntonRaidRewardAdvanceKind.CardsOpened).MissingMovieReports);
        var cards = Advance(service, AntonRaidRewardAdvanceKind.CardsAutoSelected);
        Assert.Equal(seed.Eligible.Count * 2, cards.Grants.Count);
    });

    [Fact]
    public void MovieFallbackStartsCardsAndFailureOnlyGrantsRetryCertificates() => TestGameplay.Run(() =>
    {
        var service = Create();
        var success = Seed(true);
        Assert.NotNull(service.Begin(success, End));
        var watchdog = Assert.Single(service.Deadlines());
        Assert.True(watchdog.At > End.AddSeconds(35));
        Assert.Null(service.Advance(watchdog, End.AddSeconds(15)));
        var first = success.Eligible[0].Character;
        Assert.False(service.FinishMovie(success.Instance, 0, first, 1, End.AddSeconds(8))!.OpenedNow);
        Assert.Equal(watchdog, Assert.Single(service.Deadlines()));
        Assert.Equal(2, Advance(service, AntonRaidRewardAdvanceKind.CardsOpened).MissingMovieReports);
        Assert.False(service.FinishMovie(success.Instance, 0, first, 1, watchdog.At.AddSeconds(1))!.OpenedNow);
        Assert.Equal(watchdog.At.AddSeconds(10), Assert.Single(service.Deadlines()).At);

        var failure = Seed(false);
        Assert.NotNull(service.Begin(failure, End));
        var due = service.Deadlines().Single(deadline => deadline.Instance == failure.Instance);
        var advance = Assert.IsType<AntonRaidRewardAdvance>(service.Advance(due, End));
        Assert.Equal(AntonRaidRewardAdvanceKind.Deliver, advance.Kind);
        service.MarkDelivered(failure.Instance, 0, End);
        var finish = service.Deadlines().Single(deadline => deadline.Instance == failure.Instance);
        Assert.Equal(End, finish.At);
        Assert.Equal(AntonRaidRewardAdvanceKind.Finish, service.Advance(finish, End)!.Kind);
        Assert.True(service.Complete(failure.Instance, 0));
        Assert.Equal(failure.Eligible.Count, advance.Grants.Count);
        Assert.All(advance.Grants, grant =>
        {
            Assert.Equal(AntonRaidRewardKind.RetryCertificate, grant.Kind);
            Assert.Equal(new AntonRaidRewardItem(10099897, 1), grant.Item);
        });
    });

    private static AntonRaidRewardAdvance Advance(IAntonRaidRewardSettlementDomainService service, AntonRaidRewardAdvanceKind kind)
    {
        var due = Assert.Single(service.Deadlines());
        var advance = Assert.IsType<AntonRaidRewardAdvance>(service.Advance(due, due.At));
        Assert.Equal(kind, advance.Kind);
        return advance;
    }

    private static AntonRaidRewardSettlementSeed Seed(bool succeeded)
    {
        AntonRaidRewardParticipant[] players = [new(new(1), new(11), 1, 0),
            new(new(2), new(12), 1, 2), new(new(3), new(13), 0, 2)];
        return new(Guid.NewGuid(), 65, 0, succeeded, 0, Start, End,
            players.Select(player => player.Character).ToArray(), players);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Reward_draw_replays_both_weight_boundaries_and_filters_gold_by_rank()
    {
        const int seed = 47;
        var draws = new Random(seed);
        var poolBoundary = (int)draws.NextInt64(1000);
        var itemBoundary = (int)draws.NextInt64(1000);
        var phase = new AntonRaidPhaseRewardDefinition([], [
            new(AntonRaidRewardKind.Gold, 2, 1000, 7, [new(1, new(0, 500))]),
            new(AntonRaidRewardKind.Gold, 3, poolBoundary, 8, [new(1, new(0, 1000))]),
            new(AntonRaidRewardKind.Gold, 3, 1000 - poolBoundary, 9,
                [new(itemBoundary, new(0, 1500)), new(1000 - itemBoundary, new(0, 2000))]),
        ]);

        var draw = AntonRaidRewardRuleService.Draw(phase, AntonRaidRewardKind.Gold, 0, seed);
        Assert.Equal((new AntonRaidRewardItem(0, 2000), (byte)9), draw);
        Assert.Equal(draw, AntonRaidRewardRuleService.Draw(phase, AntonRaidRewardKind.Gold, 0, seed));
        Assert.Equal((new AntonRaidRewardItem(0, 500), (byte)7),
            AntonRaidRewardRuleService.Draw(phase, AntonRaidRewardKind.Gold, 1, seed));
    }

    private static AntonRaidRewardSettlementDomainService Create() => new(new AntonRaidRewardRuleService(new TestContent()), new WakeProbe());

    private sealed class WakeProbe : IDungeonDeadlineWake
    {
        public void Wake(DungeonDeadlineKind kind) { }
    }

    private sealed class TestContent : IAntonRaidRewardContentSource
    {
        public AntonRaidRewardDefinition Read()
        {
            var phase = new AntonRaidPhaseRewardDefinition([new(0, 1, 0), new(2, 5, 1), new(6, 9, 2), new(10, 14, 3)],
                [new(AntonRaidRewardKind.Gold, 3, 1, 0, [new(1, new(0, 160000))]),
                 new(AntonRaidRewardKind.PartyCard, -1, 1, 0, [new(1, new(10093974, 3))]),
                 new(AntonRaidRewardKind.SquadItem, -1, 1, 1, [new(1, new(10095702, 1))])]);
            return new([phase, phase], new(10099897, 1));
        }
    }
}
