using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate.Tests;

[Trait("Category", "Unit")]
public sealed class ItemSlotForeignKeyMigrationTests
{
    private const string LegacyV108ItemSlotsDdl = """
        DROP INDEX IF EXISTS idx_item_slots_core;
        DROP TABLE item_slots;
        CREATE TABLE item_slots ( owner_scope TEXT NOT NULL CHECK (owner_scope IN ('character', 'account')), owner_id INTEGER NOT NULL, list_type INTEGER NOT NULL, slot_index INTEGER NOT NULL, kind TEXT NOT NULL CHECK (kind IN ('world', 'template')), id INTEGER NOT NULL, core_uid INTEGER NOT NULL, count INTEGER NOT NULL, UNIQUE(owner_scope, owner_id, list_type, slot_index), CONSTRAINT slot_count_is_positive CHECK (count > 0), CONSTRAINT world_slot_holds_exactly_one CHECK (kind <> 'world' OR count = 1), CONSTRAINT world_slot_names_its_own_row CHECK (kind <> 'world' OR core_uid = id) );
        CREATE INDEX idx_item_slots_core ON item_slots(core_uid);
        PRAGMA user_version=108;
        """;

    [Fact]
    public void Version_one_hundred_eight_adds_item_slots_foreign_key_and_preserves_existing_items()
    {
        var path = Unversioned.NewPath("item-slots-fk-v108");
        try
        {
            _ = Unversioned.Open(path);
            var freshShape = ShapeOf(path);

            Execute(path, LegacyV108ItemSlotsDdl + """
                INSERT INTO items(item_uid,item_core) VALUES(10,zeroblob(82)),(11,zeroblob(82));
                INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
                VALUES('character',1,0,3,'template',8474,10,5),
                      ('account',1,12,0,'world',11,11,1);
                """);

            var migrated = Migrator.Migrate(path, backup: false);
            Assert.Equal((108L, (long)CharacterDatabaseSchema.Version), (migrated.From, migrated.To));
            Assert.Equal(freshShape, ShapeOf(path));
            Assert.True(HasItemForeignKey(path));
            Assert.Equal(5L, Scalar(path, "SELECT count FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=3 AND core_uid=10"));
            Assert.Equal(1L, Scalar(path, "SELECT count FROM item_slots WHERE owner_scope='account' AND owner_id=1 AND list_type=12 AND slot_index=0 AND core_uid=11"));

            // Foreign key is now enforced for both orphan inserts and referenced parent deletion.
            var insertRefusal = Assert.Throws<SqliteException>(() =>
                Execute(path, "INSERT INTO item_slots VALUES('character',1,0,4,'template',8474,8474,1)"));
            Assert.Equal(787, insertRefusal.SqliteExtendedErrorCode);

            var deleteRefusal = Assert.Throws<SqliteException>(() =>
                Execute(path, "DELETE FROM items WHERE item_uid=10"));
            Assert.Equal(787, deleteRefusal.SqliteExtendedErrorCode);

            // Re-running migration is a no-op.
            Assert.Null(Migrator.Migrate(path).Backup);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public void Version_one_hundred_eight_refuses_migration_without_deleting_orphan_slot_rows()
    {
        var path = Unversioned.NewPath("item-slots-fk-orphan-v108");
        try
        {
            _ = Unversioned.Open(path);

            Execute(path, LegacyV108ItemSlotsDdl + """
                INSERT INTO items(item_uid,item_core) VALUES(10,zeroblob(82));
                INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
                VALUES('character',1,0,65,'template',8474,10,2),
                      ('character',1,0,3,'template',8474,8474,1);
                """);

            var failure = Assert.Throws<InvalidDataException>(() => Migrator.Migrate(path, backup: false));
            Assert.Contains("character:1", failure.Message, StringComparison.Ordinal);
            Assert.Contains("slot 3", failure.Message, StringComparison.Ordinal);
            Assert.Contains("core_uid=8474", failure.Message, StringComparison.Ordinal);

            // Schema version remains 108 and zero rows (neither valid nor orphan) are modified or deleted.
            Assert.Equal(108L, Scalar(path, "PRAGMA user_version"));
            Assert.Equal(2L, Scalar(path, "SELECT COUNT(*) FROM item_slots"));
            Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=3 AND core_uid=8474"));
            Assert.Equal(1L, Scalar(path, "SELECT COUNT(*) FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=65 AND core_uid=10"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private static bool HasItemForeignKey(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return ItemSlotForeignKeyUpgrade.HasItemForeignKey(connection, null);
    }

    private static string[] ShapeOf(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        var shape = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.name||'.'||c.name||':'||c.type||':'||c."notnull"||':'||IFNULL(c.dflt_value,'')||':'||c.pk
            FROM sqlite_master m JOIN pragma_table_info(m.name) c
            WHERE m.type='table' AND m.name NOT LIKE 'sqlite_%'
            UNION ALL
            SELECT m.type||' '||m.name||' on '||m.tbl_name||': '||IFNULL(m.sql,'')
            FROM sqlite_master m WHERE m.type IN ('index','trigger')
            ORDER BY 1;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read()) shape.Add(reader.GetString(0));
        return [.. shape];
    }

    private static void Execute(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
