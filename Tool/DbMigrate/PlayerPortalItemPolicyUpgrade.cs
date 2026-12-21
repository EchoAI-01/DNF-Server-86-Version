using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>
/// Adds the player portal's item-category switches and per-item exceptions (schema 109 to 110).
/// </summary>
/// <remarks>
/// Existing settings rows take equipment closed and material/consumable/quest/other open, and no per-item rules,
/// which matches the behavior before this migration. Columns are added only when missing so a database created in
/// the new shape passes through unchanged.
/// </remarks>
internal static class PlayerPortalItemPolicyUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        if (!Shape.HasTable(connection, transaction, "player_portal_settings"))
        {
            transaction.Commit();
            return;
        }
        AddColumnIfMissing(connection, transaction, "equipment_enabled",
            "ALTER TABLE player_portal_settings ADD COLUMN equipment_enabled INTEGER NOT NULL DEFAULT 0 CHECK(equipment_enabled IN(0,1));");
        AddColumnIfMissing(connection, transaction, "material_enabled",
            "ALTER TABLE player_portal_settings ADD COLUMN material_enabled INTEGER NOT NULL DEFAULT 1 CHECK(material_enabled IN(0,1));");
        AddColumnIfMissing(connection, transaction, "consumable_enabled",
            "ALTER TABLE player_portal_settings ADD COLUMN consumable_enabled INTEGER NOT NULL DEFAULT 1 CHECK(consumable_enabled IN(0,1));");
        AddColumnIfMissing(connection, transaction, "quest_enabled",
            "ALTER TABLE player_portal_settings ADD COLUMN quest_enabled INTEGER NOT NULL DEFAULT 1 CHECK(quest_enabled IN(0,1));");
        AddColumnIfMissing(connection, transaction, "other_enabled",
            "ALTER TABLE player_portal_settings ADD COLUMN other_enabled INTEGER NOT NULL DEFAULT 1 CHECK(other_enabled IN(0,1));");
        AddColumnIfMissing(connection, transaction, "item_overrides",
            "ALTER TABLE player_portal_settings ADD COLUMN item_overrides TEXT NOT NULL DEFAULT '[]';");
        transaction.Commit();
    }

    private static void AddColumnIfMissing(SqliteConnection connection, SqliteTransaction transaction, string column, string statement)
    {
        if (Shape.HasColumn(connection, transaction, "player_portal_settings", column)) return;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = statement;
        command.ExecuteNonQuery();
    }
}
