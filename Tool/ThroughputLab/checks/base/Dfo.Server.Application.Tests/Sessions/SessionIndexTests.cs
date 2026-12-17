using Dfo.Server.Data.World;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Sessions;

public sealed class SessionIndexTests
{
    [Fact]
    public void Replacement_revocation_and_stale_release_leave_no_alias()
    {
        var sessions = TestSessions.Directory(out var state);
        var original = sessions.InWorld(state, new(3), new(13), "c-1");
        var other = sessions.InWorld(state, new(4), new(14), "c-2");
        AssertFound(original);
        AssertFound(other);
        var pending = sessions.Selected(state, original.AccountId, new(15), "new");
        Assert.Null(sessions.FindByConnection(original.ConnectionId));
        Assert.Null(sessions.FindByCharacter(original.CharacterId));
        Assert.Null(sessions.FindByWireUserId(original.WireUserId));
        Assert.False(sessions.TryGetInWorld(pending.CharacterId, out _));
        Assert.Equal(pending, sessions.FindByCharacter(pending.CharacterId));
        TestGameplay.Run(() =>
        {
            Assert.False(sessions.ReleaseExact(original));
            sessions.EnterWorld(pending);
        });
        AssertFound(pending);
        TestGameplay.Run(() =>
        {
            var conflict = SelectedSessionIdentity.Create(new(4), pending.CharacterId, other.ConnectionId, 5, 10011);
            Assert.Throws<InvalidOperationException>(() => sessions.Select(conflict));
        });
        AssertFound(pending);
        AssertFound(other);
        TestGameplay.Run(() => Assert.True(state.TryDisconnectConnection(pending.ConnectionId)));
        Assert.False(sessions.TryGetInWorld(pending.CharacterId, out _));
        Assert.False(sessions.TryGetInWorld(pending.WireUserId, out _));
        Assert.False(sessions.TryGetInWorld(pending.ConnectionId, out _));
        Assert.Equal(pending, sessions.FindByConnection(pending.ConnectionId));
        TestGameplay.Run(() => Assert.True(sessions.ReleaseExact(pending)));
        Assert.Null(sessions.FindByConnection(pending.ConnectionId));
        Assert.Null(sessions.FindByCharacter(pending.CharacterId));
        Assert.Null(sessions.FindByWireUserId(pending.WireUserId));
        AssertFound(other);

        void AssertFound(SelectedSessionIdentity session)
        {
            Assert.True(sessions.TryGetInWorld(session.CharacterId, out var character));
            Assert.True(sessions.TryGetInWorld(session.WireUserId, out var wire));
            Assert.True(sessions.TryGetInWorld(session.ConnectionId, out var bound));
            Assert.Equal(session, character);
            Assert.Equal(session, wire);
            Assert.Equal(session, bound);
        }
    }
}
