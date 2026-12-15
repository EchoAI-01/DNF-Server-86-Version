using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>How the shared writer session batches and persists.</summary>
/// <param name="IdleCommit">Commit once nothing has used the session for this long.</param>
/// <param name="MaxBatch">Commit at least this often while changes are pending, however busy the session is.</param>
/// <param name="CheckpointIdle">Copy the WAL into the database file once nothing was committed for this long.</param>
/// <param name="CheckpointWalBytes">Copy the WAL and start it over even under load once it grows past this size.</param>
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

    /// <summary>The least time between two checkpoints forced by the WAL's size.</summary>
    public TimeSpan CheckpointInterval { get; init; } = TimeSpan.FromSeconds(2);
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
    private static readonly Dictionary<string, SqliteSession> Open = new(StringComparer.Ordinal);
    private int owners = 1;
    internal static Action<string, Exception?> OnLost { get; set; } = static (message, cause) =>
        Environment.FailFast("SQLite session lost committed work: " + message, cause);

    private const string Savepoint = "dfo_use_case";
    private const int MaxStatements = 2048;
    private const int DeferredForeignKeys = 10; // SQLITE_DBSTATUS_DEFERRED_FKS
    private readonly SqliteSessionOptions options;
    private readonly string walPath;
    private readonly SqliteConnection connection;
    private readonly Dictionary<(object Site, int Line), SessionCommand> statements = new();
    private readonly LinkedList<SessionCommand> recency = new();
    private readonly SqliteCommand save, release, undo, queryOnly, writable;
    /// <summary>Whether a read-only use case holds the session, with writes refused.</summary>
    private bool reading;
    private readonly CancellationTokenSource stopping = new();
    private readonly Task background;
    private SqliteTransaction? outer;
    private long dirtySince;
    private long lastUse = Stopwatch.GetTimestamp();
    private long lastCommit = Stopwatch.GetTimestamp();
    private long commits;
    // Written only by the background loop: the commit count the last complete checkpoint covered.
    private long checkpointed;
    private volatile string? lost;
    private bool disposed;
    private object? hookOwner;
    private readonly string? statementStats, sessionTrace;
    private readonly List<string> samples = [];
    private long nextSample = Stopwatch.GetTimestamp();
    private long lastCheckpoint = Stopwatch.GetTimestamp();
    private Task? checkpointing;
    private bool rewinding;

    /// <summary>The session for the file behind <paramref name="connectionString"/>, opening it on first use.</summary>
    /// <remarks>
    /// Every database object over one file shares the one session; a second writer connection
    /// would only wait behind the first one's open transaction.
    /// </remarks>
    internal static SqliteSession Acquire(string connectionString, SqliteSessionOptions options)
    {
        lock (Open)
        {
            if (Open.TryGetValue(connectionString, out var existing))
            {
                existing.owners++;
                return existing;
            }
            var session = new SqliteSession(connectionString, options);
            Open.Add(connectionString, session);
            return session;
        }
    }

    private SqliteSession(string connectionString, SqliteSessionOptions options)
    {
        ConnectionString = connectionString;
        this.options = options;
        walPath = new SqliteConnectionStringBuilder(connectionString).DataSource + "-wal";
        connection = new SqliteConnection(connectionString);
        connection.Open();
        statementStats = Environment.GetEnvironmentVariable("DFO_SQLITE_STATEMENT_STATS") is { Length: > 0 } stats ? stats : null;
        sessionTrace = Environment.GetEnvironmentVariable("DFO_SQLITE_SESSION_TRACE") is { Length: > 0 } trace ? trace : null;
        if (statementStats is not null) connection.Handle!.enable_sqlite3_next_stmt(true);
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = $"""
                PRAGMA synchronous={(options.FullSync ? "FULL" : "NORMAL")};
                PRAGMA wal_autocheckpoint=0;
                PRAGMA journal_size_limit=67108864;
                PRAGMA cache_size=-262144;
                PRAGMA temp_store=MEMORY;
                """;
            pragma.ExecuteNonQuery();
        }
        save = connection.CreateCommand(); save.CommandText = "SAVEPOINT " + Savepoint + ";";
        release = connection.CreateCommand(); release.CommandText = "RELEASE " + Savepoint + ";";
        undo = connection.CreateCommand(); undo.CommandText = "ROLLBACK TO " + Savepoint + "; RELEASE " + Savepoint + ";";
        queryOnly = connection.CreateCommand(); queryOnly.CommandText = "PRAGMA query_only=1;";
        writable = connection.CreateCommand(); writable.CommandText = "PRAGMA query_only=0;";
        // The loop belongs to the session, not to whichever use case happened to open it.
        using (ExecutionContext.SuppressFlow())
            background = Task.Run(BackgroundAsync);
    }

    /// <summary>The session that owns the file behind <paramref name="connectionString"/>, if one does.</summary>
    internal static SqliteSession? For(string connectionString)
    {
        lock (Open) return Open.GetValueOrDefault(connectionString);
    }

    internal string ConnectionString { get; }
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal SqliteConnection Connection => connection;
    internal SqliteTransaction? Transaction => outer;
    internal long Commits => Volatile.Read(ref commits);
    internal long Released { get; private set; }
    internal long Undone { get; private set; }
    internal long Checkpoints { get; private set; }
    internal long Rewinds { get; private set; }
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
    internal void Begin()
    {
        ThrowIfLost();
        outer ??= connection.BeginTransaction(deferred: false);
        Run(save);
    }

    /// <summary>Starts a read-only use case. The caller holds <see cref="Gate"/>.</summary>
    /// <remarks>
    /// Its statements share one snapshot, as a deferred transaction gives them on a connection of
    /// their own: with no batch open, each would otherwise see the latest commit by itself. And it
    /// cannot write, as a read-only connection could not; the session's connection is writable.
    /// </remarks>
    internal void BeginRead()
    {
        ThrowIfLost();
        outer ??= connection.BeginTransaction(deferred: true);
        Run(queryOnly);
        reading = true;
    }

    /// <summary>Keeps everything the use case wrote. The caller holds <see cref="Gate"/>.</summary>
    internal void Release()
    {
        // A deferred foreign key is checked only when the outer transaction commits, so a use case that left one
        // unresolved would fail the whole batch. It fails here instead, as its own commit would have, and the
        // rollback to its savepoint also restores SQLite's count of pending deferred violations.
        SQLitePCL.raw.sqlite3_db_status(connection.Handle!, DeferredForeignKeys, out var pending, out _, 0);
        if (pending != 0)
        {
            Undo();
            // The use case's writes are gone, as after a failed commit; the caller must not undo again.
            throw new SqliteException("SQLite Error 19: 'FOREIGN KEY constraint failed'.", 19, 787);
        }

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
    internal void Left()
    {
        if (reading)
        {
            reading = false;
            Run(writable);
        }
        Volatile.Write(ref lastUse, Stopwatch.GetTimestamp());
        if (dirtySince == 0)
        {
            // Only rolled-back use cases ran since the last commit. The open transaction holds nothing, but it
            // still holds SQLite's write lock against every other connection, so it ends now.
            if (outer is null) return;
            try { outer.Rollback(); }
            catch (Exception cause) when (lost is null) { Lose("an empty batch could not be ended", cause); }
            outer.Dispose();
            outer = null;
        }
        // A zero batch window commits every use case as it ends: no batching, the file is always current.
        else if (options.MaxBatch == TimeSpan.Zero) CommitLocked();
    }

    /// <summary>A fresh command inside the session's transaction. The caller holds <see cref="Gate"/>.</summary>
    internal SqliteCommand Command()
    {
        ThrowIfLost();
        var command = connection.CreateCommand();
        command.Transaction = outer;
        return command;
    }

    /// <summary>
    /// The command kept for <paramref name="site"/>, inside the session's transaction and with no
    /// parameters. The caller holds <see cref="Gate"/> and disposes the command, which returns it.
    /// </summary>
    /// <remarks>
    /// A site is one place that issues statements: a statement text, a delegate, or a source line.
    /// A site almost always issues the same text, and setting the same text again keeps what
    /// SQLite already prepared, so the statement is compiled once per site rather than per use.
    /// A site that issues different texts still works; it only prepares each time.
    /// </remarks>
    internal SqliteCommand Rent(object site, int line = 0)
    {
        ThrowIfLost();
        if (statements.TryGetValue((site, line), out var cached))
        {
            if (cached.Busy) return Command();
            recency.Remove(cached.Node!);
            recency.AddFirst(cached.Node!);
        }
        else
        {
            cached = new SessionCommand(site, line) { Connection = connection };
            cached.Node = recency.AddFirst(cached);
            statements.Add((site, line), cached);
            Prepared++;
            if (statements.Count > MaxStatements && recency.Last is { Value: { Busy: false } oldest })
            {
                recency.RemoveLast();
                statements.Remove((oldest.Origin, oldest.Line));
                oldest.Retire();
            }
        }
        cached.Busy = true;
        cached.Transaction = outer;
        cached.Parameters.Clear();
        return cached;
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
        Volatile.Write(ref commits, commits + 1);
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
        // Batching needs a fine tick; committing per use case only needs the checkpoints.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.MaxBatch == TimeSpan.Zero ? 100 : 2));
        try
        {
            while (await timer.WaitForNextTickAsync(stopping.Token).ConfigureAwait(false))
            {
                if (sessionTrace is not null && Stopwatch.GetTimestamp() >= nextSample)
                {
                    nextSample = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
                    Sample("tick");
                }
                var since = Volatile.Read(ref dirtySince);
                if (since != 0 && Since(Volatile.Read(ref lastUse)) >= options.IdleCommit)
                {
                    if (Gate.Wait(0))
                    {
                        try { CommitLocked(); }
                        finally { Gate.Release(); }
                    }
                }
                else if (since != 0 && Since(since) >= options.MaxBatch)
                {
                    await Gate.WaitAsync(stopping.Token).ConfigureAwait(false);
                    try { CommitLocked(); }
                    finally { Gate.Release(); }
                }
                // A checkpoint runs beside the loop, so batches keep committing on time while it copies.
                if (checkpointing is { IsCompleted: false }) continue;
                if (checkpointing is not null)
                {
                    checkpointing = null;
                    if (rewinding) await FinishRewindAsync().ConfigureAwait(false);
                    rewinding = false;
                }
                // Busy: keep the WAL bounded. Quiet: catch the database file up.
                else if (Since(lastCheckpoint) >= options.CheckpointInterval && WalBytes() >= options.CheckpointWalBytes)
                {
                    rewinding = true;
                    checkpointing = Task.Run(() => Checkpoint("PASSIVE"));
                }
                else if (Volatile.Read(ref dirtySince) == 0 && Commits != checkpointed
                    && Since(Volatile.Read(ref lastCommit)) >= options.CheckpointIdle)
                    checkpointing = Task.Run(() => Checkpoint("PASSIVE"));
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception) when (lost is not null) { }
    }

    /// <remarks>
    /// A checkpoint alongside a writer that never stops can copy only what was committed when it
    /// started, so it never catches up, and SQLite starts the WAL over only after a complete one.
    /// Under a long spike the WAL would grow without bound. So most of it is copied while use
    /// cases keep running, and the rest here, between two batches, with the gate held: nothing can
    /// be added, the checkpoint completes, and the next batch writes from the start of the WAL.
    /// The pause lasts as long as copying what was committed during the first pass.
    /// </remarks>
    private async Task FinishRewindAsync()
    {
        await Gate.WaitAsync(stopping.Token).ConfigureAwait(false);
        var paused = Stopwatch.GetTimestamp();
        try
        {
            CommitLocked();
            Checkpoint("PASSIVE");
            Rewinds++;
        }
        finally { Gate.Release(); }
        if (sessionTrace is not null) Sample("rewind:" + (long)Since(paused).TotalMilliseconds);
    }

    // Diagnostics: one line per quarter second, to see batches grow under load and drain afterwards.
    private void Sample(string what)
    {
        var since = Volatile.Read(ref dirtySince);
        samples.Add(string.Join('\t', DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), what, Commits, Released, Undone,
            Checkpoints, since == 0 ? 0 : (long)Since(since).TotalMilliseconds, WalBytes(), DatabaseBytes()));
    }

    private long DatabaseBytes()
    {
        try { return new FileInfo(walPath[..^4]).Length; }
        catch (IOException) { return 0; }
    }

    private long WalBytes()
    {
        try { return new FileInfo(walPath).Length; }
        catch (IOException) { return 0; }
    }

    private void Checkpoint(string mode)
    {
        lastCheckpoint = Stopwatch.GetTimestamp();
        // A batch that commits while the checkpoint runs may or may not be in it; it counts as not.
        var through = Commits;
        try
        {
            using var checkpointer = new SqliteConnection(ConnectionString);
            checkpointer.Open();
            using var command = checkpointer.CreateCommand();
            command.CommandText = $"PRAGMA wal_checkpoint({mode});";
            using var reader = command.ExecuteReader();
            // busy, log frames, checkpointed frames
            if (reader.Read() && reader.GetInt32(0) == 0 && reader.GetInt64(1) == reader.GetInt64(2))
                checkpointed = through;
            Checkpoints++;
        }
        catch (SqliteException) { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (Open)
        {
            if (disposed || --owners > 0) return;
            Open.Remove(ConnectionString);
        }
        stopping.Cancel();
        try { await background.ConfigureAwait(false); } catch (Exception) { }
        if (checkpointing is not null) await checkpointing.ConfigureAwait(false);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (lost is null && outer is not null) CommitLocked();
            disposed = true;
            if (statementStats is not null) WriteStatementStats(statementStats);
            foreach (var cached in statements.Values) cached.Retire();
            statements.Clear();
            save.Dispose(); release.Dispose(); undo.Dispose(); queryOnly.Dispose(); writable.Dispose();
            outer?.Dispose();
            outer = null;
            if (hookOwner is not null) SQLitePCL.raw.sqlite3_update_hook(connection.Handle, (SQLitePCL.delegate_update)null!, null);
            connection.Dispose();
        }
        finally { Gate.Release(); }
        if (lost is null) Checkpoint("TRUNCATE");
        if (sessionTrace is not null)
        {
            Sample("disposed");
            try { File.WriteAllLines(sessionTrace, samples); } catch (IOException) { }
        }
        stopping.Dispose();
    }

    /// <summary>A command that goes back to the session's cache when disposed instead of finalizing its statements.</summary>
    // Diagnostics: how often each prepared statement ran and how much work SQLite did for it.
    private void WriteStatementStats(string path)
    {
        try
        {
            using var file = new StreamWriter(path);
            file.WriteLine("runs\tvm_steps\tfullscan_steps\tsorts\tautoindex\tsql");
            for (var stmt = SQLitePCL.raw.sqlite3_next_stmt(connection.Handle, null); stmt is not null && !stmt.IsInvalid;
                 stmt = SQLitePCL.raw.sqlite3_next_stmt(connection.Handle, stmt))
            {
                int Status(int op) => SQLitePCL.raw.sqlite3_stmt_status(stmt, op, 0);
                var sql = SQLitePCL.raw.sqlite3_sql(stmt).utf8_to_string()?.ReplaceLineEndings(" ") ?? "";
                file.WriteLine($"{Status(6)}\t{Status(4)}\t{Status(1)}\t{Status(2)}\t{Status(3)}\t{sql}");
            }
        }
        catch (Exception) { }
    }

    private sealed class SessionCommand(object site, int line) : SqliteCommand
    {
        private SqliteDataReader? last;
        private bool retired;
        public object Origin { get; } = site;
        public int Line { get; } = line;
        public bool Busy;
        public LinkedListNode<SessionCommand>? Node;

        public override SqliteDataReader ExecuteReader(CommandBehavior behavior) => last = base.ExecuteReader(behavior);

        public void Retire()
        {
            retired = true;
            Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (retired || !disposing)
            {
                base.Dispose(disposing);
                return;
            }
            // A reader left open would keep its statement running, and SQLite refuses to commit
            // a transaction with a statement still running.
            if (last is { IsClosed: false } open) open.Dispose();
            last = null;
            Busy = false;
        }
    }
}
