using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate.Tests;

[Trait("Category", "Unit")]
public sealed class PotionBuffMigrationTests
{
    [Fact]
    public void Migrating_v107_preserves_the_old_effect_table_and_creates_empty_graded_buffs()
    {
        var path = Unversioned.NewPath("character-potion-buffs");
        try
        {
            _ = Unversioned.Open(path);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE character_potion_buffs;
                INSERT INTO accounts(account_id, m_id, cera) VALUES(42, 'potion-user', 123);
                PRAGMA user_version=107;
                """;
            command.ExecuteNonQuery();
            var result = Migrator.Migrate(path, backup: false);
            Assert.Equal((107L, (long)CharacterDatabaseSchema.Version), (result.From, result.To));
            command.CommandText = "SELECT COUNT(*) FROM character_potion_buffs";
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "SELECT COUNT(*) FROM character_timed_item_effects";
            Assert.Equal(0L, command.ExecuteScalar());
            command.CommandText = "SELECT cera FROM accounts WHERE account_id=42";
            Assert.Equal(123L, command.ExecuteScalar());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
