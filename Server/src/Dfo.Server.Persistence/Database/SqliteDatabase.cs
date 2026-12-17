using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>
/// The one database, reached the way the use case currently running reaches it.
/// </summary>
/// <remarks>
/// Every repository asks here for its statements instead of opening a connection. That is the
/// whole point: a repository that opens its own connection is its own transaction, so two of them
/// in one use case can never settle together and two reads can never describe one moment.
///
/// Which connection a statement lands on is not the repository's business and not decided by what
/// it was handed at construction. It follows the use case currently on this flow, which is why
/// nothing here is passed down through a signature.
/// </remarks>
internal sealed class SqliteDatabase : IDisposable, IAsyncDisposable
{
    private readonly IDomainTransactionAccessor transactions;
    private readonly SqliteResidentConnections? resident;

    /// <remarks>
    /// Putting the database in shape happens here, once, rather than in each repository's
    /// constructor. A repository is about one table; which tables exist is about the file, and the
    /// file is what this is. It also removes the old arrangement's surprise, where whether a table
    /// existed depended on which repository had been asked for first.
    /// </remarks>
    /// <param name="keepConnections">Whether connections are kept between use cases; see
    /// <see cref="SqliteResidentConnections"/>.</param>
    public SqliteDatabase(string databasePath, IDomainTransactionAccessor transactions, bool keepConnections = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(transactions);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        this.ConnectionString =
            new SqliteConnectionStringBuilder { DataSource = fullPath }.ToString();
        this.transactions = transactions;
        CharacterDatabaseSchema.Ensure(this.ConnectionString);
        if (keepConnections)
            this.resident = SqliteResidentConnections.Register(this.ConnectionString);
    }

    public void Dispose() => this.resident?.Dispose();

    public ValueTask DisposeAsync() => this.resident?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>What enlistment is keyed on, shared with every store over the same file.</summary>
    public string ConnectionString { get; }

