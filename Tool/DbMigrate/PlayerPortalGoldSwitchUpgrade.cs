using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>Adds the player portal's separate gold-sending switch (schema 110 to 111).</summary>
/// <remarks>
/// Existing rows default to gold enabled, preserving the behavior before this migration. The column is added only
/// when missing so a database created in the new shape passes through unchanged.
/// </remarks>
internal static class PlayerPortalGoldSwitchUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        if (!Shape.HasTable(connection, transaction, "player_portal_settings"))
        {
            transaction.Commit();
            return;
        }
        if (!Shape.HasColumn(connection, transaction, "player_portal_settings", "gold_enabled"))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "ALTER TABLE player_portal_settings ADD COLUMN gold_enabled INTEGER NOT NULL DEFAULT 1 CHECK(gold_enabled IN(0,1));";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
