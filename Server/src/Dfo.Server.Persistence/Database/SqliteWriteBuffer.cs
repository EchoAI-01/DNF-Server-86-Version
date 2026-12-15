using System.Collections.Concurrent;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.DomainEvents;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>One database, one gameplay writer. Readers only see immutable committed batches.</summary>
internal sealed class SqliteWriteBuffer(SqliteDatabase database, TimeProvider clock) : IBufferedPersistence
{
    internal const int MaxOwners = 4096;
    internal const int MaxEventsPerBatch = 128;
    private readonly ConcurrentDictionary<CharacterId, PendingBatch> pending = new();

    public bool HasPending(CharacterId owner) => pending.ContainsKey(owner);

    internal PendingBatch? Visible(CharacterId id)
    {
        var unit = database.Participant()?.BufferUnit;
        return unit is null ? Committed(id) : unit.Visible(id);
    }

    internal PendingBatch? Committed(CharacterId id) => pending.GetValueOrDefault(id);

    internal ValueTask BeforeDirectWriteAsync(CharacterId id, CancellationToken ct) =>
        Visible(id) is null ? ValueTask.CompletedTask : Unit().FlushAsync(id, ct);

    internal BufferedWriteUnit Unit()
    {
        var participant = database.WritableParticipant();
        return participant.BufferUnit ??= new(this, participant);
    }

    public async ValueTask BeginAsync(WriteIntent intent, IReadOnlyCollection<CharacterId> owners, CancellationToken ct)
    {
        if (owners.Count == 0) return;
        if (intent == WriteIntent.Durable && !owners.Any(HasPending)) return;
        var unit = Unit();
        // A party's kill and its facts drain together, including when the party changes.
        var existing = pending.GetValueOrDefault(owners.First());
        if (intent == WriteIntent.MonsterKill && existing is { Intent: WriteIntent.MonsterKill }
            && existing.Owners.SetEquals(owners))
        {
            unit.Start(existing);
            return;
        }
        foreach (var id in owners)
            await unit.FlushAsync(id, ct).ConfigureAwait(false);
        if (intent is WriteIntent.MonsterKill or WriteIntent.LearnSkill && pending.Count + owners.Count <= MaxOwners)
            unit.Start(new(intent, owners.ToImmutableHashSet(), clock.GetUtcNow()));
    }

    public async ValueTask FlushDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        foreach (var pair in pending)
            if (pair.Value.IsDue(now))
                await Unit().FlushAsync(pair.Key, ct).ConfigureAwait(false);
    }

    // Called only after the executor has drained. No gameplay or producer can race final shutdown.
    public async ValueTask DrainAfterStopAsync(CancellationToken ct)
    {
        if (pending.IsEmpty) return;
        await using var link = new SqliteConnection(database.ConnectionString);
        await link.OpenAsync(ct).ConfigureAwait(false);
        using var tx = link.BeginTransaction();
        using var command = link.CreateCommand();
        command.Transaction = tx;
        foreach (var batch in pending.Values.Distinct())
            await batch.WriteAsync(command, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        pending.Clear();
    }

    internal void Publish(PendingBatch batch)
    {
        foreach (var id in batch.Owners) pending[id] = batch;
    }

    internal void Remove(PendingBatch batch)
    {
        foreach (var id in batch.Owners) pending.TryRemove(new KeyValuePair<CharacterId, PendingBatch>(id, batch));
    }
}

/// <summary>Private changes of one domain transaction, published only at its SQLite commit point.</summary>
internal sealed class BufferedWriteUnit(SqliteWriteBuffer store, SqliteDatabaseParticipant participant)
{
    private readonly HashSet<PendingBatch> drained = [];
    private PendingBatch? batch;
    private bool changed;
    private bool failed;
    private readonly Dictionary<CharacterId, CharacterProgressRow> reads = [];

    internal void Start(PendingBatch value)
    {
        if (batch is not null) throw new InvalidOperationException("This transaction already has a write intent.");
        batch = value;
    }

    internal PendingBatch? Visible(CharacterId id)
    {
        if (batch?.Owners.Contains(id) == true) return batch;
        var prior = store.Committed(id);
        return prior is not null && !drained.Contains(prior) ? prior : null;
    }

    internal CharacterProgressRow? Progress(CharacterId id) =>
        Visible(id)?.Progress.GetValueOrDefault(id)?.After ?? reads.GetValueOrDefault(id);

    internal void Remember(CharacterId id, CharacterProgressRow row)
    {
        if (batch?.Intent == WriteIntent.MonsterKill && batch.Owners.Contains(id)) reads[id] = row;
    }

    internal bool TryAddExperience(CharacterId id, CharacterProgressRow before, long experience)
    {
        if (batch?.Intent != WriteIntent.MonsterKill || !batch.Owners.Contains(id) || before != Progress(id)
            || experience <= before.Experience) return false;
        var original = batch.Progress.GetValueOrDefault(id)?.Before ?? before;
        batch = batch with { Progress = batch.Progress.SetItem(id, new(original, before with { Experience = experience })) };
        changed = true;
        return true;
    }

    internal bool TryAddFact(StoredDomainEvent item)
    {
        if (batch?.Intent != WriteIntent.MonsterKill || item.EventType != "character.monster-defeated") return false;
        batch = batch with { Events = batch.Events.Add(item) };
        changed = true;
        return true;
    }

