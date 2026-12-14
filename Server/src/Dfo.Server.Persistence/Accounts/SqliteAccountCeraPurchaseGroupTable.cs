using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Accounts;

internal sealed class SqliteAccountCeraPurchaseGroupTable(SqliteDatabase database) : IAccountCeraPurchaseGroupTable
{
    public ValueTask<IReadOnlyList<int>> ReadAsync(AccountId accountId, CancellationToken ct) =>
        database.ReadAllAsync(
            "SELECT group_id FROM account_cera_purchase_groups WHERE account_id=$owner ORDER BY group_id",
            p => p.AddWithValue("$owner", accountId.Value),
            r => r.GetInt32(0),
            ct);

    public async ValueTask<bool> TryRecordAsync(AccountId accountId, int groupId, long purchasedAtUnixSeconds, CancellationToken ct) =>
        await database.ExecuteAsync(
            "INSERT INTO account_cera_purchase_groups(account_id,group_id,purchased_at) VALUES($owner,$group,$at) ON CONFLICT(account_id,group_id) DO NOTHING",
            p =>
            {
                p.AddWithValue("$owner", accountId.Value);
                p.AddWithValue("$group", groupId);
                p.AddWithValue("$at", purchasedAtUnixSeconds);
            },
            ct).ConfigureAwait(false) == 1;
}