    /// <summary>
    /// Reads through the running use case, or on a connection of its own when there is none.
    /// </summary>
    /// <remarks>
    /// A read outside a use case is allowed because reading is not a change: it has nothing to
    /// settle and belongs to no outcome. Refusing it would push a boundary onto every caller that
    /// only wanted to look at something, and there are callers -- a login checking an account
    /// exists -- that legitimately have none.
    /// </remarks>
    public async ValueTask<TResult> ReadAsync<TResult>(
        Func<SqliteCommand, CancellationToken, ValueTask<TResult>> read,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (this.Participant() is { } ambient)
        {
            await using var joined = await ambient.CommandAsync(cancellationToken)
                .ConfigureAwait(false);
            return await read(joined, cancellationToken).ConfigureAwait(false);
        }

        if (this.Ledger() is { } ledger)
            return await ledger.ReadAsync(null, read, cancellationToken).ConfigureAwait(false);

        await using var connection = new SqliteConnection(this.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var alone = connection.CreateCommand();
        return await read(alone, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Like <see cref="ReadAsync{TResult}(Func{SqliteCommand, CancellationToken, ValueTask{TResult}}, CancellationToken)"/>
    /// for one statement, given before the command is, so a kept connection can run it already compiled.
    /// </summary>
    public async ValueTask<TResult> ReadAsync<TResult>(
        string statement,
        Func<SqliteCommand, CancellationToken, ValueTask<TResult>> read,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(statement);
        ArgumentNullException.ThrowIfNull(read);
        if (this.Participant() is { } ambient)
        {
            await using var joined = await ambient.LeaseAsync(statement, cancellationToken).ConfigureAwait(false);
            return await read(joined.Command, cancellationToken).ConfigureAwait(false);
        }

        if (this.Ledger() is { } ledger)
            return await ledger.ReadAsync(statement, read, cancellationToken).ConfigureAwait(false);

        if (SqliteResidentConnections.For(this.ConnectionString) is { } kept)
        {
            var connection = await kept.TakeAsync(readOnly: false, cancellationToken).ConfigureAwait(false);
            var settled = false;
            try
            {
                var alone = connection.Rent(statement, transaction: null);
                try { return await read(alone, cancellationToken).ConfigureAwait(false); }
                finally { connection.Return(statement, alone); settled = true; }
            }
            finally
            {
                if (settled) await kept.ReturnAsync(connection).ConfigureAwait(false);
                else await connection.Link.DisposeAsync().ConfigureAwait(false);
            }
        }

        return await this.ReadAsync(
            (command, token) =>
            {
                command.CommandText = statement;
                return read(command, token);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Like <see cref="ReadAsync{TResult}(string, Func{SqliteCommand, CancellationToken, ValueTask{TResult}}, CancellationToken)"/>
    /// for a read about <paramref name="owner"/>'s rows, answered again without the database until one
    /// of the rows it could have come from changes.
    /// </summary>
    /// <remarks>
    /// The answer is shared by every later read with the same statement and owner, so it must not be
    /// changed by whoever receives it. Only the executor keeps answers, since only its connection
    /// hears of every change; see <see cref="SqliteOwnerCache"/>.
    /// </remarks>
    public async ValueTask<TResult> ReadAsync<TResult>(
        string statement,
        SqliteOwner owner,
        Func<SqliteCommand, CancellationToken, ValueTask<TResult>> read,
        CancellationToken cancellationToken)
    {
        if (this.Ledger() is not { } ledger)
            return await this.ReadAsync(statement, read, cancellationToken).ConfigureAwait(false);
        ledger.Hold();
        var cache = ledger.Cache;
        if (cache.TryGet<TResult>(statement, owner, out var kept)) return kept;
        var readAt = cache.Now;
        var value = await this.ReadAsync(statement, read, cancellationToken).ConfigureAwait(false);
        cache.Keep(statement, owner, readAt, value);
        return value;
    }

    /// <summary>
    /// What <paramref name="project"/> makes of character <paramref name="id"/>'s row of
    /// <paramref name="shape"/>'s table, read again only when it changed since it was last read.
    /// </summary>
    /// <remarks>
    /// The row is kept only on the executor, for the reason answers are; see <see cref="SqliteResidentRow"/>.
    /// Elsewhere it is read for this call alone. <paramref name="project"/> must not keep the row.
    /// </remarks>
    public async ValueTask<TResult> ReadResidentAsync<TRow, TResult>(
        SqliteResidentShape<TRow> shape,
        long id,
        Func<TRow, TResult> project,
        CancellationToken cancellationToken)
        where TRow : SqliteResidentRow
    {
        if (this.Ledger() is not { } ledger)
        {
            var alone = shape.Create(id);
            await this.ReadAsync(shape.Statement, alone.Load, cancellationToken).ConfigureAwait(false);
            return project(alone);
        }
        ledger.Hold();
        var cache = ledger.Cache;
        var row = cache.Resident(shape).Row(shape, id);
        if (row.Valid)
            cache.ResidentHit();
        else
        {
            var readAt = cache.Now;
            await this.ReadAsync(shape.Statement, row.Load, cancellationToken).ConfigureAwait(false);
            // A change during the read leaves the row to be read again.
            row.Valid = cache.Now == readAt;
            cache.ResidentRead();
        }
        return project(row);
    }

    /// <summary>
    /// A mark that grows whenever a row held by the character or the account changes; null off the
    /// executor, where changes are not heard of. See <see cref="SqliteOwnerCache.StampOf"/>.
    /// </summary>
    public long? OwnerStamp(long character, long account)
    {
        if (this.Ledger() is not { } ledger) return null;
        ledger.Hold();
        return ledger.Cache.StampOf(character, account);
    }

    /// <summary>
    /// Like <see cref="WriteAsync(Func{SqliteCommand, CancellationToken, ValueTask}, CancellationToken)"/>
    /// for one statement, given before the command is, so a kept connection can run it already compiled.
    /// </summary>
    public async ValueTask<TResult> WriteAsync<TResult>(
        string statement,
        Func<SqliteCommand, CancellationToken, ValueTask<TResult>> write,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(statement);
        ArgumentNullException.ThrowIfNull(write);
        if (this.transactions.Current?.IsReadOnly == true)
            throw new InvalidOperationException("A read-only query cannot write to the database.");
        var ambient = this.Participant()
            ?? throw new InvalidOperationException(
                "This database keeps what is written to it past this process, so it is only "
                + "changed inside a use case.");
        await using var command = await ambient.LeaseAsync(statement, cancellationToken).ConfigureAwait(false);
        return await write(command.Command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes through the running use case.</summary>
    /// <remarks>
    /// A write outside a use case is refused rather than carried out on a connection of its own.
    /// Doing it alone would look like it worked and would not be taken back by whatever the caller
    /// was in the middle of -- which is the failure this whole arrangement exists to remove, and
    /// the one that no test would show, because a lone write does succeed.
    /// </remarks>
    public async ValueTask WriteAsync(
        Func<SqliteCommand, CancellationToken, ValueTask> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (this.transactions.Current?.IsReadOnly == true)
            throw new InvalidOperationException("A read-only query cannot write to the database.");
        var ambient = this.Participant()
            ?? throw new InvalidOperationException(
                "This database keeps what is written to it past this process, so it is only "
                + "changed inside a use case.");
        await using var command = await ambient.CommandAsync(cancellationToken)
            .ConfigureAwait(false);
        await write(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Completes once a reader off the executor sees every use case committed before this was asked.
    /// </summary>
    /// <remarks>Use cases on the executor commit into the ledger's open batch, which reaches other
    /// connections only when the batch does; see <see cref="SqliteLedger"/>.</remarks>
    public ValueTask WaitCommittedAsync(CancellationToken cancellationToken) =>
        this.resident?.Ledger.WhenVisible() is { IsCompleted: false } pending
            ? new ValueTask(pending.WaitAsync(cancellationToken))
            : ValueTask.CompletedTask;

    /// <summary>This database's part in the use case running on this flow, if there is one.</summary>
    private SqliteDatabaseParticipant? Participant() =>
        this.transactions.Current is { } ambient
            ? ambient.Enlist(
                this.ConnectionString, () => new SqliteDatabaseParticipant(this.ConnectionString, ambient.IsReadOnly, ambient))
            : null;

    /// <summary>The ledger a read outside any use case goes through: on the executor, it alone sees
    /// what the executor's use cases have committed but not yet written out.</summary>
    private SqliteLedger? Ledger() =>
        this.resident is { } kept && GameplayJob.IsOnExecutor ? kept.Ledger : null;
}
