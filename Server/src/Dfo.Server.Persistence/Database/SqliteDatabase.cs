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
internal sealed class SqliteDatabase : IAsyncDisposable, IDisposable
{
    private readonly IDomainTransactionAccessor transactions;

    /// <remarks>
    /// Putting the database in shape happens here, once, rather than in each repository's
    /// constructor. A repository is about one table; which tables exist is about the file, and the
    /// file is what this is. It also removes the old arrangement's surprise, where whether a table
    /// existed depended on which repository had been asked for first.
    /// </remarks>
    public SqliteDatabase(string databasePath, IDomainTransactionAccessor transactions, SqliteSessionOptions? session = null)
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
        if ((session ?? DefaultSession) is { } options) Session = SqliteSession.Acquire(this.ConnectionString, options);
    }

    /// <summary>The session used when none is configured; null keeps a connection per use case.</summary>
    /// <remarks>Lets a test run switch every database in the process to sessions at once.</remarks>
    internal static SqliteSessionOptions? DefaultSession { get; set; }

    /// <summary>The shared writer session every use case runs on, when the database is configured for one.</summary>
    internal SqliteSession? Session { get; }

    private int disposed;

    /// <summary>Gives back this database's hold on the session; the last holder commits and closes it.</summary>
    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref disposed, 1) == 0 && Session is { } session ? session.DisposeAsync() : ValueTask.CompletedTask;

    /// <remarks>A container disposed synchronously still has to commit what the session holds.</remarks>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    internal SqliteWriteBuffer? Buffer { get; private set; }
    internal SqliteWriteBuffer EnableBuffer(TimeProvider clock, bool rooms = false, bool memory = false) =>
        Buffer ??= new(this, clock, rooms, memory);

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
            await using var joined = await ambient.CommandAsync(read.Method, 0, cancellationToken)
                .ConfigureAwait(false);
            return await read(joined, cancellationToken).ConfigureAwait(false);
        }

        if (Session is { } session)
        {
            // Reads on their own still read through the session, so they see every released use case.
            await GameplayJob.ReserveWriterAsync(session.Gate, cancellationToken).ConfigureAwait(false);
            try
            {
                await using var shared = session.Rent(read.Method);
                return await read(shared, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                session.Left();
                session.Gate.Release();
            }
        }

        await using var connection = new SqliteConnection(this.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var alone = connection.CreateCommand();
        return await read(alone, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs one statement, prepared once and reused when the database has a session.
    /// </summary>
    internal async ValueTask<TResult> StatementAsync<TResult>(
        string statement,
        Action<SqliteParameterCollection> bind,
        bool write,
        Func<SqliteCommand, CancellationToken, ValueTask<TResult>> run,
        CancellationToken cancellationToken)
    {
        if (write && this.transactions.Current?.IsReadOnly == true)
            throw new InvalidOperationException("A read-only query cannot write to the database.");
        if (this.Participant() is { } ambient)
        {
            await using var command = await ambient.StatementAsync(statement, cancellationToken).ConfigureAwait(false);
            bind(command.Parameters);
            return await run(command, cancellationToken).ConfigureAwait(false);
        }
        if (write)
            throw new InvalidOperationException(
                "This database keeps what is written to it past this process, so it is only "
                + "changed inside a use case.");
        if (Session is { } session)
        {
            await GameplayJob.ReserveWriterAsync(session.Gate, cancellationToken).ConfigureAwait(false);
            try
            {
                await using var command = session.Rent(statement, -1);
                command.CommandText = statement;
                bind(command.Parameters);
                return await run(command, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                session.Left();
                session.Gate.Release();
            }
        }
        return await this.ReadAsync((command, token) =>
        {
            command.CommandText = statement;
            bind(command.Parameters);
            return run(command, token);
        }, cancellationToken).ConfigureAwait(false);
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
        await using var command = await ambient.CommandAsync(write.Method, 0, cancellationToken)
            .ConfigureAwait(false);
        await write(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>This database's part in the use case running on this flow, if there is one.</summary>
    internal SqliteDatabaseParticipant WritableParticipant() =>
        transactions.Current is { IsReadOnly: false } ? Participant()!
            : throw new InvalidOperationException("Buffered writes require a writable domain transaction.");

    internal SqliteDatabaseParticipant? Participant() =>
        this.transactions.Current is { } ambient
            ? ambient.Enlist(
                this.ConnectionString, () => new SqliteDatabaseParticipant(this.ConnectionString, ambient.IsReadOnly, Buffer))
            : null;
}
