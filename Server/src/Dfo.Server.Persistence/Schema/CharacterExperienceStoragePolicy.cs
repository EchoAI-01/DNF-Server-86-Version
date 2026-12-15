using System.Globalization;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Persistence.Database;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Schema;

internal sealed class CharacterExperienceStoragePolicy(SqliteDatabase database) : ICharacterExperienceStoragePolicy
{
    public async ValueTask InstallAsync(CharacterExperienceScale scale, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scale);
        // Schema setup owns this transaction, like CharacterDatabaseSchema.Ensure. No game use case is running.
        if (database.Session is { } session)
        {
            await session.ExclusiveAsync((connection, token) => InstallAsync(connection, scale, token), ct).ConfigureAwait(false);
            return;
        }
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await InstallAsync(connection, scale, ct).ConfigureAwait(false);
    }

    private static async ValueTask InstallAsync(SqliteConnection connection, CharacterExperienceScale scale, CancellationToken ct)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var maximum = scale.MaximumExperience.ToString(CultureInfo.InvariantCulture);
        // Keep the archive thresholds in one SQL literal. Expanding a CASE per level in
        // every projection made SQLite compile hundreds of branches on each exp write.
        var thresholds = string.Join(",", scale.Thresholds.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        var level = $"SELECT 1 + count(*) FROM json_each('[{thresholds}]') WHERE value <= characters.exp";
        var newLevel = $"SELECT 1 + count(*) FROM json_each('[{thresholds}]') WHERE value <= NEW.exp";
        command.CommandText = $"""
            DROP TRIGGER IF EXISTS character_exp_insert_guard;
            DROP TRIGGER IF EXISTS character_exp_update_guard;
            DROP TRIGGER IF EXISTS character_level_insert_projection;
            DROP TRIGGER IF EXISTS character_level_update_projection;
            UPDATE characters SET exp=CAST(MIN({maximum},MAX(0,exp)) AS INTEGER)
            WHERE exp<0 OR exp>{maximum} OR typeof(exp)<>'integer';
            UPDATE characters SET level=({level}),highest_level=MAX(highest_level,level,({level}))
            WHERE level<>({level}) OR highest_level<level;
            CREATE TRIGGER character_exp_insert_guard BEFORE INSERT ON characters
            WHEN typeof(NEW.exp)<>'integer' OR NEW.exp<0 OR NEW.exp>{maximum}
            BEGIN SELECT RAISE(ABORT,'Character experience outside playable range'); END;
            CREATE TRIGGER character_exp_update_guard BEFORE UPDATE OF exp ON characters
            WHEN typeof(NEW.exp)<>'integer' OR NEW.exp<0 OR NEW.exp>{maximum}
            BEGIN SELECT RAISE(ABORT,'Character experience outside playable range'); END;
            CREATE TRIGGER character_level_insert_projection AFTER INSERT ON characters
            WHEN NEW.level<>({newLevel}) OR NEW.highest_level<NEW.level
            BEGIN
                UPDATE characters SET level=({level}),highest_level=MAX(highest_level,({level}))
                WHERE character_id=NEW.character_id;
            END;
            CREATE TRIGGER character_level_update_projection AFTER UPDATE OF exp,level ON characters
            WHEN NEW.level<>({newLevel}) OR NEW.highest_level<NEW.level
            BEGIN
                UPDATE characters SET level=({level}),highest_level=MAX(highest_level,({level}))
                WHERE character_id=NEW.character_id;
            END;
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        transaction.Commit();
    }
}
