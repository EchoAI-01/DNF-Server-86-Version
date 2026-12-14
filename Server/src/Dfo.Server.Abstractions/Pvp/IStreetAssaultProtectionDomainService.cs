using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Pvp;

public interface IStreetAssaultProtectionDomainService
{
    ValueTask<bool> IsProtectedAsync(SelectedSessionIdentity session, CancellationToken ct);
    void RecordChallenge(SelectedSessionIdentity session);
    ItemUsability CanUsePeaceShout(SelectedSessionIdentity session);
}
