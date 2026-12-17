using System.Diagnostics;
using System.Globalization;
using Dfo.Server.Abstractions.Execution;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>How a use of the ledger relates to the use case it belongs to.</summary>
internal enum SqliteLedgerUse
{
    /// <summary>A read outside any use case; it settles nothing.</summary>
    Read,

    /// <summary>A read-only use case: writing anything is refused until it settles.</summary>
    ReadOnlyUseCase,

    /// <summary>A use case that may write; it commits or rolls back on its own.</summary>
    UseCase,
}

/// <summary>
/// The one connection that everything on the gameplay executor reads and writes through, committing
/// the use cases it carries a batch at a time.
/// </summary>
/// <remarks>
/// <para>
/// Committing each use case on its own made the executor wait for the disk once per use case, which
/// was a third of everything it did under load. Here a use case is a savepoint inside one open batch
/// transaction: committing it releases the savepoint and rolling it back returns to it, and the batch
/// itself commits when a job ends with nothing queued behind it, once it is <see cref="BatchAge"/>
/// old, or when a use case requires durability.
/// </para>
/// <para>
/// A committed batch is in the log but not yet on the disk: it survives the process ending, and the
/// checkpointer makes it survive the machine ending within about a second (see <see cref="SyncLog"/>).
/// Waiting for the disk at every batch still cost the executor a tenth of its time, and the tiers of
/// value this server keeps allow the low-value tail to be lost. A use case that cannot afford that
/// asks for durability: its batch commits and the log reaches the disk before its reply is composed.
/// </para>
/// <para>
/// Use cases enter the batch in the order they commit, so after a crash the file holds every use case
/// up to some point and none after it. Because everything before a durable use case is in its batch
/// or an earlier one, its durability never depends on an earlier use case's.
/// </para>
/// <para>
/// Readers off the executor keep their own connections and see the last committed batch.
/// <see cref="WhenVisible"/> is how one of them waits for what was committed before it asked.
/// </para>
/// <para>
/// A job holds the ledger from its first use until it ends, so the use cases of one job, nested or
/// not, share it without asking again; the batch timer and the checkpointer take it only between
/// jobs. The executor waits for it synchronously: an asynchronous wait would resume the job on
/// another thread. Production has one executor; a second one would wait here for the first one's
/// whole job.
/// </para>
/// </remarks>
internal sealed class SqliteLedger : IDisposable
{
    /// <summary>How long a batch may stay open while the executor stays busy.</summary>
    internal static readonly TimeSpan BatchAge = TimeSpan.FromMilliseconds(20);

    /// <summary>Log frames past which a checkpoint tries to send the log back to its start.</summary>
    private const long RestartFrames = 16384;

    /// <summary>Frames a passive checkpoint may leave uncopied for that restart to be worth a pause.</summary>
    private const long RestartRemaining = 2048;

    private static readonly long BatchTicks = (long)(BatchAge.TotalSeconds * Stopwatch.Frequency);
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(10);
    private const string DataVersion = "PRAGMA data_version";

    private readonly string connectionString;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly List<Level> levels = [];
    private readonly Func<GameplayJobEnd, Exception?> jobEnded;
    private readonly object timersLock = new();
    private Timer? committer;
    private Timer? checkpointer;
    private SqliteResidentConnection? connection;
    private SqliteConnection? checkpointLink;
    private Microsoft.Win32.SafeHandles.SafeFileHandle? log;
    private readonly object logLock = new();
    private SqliteTransaction? batch;
    private TaskCompletionSource? visible;
    private long batchStart;
    private object? holder;
    private long tickets;
    private bool queryOnly;
    private bool durablePending;
    private int checkpointing;
    private volatile bool disposed;
    private long dataVersion;

    public SqliteLedger(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        this.connectionString = connectionString;
        this.jobEnded = this.JobEnded;
        this.Cache = new SqliteOwnerCache(connectionString);
    }

    /// <summary>What the ledger has done so far, for measurement.</summary>
    public SqliteLedgerCounters Counters { get; } = new();

    /// <summary>What the executor read through the ledger; usable only while the running job holds it
    /// (see <see cref="Hold"/>).</summary>
    public SqliteOwnerCache Cache { get; }

    /// <summary>The ledger's connection; valid only while the running job holds the ledger.</summary>
    public SqliteResidentConnection Connection =>
        this.connection ?? throw new InvalidOperationException("The ledger has not been entered.");

