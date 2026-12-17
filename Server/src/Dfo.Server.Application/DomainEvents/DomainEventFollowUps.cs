using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.DomainEvents;

/// <summary>
/// Hands high-frequency facts to their runtime subscribers right after the transaction that recorded
/// them commits, in the same job, each subscriber in a transaction of its own.
/// </summary>
/// <remarks>
/// <para>
/// Kills and inventory changes arrive many times a second per player. Through the reliable outbox each
/// one wrote an event row and a delivery row per subscriber, and ran a job per delivery that claimed
/// and then completed its row; that bookkeeping was most of what the executor spent on these facts.
/// What they feed -- achievement, daily challenge and quest collection progress -- is low-value state
/// that may be lost, so these facts skip the outbox.
/// </para>
/// <para>
/// After the commit rather than inside the recording transaction: a subscriber sees the final state of
/// the use case that recorded the fact, as it did through the outbox, and one that fails takes back
/// only its own work through the ordinary rollback. A savepoint inside the recording transaction could
/// not do that for the state participants hold in memory. On the executor the follow-up transactions
/// join the same ledger batch as the one they follow, unless that one demanded durability, so a crash
/// keeps both or neither.
/// </para>
/// <para>A subscriber that fails is logged and its progress for that commit is dropped; it is never
/// retried. Facts that must not be lost stay on <see cref="IEventService.EnqueueAsync{TEvent}"/>.</para>
/// </remarks>
internal sealed class DomainEventFollowUps(DomainEventRegistry registry, DomainTransactionScope transactions,
    IServiceScopeFactory scopes, DomainEventInstance instance, TimeProvider clock, ILogger<DomainEventFollowUps> logger)
{
    /// <summary>Follow-ups that record facts of their own nest; past this depth those facts are dropped.</summary>
    private const int MaximumDepth = 4;

    private readonly AsyncLocal<int> depth = new();

    /// <summary>
    /// Queues <paramref name="payload"/> for the runtime subscribers of <typeparamref name="TEvent"/>, to
    /// run once the current writable transaction has committed; nothing runs if it rolls back.
    /// </summary>
    /// <param name="key">A later payload of the same type under an equal key replaces this one in place,
    /// for a publisher that widens one fact as its transaction goes on.</param>
    public void Follow<TEvent>(TEvent payload, object? key = null) where TEvent : class, IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.GetType() != typeof(TEvent))
            throw new ArgumentException("Follow the concrete payload type rather than a widened event interface or base type.", nameof(payload));
        var subscribers = registry.RuntimeOrNone(typeof(TEvent));
        if (subscribers.Length == 0) return;
        var transaction = transactions.Current;
        if (transaction is null || transaction.IsReadOnly)
            throw new InvalidOperationException("A follow-up requires the current writable business transaction.");
        var batch = transaction.Enlist(this, static () => new Batch());
        var envelope = new DomainEventEnvelope<TEvent>(Guid.NewGuid(), batch.Id, clock.GetUtcNow(), instance.Id, payload);
        if (batch.Add(key is null ? null : (typeof(TEvent), key), subscribers, envelope))
            transaction.RegisterAfterCommit(this, _ => this.RunAsync(batch));
    }

    private async ValueTask RunAsync(Batch batch)
    {
        if (this.depth.Value >= MaximumDepth)
        {
            logger.LogWarning("Follow-ups nested {Depth} deep; {Count} fact(s) dropped.", this.depth.Value, batch.Count);
            return;
        }
        // Set inside this method, so it covers the follow-ups' own commits and is gone when it returns.
        this.depth.Value++;
        foreach (var (handler, work) in batch.ByHandler())
        {
            try { await this.RunSubscriberAsync(work).ConfigureAwait(false); }
            catch (Exception error)
            {
                logger.LogWarning(error, "Follow-up subscriber {Subscriber} failed; its progress for this commit is dropped.", handler.Name);
            }
        }
    }

    private async ValueTask RunSubscriberAsync(List<(RuntimeSubscriberRegistration Subscriber, object Envelope)> work)
    {
        await using var lease = transactions.Begin();
        var scope = scopes.CreateAsyncScope();
        Exception? invocation = null;
        try
        {
            foreach (var (subscriber, envelope) in work)
                await subscriber.Invoke(scope.ServiceProvider, envelope, CancellationToken.None).ConfigureAwait(false);
            await lease.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) { invocation = error; throw; }
        finally { await DomainEventScopeCleanupException.DisposeAsync(scope, invocation).ConfigureAwait(false); }
    }

    /// <summary>What one transaction has queued, in the order it was recorded.</summary>
    private sealed class Batch : ITransactionParticipant
    {
        private readonly List<(RuntimeSubscriberRegistration[] Subscribers, object Envelope)> items = [];
        private readonly Dictionary<(Type, object), int> keyed = [];
        public Guid Id { get; } = Guid.NewGuid();
        public int Count => this.items.Count;
        public bool CommitCanFail => false;

        /// <returns>Whether this is the first item, which is when the run has to be registered.</returns>
        public bool Add((Type, object)? key, RuntimeSubscriberRegistration[] subscribers, object envelope)
        {
            if (key is { } k && this.keyed.TryGetValue(k, out var at))
            {
                this.items[at] = (subscribers, envelope);
                return false;
            }
            if (key is { } added) this.keyed.Add(added, this.items.Count);
            this.items.Add((subscribers, envelope));
            return this.items.Count == 1;
        }

        /// <summary>The work of each subscriber, subscribers in the order their first fact was recorded.</summary>
        public List<(Type Handler, List<(RuntimeSubscriberRegistration, object)> Work)> ByHandler()
        {
            var plan = new List<(Type Handler, List<(RuntimeSubscriberRegistration, object)> Work)>();
            foreach (var (subscribers, envelope) in this.items)
            {
                foreach (var subscriber in subscribers)
                {
                    var index = plan.FindIndex(x => x.Handler == subscriber.HandlerType);
                    if (index < 0) plan.Add((subscriber.HandlerType, [(subscriber, envelope)]));
                    else plan[index].Work.Add((subscriber, envelope));
                }
            }
            return plan;
        }

        public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask CommitAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask RollbackAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }
}
