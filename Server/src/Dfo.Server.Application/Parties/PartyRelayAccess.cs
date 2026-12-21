using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Users;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Parties;

namespace Dfo.Server.Application.Parties;

internal sealed class PartyRelayAccess(IOnlineUserQueryDomainService online,
    ISelectedSessionDomainService sessions, PartyService parties, OnlineStateRegistry registry)
    : IPartyRelayAccess, IPartyRelayLoginDomainService, IPartyRelayEligibilityDomainService
{
    private sealed record Listener(int Port, Guid Instance);
    private volatile Listener? active;

    public void Listening(int? port) =>
        active = port is { } bound ? new(bound, Guid.NewGuid()) : null;

    public int? Issue(GameSessionIdentity session, int advertisedPort) =>
        active is { } listener && listener.Port == advertisedPort
            ? registry.IssueRelayIdentity(session, listener.Instance) : null;

    public GameSessionIdentity? Resolve(int identity, System.Net.IPAddress address) =>
        active is { } listener ? registry.ResolveRelayIdentity(identity, listener.Instance, address) : null;

    public bool IsCurrent(GameSessionIdentity session) =>
        online.TryGetByConnection(session.ConnectionId, out var user)
        && user is { AccountId: not null, Connection.EndpointKind: NetworkEndpointKind.Game }
        && user.SessionIdentity == session;

    public bool CanRelayLocalParty(PartySnapshot party)
    {
        if (active is not { } listener || party.Members.Length < 2)
            return false;
        foreach (var member in party.Members)
        {
            if (!sessions.TryGetInWorld(member.CharacterId, out var session)
                || session.AccountId != member.Character.AccountId || session.WireUserId != member.WireUserId
                || !online.TryGetByConnection(session.ConnectionId, out var user)
                || user?.CurrentCharacterId != member.CharacterId || user.AccountId != session.AccountId
                || !registry.HasLocalRelayGrant(user.SessionIdentity, listener.Instance))
                return false;
        }
        return active == listener;
    }

    public bool TryRoute(GameSessionIdentity sender, CharacterId destination,
        out CharacterId source, out GameSessionIdentity recipient, out PartyKey party)
    {
        source = default;
        recipient = default;
        party = default;
        if (destination.Value <= 0
            || !online.TryGetByConnection(sender.ConnectionId, out var owner)
            || owner?.SessionIdentity != sender || owner.CurrentCharacterId is not { } character
            || character == destination
            || parties.SharedParty(character, destination) is not { } shared
            || sessions.Find(shared.Target.AccountId) is not { } to || to.CharacterId != destination
            || !online.TryGetByConnection(to.ConnectionId, out var target)
            || target?.CurrentCharacterId != destination || target.AccountId != to.AccountId)
            return false;

        source = character;
        recipient = target.SessionIdentity;
        party = shared.Key;
        return true;
    }
}
