using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>
/// Connections to one database file kept open between use cases, each holding the statements it
/// has already compiled.
/// </summary>
/// <remarks>
/// A connection opened per use case compiles every statement afresh, and compiling costs far more
/// than running: the experience update alone, with the level triggers it carries, compiles in
/// about sixty times the time it runs. Keeping the connection keeps what it compiled.
/// <para>
/// A connection that commits also checkpoints once the log has passed its threshold, and each
/// checkpoint waits for the database file to reach the disk -- on the gameplay executor, inside
/// whichever use case happened to commit. At the default threshold that wait came several times a
/// second under load. Kept connections checkpoint at <see cref="CheckpointPages"/> instead, so the
/// wait comes an eighth as often and pages rewritten in between are copied once. The checkpoint
/// stays with the writer on purpose: one run beside it can never finish while writes keep coming,
/// and the log only starts over after one finishes, so it grows for as long as the load lasts.
/// The log stays the durable record either way, so this changes when the file catches up, not
/// what survives a crash.
/// </para>
/// <para>
/// Only the connections and their compiled statements are shared. A connection carries nothing
/// from one use case to the next, since each begins and ends its own transaction. One whose
/// settlement failed is closed rather than kept, so whatever state the failure left it in goes
/// with it.
/// </para>
/// <para>
/// Off unless the host configures it. A kept connection keeps its file open, and tests that delete
/// their database after clearing the connection pool would find it still held.
/// </para>
/// </remarks>
internal sealed class SqliteResidentConnections : IDisposable, IAsyncDisposable
{
    /// <summary>Log pages a kept connection lets accumulate before its commit checkpoints.</summary>
    /// <remarks>32 MiB at the default page size, eight times SQLite's default.</remarks>
    internal const int CheckpointPages = 8192;

    private static readonly ConcurrentDictionary<string, SqliteResidentConnections> Registered = new(StringComparer.Ordinal);

    /// <summary>Connections each kind keeps idle; more than this are closed on return.</summary>
    private const int IdleLimit = 4;

    private readonly string connectionString;
    private readonly ConcurrentStack<SqliteResidentConnection> idleWriters = new();
    private readonly ConcurrentStack<SqliteResidentConnection> idleReaders = new();
    private volatile bool disposed;

    private SqliteResidentConnections(string connectionString)
    {
        this.connectionString = connectionString;
        this.Ledger = new SqliteLedger(connectionString);
    }

    /// <summary>The connection the gameplay executor works through; see <see cref="SqliteLedger"/>.</summary>
    /// <remarks>Kept with the connections because both exist for the same configured database and
    /// end together; the ledger opens nothing until the executor first uses it.</remarks>
    public SqliteLedger Ledger { get; }

    /// <summary>Keeps connections to this database from now on.</summary>
    public static SqliteResidentConnections Register(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var resident = new SqliteResidentConnections(connectionString);
        if (!Registered.TryAdd(connectionString, resident))
            throw new InvalidOperationException("This database already keeps its connections.");
        return resident;
    }

    /// <summary>The kept connections of this database, when it keeps them.</summary>
    public static SqliteResidentConnections? For(string connectionString) =>
        Registered.TryGetValue(connectionString, out var resident) ? resident : null;

    /// <summary>A connection for one use case's exclusive use until it is returned.</summary>
    public async ValueTask<SqliteResidentConnection> TakeAsync(bool readOnly, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        if ((readOnly ? this.idleReaders : this.idleWriters).TryPop(out var kept)) return kept;
        var link = new SqliteConnection(readOnly
            ? new SqliteConnectionStringBuilder(this.connectionString) { Mode = SqliteOpenMode.ReadOnly }.ToString()
            : this.connectionString);
        try
        {
            await link.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var pragma = link.CreateCommand();
            pragma.CommandText = $"PRAGMA wal_autocheckpoint={CheckpointPages};";
            await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await link.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return new SqliteResidentConnection(link, readOnly);
    }

    /// <summary>Takes back a connection whose use case settled cleanly.</summary>
    public async ValueTask ReturnAsync(SqliteResidentConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var idle = connection.ReadOnly ? this.idleReaders : this.idleWriters;
        if (!this.disposed && idle.Count < IdleLimit)
        {
            idle.Push(connection);
            if (!this.disposed) return;
            // Disposal may have emptied the stack just before this push; close what it missed.
            if (!idle.TryPop(out connection!)) return;
        }
        await connection.Link.DisposeAsync().ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        this.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <remarks>Closing a connection does no waiting worth yielding for, so both disposals close
    /// synchronously; a container disposed either way lets go of the file.</remarks>
    public void Dispose()
    {
        if (this.disposed) return;
        this.disposed = true;
        Registered.TryRemove(new KeyValuePair<string, SqliteResidentConnections>(this.connectionString, this));
        this.Ledger.Dispose();
        foreach (var idle in new[] { this.idleWriters, this.idleReaders })
            while (idle.TryPop(out var connection))
                connection.Link.Dispose();
    }
}

/// <summary>One kept connection and the statements compiled on it, keyed by their text.</summary>
internal sealed class SqliteResidentConnection(SqliteConnection link, bool readOnly)
{
    /// <summary>Distinct statements one connection keeps compiled; texts past this are compiled each time.</summary>
    /// <remarks>The statements are the code's own and number in the hundreds; the bound only stops
    /// text built at run time from growing it without end.</remarks>
    private const int StatementLimit = 2048;

    private readonly Dictionary<string, Statement> statements = new(StringComparer.Ordinal);

    public SqliteConnection Link { get; } = link;

    public bool ReadOnly { get; } = readOnly;

    /// <summary>A command carrying <paramref name="text"/>, compiled already when it ran here before.</summary>
    /// <remarks>A statement still in use -- one read nested inside another's rows -- gets a command of
    /// its own, since one compiled statement can only run once at a time.</remarks>
    public SqliteCommand Rent(string text, SqliteTransaction? transaction)
    {
        if (!this.statements.TryGetValue(text, out var statement) && this.statements.Count < StatementLimit)
        {
            var created = this.Link.CreateCommand();
            created.CommandText = text;
            this.statements.Add(text, statement = new Statement(created));
        }
        SqliteCommand command;
        if (statement is { Rented: false })
        {
            statement.Rented = true;
            command = statement.Command;
        }
        else
        {
            command = this.Link.CreateCommand();
            command.CommandText = text;
        }
        command.Transaction = transaction;
        return command;
    }

    /// <summary>Gives back a command <see cref="Rent"/> handed out for <paramref name="text"/>.</summary>
    /// <remarks>A command whose text the caller changed no longer runs what it is kept under: it is
    /// dropped, and the text compiles afresh on its next use.</remarks>
    public void Return(string text, SqliteCommand command)
    {
        if (this.statements.TryGetValue(text, out var statement) && ReferenceEquals(statement.Command, command))
        {
            if (string.Equals(command.CommandText, text, StringComparison.Ordinal))
            {
                command.Parameters.Clear();
                command.Transaction = null;
                statement.Rented = false;
                return;
            }
            this.statements.Remove(text);
        }
        command.Dispose();
    }

    private sealed class Statement(SqliteCommand command)
    {
        public SqliteCommand Command { get; } = command;
        public bool Rented { get; set; }
    }
}
