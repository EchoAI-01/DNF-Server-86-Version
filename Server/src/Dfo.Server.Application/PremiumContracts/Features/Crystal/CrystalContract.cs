using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class CrystalContract
{
    internal static readonly ContractId Id = new("crystal");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.CrystalContract,
        InitializationName: "晶之契约", SoldDirectly: true);

    internal static async ValueTask<bool> CanSelectAsync(ISelectedSessionDomainService sessions,
        IPremiumServiceDomainService premiums, SelectedSessionIdentity session, byte mode, byte selection,
        CancellationToken ct)
    {
        // Mode identifies the client UI origin. Selection 255 clears the current choice.
        if (mode > 1 || selection is > 5 and not 255 || !sessions.IsInWorld(session))
            return false;
        return await premiums.For(session.AccountId).IsActiveAsync(Definition.Service, ct).ConfigureAwait(false);
    }
}
