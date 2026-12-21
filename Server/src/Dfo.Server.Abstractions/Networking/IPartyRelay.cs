using Dfo.Server.Data.Characters;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Parties;

namespace Dfo.Server.Abstractions.Networking;

/// <summary>Issues an in-memory identity only when the advertised relay is listening.</summary>
public interface IPartyRelayLoginDomainService
{
    int? Issue(GameSessionIdentity session, int advertisedPort);
}

/// <summary>Checks the game sessions and listener grants used for local peer selection.</summary>
public interface IPartyRelayEligibilityDomainService
{
    bool CanRelayLocalParty(PartySnapshot party);
}

/// <summary>Listener lifetime and read-only authorization. No party membership is cached on the transport.</summary>
public interface IPartyRelayAccess
{
    void Listening(int? port);
    GameSessionIdentity? Resolve(int identity, System.Net.IPAddress address);
    bool IsCurrent(GameSessionIdentity session);

    bool TryRoute(GameSessionIdentity sender, CharacterId destination,
        out CharacterId source, out GameSessionIdentity recipient, out PartyKey party);
}
