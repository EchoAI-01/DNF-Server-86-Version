using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Abstractions.Persistence;

public interface IAccountCeraPurchaseGroupTable
{
    ValueTask<IReadOnlyList<int>> ReadAsync(AccountId accountId, CancellationToken ct);
    ValueTask<bool> TryRecordAsync(AccountId accountId, int groupId, long purchasedAtUnixSeconds, CancellationToken ct);
}
