using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>Adds the one-row GM mail per-item grant ceiling document (schema 114 to 115).</summary>
/// <remarks>
/// The table is empty on an existing database; every item keeps the shared single-grant ceiling until a GM configures one.
/// </remarks>
internal static class GmMailGrantSettingsUpgrade
{
    internal static void Apply(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        CharacterDatabaseSchema.DeclareGmMailGrantSettings(connection, transaction);
        transaction.Commit();
    }
}
