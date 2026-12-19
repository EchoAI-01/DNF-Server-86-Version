using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Application.Tests.World;

/// <summary>
/// Server-authoritative timed boss-room entrance conditions (<c>[boss room entrance condition] [time condition]</c>,
/// Gent Infiltrate DGN 2005 / 8001, #140).
/// </summary>
[Trait("Category", "Unit")]
public sealed class DungeonTimedEntranceTests
{
    private static readonly AccountId Account = new(1);
    private static readonly CharacterId Leader = new(1);
    private static readonly MazeCell StartCell = new(0, 2);
    private static readonly MazeCell FrontCell = new(1, 2);
    private static readonly MazeCell BossCell = new(2, 2);
    private const int TowerA = 69201;
    private const int TowerB = 69210;

    private static readonly DungeonBossRoomEntranceCondition GentCondition = new(
        Hunts: [new(TowerA, 0, 2), new(TowerB, 0, 2)],
        SummonCode: 0,
        SummonCount: 0,
        SkipsBossRoomCheck: false)
    {
        TimeCondition = new DungeonEntranceTimeCondition(1, 0, 300),
    };

    [Fact]
    public void Timed_entrance_rules_require_every_declared_tower_count_regardless_of_room()
    {
        var rules = new DungeonSettlementRuleService();
        Assert.False(rules.IsTimedEntranceConditionMet(GentCondition, [TowerA, TowerA, TowerB]));
        Assert.False(rules.CompletesTimedEntranceCondition(GentCondition, [TowerA, TowerA, TowerB], 69206));
        Assert.False(rules.CompletesTimedEntranceCondition(GentCondition, [TowerA, TowerA, TowerB], TowerA));
        Assert.True(rules.CompletesTimedEntranceCondition(GentCondition, [TowerA, TowerA, TowerB], TowerB));
        Assert.True(rules.IsTimedEntranceConditionMet(GentCondition, [TowerA, TowerA, TowerB, TowerB]));
        // Already completed: a 5th kill does not complete it a second time.
        Assert.False(rules.CompletesTimedEntranceCondition(GentCondition, [TowerA, TowerA, TowerB, TowerB], TowerB));
    }

