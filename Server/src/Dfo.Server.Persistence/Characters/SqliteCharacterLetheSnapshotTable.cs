using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Characters;

internal sealed class SqliteCharacterLetheSnapshotTable(SqliteDatabase database) : ICharacterLetheSnapshotTable
{
    private const int ExtraValuesBound = 1024;

    public async ValueTask<IReadOnlyList<CharacterLetheSnapshotPageRow>> ReadPagesAsync(
        CharacterId characterId, CancellationToken cancellationToken)
    {
        var pages = await database.ReadAllAsync(
            "SELECT page_index, captured_at_utc_ticks FROM character_lethe_snapshot_pages "
            + "WHERE character_id=@cid ORDER BY page_index",
            p => p.AddWithValue("@cid", characterId.Value),
            reader => (PageIndex: reader.GetInt32(0), CapturedAt: reader.GetInt64(1)),
            cancellationToken).ConfigureAwait(false);
        if (pages.Count == 0)
            return [];

        var skills = await database.ReadAllAsync(
            "SELECT page_index, slot, skill_id, level, extra_values FROM character_lethe_snapshot_skills "
            + "WHERE character_id=@cid ORDER BY page_index, slot",
            p => p.AddWithValue("@cid", characterId.Value),
            reader => new CharacterLetheSnapshotSkillRow(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                EntryBlob.Bounded(reader, 4, ExtraValuesBound, "lethe snapshot extra values", allowNull: true)),
            cancellationToken).ConfigureAwait(false);

        var byPage = skills.GroupBy(row => row.PageIndex)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<CharacterLetheSnapshotSkillRow>)group.ToArray());

        return pages.Select(page => new CharacterLetheSnapshotPageRow(
            page.PageIndex,
            page.CapturedAt,
            byPage.GetValueOrDefault(page.PageIndex, []))).ToArray();
    }

    public async ValueTask<bool> HasAnyPageAsync(CharacterId characterId, CancellationToken cancellationToken)
    {
        var found = await database.ReadAllAsync(
            "SELECT 1 FROM character_lethe_snapshot_pages WHERE character_id=@cid LIMIT 1",
            p => p.AddWithValue("@cid", characterId.Value),
            _ => 1,
            cancellationToken).ConfigureAwait(false);
        return found.Count > 0;
    }

    public async ValueTask<bool> TryInsertPageAsync(
        CharacterId characterId,
        int pageIndex,
        long capturedAtUtcTicks,
        IReadOnlyList<CharacterLetheSnapshotSkillRow> skills,
        CancellationToken cancellationToken)
    {
        var inserted = await database.ExecuteAsync(
            """
            INSERT OR IGNORE INTO character_lethe_snapshot_pages (character_id, page_index, captured_at_utc_ticks)
            VALUES (@cid, @page, @capturedAt);
            """,
            p =>
            {
                p.AddWithValue("@cid", characterId.Value);
                p.AddWithValue("@page", pageIndex);
                p.AddWithValue("@capturedAt", capturedAtUtcTicks);
            },
            cancellationToken).ConfigureAwait(false);
        if (inserted == 0)
            return false;

        foreach (var skill in skills)
        {
            _ = await database.ExecuteAsync(
                """
                INSERT INTO character_lethe_snapshot_skills (character_id, page_index, slot, skill_id, level, extra_values)
                VALUES (@cid, @page, @slot, @skill, @level, @extra);
                """,
                p =>
                {
                    p.AddWithValue("@cid", characterId.Value);
                    p.AddWithValue("@page", pageIndex);
                    p.AddWithValue("@slot", skill.Slot);
                    p.AddWithValue("@skill", skill.SkillId);
                    p.AddWithValue("@level", skill.Level);
                    p.AddWithValue("@extra", skill.ExtraValues is { Length: > 0 } ? skill.ExtraValues : DBNull.Value);
                },
                cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    public async ValueTask DeleteAllPagesAsync(CharacterId characterId, CancellationToken cancellationToken) =>
        _ = await database.ExecuteAsync(
            "DELETE FROM character_lethe_snapshot_pages WHERE character_id=@cid",
            p => p.AddWithValue("@cid", characterId.Value),
            cancellationToken).ConfigureAwait(false);

    public async ValueTask<LetheContractNotice?> FindPendingNoticeAsync(
        CharacterId characterId, CancellationToken cancellationToken)
    {
        var rows = await database.ReadAllAsync(
            "SELECT notice_kind, notice_param FROM character_lethe_notices WHERE character_id=@cid",
            p => p.AddWithValue("@cid", characterId.Value),
            reader =>
            {
                var kind = (LetheContractNoticeKind)checked((byte)reader.GetInt32(0));
                var param = checked((byte)reader.GetInt32(1));
                return new LetheContractNotice(kind, kind == LetheContractNoticeKind.SnapshotCaptured ? param : null);
            },
            cancellationToken).ConfigureAwait(false);
        return rows.Count > 0 ? rows[0] : null;
    }

    public async ValueTask SavePendingNoticeAsync(
        CharacterId characterId, LetheContractNotice notice, CancellationToken cancellationToken) =>
        _ = await database.ExecuteAsync(
            """
            INSERT INTO character_lethe_notices (character_id, notice_kind, notice_param)
            VALUES (@cid, @kind, @param)
            ON CONFLICT(character_id) DO UPDATE SET notice_kind=@kind, notice_param=@param;
            """,
            p =>
            {
                p.AddWithValue("@cid", characterId.Value);
                p.AddWithValue("@kind", (int)notice.Kind);
                p.AddWithValue("@param", (int)(notice.PageIndex ?? 0));
            },
            cancellationToken).ConfigureAwait(false);

    public async ValueTask DeletePendingNoticeAsync(CharacterId characterId, CancellationToken cancellationToken) =>
        _ = await database.ExecuteAsync(
            "DELETE FROM character_lethe_notices WHERE character_id=@cid",
            p => p.AddWithValue("@cid", characterId.Value),
            cancellationToken).ConfigureAwait(false);
}
