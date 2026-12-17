using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.DomainEvents;

public sealed class DomainEventFollowUpTests
{
    [Fact]
    public async Task Subscribers_run_after_the_commit_each_in_a_transaction_of_its_own_and_never_after_a_rollback()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var provider = Provider(out var trace);
            var followUps = provider.GetRequiredService<DomainEventFollowUps>();
            var scope = provider.GetRequiredService<DomainTransactionScope>();
            await using (scope.Begin()) followUps.Follow(new Kill(1));
            Assert.Empty(trace.Seen);

            await using (var publisher = scope.Begin())
            {
                trace.Publisher = scope.Current;
                scope.Current!.Enlist(trace, () => new Mark(trace, "publisher"));
                followUps.Follow(new Kill(2));
                followUps.Follow(new Kill(3));
                Assert.Empty(trace.Seen);
                await publisher.CommitAsync(default);
            }

            Assert.Equal(["first:2", "first:3", "second:2", "second:3"], trace.Seen);
            Assert.Equal(["publisher:commit", "first:commit", "second:commit"], trace.Settled);
            Assert.False(trace.SharedThePublishersTransaction);
        });
    }

    [Fact]
    public async Task A_failing_subscriber_takes_back_only_its_own_work()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var provider = Provider(out var trace);
            trace.FirstFails = true;
            var scope = provider.GetRequiredService<DomainTransactionScope>();
            await using (var publisher = scope.Begin())
            {
                scope.Current!.Enlist(trace, () => new Mark(trace, "publisher"));
                provider.GetRequiredService<DomainEventFollowUps>().Follow(new Kill(1));
                await publisher.CommitAsync(default);
            }

            Assert.Equal(["first:1", "second:1"], trace.Seen);
            Assert.Equal(["publisher:commit", "first:rollback", "second:commit"], trace.Settled);
        });
    }

    [Fact]
    public async Task A_later_payload_under_the_same_key_replaces_the_earlier_one_in_place()
    {
        await TestGameplay.RunAsync(async () =>
        {
            await using var provider = Provider(out var trace);
            var followUps = provider.GetRequiredService<DomainEventFollowUps>();
            var scope = provider.GetRequiredService<DomainTransactionScope>();
            await using (var publisher = scope.Begin())
            {
                followUps.Follow(new Kill(1), key: "bag");
                followUps.Follow(new Kill(2));
                followUps.Follow(new Kill(3), key: "bag");
                await publisher.CommitAsync(default);
            }

            Assert.Equal(["first:3", "first:2", "second:3", "second:2"], trace.Seen);
        });
    }

    [Fact]
    public async Task Follow_ups_that_record_facts_of_their_own_stop_nesting_at_a_fixed_depth()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var trace = new Trace();
            var services = new ServiceCollection().AddLogging();
            services.AddEventDispatching().AddSingleton(trace);
            services.AddRuntimeEventSubscriber<Echo, EchoSubscriber>();
            await using var provider = services.BuildServiceProvider();
            var scope = provider.GetRequiredService<DomainTransactionScope>();
            await using (var publisher = scope.Begin())
            {
                provider.GetRequiredService<DomainEventFollowUps>().Follow(new Echo(1));
                await publisher.CommitAsync(default);
            }

            Assert.Equal(["echo:1", "echo:2", "echo:3", "echo:4"], trace.Seen);
        });
    }

    [Fact]
    public void A_fact_nobody_follows_needs_no_transaction()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddEventDispatching();
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<DomainEventFollowUps>().Follow(new Kill(1));
    }

    private static ServiceProvider Provider(out Trace trace)
    {
        trace = new Trace();
        var services = new ServiceCollection().AddLogging();
        services.AddEventDispatching().AddSingleton(trace);
        services.AddRuntimeEventSubscriber<Kill, FirstSubscriber>();
        services.AddRuntimeEventSubscriber<Kill, SecondSubscriber>();
        return services.BuildServiceProvider();
    }

    private sealed record Kill(int Value) : IDomainEvent;
    private sealed record Echo(int Value) : IDomainEvent;

    private sealed class Trace
    {
        public List<string> Seen { get; } = [];
        public List<string> Settled { get; } = [];
        public bool FirstFails;
        public IDomainTransaction? Publisher;
        public bool SharedThePublishersTransaction;
    }

    private sealed class Mark(Trace trace, string name) : ITransactionParticipant
    {
        public bool CommitCanFail => false;
        public ValueTask PrepareAsync(CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask CommitAsync(CancellationToken ct) { trace.Settled.Add(name + ":commit"); return ValueTask.CompletedTask; }
        public ValueTask RollbackAsync(CancellationToken ct) { trace.Settled.Add(name + ":rollback"); return ValueTask.CompletedTask; }
    }

    private sealed class FirstSubscriber(Trace trace, DomainTransactionScope scope) : IDomainEventSubscriber<Kill>
    {
        public ValueTask HandleAsync(DomainEventEnvelope<Kill> e, CancellationToken ct)
        {
            var current = scope.Current!;
            trace.SharedThePublishersTransaction |= ReferenceEquals(current, trace.Publisher);
            current.Enlist(this, () => new Mark(trace, "first"));
            trace.Seen.Add("first:" + e.Payload.Value);
            return trace.FirstFails ? throw new IOException("The first subscriber failed.") : ValueTask.CompletedTask;
        }
    }

    private sealed class SecondSubscriber(Trace trace, DomainTransactionScope scope) : IDomainEventSubscriber<Kill>
    {
        public ValueTask HandleAsync(DomainEventEnvelope<Kill> e, CancellationToken ct)
        {
            scope.Current!.Enlist(this, () => new Mark(trace, "second"));
            trace.Seen.Add("second:" + e.Payload.Value);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EchoSubscriber(Trace trace, DomainEventFollowUps followUps) : IDomainEventSubscriber<Echo>
    {
        public ValueTask HandleAsync(DomainEventEnvelope<Echo> e, CancellationToken ct)
        {
            trace.Seen.Add("echo:" + e.Payload.Value);
            followUps.Follow(new Echo(e.Payload.Value + 1));
            return ValueTask.CompletedTask;
        }
    }
}
