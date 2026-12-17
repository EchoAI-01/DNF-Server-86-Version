using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Sessions;
using Dfo.Server.Testing;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Channel;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Tests.Sessions;

public sealed class SelectedCharacterCurrentViewTests
{
    [Fact]
    public async Task ReplacementCannotReadOrRemoveItsPredecessorsPublication()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery();
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query, TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");

            Assert.NotNull(await views.TryLoadAsync(old, CancellationToken.None));
            var replacement = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "replacement");

            Assert.Null(await views.TryLoadAsync(old, CancellationToken.None));
            Assert.False(sessions.ReleaseExact(old));
            Assert.True(sessions.IsInWorld(replacement));
            Assert.NotNull(await views.TryLoadAsync(replacement, CancellationToken.None));
            Assert.Equal(2, query.Loads);
        });
    }

    [Fact]
    public async Task ThePreparedTimeIsTheClockForTheExactSessionAndReadsNothing()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery();
            var now = new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero);
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query, new FixedClock(now));
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");

            Assert.Equal(now, await views.TryReadPreparedAtAsync(old, CancellationToken.None));
            var replacement = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "replacement");

            Assert.Null(await views.TryReadPreparedAtAsync(old, CancellationToken.None));
            Assert.Equal(now, await views.TryReadPreparedAtAsync(replacement, CancellationToken.None));
            Assert.Equal(0, query.Loads);
        });
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task DelayedReadCannotProjectIntoReplacementConnection()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery { HoldNextRead = true };
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query, TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");

            var delayed = views.TryLoadAsync(old, CancellationToken.None).AsTask();
            await query.Started.Task;
            var replacement = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "replacement");
            query.Release();

            Assert.Null(await delayed);
            Assert.True(sessions.IsInWorld(replacement));
        });
    }

    [Fact]
    public async Task AreaStateFollowsTheExactSessionWithoutAssemblingTheView()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery();
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query, TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");

            Assert.Equal(EntrySpawnState.ArrivalAreaState, await views.TryReadAreaStateAsync(old, CancellationToken.None));
            var replacement = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "replacement");

            Assert.Null(await views.TryReadAreaStateAsync(old, CancellationToken.None));
            Assert.Equal(EntrySpawnState.ArrivalAreaState, await views.TryReadAreaStateAsync(replacement, CancellationToken.None));
            Assert.Equal(0, query.Loads);
        });
    }

    [Fact]
    public async Task ParticipantFollowsTheExactSessionWithoutAssemblingTheView()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery();
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query, TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");

            Assert.Same(FixedQuery.Participant, await views.TryReadParticipantAsync(old, CancellationToken.None));
            var replacement = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "replacement");

            Assert.Null(await views.TryReadParticipantAsync(old, CancellationToken.None));
            Assert.Same(FixedQuery.Participant, await views.TryReadParticipantAsync(replacement, CancellationToken.None));
            Assert.Equal(0, query.Loads);
            Assert.Equal(2, query.Participants);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NarrowReadsRejectAReplacementPublishedDuringTheReadWithoutAssemblingTheView(bool dungeon)
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery { HoldNextNarrowRead = true };
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query, TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");
            async Task<object?> Read(SelectedSessionIdentity session) => dungeon
                ? await views.TryLoadDungeonAsync(session, includeSupport: true, CancellationToken.None)
                : await views.TryLoadReturnAsync(session, CancellationToken.None);

            var pending = Read(old);
            await query.Started.Task;
            var replacement = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "replacement");
            query.Release();

            Assert.Null(await pending);
            Assert.Null(await Read(old));
            Assert.Same(dungeon ? FixedQuery.Dungeon : FixedQuery.Return, await Read(replacement));
            Assert.Equal(2, query.NarrowReads);
            Assert.Equal(0, query.Loads);
            Assert.Equal(dungeon ? true : (bool?)null, query.Support);
        });
    }

    [Fact]
    public void LateVitalCleanupDoesNotEraseTheReplacement()
    {
        TestGameplay.Run(() =>
        {
            var old = Session("old", 1);
            var replacement = Session("replacement", 2);
            var vitals = new OnlineCharacterRuntimeDomainService(TimeProvider.System, new OnlineCharacterLocationDomainService());
            vitals.Begin(old, new CharacterPositionState(1, 0, 0, 0, 0), 70);
            vitals.Begin(replacement, new CharacterPositionState(1, 0, 0, 0, 0), 85);

            Assert.False(vitals.EndExact(old));
            Assert.Equal(85, vitals.HpPercentOf(old.CharacterId));
            Assert.True(vitals.EndExact(replacement));
            Assert.Equal(0, vitals.HpPercentOf(old.CharacterId));
        });
    }

    private static SelectedSessionIdentity Session(string connection, long generation) =>
        SelectedSessionIdentity.Create(
            new AccountId(7), new CharacterId(70), new NetworkConnectionId(connection),
            generation, 10011);

    private sealed class FixedQuery : ICharacterCurrentStateQueryDomainService
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started => started;
        public bool HoldNextRead { get; set; }
        public int Loads { get; private set; }

        public async ValueTask<SelectCharacterResult> ReadAsync(
            SelectedSessionIdentity session, CancellationToken cancellationToken)
        {
            Loads++;
            if (HoldNextRead)
            {
                started.SetResult();
                await released.Task.WaitAsync(cancellationToken);
            }
            return new SelectCharacterResult(null!, null!, null!, null!, null!, null!, null!);
        }

        public static TownParticipantEntryState Participant { get; } = new(null!, null!, [], [], null!);
        public int Participants { get; private set; }

        public ValueTask<TownParticipantEntryState> ReadParticipantAsync(
            SelectedSessionIdentity session, CancellationToken cancellationToken)
        {
            Participants++;
            return ValueTask.FromResult(Participant);
        }

        public static TownReturnView Return { get; } = new(Participant, 10, SkillGroup.Pve, DateTimeOffset.UnixEpoch, true);
        public static DungeonEntryView Dungeon { get; } =
            new(null!, null!, null!, SkillGroup.Pve, [], [], [], DateTimeOffset.UnixEpoch);
        public bool HoldNextNarrowRead { get; set; }
        public int NarrowReads { get; private set; }
        public bool? Support { get; private set; }

        public async ValueTask<TownReturnView> ReadReturnAsync(
            SelectedSessionIdentity session, CancellationToken cancellationToken)
        {
            await NarrowReadAsync(cancellationToken);
            return Return;
        }

        public async ValueTask<DungeonEntryView> ReadDungeonAsync(
            SelectedSessionIdentity session, bool includeSupport, CancellationToken cancellationToken)
        {
            Support = includeSupport;
            await NarrowReadAsync(cancellationToken);
            return Dungeon;
        }

        private async ValueTask NarrowReadAsync(CancellationToken cancellationToken)
        {
            NarrowReads++;
            if (!HoldNextNarrowRead) return;
            HoldNextNarrowRead = false;
            started.SetResult();
            await released.Task.WaitAsync(cancellationToken);
        }

        public void Release() => released.SetResult();
    }
}
