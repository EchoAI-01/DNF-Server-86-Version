using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DbMigrate;

/// <summary>Retires the one-row GM mail per-item grant ceiling table (schema 115 to 116).</summary>
/// <remarks>
/// The player portal's per-item rules took the ceilings over: an item's own carry limit is now what a mail obeys by
/// default, and a ceiling an operator configured survives as that item's single per-mail cap. That cap is the same one
/// a player's self-service mail obeys, so a rule that already carried a smaller cap keeps the smaller of the two — the
/// merge never widens what a player may mail themselves. A ceiling whose item has no rule yet gets a rule that forbids
/// the player's claim, for the same reason; the rule is visible on the portal page and an administrator can open it
/// again. A ceiling can only be folded into a settings row that exists, which is the only case a database that
/// configured ceilings can be in.
/// </remarks>
internal static class GmMailGrantSettingsRetirement
{
    /// <summary>Reads both spellings of the stored document, so a row written by hand still folds.</summary>
    private static readonly JsonSerializerOptions Read = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The shape the server writes the per-item rules in, so a folded rule reads back like any other.</summary>
    private static readonly JsonSerializerOptions Write = new(JsonSerializerDefaults.Web);

    private sealed record Ceiling(int ItemId, int MaximumCount);
    private sealed record Document(IReadOnlyList<Ceiling>? Limits);
    private sealed record ItemRule(int ItemId, bool Allowed, int? MaxPerMail);

    internal static void Apply(SqliteConnection connection)
    {
        // A database that never ran the build which added the table has nothing to retire.
        if (!Shape.HasTable(connection, null, "gm_mail_grant_settings")) return;
        using var transaction = connection.BeginTransaction();
        var ceilings = Ceilings(connection, transaction);
        // A ceiling belongs to an item's rule, so it can only survive where the settings row that holds the rules exists.
        if (ceilings.Count > 0 && ReadOverrides(connection, transaction) is { } stored)
            Fold(connection, transaction, ceilings, stored);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DROP TABLE gm_mail_grant_settings;";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static List<Ceiling> Ceilings(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT input FROM gm_mail_grant_settings WHERE id=1;";
        if (command.ExecuteScalar() is not string input) return [];
        try
        {
            // A document nobody can parse was already ignored by the server, so nothing of it is worth keeping.
            return JsonSerializer.Deserialize<Document>(input, Read)?.Limits?.ToList() ?? [];
        }
        catch (JsonException) { return []; }
    }

    private static string? ReadOverrides(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!Shape.HasTable(connection, transaction, "player_portal_settings")) return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT item_overrides FROM player_portal_settings WHERE id=1;";
        return command.ExecuteScalar() as string;
    }

    private static void Fold(SqliteConnection connection, SqliteTransaction transaction, List<Ceiling> ceilings, string stored)
    {
        var rules = Rules(stored);
        foreach (var ceiling in ceilings)
        {
            var index = rules.FindIndex(rule => rule.ItemId == ceiling.ItemId);
            if (index < 0) rules.Add(new ItemRule(ceiling.ItemId, false, ceiling.MaximumCount));
            // Both numbers cap the same mail now, so the tighter one is the only one that keeps both promises.
            else rules[index] = rules[index] with
            {
                MaxPerMail = rules[index].MaxPerMail is { } existing ? Math.Min(existing, ceiling.MaximumCount) : ceiling.MaximumCount,
            };
        }
        // The server writes the rules in item order, so the folded document reads back exactly like a saved one.
        rules.Sort((left, right) => left.ItemId.CompareTo(right.ItemId));
        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = "UPDATE player_portal_settings SET item_overrides=@overrides WHERE id=1;";
        write.Parameters.AddWithValue("@overrides", JsonSerializer.Serialize(rules, Write));
        _ = write.ExecuteNonQuery();
    }

    /// <summary>The rules as the server reads them: a damaged document is no rules, exactly as it reads at runtime.</summary>
    private static List<ItemRule> Rules(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<ItemRule>>(json, Read) ?? []; }
        catch (JsonException) { return []; }
    }
}