    /// <summary>The open batch; valid only while the running job holds the ledger.</summary>
    public SqliteTransaction Batch =>
        this.batch ?? throw new InvalidOperationException("The ledger has no open batch.");

    /// <summary>
    /// Completes once every use case committed so far can be read off the executor; at once when no
    /// batch is open.
    /// </summary>
    public Task WhenVisible() => Volatile.Read(ref this.visible)?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Takes the ledger for the running job if it does not hold it yet and begins a use of it.
    /// </summary>
    /// <returns>The ticket that <see cref="Complete"/> settles this use with.</returns>
    public long Enter(SqliteLedgerUse use)
    {
        this.Hold();
        var ticket = ++this.tickets;
        var depth = 0;
        var mark = 0;
        if (use == SqliteLedgerUse.UseCase)
        {
            depth = this.levels.Count + 1;
            mark = this.Cache.Mark();
            this.Run(Savepoints.Of(depth).Begin);
        }
        this.levels.Add(new Level(ticket, use, depth, mark));
        this.ApplyQueryOnly();
        this.Counters.Uses++;
        return ticket;
    }

    /// <summary>Takes the ledger for the running job if it does not hold it yet, with a batch open.</summary>
    /// <remarks>Also what makes <see cref="Cache"/> the job's own to use, and current: a batch begun
    /// has had the cache forget what another connection may have changed.</remarks>
    public void Hold()
    {
        var job = GameplayJob.RunningJob
            ?? throw new InvalidOperationException("Only the gameplay executor writes through the ledger.");
        ObjectDisposedException.ThrowIf(this.disposed, this);
        if (!ReferenceEquals(this.holder, job))
        {
            if (!this.gate.Wait(0))
            {
                var waited = Stopwatch.GetTimestamp();
                this.gate.Wait();
                this.Counters.WaitTicks += Stopwatch.GetTimestamp() - waited;
            }
            this.holder = job;
            GameplayJob.OnEnd("Settling the ledger", this.jobEnded);
        }
        this.EnsureBatch();
    }

    /// <summary>Settles the innermost use, committing or rolling back what it wrote.</summary>
    /// <param name="durable">Whether the use case asked for its outcome to reach the disk before it
    /// replies; the batch then commits as soon as no enclosing use is left open.</param>
    /// <remarks>A commit that fails is rolled back here before the failure is thrown, so the caller
    /// is left with a settled use either way.</remarks>
    public void Complete(long ticket, bool commit, bool durable)
    {
        if (this.levels.Count == 0 || this.levels[^1].Ticket != ticket)
            throw new InvalidOperationException(
                "A use of the ledger settled out of order or after its job ended; uses settle innermost first.");
        var level = this.levels[^1];
        this.levels.RemoveAt(this.levels.Count - 1);
        try
        {
            if (level.Depth != 0)
            {
                if (commit)
                {
                    try { this.Run(Savepoints.Of(level.Depth).Release); }
                    catch (SqliteException)
                    {
                        this.Undo(level);
                        throw;
                    }
                }
                else
                    this.Undo(level);
            }
        }
        finally
        {
            this.ApplyQueryOnly();
            if (this.levels.Count == 0) this.Cache.Settled();
        }

        if (commit && durable) this.durablePending = true;
        if (this.levels.Count == 0 && this.durablePending)
        {
            this.CommitBatch();
            this.SyncLog();
            this.Counters.DurableCommits++;
        }
    }

    /// <summary>Reads outside any use case, seeing the open batch.</summary>
    public async ValueTask<TResult> ReadAsync<TResult>(
        string? statement,
        Func<SqliteCommand, CancellationToken, ValueTask<TResult>> read,
        CancellationToken cancellationToken)
    {
        var ticket = this.Enter(SqliteLedgerUse.Read);
        try
        {
            var link = this.Connection;
            if (statement is null)
            {
                await using var command = link.Link.CreateCommand();
                command.Transaction = this.batch;
                return await read(command, cancellationToken).ConfigureAwait(false);
            }
            var rented = link.Rent(statement, this.batch);
            try { return await read(rented, cancellationToken).ConfigureAwait(false); }
            finally { link.Return(statement, rented); }
        }
        finally
        {
            this.Complete(ticket, commit: false, durable: false);
        }
    }

