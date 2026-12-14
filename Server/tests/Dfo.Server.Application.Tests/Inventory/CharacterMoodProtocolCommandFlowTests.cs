using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Users;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class CharacterMoodProtocolCommandFlowTests
{
    [Fact]
    public async Task Return_and_peer_projection_share_appearance_but_read_disguise_live_and_isolate_transactions()
    {
        using var f = Fixture();
        var views = f.Services.GetRequiredService<ISelectedCharacterCurrentViewDomainService>();
        var member = f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>().StandingOf(f.Session)!;
        var disguises = f.Services.GetRequiredService<ITownDisguiseDomainService>();
        var original = (await views.TryLoadReturnAsync(f.Session, default))!.Display;
        Assert.NotNull(original.Public.Display);
        var disguise = new TownDisguiseAppearance(TownDisguiseModelKind.Npc, 11);
        TestGameplay.Run(f.Services, () => disguises.StartTownDisguise(f.Session, disguise, DateTimeOffset.MaxValue));
        var transformed = (await views.TryLoadTownAsync(member, default))!;
        Assert.Equal(disguise, transformed.Public.TownDisguise);
        Assert.Same(original.Public.Display, transformed.Public.Display);
        Assert.Null(original.Public.TownDisguise);
        TestGameplay.Run(f.Services, () => Assert.True(disguises.ClearTownDisguise(f.Session)));
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var rollback = f.Services.GetRequiredService<DomainTransactionScope>().Begin();
            var inside = (await views.TryLoadTownAsync(member, default))!;
            Assert.NotSame(original.Public.Display, inside.Public.Display);
        });
        var after = (await views.TryLoadTownAsync(member, default))!;
        Assert.Null(after.Public.TownDisguise);
        Assert.Same(original.Public.Display, after.Public.Display);
    }

    [Fact]
    public async Task Return_view_matches_the_full_public_projection_and_refreshes_after_a_write()
    {
        using var f = Fixture();
        var views = f.Services.GetRequiredService<ISelectedCharacterCurrentViewDomainService>();
        var full = Assert.IsType<Dfo.Server.Data.Game.SelectCharacterResult>(await views.TryLoadAsync(f.Session, default));
        var expected = TownReturnView.From(full);
        var actual = Assert.IsType<TownReturnView>(await views.TryLoadReturnAsync(f.Session, default));
        Assert.Equal(expected.ChannelId, actual.ChannelId);
        Assert.Equal(expected.SkillGroup, actual.SkillGroup);
        Assert.Equal(expected.IncludeEvents, actual.IncludeEvents);
        Assert.Equivalent(expected.Display, actual.Display, strict: true);
        Assert.Equivalent(expected.Skills, actual.Skills, strict: true);
        Assert.NotNull(await views.TryReadCardTimeAsync(f.Session, default));
        await Send(f, 9, 7);
        Assert.Equal(9, (await views.TryLoadReturnAsync(f.Session, default))!.Display.Public.Condition.MoodValue);
        Assert.Equal(7, actual.Display.Public.Condition.MoodValue);
    }

    [Fact]
    public async Task Clear_view_matches_the_honor_fallback_and_takes_a_fresh_reward_timestamp()
    {
        using var f = Fixture();
        var views = f.Services.GetRequiredService<ISelectedCharacterCurrentViewDomainService>();
        var full = Assert.IsType<Dfo.Server.Data.Game.SelectCharacterResult>(await views.TryLoadAsync(f.Session, default));
        var before = Assert.IsType<DungeonClearView>(await views.TryLoadClearAsync(f.Session, default));
        Assert.Equal(DungeonClearView.From(full), before);

        f.Clock.Advance(TimeSpan.FromMinutes(1));
        var after = Assert.IsType<DungeonClearView>(await views.TryLoadClearAsync(f.Session, default));
        Assert.Equal(before.PreparedAt.AddMinutes(1), after.PreparedAt);
        Assert.Equal(before.Honor, after.Honor);
    }

    [Fact]
    public async Task Dungeon_selection_and_confirmation_read_fresh_state_in_separate_commands()
    {
        using var f = Fixture();
        var views = f.Services.GetRequiredService<ISelectedCharacterCurrentViewDomainService>();
        var full = Assert.IsType<Dfo.Server.Data.Game.SelectCharacterResult>(await views.TryLoadAsync(f.Session, default));
        var selection = Assert.IsType<DungeonEntryView>(
            await views.TryLoadDungeonAsync(f.Session, includeSupport: false, default));
        Assert.Empty(selection.SupportRelations);
        Assert.Equal(TownParticipantEntryState.From(full, full.Character.Position).Equipment, selection.Equipment);
        Assert.Equal(full.CharacterEntry.Progression.Dungeons, selection.Dungeons);
        Assert.Equal(full.CharacterEntry.Skills.ProtocolMirror, selection.Skills.ProtocolMirror);
        Assert.Equal(7, selection.Public.Condition.MoodValue);

        await Send(f, 9, 7);
        var confirmation = Assert.IsType<DungeonEntryView>(
            await views.TryLoadDungeonAsync(f.Session, includeSupport: true, default));
        Assert.Equal(9, confirmation.Public.Condition.MoodValue);
        Assert.Equal(7, selection.Public.Condition.MoodValue);
    }

    [Fact]
    public async Task Commit_updates_self_and_visible_peer_with_public_mood_only()
    {
        using var f = Fixture();
        var views = f.Services.GetRequiredService<ISelectedCharacterCurrentViewDomainService>();
        var full = await views.TryLoadAsync(f.Session, default);
        Assert.NotNull(full);
        var member = f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>().StandingOf(f.Session)!;
        var before = await views.TryLoadTownAsync(member, default);
        Assert.NotNull(before);
        Assert.Equal(7, before.Public.Condition.MoodValue);
        Assert.Equal(TownParticipantEntryState.From(full, member.Position).Equipment, before.Equipment);
        var visible = AddObserver(f, 2, 0);
        var otherArea = AddObserver(f, 3, 1);

        await Send(f, 9, 7);

        Assert.Equal(9, Stored(f));
        Assert.Equal(9, (await views.TryLoadTownAsync(member, default))!.Public.Condition.MoodValue);
        Assert.Equal(7, before.Public.Condition.MoodValue);
        Assert.Equal(0, f.Scalar("SELECT mood_value FROM character_condition WHERE character_id=2"));
        Assert.Equal(new byte[] { 1, 9, 0 }, FramesFor(f, f.Connection.ConnectionId)[0][15..]);
        var self = Assert.Single(FramesFor(f, f.Connection.ConnectionId).Skip(1));
        var observer = Assert.Single(FramesFor(f, visible));
        Assert.Equal(9, PublicMood(self));
        Assert.Equal(self, observer);
        Assert.Empty(FramesFor(f, otherArea));

        var oldSession = f.Session;
        var reconnected = TestGameplay.Run(f.Services, () =>
        {
            var sessions = f.Services.GetRequiredService<OnlineStateRegistry>();
            var runtime = f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>();
            Assert.True(sessions.ReleaseExact(oldSession));
            Assert.True(runtime.EndExact(oldSession));
            var connection = new NetworkConnectionContext(new("mood-reconnect"), NetworkEndpointKind.Game, 10011);
            var user = sessions.RegisterConnection(connection);
            sessions.Authenticate(user.OnlineUserId, oldSession.AccountId);
            var session = SelectedSessionIdentity.Create(oldSession.AccountId, oldSession.CharacterId, connection.ConnectionId,
                sessions.GetRequiredUser(user.OnlineUserId).Generation, connection.ListenerPort);
            sessions.Select(session);
            sessions.EnterWorld(session);
            runtime.Begin(session, new(1, 0, 0), new(0, 0, 0, 0, 0), true, 100);
            return session;
        });
        Assert.Null(await views.TryLoadTownAsync(member, default));
        await Send(f, 1, 8);
        var view = await views.TryLoadAsync(reconnected, default);
        Assert.NotNull(view);
        Assert.Equal(9, view.CharacterEntry.Public.Condition.MoodValue);
        Assert.Equal(2, FramesFor(f, f.Connection.ConnectionId).Length);
    }

    [Fact]
    public async Task Overlapping_requests_register_in_order_and_a_stale_frame_cannot_undo_reset()
    {
        using var f = Fixture();
        var first = Send(f, 1, 7).AsTask();
        var reset = Send(f, 0, 8).AsTask();
        await Task.WhenAll(first, reset);
        await Send(f, 9, 7);

        Assert.Equal(0, Stored(f));
        var frames = FramesFor(f, f.Connection.ConnectionId);
        Assert.Equal(4, frames.Length);
        Assert.Equal(new byte[] { 1, 1, 0 }, frames[0][15..]);
        Assert.Equal(1, PublicMood(frames[1]));
        Assert.Equal(new byte[] { 1, 0, 0 }, frames[2][15..]);
        Assert.Equal(0, PublicMood(frames[3]));
    }

    [Theory]
    [InlineData(65535, 1)]
    [InlineData(10, 3)]
    [InlineData(1001, 3)]
    public async Task Undefined_and_unavailable_moods_return_their_rejection_to_sender_only(ushort mood, byte reason)
    {
        using var f = Fixture();
        var observer = AddObserver(f, 2, 0);
        await Send(f, mood, 7);

        Assert.Equal(7, Stored(f));
        var reply = Assert.Single(FramesFor(f, f.Connection.ConnectionId));
        Assert.Equal(new byte[] { 0, reason }, reply[15..]);
        Assert.Empty(FramesFor(f, observer));
    }

    [Fact]
    public async Task Non_world_session_has_no_response_or_write()
    {
        using var f = Fixture();
        TestGameplay.Run(f.Services, () =>
        {
            var sessions = f.Services.GetRequiredService<ISelectedSessionDomainService>();
            Assert.True(sessions.ReleaseExact(f.Session));
            Assert.Null(sessions.Select(f.Session));
        });

        await Send(f, 9, 7);

        Assert.Equal(7, Stored(f));
        Assert.Empty(f.Sender.Outbound.Frames);
    }

    [Fact]
    public async Task Character_away_from_town_cannot_change_mood()
    {
        using var f = Fixture();
        TestGameplay.Run(f.Services, () => Assert.NotNull(f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>()
            .LeaveTown(f.Session, TownAreaDepartureReason.DungeonSelection)));

        await Send(f, 9, 7);

        Assert.Equal(7, Stored(f));
        var reply = Assert.Single(f.Sender.Outbound.Frames);
        Assert.Equal(new byte[] { 0, 3 }, reply[15..]);
    }

    [Fact]
    public async Task Failed_sqlite_write_preserves_mood_and_never_registers_success_or_public_state()
    {
        using var f = Fixture();
        f.Sql("""
            CREATE TRIGGER reject_mood BEFORE UPDATE OF mood_value ON character_condition
            BEGIN SELECT RAISE(ABORT,'mood test rollback'); END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() => Send(f, 9, 7).AsTask());

        Assert.Equal(7, Stored(f));
        Assert.Empty(f.Sender.Outbound.Frames);
    }

    private static ShopFixture Fixture()
    {
        var f = new ShopFixture(s =>
        {
            s.AddSingleton<Dfo.Server.Abstractions.Content.IItemUseRuleDefinitionSource>(new FakeItemUseRules());
            s.AddSingleton<ICharacterMoodContentSource, TestMoods>();
            s.AddSingleton<IWorldContentEntryDomainService, StubWorldContentEntryRuleService>();
        });
        f.Sql("""
            INSERT INTO character_condition(character_id,pc_room_state,mood_value) VALUES(1,0,7),(2,0,0);
            INSERT INTO character_settings(character_id) VALUES(1),(2);
            INSERT INTO character_pvp_record(character_id) VALUES(1),(2);
            INSERT INTO character_pvp_skill_state(character_id) VALUES(1),(2);
            INSERT INTO character_expert_job(character_id) VALUES(1),(2);
            """);
        return f;
    }

    private static int Stored(ShopFixture f) =>
        f.Scalar("SELECT mood_value FROM character_condition WHERE character_id=1");

    private static ValueTask Send(ShopFixture f, ushort mood, ushort sequence)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, mood);
        return EffectRequestTransport.SendRaw(f, new(1, 0x00FE, 0, sequence), bytes);
    }

    private static NetworkConnectionId AddObserver(ShopFixture f, int account, byte area)
    {
        var connection = new NetworkConnectionContext(new($"mood-observer-{account}"), NetworkEndpointKind.Game, 10011);
        TestGameplay.Run(f.Services, () =>
        {
            var online = f.Services.GetRequiredService<OnlineStateRegistry>();
            var user = online.RegisterConnection(connection);
            online.Authenticate(user.OnlineUserId, new(account));
            var session = SelectedSessionIdentity.Create(new(account), new(account + 1), connection.ConnectionId,
                online.GetRequiredUser(user.OnlineUserId).Generation, connection.ListenerPort);
            online.Select(session);
            online.EnterWorld(session);
            f.Services.GetRequiredService<ITownAreaDomainService>().Enter(new(session, new(1, 0, area), new(0, area, 0, 0, 0), true));
        });
        f.Sender.Outbound.Connections.Add(connection);
        return connection.ConnectionId;
    }

    private static byte[][] FramesFor(ShopFixture f, NetworkConnectionId connection) =>
        f.Sender.Outbound.Entries.Where(entry => !entry.IsClose && entry.Connection.ConnectionId == connection)
            .SelectMany(f.Sender.Outbound.FramesOf).ToArray();

    private static ushort PublicMood(byte[] frame)
    {
        Assert.Equal(0, frame[0]);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)));
        Assert.Equal(0, frame[15]);
        return BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(frame.Length - 5));
    }

    private sealed class TestMoods : ICharacterMoodContentSource
    {
        public IReadOnlyDictionary<ushort, CharacterMoodDefinition> Definitions { get; } =
            new Dictionary<ushort, CharacterMoodDefinition>
            {
                [0] = new(0, false), [1] = new(1, false), [9] = new(1, false),
                [10] = new(3, false), [1001] = new(300, true),
            };
    }
}
