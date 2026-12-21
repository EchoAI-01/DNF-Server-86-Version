using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>Adds the player portal's cash-shop switch (schema 111 to 112).</summary>
/// <remarks>
/// Existing rows default to closed, preserving the behavior before this migration: cash-shop items and avatar
/// packages were never grantable through the portal. The column is added only when missing so a database created
/// in the new shape passes through unchanged.
/// </remarks>
internal static class PlayerPortalMallSwitchUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        if (!Shape.HasTable(connection, transaction, "player_portal_settings"))
        {
            transaction.Commit();
            return;
        }
        if (!Shape.HasColumn(connection, transaction, "player_portal_settings", "mall_enabled"))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "ALTER TABLE player_portal_settings ADD COLUMN mall_enabled INTEGER NOT NULL DEFAULT 0 CHECK(mall_enabled IN(0,1));";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
