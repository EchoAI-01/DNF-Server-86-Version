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
    public async Task Card_timestamp_needs_the_exact_live_position_but_no_character_load()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = TestSessions.Directory(out var state);
            var query = new FixedQuery();
            var locations = new OnlineCharacterLocationDomainService();
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query,
                locations, TestRequired.TransactionScope(), TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");
            Assert.Null(await views.TryReadCardTimeAsync(old, default));
            locations.Begin(old, new(1, 0, 0), new(0, 0, 0, 0, 0), true);
            var slot = locations.DisplayOf(old);
            locations.Depart(old, TownAreaDepartureReason.DungeonEntry);
            Assert.NotNull(await views.TryReadCardTimeAsync(old, default));
            var next = sessions.InWorld(state, old.AccountId, old.CharacterId, "replacement");
            Assert.Null(await views.TryReadCardTimeAsync(old, default));
            Assert.Null(await views.TryReadCardTimeAsync(next, default));
            locations.Begin(next, new(1, 0, 0), new(0, 0, 0, 0, 0), true);
            Assert.Null(locations.DisplayOf(old));
            Assert.NotSame(slot, locations.DisplayOf(next));
            Assert.NotNull(await views.TryReadCardTimeAsync(next, default));
            Assert.Equal(0, query.Loads);
        });
    }

    [Fact]
    public async Task ReplacementCannotReadOrRemoveItsPredecessorsPublication()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery();
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query,
                new OnlineCharacterLocationDomainService(), TestRequired.TransactionScope(), TimeProvider.System);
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
    public async Task DelayedReadCannotProjectIntoReplacementConnection()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = Dfo.Server.Testing.TestSessions.Directory(out var state);
            var query = new FixedQuery { HoldNextRead = true };
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query,
                new OnlineCharacterLocationDomainService(), TestRequired.TransactionScope(), TimeProvider.System);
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
    public async Task Dungeon_read_rejects_a_replacement_during_load_and_skips_departed_sessions()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = TestSessions.Directory(out var state);
            var query = new FixedQuery { HoldNextRead = true };
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query,
                new OnlineCharacterLocationDomainService(), TestRequired.TransactionScope(), TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");
            var pending = views.TryLoadDungeonAsync(old, includeSupport: true, default).AsTask();
            await query.Started.Task;
            sessions.InWorld(state, old.AccountId, old.CharacterId, "replacement");
            query.Release();

            Assert.Null(await pending);
            Assert.Null(await views.TryLoadDungeonAsync(old, includeSupport: false, default));
            Assert.Equal(1, query.Loads);
        });
    }

    [Fact]
    public async Task Clear_read_rejects_a_session_replaced_during_the_honor_query()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var sessions = TestSessions.Directory(out var state);
            var query = new FixedQuery { HoldNextRead = true };
            var views = new SelectedCharacterCurrentViewDomainService(sessions, query,
                new OnlineCharacterLocationDomainService(), TestRequired.TransactionScope(), TimeProvider.System);
            var old = sessions.InWorld(state, new AccountId(7), new CharacterId(70), "old");
            var pending = views.TryLoadClearAsync(old, default).AsTask();
            await query.Started.Task;
            sessions.InWorld(state, old.AccountId, old.CharacterId, "replacement");
            query.Release();

            Assert.Null(await pending);
            Assert.Null(await views.TryLoadClearAsync(old, default));
            Assert.Equal(1, query.Loads);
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

        public async ValueTask<DungeonClearView> ReadClearAsync(SelectedSessionIdentity session, CancellationToken token)
        {
            await ReadAsync(session, token);
            return new(DateTimeOffset.UnixEpoch, AccountHonorLevel.Initial);
        }

        public async ValueTask<DungeonEntryView> ReadDungeonAsync(
            SelectedSessionIdentity session, bool includeSupport, CancellationToken token)
        {
            await ReadAsync(session, token);
            return new(null!, null!, null!, SkillGroup.Pve, [], [], [], default);
        }

        public void Release() => released.SetResult();
    }
}
