using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>How the shared writer session batches and persists.</summary>
/// <param name="IdleCommit">Commit once nothing has used the session for this long.</param>
/// <param name="MaxBatch">Commit at least this often while changes are pending, however busy the session is.</param>
/// <param name="CheckpointIdle">Copy the WAL into the database file once nothing was committed for this long.</param>
/// <param name="CheckpointWalBytes">Copy the WAL even under load once it grows past this size.</param>
/// <param name="FullSync">Sync the WAL on every batch commit instead of only at checkpoints.</param>
internal sealed record SqliteSessionOptions(
    TimeSpan IdleCommit,
    TimeSpan MaxBatch,
    TimeSpan CheckpointIdle,
    long CheckpointWalBytes,
    bool FullSync)
{
    public static SqliteSessionOptions Default { get; } = new(
        TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), 256L << 20, FullSync: false);
}

/// <summary>
/// One long-lived connection that every use case on the database shares, one at a time.
/// </summary>
/// <remarks>
/// <para>
/// A use case no longer opens a connection, begins a transaction and commits it. It takes the
/// session's gate, opens a savepoint inside the session's one outer transaction, and releases the
/// savepoint when it commits. A released savepoint is visible to every later use case at once,
/// because they all read through this connection; it reaches the file when the outer transaction
/// commits. That commit is batched: it happens once the session has been idle for a moment, and
/// at least every <see cref="SqliteSessionOptions.MaxBatch"/> under load. Under a spike the
/// batches grow, so the per-commit cost is paid once for many use cases.
/// </para>
/// <para>
/// The WAL is not checkpointed by the writer. A background connection copies it into the database
/// file once the session has gone quiet, or when it grows too large. During a spike the database
/// file falls behind and catches up afterwards.
/// </para>
/// <para>
/// A rolled back use case rolls back to its savepoint, so atomicity per use case is unchanged.
/// What changes is durability: a use case that reported success can still be lost if the process
/// dies before its batch commits. Losing a batch while the process keeps running is not
/// acceptable, because the game state in memory already moved on; the session then stops the
/// process (fail-stop) rather than carry on with a database that silently went back in time.
/// </para>
/// <para>
/// Statements are prepared once per distinct text and reused. Preparing was a large share of the
/// time a use case spent in SQLite when every use case had a fresh connection.
/// </para>
/// </remarks>
internal sealed class SqliteSession : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<string, SqliteSession> Open = new(StringComparer.Ordinal);
    internal static Action<string, Exception?> OnLost { get; set; } = static (message, cause) =>
        Environment.FailFast("SQLite session lost committed work: " + message, cause);

    private const string Savepoint = "dfo_use_case";
    private const int MaxStatements = 2048;
    private readonly SqliteSessionOptions options;
    private readonly string walPath;
    private readonly SqliteConnection connection;
    private readonly Dictionary<string, Cached> statements = new(StringComparer.Ordinal);
    private readonly LinkedList<Cached> recency = new();
    private readonly SqliteCommand save, release, undo;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task background;
    private SqliteTransaction? outer;
    private long dirtySince;
    private long lastUse = Stopwatch.GetTimestamp();
    private long lastCommit = Stopwatch.GetTimestamp();
    private bool walDirty;
    private volatile string? lost;
    private bool disposed;
    private object? hookOwner;

    internal SqliteSession(string connectionString, SqliteSessionOptions options)
    {
        ConnectionString = connectionString;
        this.options = options;
        walPath = new SqliteConnectionStringBuilder(connectionString).DataSource + "-wal";
        connection = new SqliteConnection(connectionString);
        connection.Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = $"""
                PRAGMA synchronous={(options.FullSync ? "FULL" : "NORMAL")};
                PRAGMA wal_autocheckpoint=0;
                PRAGMA cache_size=-262144;
                PRAGMA temp_store=MEMORY;
                """;
            pragma.ExecuteNonQuery();
        }
        save = connection.CreateCommand(); save.CommandText = "SAVEPOINT " + Savepoint + ";";
        release = connection.CreateCommand(); release.CommandText = "RELEASE " + Savepoint + ";";
        undo = connection.CreateCommand(); undo.CommandText = "ROLLBACK TO " + Savepoint + "; RELEASE " + Savepoint + ";";
        if (!Open.TryAdd(connectionString, this))
        {
            connection.Dispose();
            throw new InvalidOperationException("Only one session may own a database file.");
        }
        background = Task.Run(BackgroundAsync);
    }

    /// <summary>The session that owns the file behind <paramref name="connectionString"/>, if one does.</summary>
    internal static SqliteSession? For(string connectionString) => Open.GetValueOrDefault(connectionString);

    internal string ConnectionString { get; }
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal SqliteConnection Connection => connection;
    internal SqliteTransaction? Transaction => outer;
    internal long Commits { get; private set; }
    internal long Released { get; private set; }
    internal long Undone { get; private set; }
    internal long Checkpoints { get; private set; }
    internal long Prepared { get; private set; }
    internal bool HasPendingCommit => Volatile.Read(ref dirtySince) != 0;

    /// <summary>Installs <paramref name="hook"/> once; the connection lives as long as the session.</summary>
    internal void EnsureUpdateHook(object owner, SQLitePCL.delegate_update hook)
    {
        if (ReferenceEquals(hookOwner, owner)) return;
        SQLitePCL.raw.sqlite3_update_hook(connection.Handle, hook, owner);
        hookOwner = owner;
    }

    /// <summary>Starts a use case's savepoint. The caller holds <see cref="Gate"/>.</summary>
    internal void Enter()
    {
        ThrowIfLost();
        outer ??= connection.BeginTransaction(deferred: false);
        Run(save);
    }

    /// <summary>Keeps everything the use case wrote. The caller holds <see cref="Gate"/>.</summary>
    internal void Release()
    {
        // A nested savepoint's release cannot fail on its own. If it does, what the batch holds is unknown.
        try { Run(release); }
        catch (Exception cause) when (lost is null) { Lose("a use case's savepoint could not be released", cause); }
        Released++;
        if (dirtySince == 0) Volatile.Write(ref dirtySince, Stopwatch.GetTimestamp());
    }

    /// <summary>Takes back everything the use case wrote. The caller holds <see cref="Gate"/>.</summary>
    internal void Undo()
    {
        // Left on the stack, the savepoint would let the next use case commit this one's writes.
        try { Run(undo); }
        catch (Exception cause) when (lost is null) { Lose("a use case's savepoint could not be rolled back", cause); }
        Undone++;
    }

    /// <summary>Marks the end of a use of the session, for the idle commit. The caller holds <see cref="Gate"/>.</summary>
    internal void Left() => Volatile.Write(ref lastUse, Stopwatch.GetTimestamp());

    /// <summary>A fresh command inside the session's transaction. The caller holds <see cref="Gate"/>.</summary>
    internal SqliteCommand Command()
    {
        ThrowIfLost();
        var command = connection.CreateCommand();
        command.Transaction = outer;
        return command;
    }

    /// <summary>A prepared command for <paramref name="statement"/>, with no parameters bound. The caller holds <see cref="Gate"/>.</summary>
    internal Lease Statement(string statement)
    {
        ThrowIfLost();
        if (statements.TryGetValue(statement, out var cached))
        {
            if (cached.Busy) return new(this, Command(statement), null);
            recency.Remove(cached.Node);
            recency.AddFirst(cached.Node);
        }
        else
        {
            cached = new Cached(Command(statement));
            cached.Node = recency.AddFirst(cached);
            statements.Add(statement, cached);
            Prepared++;
            if (statements.Count > MaxStatements && recency.Last is { Value: { Busy: false } oldest })
            {
                recency.RemoveLast();
                statements.Remove(oldest.Command.CommandText);
                oldest.Command.Dispose();
            }
        }
        cached.Busy = true;
        cached.Command.Transaction = outer;
        cached.Command.Parameters.Clear();
        return new(this, cached.Command, cached);
    }

    private SqliteCommand Command(string statement)
    {
        var command = connection.CreateCommand();
        command.CommandText = statement;
        command.Transaction = outer;
        return command;
    }

    /// <summary>
    /// Commits whatever is pending and runs <paramref name="work"/> on the bare connection, which
    /// may begin and commit its own transaction. For schema work outside any use case.
    /// </summary>
    internal async ValueTask ExclusiveAsync(Func<SqliteConnection, CancellationToken, ValueTask> work, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CommitLocked();
            await work(connection, ct).ConfigureAwait(false);
            Left();
        }
        finally { Gate.Release(); }
    }

    /// <summary>Commits the pending batch now and waits for it. For shutdown and tests.</summary>
    internal async ValueTask FlushAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try { CommitLocked(); }
        finally { Gate.Release(); }
    }

    private void CommitLocked()
    {
        ThrowIfLost();
        if (outer is null) return;
        if (SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle) != 0)
            Lose("the outer transaction ended without a commit", null);
        try { outer.Commit(); }
        catch (Exception cause) { Lose("the batch commit failed", cause); throw; }
        outer.Dispose();
        outer = null;
        Commits++;
        walDirty = true;
        Volatile.Write(ref dirtySince, 0);
        Volatile.Write(ref lastCommit, Stopwatch.GetTimestamp());
    }

    private void Run(SqliteCommand command)
    {
        command.Transaction = outer;
        try { command.ExecuteNonQuery(); }
        catch (SqliteException cause)
        {
            CheckIntact(cause);
            throw;
        }
    }

    /// <summary>
    /// After any SQLite failure inside the session: if SQLite rolled the whole outer transaction
    /// back, every released savepoint of the batch went with it.
    /// </summary>
    internal void CheckIntact(Exception? cause)
    {
        if (outer is not null && SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle) != 0)
            Lose("SQLite rolled back the batch after an error", cause);
    }

    private void Lose(string message, Exception? cause)
    {
        lost ??= message;
        OnLost(message, cause);
        throw new InvalidOperationException("The database session lost committed work: " + message, cause);
    }

    private void ThrowIfLost()
    {
        if (lost is { } message)
            throw new InvalidOperationException("The database session lost committed work: " + message);
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    private static TimeSpan Since(long timestamp) => Stopwatch.GetElapsedTime(timestamp);

    private async Task BackgroundAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stopping.Token).ConfigureAwait(false))
            {
                var since = Volatile.Read(ref dirtySince);
                if (since != 0)
                {
                    if (Since(Volatile.Read(ref lastUse)) >= options.IdleCommit)
                    {
                        if (!Gate.Wait(0)) continue;
                        try { CommitLocked(); }
                        finally { Gate.Release(); }
                    }
                    else if (Since(since) >= options.MaxBatch)
                    {
                        await Gate.WaitAsync(stopping.Token).ConfigureAwait(false);
                        try { CommitLocked(); }
                        finally { Gate.Release(); }
                    }
                    continue;
                }
                if (walDirty && (Since(Volatile.Read(ref lastCommit)) >= options.CheckpointIdle || WalBytes() >= options.CheckpointWalBytes))
                    Checkpoint("PASSIVE");
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception) when (lost is not null) { }
    }

    private long WalBytes()
    {
        try { return new FileInfo(walPath).Length; }
        catch (IOException) { return 0; }
    }

    private void Checkpoint(string mode)
    {
        try
        {
            using var checkpointer = new SqliteConnection(ConnectionString);
            checkpointer.Open();
            using var command = checkpointer.CreateCommand();
            command.CommandText = $"PRAGMA wal_checkpoint({mode});";
            using var reader = command.ExecuteReader();
            // busy, log frames, checkpointed frames
            if (reader.Read() && reader.GetInt32(0) == 0 && reader.GetInt64(1) == reader.GetInt64(2))
                walDirty = Volatile.Read(ref dirtySince) != 0;
            Checkpoints++;
        }
        catch (SqliteException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        stopping.Cancel();
        try { await background.ConfigureAwait(false); } catch (Exception) { }
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (lost is null && outer is not null) CommitLocked();
            disposed = true;
            foreach (var cached in statements.Values) cached.Command.Dispose();
            statements.Clear();
            save.Dispose(); release.Dispose(); undo.Dispose();
            outer?.Dispose();
            outer = null;
            if (hookOwner is not null) SQLitePCL.raw.sqlite3_update_hook(connection.Handle, (SQLitePCL.delegate_update)null!, null);
            connection.Dispose();
            Open.TryRemove(new KeyValuePair<string, SqliteSession>(ConnectionString, this));
        }
        finally { Gate.Release(); }
        if (lost is null) Checkpoint("TRUNCATE");
        stopping.Dispose();
    }

    private sealed class Cached(SqliteCommand command)
    {
        public SqliteCommand Command { get; } = command;
        public bool Busy;
        public LinkedListNode<Cached> Node = null!;
    }

    /// <summary>A command borrowed from the statement cache; disposing returns it.</summary>
    internal readonly struct Lease(SqliteSession session, SqliteCommand command, object? cached) : IDisposable
    {
        public SqliteCommand Command => command;
        public void Dispose()
        {
            if (cached is Cached entry) entry.Busy = false;
            else command.Dispose();
            _ = session;
        }
    }
}