    public void Dispose()
    {
        if (this.disposed) return;
        this.disposed = true;
        lock (this.timersLock)
        {
            WaitDisposed(this.committer);
            WaitDisposed(this.checkpointer);
            this.committer = null;
            this.checkpointer = null;
        }
        // Whatever the executor committed last is still only in the open batch. A job disposing the
        // database it holds cannot wait for itself; its end still releases the gate.
        var held = this.holder is { } job && ReferenceEquals(job, GameplayJob.RunningJob);
        if (held || this.gate.Wait(DisposeWait))
        {
            try
            {
                if (this.batch is not null && this.levels.Count == 0) this.CommitBatch();
                if (this.connection is not null) this.SyncLog(final: true);
            }
            finally
            {
                if (!held) this.gate.Release();
            }
        }
        // Closing rolls back a batch that could not be committed, as a crash would have.
        this.batch = null;
        this.queryOnly = false;
        lock (this.logLock)
        {
            this.log?.Dispose();
            this.log = null;
        }
        this.connection?.Link.Dispose();
        this.checkpointLink?.Dispose();
        this.Cache.Dispose();
        this.connection = null;
        this.checkpointLink = null;
    }

    /// <summary>Stops <paramref name="timer"/> and waits for a callback already running, which may be
    /// using a connection about to be closed.</summary>
    private static void WaitDisposed(Timer? timer) => timer?.DisposeAsync().AsTask().Wait(DisposeWait);