    internal bool TryLearn(CharacterId id, int page, IReadOnlyList<CharacterSkillState> current,
        IReadOnlyList<CharacterSkillState> learned)
    {
        if (batch?.Intent != WriteIntent.LearnSkill || batch.Owners.Count != 1 || !batch.Owners.Contains(id)
            || batch.Skills.Length != 0 || learned.Count == 0) return false;
        var changes = learned.Select(skill => new SkillEdit(page, skill.Slot, checked((int)skill.SkillId),
            current.SingleOrDefault(old => old.SkillId == skill.SkillId)?.Level, skill.Level)).ToImmutableArray();
        if (changes.Any(change => change.Before >= change.Level)) return false;
        batch = batch with { Skills = changes };
        changed = true;
        return true;
    }

    internal ValueTask PromoteAsync(CancellationToken ct) =>
        batch is null ? ValueTask.CompletedTask : FlushAsync(batch.Owners.First(), ct);

    internal async ValueTask FlushAsync(CharacterId id, CancellationToken ct)
    {
        reads.Remove(id);
        var value = Visible(id);
        if (value is null) return;
        foreach (var owner in value.Owners) reads.Remove(owner);
        if (value == batch)
        {
            batch = null;
            changed = false;
        }
        var original = store.Committed(id);
        if (original is not null) drained.Add(original);
        if (value.IsEmpty) return;
        try
        {
            using var command = await participant.CommandAsync(ct).ConfigureAwait(false);
            await value.WriteAsync(command, ct).ConfigureAwait(false);
        }
        catch
        {
            // A caller catching an error may not commit a partial drain.
            failed = true;
            throw;
        }
    }

    internal async ValueTask PrepareAsync(CancellationToken ct)
    {
        if (failed) throw new InvalidOperationException("A failed buffer flush requires a rollback.");
        if (batch is null) return;
        // Includes writes issued by inventory/quest facets during prepare. Unknown SQL is durable.
        if (participant.HasSqlChanges || batch.Events.Count >= SqliteWriteBuffer.MaxEventsPerBatch)
            await FlushAsync(batch.Owners.First(), ct).ConfigureAwait(false);
    }

    internal void Publish()
    {
        foreach (var prior in drained) store.Remove(prior);
        if (changed && batch is not null) store.Publish(batch);
    }
}

internal sealed record ProgressEdit(CharacterProgressRow Before, CharacterProgressRow After);
internal sealed record SkillEdit(int Page, int Slot, int SkillId, int? Before, int Level);

internal sealed record PendingBatch(WriteIntent Intent, ImmutableHashSet<CharacterId> Owners, DateTimeOffset Created)
{
    internal ImmutableDictionary<CharacterId, ProgressEdit> Progress { get; init; } = ImmutableDictionary<CharacterId, ProgressEdit>.Empty;
    internal ImmutableList<StoredDomainEvent> Events { get; init; } = ImmutableList<StoredDomainEvent>.Empty;
    internal ImmutableArray<SkillEdit> Skills { get; init; } = [];
    internal bool IsEmpty => Progress.Count == 0 && Events.Count == 0 && Skills.IsEmpty;

    internal bool IsDue(DateTimeOffset now) =>
        now - Created >= TimeSpan.FromSeconds(Intent == WriteIntent.LearnSkill ? 5 : 60);

    internal async ValueTask WriteAsync(SqliteCommand command, CancellationToken ct)
    {
        foreach (var (id, edit) in Progress)
        {
            command.Parameters.Clear();
            command.CommandText = """
                UPDATE characters SET exp=@exp
                WHERE character_id=@id AND level=@level AND exp=@before AND delete_flag=0
                """;
            command.Parameters.AddWithValue("@id", id.Value);
            command.Parameters.AddWithValue("@level", edit.Before.Level);
            command.Parameters.AddWithValue("@before", edit.Before.Experience);
            command.Parameters.AddWithValue("@exp", edit.After.Experience);
            if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Buffered experience conflicts with persisted progression.");
        }
        foreach (var skill in Skills)
        {
            command.Parameters.Clear();
            command.CommandText = skill.Before is null
                ? "INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level) VALUES(@id,'pve',@page,@slot,@skill,@level)"
                : "UPDATE character_skills SET level=@level WHERE character_id=@id AND mode='pve' AND page_index=@page AND slot=@slot AND skill_id=@skill AND level=@before";
            command.Parameters.AddWithValue("@id", Owners.Single().Value);
            command.Parameters.AddWithValue("@page", skill.Page);
            command.Parameters.AddWithValue("@slot", skill.Slot);
            command.Parameters.AddWithValue("@skill", skill.SkillId);
            command.Parameters.AddWithValue("@level", skill.Level);
            if (skill.Before.HasValue) command.Parameters.AddWithValue("@before", skill.Before.Value);
            if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Buffered skill conflicts with persisted skill.");
        }
        if (Events.IsEmpty) return;
        command.Parameters.Clear();
        command.CommandText = SqliteDomainEventPersistence.InsertSql;
        foreach (var item in Events)
        {
            command.Parameters.Clear();
            SqliteDomainEventPersistence.Bind(command.Parameters, item);
            if (await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("Buffered event was not appended.");
        }
    }
}
