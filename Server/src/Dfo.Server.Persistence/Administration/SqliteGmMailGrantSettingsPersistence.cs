using Dfo.Server.Abstractions.Administration;
using Dfo.Server.Data.Administration;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Administration;

/// <summary>The one-row <c>gm_mail_grant_settings</c> table: the per-item ceilings are stored as one JSON document.</summary>
internal sealed class SqliteGmMailGrantSettingsPersistence(SqliteDatabase database) : IGmMailGrantSettingsPersistence
{
    public async ValueTask AcquireWriteAsync(CancellationToken token) =>
        _ = await database.ExecuteAsync("UPDATE gm_mail_grant_settings SET revision=revision WHERE 0;", _ => { }, token);

    public ValueTask<GmMailGrantSettingsDocument?> ReadAsync(CancellationToken token) =>
        database.ReadFirstAsync("SELECT revision,input,updated_at,updated_by FROM gm_mail_grant_settings WHERE id=1;", _ => { },
            r => new GmMailGrantSettingsDocument(r.GetInt64(0), r.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)), r.GetString(3)), token);

    public async ValueTask<bool> SaveAsync(long expectedRevision, string input, DateTimeOffset at, string actor, CancellationToken token) =>
        await database.ExecuteAsync("""
            INSERT INTO gm_mail_grant_settings(id,revision,input,updated_at,updated_by)
            SELECT 1,1,@input,@at,@actor WHERE @revision=0 ON CONFLICT(id) DO NOTHING;
            UPDATE gm_mail_grant_settings SET revision=revision+1,input=@input,updated_at=@at,updated_by=@actor
            WHERE id=1 AND revision=@revision AND @revision>0;
            """, p =>
        {
            p.AddWithValue("@revision", expectedRevision);
            p.AddWithValue("@input", input);
            p.AddWithValue("@at", at.ToUnixTimeMilliseconds());
            p.AddWithValue("@actor", actor);
        }, token).ConfigureAwait(false) == 1;
}
