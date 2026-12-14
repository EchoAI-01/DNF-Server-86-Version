using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate.Tests;

[Trait("Category", "Unit")]
public sealed class AccountCeraPurchaseGroupsMigrationTests
{
    [Fact]
    public void Migrating_from_v106_adds_account_cera_purchase_groups_and_preserves_existing_accounts()
    {
        var path = Unversioned.NewPath("account-cera-purchase-groups");
        try
        {
            _ = Unversioned.Open(path);
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE account_cera_purchase_groups;
                INSERT INTO accounts(account_id, m_id, cera) VALUES(42, 'capsule-user', 19800);
                PRAGMA user_version=106;
                """;
            command.ExecuteNonQuery();

            var migrated = Migrator.Migrate(path, backup: false);
            Assert.Equal((106L, (long)CharacterDatabaseSchema.Version), (migrated.From, migrated.To));

            command.CommandText = "SELECT cera FROM accounts WHERE account_id=42";
            Assert.Equal(19800L, command.ExecuteScalar());

            command.CommandText = "INSERT INTO account_cera_purchase_groups(account_id, group_id, purchased_at) VALUES(42, 70052, 1734000000)";
            Assert.Equal(1, command.ExecuteNonQuery());

            command.CommandText = "SELECT group_id FROM account_cera_purchase_groups WHERE account_id=42";
            Assert.Equal(70052L, command.ExecuteScalar());

            command.CommandText = "INSERT INTO account_cera_purchase_groups(account_id, group_id, purchased_at) VALUES(42, 0, 1734000000)";
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
