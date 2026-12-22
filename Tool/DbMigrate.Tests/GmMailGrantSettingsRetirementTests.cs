using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate.Tests;

/// <summary>Schema 115 to 116: the GM mail per-item grant ceilings are retired, and a ceiling an operator saved survives as a grant cap.</summary>
public sealed class GmMailGrantSettingsRetirementTests
{
    /// <summary>The table as schema 115 declared it: the current shape no longer has it, so a test builds it itself.</summary>
    private const string GrantSettingsTable = """
        CREATE TABLE gm_mail_grant_settings(
            id INTEGER PRIMARY KEY CHECK(id=1),
            revision INTEGER NOT NULL CHECK(revision>=1),
            input TEXT NOT NULL,
            updated_at INTEGER NOT NULL,
            updated_by TEXT NOT NULL
        );

        """;

    [Fact]
    public void Version_115_upgrade_drops_the_ceiling_table_and_keeps_every_mail_ledger()
    {
        var path = Unversioned.NewPath("gm-mail-grant-limits-v115");
        var fresh = Unversioned.NewPath("gm-mail-grant-limits-fresh");
        try
        {
            _ = Unversioned.Open(fresh);
            _ = Unversioned.Open(path);
            Execute(path, GrantSettingsTable + """
                INSERT INTO gm_mail_grant_settings VALUES(1,3,'{"limits":[{"itemId":3,"maximumCount":10}]}',1800000000000,'admin');
                PRAGMA user_version=115;
                INSERT INTO accounts(account_id,m_id) VALUES(7,'kept');
                INSERT INTO characters(character_id,account_id,name) VALUES(71,7,'alive');
                INSERT INTO gm_administrators(id,login_name,password_record,enabled,permissions) VALUES(1,'admin','record',1,15);
                INSERT INTO gm_mail_operations(administrator_id,request_id,payload_hash,committed_at,receipt) VALUES(1,'abc','hash',1800000000000,'{}');
                INSERT INTO auction_restock_settings VALUES(1,3,'{"Enabled":true}',1800000000000,'admin');
                """);
            const string operations = "SELECT administrator_id,request_id,payload_hash,committed_at FROM gm_mail_operations ORDER BY request_id";
            var before = Rows(path, operations);

            var migrated = Migrator.Migrate(path, backup: false);

            Assert.Equal((115L, (long)CharacterDatabaseSchema.Version), (migrated.From, migrated.To));
            Assert.Equal(ShapeOf(fresh), ShapeOf(path));
            Assert.Empty(Rows(path, "SELECT name FROM sqlite_master WHERE name='gm_mail_grant_settings';"));
            // The saved ceiling had no settings row to fold into here, so the item rules stay as they were.
            Assert.Equal(before, Rows(path, operations));
            Assert.Equal(["3|{\"Enabled\":true}|admin"], Rows(path, "SELECT revision,input,updated_by FROM auction_restock_settings WHERE id=1"));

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

    /// <summary>The table was never saved to in production, so an empty one retires without touching the item rules.</summary>
    [Fact]
    public void An_empty_ceiling_table_leaves_the_per_item_rules_as_they_were()
    {
        var path = Unversioned.NewPath("gm-mail-grant-limits-empty");
        try
        {
            _ = Unversioned.Open(path);
            Execute(path, GrantSettingsTable + """
                INSERT INTO player_portal_settings(id,enabled,cera_enabled,mail_enabled,cera_per_grant,cera_per_day,token_cera_per_grant,
                    token_cera_per_day,mail_gold_per_mail,mails_per_day,revision,item_overrides)
                VALUES(1,1,1,1,0,0,0,0,0,0,44,'[{"itemId":3037,"allowed":true,"maxPerMail":null}]');
                INSERT INTO gm_mail_grant_settings VALUES(1,1,'{"limits":[]}',1800000000000,'admin');
                PRAGMA user_version=115;
                """);
            var rules = Rows(path, "SELECT item_overrides FROM player_portal_settings WHERE id=1");

            _ = Migrator.Migrate(path, backup: false);

            Assert.Equal(rules, Rows(path, "SELECT item_overrides FROM player_portal_settings WHERE id=1"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    /// <summary>
    /// A saved ceiling becomes the single per-mail cap of its item's rule. An item that already has a rule keeps the
    /// tighter of the two numbers, because both of them cap the same mail; an item without one gets a rule that forbids
    /// the player's claim rather than widening it.
    /// </summary>
    [Fact]
    public void A_saved_ceiling_survives_as_the_cap_of_its_item_rule()
    {
        var path = Unversioned.NewPath("gm-mail-grant-limits-folded");
        try
        {
            _ = Unversioned.Open(path);
            Execute(path, GrantSettingsTable + """
                INSERT INTO player_portal_settings(id,enabled,cera_enabled,mail_enabled,cera_per_grant,cera_per_day,token_cera_per_grant,
                    token_cera_per_day,mail_gold_per_mail,mails_per_day,revision,item_overrides)
                VALUES(1,1,1,1,0,0,0,0,0,0,44,'[{"itemId":3037,"allowed":true,"maxPerMail":25}]');
                INSERT INTO gm_mail_grant_settings VALUES(1,2,'{"Limits":[{"ItemId":3037,"MaximumCount":5000},{"ItemId":3,"MaximumCount":10}]}',1800000000000,'admin');
                PRAGMA user_version=115;
                """);

            _ = Migrator.Migrate(path, backup: false);

            Assert.Equal("""[{"itemId":3,"allowed":false,"maxPerMail":10},{"itemId":3037,"allowed":true,"maxPerMail":25}]""",
                Scalar(path, "SELECT item_overrides FROM player_portal_settings WHERE id=1;"));
            // The portal's own settings, other than the rules, are untouched.
            Assert.Equal("44", Scalar(path, "SELECT revision FROM player_portal_settings WHERE id=1;"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    /// <summary>A document nobody can parse, or a database without a settings row, retires the table without inventing rules.</summary>
    [Fact]
    public void A_ceiling_document_that_cannot_be_folded_is_dropped_with_the_table()
    {
        foreach (var (name, seed) in new (string, string)[]
        {
            ("unreadable", GrantSettingsTable + """
                INSERT INTO player_portal_settings(id,enabled,cera_enabled,mail_enabled,cera_per_grant,cera_per_day,token_cera_per_grant,
                    token_cera_per_day,mail_gold_per_mail,mails_per_day,revision,item_overrides)
                VALUES(1,1,1,1,0,0,0,0,0,0,44,'[]');
                INSERT INTO gm_mail_grant_settings VALUES(1,2,'not json',1800000000000,'admin');
                """),
            ("no settings row", GrantSettingsTable + """
                INSERT INTO gm_mail_grant_settings VALUES(1,2,'{"Limits":[{"ItemId":3,"MaximumCount":10}]}',1800000000000,'admin');
                """),
        })
        {
            var path = Unversioned.NewPath($"gm-mail-grant-limits-{name}");
            try
            {
                _ = Unversioned.Open(path);
                Execute(path, seed + "PRAGMA user_version=115;");

                _ = Migrator.Migrate(path, backup: false);

                Assert.Empty(Rows(path, "SELECT name FROM sqlite_master WHERE name='gm_mail_grant_settings';"));
                Assert.Equal(name == "unreadable" ? "[]" : "",
                    Scalar(path, "SELECT COALESCE((SELECT item_overrides FROM player_portal_settings WHERE id=1),'');"));
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                File.Delete(path);
            }
        }
    }

    private static string Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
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
