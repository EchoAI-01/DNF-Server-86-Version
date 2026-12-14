using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.Inventory;

internal sealed class CeraShopPurchaseGroupDomainService(IAccountCeraPurchaseGroupTable table)
    : ICeraShopPurchaseGroupDomainService
{
    public ValueTask<IReadOnlyList<int>> ReadAsync(AccountId accountId, CancellationToken cancellationToken) =>
        table.ReadAsync(accountId, cancellationToken);
}
