using System.Runtime.ExceptionServices;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Transactions;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Database;

/// <summary>
/// Everything one use case writes to one database, settled as a single participant.
/// </summary>
/// <remarks>
/// The participant is the database, not the store. That is forced rather than chosen: a
/// transaction admits at most one participant whose commit can still fail, so if every store on a
/// database joined on its own, the second one would be refused and no use case could ever change
/// two kinds of state at once. Sharing one connection and one database transaction also makes the
/// guarantee real rather than approximate -- two connections would settle independently however
/// carefully they were ordered.
///
/// Each kind of state contributes a <see cref="ISqliteStoreFacet"/>. Facets stage their own writes
/// in their own vocabulary and are asked to flush during prepare; they never open a connection,
/// begin a transaction, or commit.
/// <para>
/// On the gameplay executor, when the database keeps its connections, the participant does not own a
/// connection or a transaction: it is one use of the <see cref="SqliteLedger"/>, a savepoint in the
/// batch that commits many use cases at once. Its commit releases the savepoint; the batch reaches the
/// disk later, or at once when <paramref name="transaction"/> requires durability.
/// </para>
/// </remarks>
/// <param name="transaction">The use case this participant settles for; it says whether the outcome
/// must reach the disk before the use case replies.</param>
internal sealed class SqliteDatabaseParticipant(string connectionString, bool readOnly = false, IDomainTransaction? transaction = null)
    : ITransactionParticipant, ITransactionFailureSource
{
    public TransactionFailureFact? LastFailure { get; private set; }
    private InvalidOperationException Guard(string message, TransactionFailurePhase phase)
    {
        var cause = new InvalidOperationException(message);
        LastFailure = new(this, cause, phase, TransactionFailureKind.Guard);
        return cause;
    }
    public bool SupportsReadOnly => readOnly;
    private readonly Dictionary<object, ISqliteStoreFacet> facets = [];

    /// <summary>The facets in the order they first joined, which is the order they are flushed.</summary>
    /// <remarks>
    /// Kept beside the lookup rather than relying on the dictionary's enumeration order, which is
    /// not part of its contract. Two facets writing the same rows would otherwise depend on an
    /// order nothing states and nothing preserves.
    /// </remarks>
    private readonly List<ISqliteStoreFacet> order = [];

    private SqliteConnection? connection;

    /// <summary>The kept connection this use case took, when the database keeps them.</summary>
    private SqliteResidentConnection? resident;

    private SqliteTransaction? pending;

    /// <summary>The ledger this use case runs in on the executor, and its ticket there.</summary>
    private SqliteLedger? ledger;

    private long ticket;

    private bool prepared;

    public bool CommitCanFail => true;

    /// <summary>The facet registered under <paramref name="key"/>, creating one on first use.</summary>
    /// <remarks>
    /// Keyed like enlistment itself, so one kind of state asked for repeatedly during one use case
    /// contributes exactly once and its reads see its own staged writes.
    /// </remarks>
    public TFacet Facet<TFacet>(object key, Func<SqliteDatabaseParticipant, TFacet> create)
        where TFacet : class, ISqliteStoreFacet
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(create);
        if (this.facets.TryGetValue(key, out var existing))
        {
            return existing as TFacet
                ?? throw new InvalidOperationException(
                    $"'{key}' already contributes as '{existing.GetType().Name}', which is not a "
                    + $"'{typeof(TFacet).Name}'.");
        }

        var facet = create(this);
        this.facets.Add(key, facet);
        this.order.Add(facet);
        return facet;
    }

    /// <summary>
    /// A command on this use case's connection, inside its database transaction, opening the
    /// connection and beginning the transaction on first use.
    /// </summary>
    /// <remarks>
    /// Facets are given commands rather than the connection, so that a statement cannot be issued
    /// outside the transaction this participant is holding open. Handing out the connection would
    /// leave every facet responsible for remembering to attach it.
    ///
    /// The transaction begins here rather than at prepare because reads need it too. A use case
    /// that reads several tables is asking one question in several statements; without a
    /// transaction spanning them, someone else's commit can land in the middle and the answer
    /// describes two different worlds with nothing to say which parts came from which.
    ///
    /// It is deferred on purpose. The default takes the database's one write lock at once, which
    /// would make every use case -- including a character entering the game, which only reads --
    /// stop everyone else from writing for as long as it ran. Deferred takes only what each
    /// statement needs, so a use case that never writes never blocks a use case that does.
    /// </remarks>
    internal async ValueTask<SqliteCommand> CommandAsync(CancellationToken cancellationToken)
    {
        var link = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        this.pending ??= link.BeginTransaction(deferred: true);
        var command = link.CreateCommand();
        command.Transaction = this.pending;
        return command;
    }

    /// <summary>
    /// Like <see cref="CommandAsync"/>, carrying <paramref name="text"/>; on a kept connection the
    /// statement stays compiled for the next use case. Disposing the lease hands it back.
    /// </summary>
    internal async ValueTask<SqliteStatementLease> LeaseAsync(string text, CancellationToken cancellationToken)
    {
        var link = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        this.pending ??= link.BeginTransaction(deferred: true);
        if (this.resident is { } kept) return new(this, text, kept.Rent(text, this.pending));
        var command = link.CreateCommand();
        command.CommandText = text;
        command.Transaction = this.pending;
        return new(this, text, command);
    }

    /// <summary>
    /// Runs <paramref name="read"/> on a lease of <paramref name="text"/>, or answers with what it
    /// answered before for <paramref name="owner"/> while nothing it read has changed.
    /// </summary>
    /// <remarks>Only on the executor's ledger, which hears of every change; elsewhere it always
    /// reads. The answer is shared with later reads, so whoever receives it must not change it; see
    /// <see cref="SqliteOwnerCache"/>.</remarks>
    internal async ValueTask<T> ReadAsync<T>(string text, SqliteOwner owner,
        Func<SqliteCommand, CancellationToken, ValueTask<T>> read, CancellationToken cancellationToken)
    {
        await this.OpenAsync(cancellationToken).ConfigureAwait(false);
        var cache = this.ledger?.Cache;
        if (cache is not null && cache.TryGet<T>(text, owner, out var kept)) return kept;
        var readAt = cache?.Now ?? 0;
        T value;
        await using (var lease = await this.LeaseAsync(text, cancellationToken).ConfigureAwait(false))
            value = await read(lease.Command, cancellationToken).ConfigureAwait(false);
        cache?.Keep(text, owner, readAt, value);
        return value;
    }

    internal void Release(string text, SqliteCommand command)
    {
        if (this.resident is { } kept && ReferenceEquals(command.Connection, kept.Link)) kept.Return(text, command);
        else command.Dispose();
    }

    private async ValueTask<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        if (this.connection is not null)
        {
            return this.connection;
        }

        if (SqliteResidentConnections.For(connectionString) is { } kept)
        {
            if (GameplayJob.IsOnExecutor)
            {
                var shared = kept.Ledger;
                this.ticket = shared.Enter(readOnly ? SqliteLedgerUse.ReadOnlyUseCase : SqliteLedgerUse.UseCase);
                this.ledger = shared;
                this.resident = shared.Connection;
                this.pending = shared.Batch;
                return this.connection = this.resident.Link;
            }
            this.resident = await kept.TakeAsync(readOnly, cancellationToken).ConfigureAwait(false);
            return this.connection = this.resident.Link;
        }

        var link = new SqliteConnection(readOnly
            ? new SqliteConnectionStringBuilder(connectionString) { Mode = SqliteOpenMode.ReadOnly }.ToString()
            : connectionString);
        try
        {
            await link.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Nothing else holds it yet, so nothing else would ever close it.
            await link.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        this.connection = link;
        return link;
    }

    /// <remarks>
    /// Every facet's staged writes are applied here, inside a database transaction that is left
    /// open. What remains for the commit is the one act that can still fail on its own.
    ///
    /// The marker is set last: a prepare that threw partway must leave a commit unable to stand in
    /// for it, and the coordinator's rollback is what undoes the statements already applied.
    /// </remarks>
    public async ValueTask PrepareAsync(CancellationToken cancellationToken)
    {
        if (readOnly && this.order.Any(facet => facet.HasStagedWork))
            throw Guard("A read-only query cannot commit staged state changes.", TransactionFailurePhase.Prepare);
        // Custody validation must also run after immediate writes or a mid-use-case flush.
        foreach (var facet in this.order)
        {
            try { facet.ValidateForCommit(); }
            catch (Exception cause)
            { LastFailure = new(this, cause, TransactionFailurePhase.Prepare, TransactionFailureKind.Guard); throw; }
        }
        if (!this.order.Any(facet => facet.HasStagedWork))
        {
            this.prepared = true;
            return;
        }

        try
        {
            var link = await this.OpenAsync(cancellationToken).ConfigureAwait(false);
            // Whoever read first already began it, and beginning a second one on the same connection
            // is not a thing SQLite offers. Deferred like the reads' one: the write lock is taken by
            // the first statement below that needs it, not by the act of starting.
            this.pending ??= link.BeginTransaction(deferred: true);

            foreach (var facet in this.order)
            {
                await facet.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SqliteException cause)
        { LastFailure = new(this, cause, TransactionFailurePhase.Prepare, TransactionFailureKind.KnownStorage); throw; }

        this.prepared = true;
    }

    /// <remarks>
    /// A commit reached without a prepare is refused rather than quietly carrying out the writes
    /// itself. Doing them here would make this the second act of the use case that can fail, which
    /// is what the one-fallible-participant rule exists to prevent, and dropping them silently
    /// would surface as lost state rather than as an exception.
    /// </remarks>
    public ValueTask CommitAsync(CancellationToken cancellationToken) =>
        this.CompleteAsync(commit: true, cancellationToken);

    public ValueTask RollbackAsync(CancellationToken cancellationToken) =>
        this.CompleteAsync(commit: false, cancellationToken);

    private async ValueTask CompleteAsync(bool commit, CancellationToken cancellationToken)
    {
        if (this.ledger is { } shared)
        {
            this.CompleteOnLedger(shared, commit);
            return;
        }
        Exception? operationFailure = null;
        var durableCommitted = false;
        try
        {
            if (commit && !this.prepared && this.order.Any(facet => facet.HasStagedWork))
                throw Guard("The database was committed before it was prepared, so it wrote nothing.", TransactionFailurePhase.FallibleCommit);
            if (this.pending is not null)
            {
                if (commit)
                {
                    try { await this.pending.CommitAsync(cancellationToken).ConfigureAwait(false); }
                    catch (SqliteException cause)
                    { LastFailure = new(this, cause, TransactionFailurePhase.FallibleCommit, TransactionFailureKind.KnownStorage); throw; }
                    durableCommitted = true;
                }
                else
                    await this.pending.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception failure)
        {
            operationFailure = failure;
        }

        try
        {
            await this.SettleAsync(clean: operationFailure is null).ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            throw new TransactionOutcomeUncertainException(
                durableCommitted
                    ? TransactionUncertaintyReason.PostDurableCleanupFailure
                    : TransactionUncertaintyReason.SettlementCleanupFailure,
                "The database settlement could not release all of its resources reliably.",
                operationFailure is null ? cleanupFailure : new AggregateException(operationFailure, cleanupFailure));
        }
        if (operationFailure is not null)
            ExceptionDispatchInfo.Capture(operationFailure).Throw();
    }

    /// <remarks>
    /// Mirrors <see cref="CompleteAsync"/> with the savepoint in place of the transaction. The
    /// ledger rolls a failed release back itself, so whatever happens the use is settled and the
    /// connection stays the ledger's.
    /// </remarks>
    private void CompleteOnLedger(SqliteLedger shared, bool commit)
    {
        Exception? operationFailure = null;
        var committed = false;
        try
        {
            if (commit && !this.prepared && this.order.Any(facet => facet.HasStagedWork))
            {
                var refused = Guard("The database was committed before it was prepared, so it wrote nothing.", TransactionFailurePhase.FallibleCommit);
                shared.Complete(this.ticket, commit: false, durable: false);
                throw refused;
            }
            try { shared.Complete(this.ticket, commit, durable: commit && transaction?.IsDurableRequired == true); }
            catch (SqliteException cause) when (commit)
            { LastFailure = new(this, cause, TransactionFailurePhase.FallibleCommit, TransactionFailureKind.KnownStorage); throw; }
            committed = commit;
        }
        catch (Exception failure)
        {
            operationFailure = failure;
        }

        List<Exception> failures = [];
        this.pending = null;
        this.prepared = false;
        this.connection = null;
        this.resident = null;
        this.ledger = null;
        foreach (var facet in this.order)
        {
            try { facet.Discard(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count != 0)
        {
            var cleanupFailure = new AggregateException("Database settlement cleanup failed.", failures);
            throw new TransactionOutcomeUncertainException(
                committed
                    ? TransactionUncertaintyReason.PostDurableCleanupFailure
                    : TransactionUncertaintyReason.SettlementCleanupFailure,
                "The database settlement could not release all of its resources reliably.",
                operationFailure is null ? cleanupFailure : new AggregateException(operationFailure, cleanupFailure));
        }
        if (operationFailure is not null)
            ExceptionDispatchInfo.Capture(operationFailure).Throw();
    }

    // Try every cleanup even if one fails, and preserve every cause. In particular, a facet's
    // Discard must never hide the earlier commit/rollback or transaction disposal failure.
    private async ValueTask SettleAsync(bool clean)
    {
        List<Exception> failures = [];
        var transaction = this.pending;
        this.pending = null;
        this.prepared = false;
        if (transaction is not null)
        {
            try { await transaction.DisposeAsync().ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        foreach (var facet in this.order)
        {
            try { facet.Discard(); }
            catch (Exception failure) { failures.Add(failure); }
        }
        var link = this.connection;
        var kept = this.resident;
        this.connection = null;
        this.resident = null;
        // A kept connection goes back only from a settlement that went entirely as asked; after
        // anything else nobody can say what state it was left in.
        if (kept is not null && clean && failures.Count == 0
            && SqliteResidentConnections.For(connectionString) is { } owner)
        {
            try { await owner.ReturnAsync(kept).ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        else if (link is not null)
        {
            try { await link.DisposeAsync().ConfigureAwait(false); }
            catch (Exception failure) { failures.Add(failure); }
        }
        if (failures.Count != 0)
            throw new AggregateException("Database settlement cleanup failed.", failures);
    }

}

/// <summary>One kind of state's contribution to what a database writes in one use case.</summary>
/// <remarks>
/// A facet holds its own staged writes in its own vocabulary. It is told when to turn them into
/// statements, and when to let them go; it decides nothing about the outcome. It reaches the
/// database only through the commands its participant hands it, so it cannot issue a statement
/// outside the transaction being held open.
/// </remarks>
internal interface ISqliteStoreFacet
{
    /// <summary>Whether this facet has anything to write.</summary>
    bool HasStagedWork { get; }

    /// <summary>Final invariants, separate from materializing writes during a use case.</summary>
    void ValidateForCommit() { }

    /// <summary>Turns the staged writes into statements, inside the open transaction.</summary>
    ValueTask FlushAsync(CancellationToken cancellationToken);

    /// <summary>Lets go of the staged writes, whatever became of them.</summary>
    void Discard();
}

/// <summary>A command from <see cref="SqliteDatabaseParticipant.LeaseAsync"/>; disposing it hands the command back.</summary>
internal readonly struct SqliteStatementLease(SqliteDatabaseParticipant owner, string text, SqliteCommand command) : IAsyncDisposable
{
    public SqliteCommand Command => command;

    public ValueTask DisposeAsync()
    {
        owner.Release(text, command);
        return ValueTask.CompletedTask;
    }
}
