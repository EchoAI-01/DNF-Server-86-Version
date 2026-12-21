using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate.Tests;

/// <summary>Schema 114 to 115: the GM mail per-item grant ceilings arrive unconfigured, and everything already there stays as it was.</summary>
public sealed class GmMailGrantSettingsMigrationTests
{
    [Fact]
    public void Version_114_upgrade_adds_an_empty_ceiling_document_and_keeps_every_mail_ledger()
    {
        var path = Unversioned.NewPath("gm-mail-grant-limits-v114");
        var fresh = Unversioned.NewPath("gm-mail-grant-limits-fresh");
        try
        {
            _ = Unversioned.Open(fresh);
            _ = Unversioned.Open(path);
            Execute(path, """
                DROP TABLE gm_mail_grant_settings;
                PRAGMA user_version=114;
                INSERT INTO accounts(account_id,m_id) VALUES(7,'kept');
                INSERT INTO characters(character_id,account_id,name) VALUES(71,7,'alive');
                INSERT INTO gm_administrators(id,login_name,password_record,enabled,permissions) VALUES(1,'admin','record',1,15);
                INSERT INTO gm_mail_operations(administrator_id,request_id,payload_hash,committed_at,receipt) VALUES(1,'abc','hash',1800000000000,'{}');
                INSERT INTO auction_restock_settings VALUES(1,3,'{"Enabled":true}',1800000000000,'admin');
                """);
            const string operations = "SELECT administrator_id,request_id,payload_hash,committed_at FROM gm_mail_operations ORDER BY request_id";
            var before = Rows(path, operations);
            var restock = Rows(path, "SELECT revision,input,updated_by FROM auction_restock_settings WHERE id=1");

            var migrated = Migrator.Migrate(path, backup: false);

            Assert.Equal((114L, (long)CharacterDatabaseSchema.Version), (migrated.From, migrated.To));
            Assert.Equal(ShapeOf(fresh), ShapeOf(path));
            Assert.Equal(0, Scalar(path, "SELECT COUNT(*) FROM gm_mail_grant_settings"));
            Assert.Equal(before, Rows(path, operations));
            Assert.Equal(restock, Rows(path, "SELECT revision,input,updated_by FROM auction_restock_settings WHERE id=1"));

            var again = Migrator.Migrate(path, backup: false);
            Assert.Equal(again.From, again.To);
            Assert.Null(again.Backup);
            Assert.Equal(ShapeOf(fresh), ShapeOf(path));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
            File.Delete(fresh);
        }
    }

    /// <summary>A database from a build that already stamped 115 keeps a ceiling document an operator saved.</summary>
    [Fact]
    public void The_step_leaves_a_database_that_already_has_the_table_and_its_document_as_it_was()
    {
        var path = Unversioned.NewPath("gm-mail-grant-limits-current");
        try
        {
            _ = Unversioned.Open(path);
            Execute(path, "INSERT INTO gm_mail_grant_settings VALUES(1,4,'{\"Limits\":[{\"ItemId\":3,\"MaximumCount\":10}]}',1800000000000,'admin');");
            var shape = ShapeOf(path);

            using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                connection.Open();
                GmMailGrantSettingsUpgrade.Apply(connection);
                GmMailGrantSettingsUpgrade.Apply(connection);
            }

            Assert.Equal(shape, ShapeOf(path));
            Assert.Equal(4, Scalar(path, "SELECT revision FROM gm_mail_grant_settings WHERE id=1"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    private static long Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string[] Rows(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount)
                .Select(i => reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
        return [.. rows];
    }

    /// <summary>Every table's columns, every index and every trigger, in a fixed order (as in <see cref="SchemaVersionTests"/>).</summary>
    private static string[] ShapeOf(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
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
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        _ = command.ExecuteNonQuery();
    }
}