    private void EnsureBatch()
    {
        if (this.batch is not null) return;
        if (this.connection is null) this.Open();
        // Immediate: the batch is the one writer, and a deferred batch that read first could not
        // upgrade to a write after anyone else committed.
        this.batch = this.connection!.Link.BeginTransaction(deferred: false);
        this.batchStart = Stopwatch.GetTimestamp();
        this.NoticeOtherWriters();
        Volatile.Write(ref this.visible, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    private void Open()
    {
        var link = new SqliteConnection(this.connectionString);
        try
        {
            link.Open();
            using var pragma = link.CreateCommand();
            // NORMAL: a commit writes the log without waiting for the disk; SyncLog does the waiting,
            // off the executor except for durable use cases. The checkpoints are this ledger's own
            // (see Checkpoint), not the commit's. Savepoint journals spill to temporary files past a
            // small size unless kept in memory, and a page cache that holds a whole batch keeps the
            // batch out of the log until it commits.
            pragma.CommandText =
                "PRAGMA synchronous=NORMAL; PRAGMA wal_autocheckpoint=0; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-262144;";
            pragma.ExecuteNonQuery();
            this.Cache.Attach(link);
        }
        catch
        {
            link.Dispose();
            throw;
        }
        this.connection = new SqliteResidentConnection(link, readOnly: false);
        lock (this.timersLock)
        {
            if (this.disposed) return;
            var period = BatchAge;
            this.committer ??= new Timer(static self => ((SqliteLedger)self!).CommitIdle(), this, period, period);
            this.checkpointer ??= new Timer(static self => ((SqliteLedger)self!).Checkpoint(), this,
                TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
    }

    private Exception? JobEnded(GameplayJobEnd end)
    {
        Exception? leaked = null;
        try
        {
            if (this.levels.Count != 0)
            {
                // A use case that never settled is rolled back, as a connection closed mid-transaction
                // would have been, and the job fails for it. Its later attempt to settle is refused.
                leaked = new InvalidOperationException(
                    $"{this.levels.Count} use(s) of the ledger were still open when their job ended; they were rolled back.");
                // Disposed under the job: closing the connection already rolled them back.
                if (this.connection is null) this.levels.Clear();
                while (this.levels.Count != 0)
                {
                    var level = this.levels[^1];
                    this.levels.RemoveAt(this.levels.Count - 1);
                    if (level.Depth != 0) this.Undo(level);
                }
                this.ApplyQueryOnly();
                this.Cache.Settled();
            }
            if (this.batch is not null && this.durablePending)
            {
                this.CommitBatch();
                this.SyncLog();
            }
            else if (this.batch is not null
                && (end.Backlog == 0 || Stopwatch.GetTimestamp() - this.batchStart >= BatchTicks))
                this.CommitBatch();
        }
        finally
        {
            this.holder = null;
            this.gate.Release();
        }
        return leaked;
    }

    private void CommitIdle()
    {
        if (this.disposed || !this.gate.Wait(0)) return;
        try
        {
            if (this.batch is not null && Stopwatch.GetTimestamp() - this.batchStart >= BatchTicks)
                this.CommitBatch();
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <remarks>
    /// The batch holds use cases whose replies may already have gone out. If it cannot commit they
    /// are lost while the players were told otherwise, and nothing in memory agrees with the file any
    /// more; going on would build on that. Ending the process leaves the file at the last committed
    /// batch, the same state a crash would.
    /// </remarks>
    private void CommitBatch()
    {
        var open = this.batch!;
        this.batch = null;
        this.durablePending = false;
        var started = Stopwatch.GetTimestamp();
        try
        {
            open.Commit();
            open.Dispose();
        }
        catch (Exception error)
        {
            Environment.FailFast("The ledger could not commit a batch of acknowledged use cases.", error);
        }
        this.Counters.Batches++;
        this.Counters.CommitTicks += Stopwatch.GetTimestamp() - started;
        Interlocked.Exchange(ref this.visible, null)?.TrySetResult();
    }

    /// <summary>Makes every batch committed so far survive the machine ending, not only the process.</summary>
    /// <remarks>
    /// The log is synced directly rather than through a checkpoint: a checkpoint syncs it only when it
    /// has frames it may copy, and a reader holding an older snapshot can leave it none. Syncing a file
    /// flushes what any handle wrote to it, so a handle of our own on the log covers the commits the
    /// ledger's connection made. A batch whose log cannot be synced is in the same position as one
    /// that cannot be committed; see <see cref="CommitBatch"/>.
    /// </remarks>
    private void SyncLog(bool final = false)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            lock (this.logLock)
            {
                if (this.disposed && !final) return;
                if (this.log is null)
                {
                    var path = new SqliteConnectionStringBuilder(this.connectionString).DataSource + "-wal";
                    // No log yet means nothing has been committed into one.
                    if (!File.Exists(path)) return;
                    this.log = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                }
                RandomAccess.FlushToDisk(this.log);
            }
        }
        catch (Exception error)
        {
            Environment.FailFast("The ledger could not bring its log to the disk.", error);
        }
        Interlocked.Increment(ref this.Counters.Syncs);
        Interlocked.Add(ref this.Counters.SyncTicks, Stopwatch.GetTimestamp() - started);
    }

    /// <summary>Returns to the savepoint of <paramref name="level"/> and leaves it.</summary>
    /// <remarks>
    /// Failing to return would leave the use case's writes in a batch that also holds use cases
    /// already acknowledged, so the batch could neither commit nor be dropped; see
    /// <see cref="CommitBatch"/>.
    /// </remarks>
    private void Undo(Level level)
    {
        if (this.connection is null) return;
        try
        {
            var savepoint = Savepoints.Of(level.Depth);
            this.Run(savepoint.Rollback);
            this.Run(savepoint.Release);
        }
        catch (Exception error)
        {
            Environment.FailFast("The ledger could not roll back a use case inside its batch.", error);
        }
        this.Cache.RolledBack(level.Mark);
        this.Counters.Rollbacks++;
    }

    /// <summary>Refuses writes while the innermost use case is read-only.</summary>
    /// <remarks>A read-only use case used to get a read-only connection; this keeps that refusal
    /// rather than letting a stray write land in the batch.</remarks>
    private void ApplyQueryOnly()
    {
        var wanted = false;
        for (var i = this.levels.Count - 1; i >= 0; i--)
        {
            if (this.levels[i].Use == SqliteLedgerUse.Read) continue;
            wanted = this.levels[i].Use == SqliteLedgerUse.ReadOnlyUseCase;
            break;
        }
        if (wanted == this.queryOnly || this.connection is null) return;
        this.Run(wanted ? "PRAGMA query_only=1" : "PRAGMA query_only=0");
        this.queryOnly = wanted;
    }

    /// <summary>
    /// Has the cache forget everything when another connection committed since the last batch.
    /// </summary>
    /// <remarks>
    /// The cache hears only of changes made on this connection. Another one can commit only between
    /// batches, since a batch holds the write lock from its start, so asking once as each begins is
    /// enough; it cannot tell what was changed, so nothing kept is trusted.
    /// </remarks>
    private void NoticeOtherWriters()
    {
        var link = this.connection!;
        var command = link.Rent(DataVersion, this.batch);
        long version;
        try { version = (long)command.ExecuteScalar()!; }
        finally { link.Return(DataVersion, command); }
        if (version != this.dataVersion && this.dataVersion != 0)
        {
            this.Cache.Forget();
            this.Counters.OtherWriters++;
        }
        this.dataVersion = version;
    }

    private void Run(string text)
    {
        var link = this.connection ?? throw new ObjectDisposedException(nameof(SqliteLedger));
        var command = link.Rent(text, this.batch);
        try { command.ExecuteNonQuery(); }
        finally { link.Return(text, command); }
    }

    /// <summary>The statements of the savepoint at one depth.</summary>
    /// <remarks>Named by depth: open savepoints are strictly nested, so the depth tells them apart and
    /// the statements stay few enough to keep compiled. Built once, so running one allocates nothing.</remarks>
    private sealed record Savepoints(string Begin, string Release, string Rollback)
    {
        private static readonly Savepoints[] Shallow = Enumerable.Range(0, 16).Select(Build).ToArray();

        public static Savepoints Of(int depth) => depth < Shallow.Length ? Shallow[depth] : Build(depth);

        private static Savepoints Build(int depth)
        {
            var name = "ledger" + depth.ToString(CultureInfo.InvariantCulture);
            return new("SAVEPOINT " + name, "RELEASE " + name, "ROLLBACK TO " + name);
        }
    }

    private void Checkpoint()
    {
        // A pass can outlast the period, and the checkpoint connection is not to be shared.
        if (Interlocked.Exchange(ref this.checkpointing, 1) == 1) return;
        try
        {
            this.CheckpointOnce();
        }
        catch (Exception)
        {
            // A checkpoint that failed leaves the log longer, not the file wrong; the next pass retries.
            this.Counters.CheckpointFailures++;
        }
        finally
        {
            Volatile.Write(ref this.checkpointing, 0);
        }
    }

    /// <remarks>
    /// The log only goes back to its start when a checkpoint has copied every frame before the next
    /// write begins. A passive checkpoint beside a batch that is nearly always open never gets
    /// there, and the log grew to gigabytes under load. So the bulk is copied passively without the
    /// ledger, and only once the log is long and little is left to copy does a restart take the
    /// ledger between jobs to finish it.
    /// </remarks>
    private void CheckpointOnce()
    {
        if (this.disposed) return;
        // Bounds what the machine ending can take to about the period of this timer.
        this.SyncLog();
        if (this.checkpointLink is null)
        {
            var link = new SqliteConnection(this.connectionString);
            try { link.Open(); }
            catch { link.Dispose(); throw; }
            this.checkpointLink = link;
        }
        long frames, copied;
        using (var command = this.checkpointLink.CreateCommand())
        {
            command.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
            using var result = command.ExecuteReader();
            if (!result.Read()) return;
            frames = result.GetInt64(1);
            copied = result.GetInt64(2);
        }
        this.Counters.LogFrames = frames;
        if (frames < RestartFrames || frames - copied > RestartRemaining) return;
        if (!this.gate.Wait(50))
        {
            this.Counters.MissedRestarts++;
            return;
        }
        var held = Stopwatch.GetTimestamp();
        try
        {
            if (this.disposed || this.connection is null) return;
            if (this.batch is not null) this.CommitBatch();
            using var restart = this.connection.Link.CreateCommand();
            restart.CommandText = "PRAGMA wal_checkpoint(RESTART);";
            using var reader = restart.ExecuteReader();
            if (reader.Read() && reader.GetInt32(0) == 0) this.Counters.Restarts++;
            else this.Counters.MissedRestarts++;
        }
        finally
        {
            this.Counters.RestartTicks += Stopwatch.GetTimestamp() - held;
            this.gate.Release();
        }
    }

    /// <param name="Depth">The savepoint's depth, or 0 for a use without one.</param>
    /// <param name="Mark">Where the savepoint begins in the cache's record of changes.</param>
    private readonly record struct Level(long Ticket, SqliteLedgerUse Use, int Depth, int Mark);
}

/// <summary>Running totals of a <see cref="SqliteLedger"/>; each is written under its gate, the sync
/// totals atomically.</summary>
internal sealed class SqliteLedgerCounters
{
    public long Uses;
    public long Batches;
    public long DurableCommits;
    public long Rollbacks;
    public long CommitTicks;
    public long WaitTicks;
    public long Restarts;
    public long MissedRestarts;

    /// <summary>Batches begun after another connection had committed.</summary>
    public long OtherWriters;
    public long RestartTicks;
    public long CheckpointFailures;
    public long LogFrames;
    public long Syncs;
    public long SyncTicks;
}