    [Fact]
    public async Task Starting_the_timer_uses_pvf_duration_ignores_client_seconds_and_is_idempotent()
    {
        await TestGameplay.RunAsync(() =>
        {
            var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
            var wakes = new RecordingDeadlines();
            var runs = TestParties.Runs(clock: clock, deadlines: wakes);
            var timed = TimedService(runs, clock, wakes);

            var run = EnterGentRun(runs, clock.GetUtcNow());

            var first = timed.StartTimer(Leader, reportedSeconds: 9999);
            Assert.Equal(new TimedEntranceStartResult(Accepted: true, ConditionMet: false, TimedOut: false), first);
            var state = Assert.IsType<DungeonRunModeState.TimedEntrance>(runs.Find(Leader)!.ModeState);
            Assert.Equal(clock.GetUtcNow().AddSeconds(300), state.Deadline);
            Assert.Contains(DungeonDeadlineKind.TimedEntrance, wakes.Kinds);
            var pending = Assert.Single(timed.PendingDeadlines());
            Assert.Equal((run.RunId, clock.GetUtcNow().AddSeconds(300)), (pending.RunId, pending.At));

            clock.Advance(TimeSpan.FromSeconds(45));
            var repeat = timed.StartTimer(Leader, reportedSeconds: 10);
            Assert.Equal(new TimedEntranceStartResult(Accepted: true, ConditionMet: false, TimedOut: false), repeat);
            // Deadline stayed anchored to the first start.
            Assert.Equal(pending.At, Assert.IsType<DungeonRunModeState.TimedEntrance>(runs.Find(Leader)!.ModeState).Deadline);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Completing_the_fourth_tower_within_time_marks_succeeded_in_time()
    {
        await TestGameplay.RunAsync(() =>
        {
            var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
            var wakes = new RecordingDeadlines();
            var runs = TestParties.Runs(clock: clock, deadlines: wakes);
            var timed = TimedService(runs, clock, wakes);

            EnterGentRun(runs, clock.GetUtcNow());
            Assert.True(timed.StartTimer(Leader, 300).Accepted);

            clock.Advance(TimeSpan.FromSeconds(120));
            var claim = runs.TryClaimActorDeath(Leader, 100)! with { CompletesTimedEntrance = true };
            var change = runs.CommitActorDeathChange(claim);
            Assert.NotNull(change);
            Assert.Equal(new DungeonTimedEntranceCompletion(SucceededInTime: true, ShouldNotifyTimerResult: true),
                change!.TimedEntranceCompletion);
            Assert.Empty(timed.PendingDeadlines());

            var mode = Assert.IsType<DungeonRunModeState.TimedEntrance>(runs.Find(Leader)!.ModeState);
            Assert.True(mode.Completed);
            Assert.True(mode.SucceededInTime);
            Assert.False(mode.TimedOut);
            Assert.Equal(new TimedEntranceStartResult(Accepted: true, ConditionMet: true, TimedOut: false),
                timed.StartTimer(Leader, 300));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Expiring_the_timer_notifies_once_and_late_completion_still_unlocks_without_duplicate_timer_notify()
    {
        await TestGameplay.RunAsync(() =>
        {
            var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
            var wakes = new RecordingDeadlines();
            var runs = TestParties.Runs(clock: clock, deadlines: wakes);
            var timed = TimedService(runs, clock, wakes);

            var run = EnterGentRun(runs, clock.GetUtcNow());
            Assert.True(timed.StartTimer(Leader, 300).Accepted);

            clock.Advance(TimeSpan.FromSeconds(299));
            Assert.Null(timed.TryExpire(run.RunId));

            clock.Advance(TimeSpan.FromSeconds(1));
            var expired = timed.TryExpire(run.RunId);
            Assert.NotNull(expired);
            Assert.Equal(run.RunId, expired!.RunId);
            Assert.Equal([Leader], expired.Recipients);
            Assert.Null(timed.TryExpire(run.RunId));
            Assert.Empty(timed.PendingDeadlines());

            var claim = runs.TryClaimActorDeath(Leader, 100)! with { CompletesTimedEntrance = true };
            var change = runs.CommitActorDeathChange(claim);
            Assert.NotNull(change);
            Assert.Equal(new DungeonTimedEntranceCompletion(SucceededInTime: false, ShouldNotifyTimerResult: false),
                change!.TimedEntranceCompletion);
            var mode = Assert.IsType<DungeonRunModeState.TimedEntrance>(runs.Find(Leader)!.ModeState);
            Assert.True(mode.Completed);
            Assert.False(mode.SucceededInTime);
            Assert.True(mode.TimedOut);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Completing_after_deadline_before_scheduler_fires_notifies_timeout_and_prevents_late_expiry()
    {
        await TestGameplay.RunAsync(() =>
        {
            var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
            var wakes = new RecordingDeadlines();
            var runs = TestParties.Runs(clock: clock, deadlines: wakes);
            var timed = TimedService(runs, clock, wakes);

            var run = EnterGentRun(runs, clock.GetUtcNow());
            Assert.True(timed.StartTimer(Leader, 300).Accepted);

            clock.Advance(TimeSpan.FromSeconds(305));
            var claim = runs.TryClaimActorDeath(Leader, 100)! with { CompletesTimedEntrance = true };
            var change = runs.CommitActorDeathChange(claim);
            Assert.NotNull(change);
            Assert.Equal(new DungeonTimedEntranceCompletion(SucceededInTime: false, ShouldNotifyTimerResult: true),
                change!.TimedEntranceCompletion);
            Assert.Empty(timed.PendingDeadlines());
            Assert.Null(timed.TryExpire(run.RunId));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Boss_room_entry_is_refused_before_timed_entrance_completes_and_allowed_after()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var clock = new TestClock(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
            var wakes = new RecordingDeadlines();
            var runs = TestParties.Runs(clock: clock, deadlines: wakes);
            var layout = GentLayout();
            var seed = new DungeonCellSeed(FrontCell, 17060, 100,
                [new(100, new DungeonRoomActor(TowerB, 63, 1), IsAiCharacter: false, IsDead: false, PendingLoot: [])], []);
            runs.PreparePartyEntry([new(Account, Leader, 0, true)], layout with { StartCell = FrontCell, StartRoomMapId = 17060 },
                DungeonDifficulty.Normal, seed, DungeonRunId.New(), clock.GetUtcNow());

            var structures = new FixedMapSelector(17068);
            var fatigue = TestRequired.Absent<ICharacterFatigueDomainService>();
            var visit = new DungeonVisitDomainService(
                structures,
                runs,
                TestRequired.Absent<IDungeonSelectionRuleService>(),
                new EmptyCellFactory(),
                fatigue,
                TestRequired.Absent<IDungeonAdmissionDomainService>(),
                TestRequired.Absent<Dfo.Server.Abstractions.World.IllusionTower.IIllusionTowerDomainService>(),
                new DungeonVisitTestFactory.NoLuckyCharacters(),
                DungeonVisitTestFactory.WithoutFatigueBenefits(fatigue),
                clock,
                NullLogger<DungeonVisitDomainService>.Instance,
                DungeonVisitTestFactory.CreateAncientGateEntry(structures, TestRequired.TransactionScope()),
                TestRequired.Absent<ICaptureObjectMissionDomainService>(),
                new DungeonPlacementDomainService([], clock));

            var blocked = await visit.TryMoveAsync(Leader, runs.Find(Leader)!, BossCell, default);
            Assert.Null(blocked.Visit);
            Assert.Equal(DungeonMoveFailure.StateRejected, blocked.Failure);

            var claim = runs.TryClaimActorDeath(Leader, 100)! with { CompletesTimedEntrance = true };
            Assert.NotNull(runs.CommitActorDeathChange(claim));

            var allowed = await visit.TryMoveAsync(Leader, runs.Find(Leader)!, BossCell, default);
            Assert.NotNull(allowed.Visit);
            Assert.Equal(BossCell, allowed.Visit!.Run.CurrentCell);
        });
    }

    private static DungeonRunStore.TimedEntranceService TimedService(
        IDungeonRunDomainService runs, TimeProvider clock, IDungeonDeadlineWake wakes) =>
        new((DungeonRunStore)runs.Service<IDungeonRunQueryDomainService>(), clock, wakes);

    private static DungeonRunState EnterGentRun(IDungeonRunDomainService runs, DateTimeOffset now)
    {
        var layout = GentLayout();
        var seed = new DungeonCellSeed(StartCell, 17059, 100,
            [new(100, new DungeonRoomActor(TowerB, 63, 1), IsAiCharacter: false, IsDead: false, PendingLoot: [])], []);
        return runs.PreparePartyEntry([new(Account, Leader, 0, true)], layout, DungeonDifficulty.Normal, seed,
            DungeonRunId.New(), now).Run;
    }

    private static DungeonLayout GentLayout() =>
        new(2005, 0, 4, 5, StartCell, BossCell, 17059, 17068,
            new Dictionary<MazeCell, DungeonCellDefinition>
            {
                [StartCell] = DungeonCellDefinition.Fixed(17059),
                [FrontCell] = DungeonCellDefinition.Fixed(17060),
                [BossCell] = DungeonCellDefinition.Fixed(17068),
            }, BasisLevel: 63)
        {
            BossRoomEntrance = GentCondition,
            ConsumesFatigue = false,
        };

    private sealed class TestClock(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset current = utcNow;
        public void Advance(TimeSpan delta) => current += delta;
        public override DateTimeOffset GetUtcNow() => current;
    }

    private sealed class RecordingDeadlines : IDungeonDeadlineWake
    {
        public List<DungeonDeadlineKind> Kinds { get; } = [];
        public void Wake(DungeonDeadlineKind kind) => Kinds.Add(kind);
    }

    private sealed class FixedMapSelector(int mapId) : IDungeonStructureRuleService
    {
        public ValueTask<DungeonDefinition?> GetDefinitionAsync(int dungeonId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<DungeonLayout?> ResolveAsync(int dungeonId, DungeonEntryFacts facts, int seed, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<DungeonLayoutResolution> ResolveWithReasonAsync(int dungeonId, DungeonEntryFacts facts, int seed, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<DungeonMapSelection> SelectMapAsync(DungeonLayout layout, MazeCell? from, MazeCell to, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new DungeonMapSelection(mapId, null));
    }

    private sealed class EmptyCellFactory : IDungeonCellFactory
    {
        public ValueTask<DungeonCellSeed> CreateAsync(DungeonCellCreationContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new DungeonCellSeed(context.Cell, context.MapId, 200, [], []));
    }
}
