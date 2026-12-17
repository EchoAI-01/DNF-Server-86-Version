using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Persistence.Database;

/// <summary>Owner changes as the ledger's cache hears them; see <see cref="SqliteOwnerCache.StampOf"/>.</summary>
internal sealed class SqliteStoredOwnerChanges(SqliteDatabase database) : IStoredOwnerChanges
{
    public long? StampOf(CharacterId character, AccountId account) =>
        database.OwnerStamp(character.Value, account.Value);
}
