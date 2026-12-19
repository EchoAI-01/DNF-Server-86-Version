using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>Adds the one-row auction restock preset (schema 113 to 114).</summary>
/// <remarks>
/// The table is empty on an existing database; the application's configured fallback preset applies until a GM saves one.
/// </remarks>
internal static class AuctionRestockSettingsUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        CharacterDatabaseSchema.DeclareAuctionRestockSettings(connection, transaction);
        transaction.Commit();
    }
}
