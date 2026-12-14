using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.PremiumContracts.Features;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Accounts;

internal sealed class CrystalContractDomainService(ISelectedSessionDomainService sessions,
    IPremiumServiceDomainService premiums,
    ICharacterConditionTable conditions) : ICrystalContractDomainService
{
    public async ValueTask<bool> SelectAsync(SelectedSessionIdentity session, byte mode, byte selection, CancellationToken ct)
    {
        if (!await CrystalContract.CanSelectAsync(sessions, premiums, session, mode, selection, ct))
            return false;
        await conditions.SaveCrystalSelectionAsync(session.CharacterId, mode, selection, ct);
        return true;
    }
}
