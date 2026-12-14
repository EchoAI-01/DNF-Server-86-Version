using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Abstractions.Inventory;

public interface ICeraShopPurchaseGroupDomainService
{
    ValueTask<IReadOnlyList<int>> ReadAsync(AccountId accountId, CancellationToken cancellationToken);
}
