using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>Enforces <c>item_slots.core_uid REFERENCES items(item_uid)</c> (schema 108 to 109).</summary>
internal static class ItemSlotForeignKeyUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        if (!Shape.HasTable(connection, transaction, "item_slots")
            || HasItemForeignKey(connection, transaction))
        {
            transaction.Commit();
            return;
        }

        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = """
                SELECT s.owner_scope, s.owner_id, s.list_type, s.slot_index, s.core_uid
                FROM item_slots s
                LEFT JOIN items i ON i.item_uid = s.core_uid
                WHERE i.item_uid IS NULL
                ORDER BY s.owner_scope, s.owner_id, s.list_type, s.slot_index
                LIMIT 1;
                """;
            using var reader = check.ExecuteReader();
            if (reader.Read())
            {
                throw new InvalidDataException(
                    $"item_slots contains orphan row ({reader.GetString(0)}:{reader.GetInt64(1)}, "
                    + $"list {reader.GetInt32(2)}, slot {reader.GetInt32(3)}, core_uid={reader.GetInt64(4)}) "
                    + "referencing a missing items row; migration was not applied.");
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DROP INDEX IF EXISTS idx_item_slots_core;
            ALTER TABLE item_slots RENAME TO item_slots_v108;
            """;
        command.ExecuteNonQuery();

        CharacterDatabaseSchema.DeclareItemSlots(connection, transaction);

        command.CommandText = """
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            SELECT owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count FROM item_slots_v108;
            DROP TABLE item_slots_v108;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    internal static bool HasItemForeignKey(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA foreign_key_list('item_slots');";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(2), "items", StringComparison.OrdinalIgnoreCase)
                && string.Equals(reader.GetString(3), "core_uid", StringComparison.OrdinalIgnoreCase)
                && string.Equals(reader.GetString(4), "item_uid", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
