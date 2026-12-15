using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.DomainEvents;

public sealed partial class DomainEventDispatchTests
{
    [Fact]
    public async Task Only_matching_groups_wake_after_commit_and_the_batch_keeps_earlier_targets()
    {
        var reads = 0;
        var owner = new DomainEventKey<Relayed, string>(fact => { reads++; return fact.Owner; });
        await using var f = new Fixture(configure: services =>
        {
            services.AddDomainEvent<Relayed>("award.relayed", 1);
            services.AddDomainSubscriber<Relayed, RelayedSubscriber>("first", DomainEventDeliveryPolicy.Reliable,
                interest: owner.In("a", "a", "b"));
            services.AddDomainSubscriber<Relayed, RelayedSubscriber>("second", DomainEventDeliveryPolicy.Reliable,
                interest: owner.In("b"));
            services.AddDomainSubscriber<Relayed, RelayedSubscriber>("other", DomainEventDeliveryPolicy.Reliable,
                interest: owner.In("c"));
        });
        var wake = f.Services.GetRequiredService<DomainEventWakeups>();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using (var aborted = f.Scope.Begin())
                await f.Events.EnqueueAsync(new Relayed("c"));
            Assert.False(wake.Reader("other").TryRead(out _));
            await using var tx = f.Scope.Begin();
            await f.Events.EnqueueAsync(new Relayed("b"));
            await f.Events.EnqueueAsync(new Relayed("a"));
            await f.Events.EnqueueAsync(new Relayed("none"));
            Assert.False(wake.Reader("first").TryRead(out _));
            await tx.CommitAsync(default);
        });
        Assert.Equal(4, reads);
        Assert.True(wake.Reader("first").TryRead(out _));
        Assert.True(wake.Reader("second").TryRead(out _));
        Assert.False(wake.Reader("other").TryRead(out _));
        Assert.False(wake.Reader("counter").TryRead(out _));
        Assert.Equal(3, f.Scalar("SELECT COUNT(*) FROM domain_events"));
        Assert.Equal(3, f.Scalar("SELECT COUNT(*) FROM domain_event_deliveries"));
        Assert.Equal(3, await f.Dispatcher.DrainOnceAsync());
        Assert.Equal(4, reads);
    }

    [Fact]
    public async Task Stored_delivery_survives_a_change_to_the_subscription_key()
    {
        var owner = new DomainEventKey<Awarded, string>(fact => fact.Owner);
        await using var first = new Fixture(configure: s => s.AddDomainSubscriber<Awarded, AuditSubscriber>(
            "keyed", DomainEventDeliveryPolicy.Reliable, interest: owner.In("a")));
        await first.SendAsync(new Awarded("a", 2));
        await using var restarted = new Fixture(path: first.Path, configure: s => s.AddDomainSubscriber<Awarded, AuditSubscriber>(
            "keyed", DomainEventDeliveryPolicy.Reliable, interest: owner.In("b")));
        Assert.Equal(1, await restarted.Dispatcher.DrainOnceAsync("keyed"));
        await restarted.SendAsync(new Awarded("a", 5));
        Assert.Equal(0, await restarted.Dispatcher.DrainOnceAsync("keyed"));
        Assert.Equal(2, restarted.Count("audit"));
        Assert.Equal(2, restarted.Scalar("SELECT COUNT(*) FROM domain_event_deliveries WHERE subscriber_id='counter'"));
    }

    private sealed class KillObserver : IDomainEventSubscriber<MonsterDefeated>
    {
        public ValueTask HandleAsync(DomainEventEnvelope<MonsterDefeated> message, CancellationToken ct) =>
            ValueTask.CompletedTask;
    }

    [Fact]
    public void Monster_and_dungeon_keys_route_independently_with_an_unfiltered_observer()
    {
        var monster = new DomainEventKey<MonsterDefeated, int>(e => e.MonsterId);
        var dungeon = new DomainEventKey<MonsterDefeated, int>(e => e.DungeonId);
        var services = new ServiceCollection().AddEventDispatching().AddDomainEvent<MonsterDefeated>("kill", 1);
        services.AddDomainSubscriber<MonsterDefeated, KillObserver>("all", DomainEventDeliveryPolicy.Reliable);
        services.AddDomainSubscriber<MonsterDefeated, KillObserver>("targets", DomainEventDeliveryPolicy.Reliable,
            interest: monster.In(65601, 65305));
        services.AddDomainSubscriber<MonsterDefeated, KillObserver>("map", DomainEventDeliveryPolicy.Reliable,
            interest: dungeon.In(145));
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<DomainEventRegistry>();
        string[] Matches(int id, int map) => registry.SubscribersFor(new MonsterDefeated(new(1), id, 0, map, 0))
            .Select(r => r.SubscriberId).Order().ToArray();
        Assert.Equal(["all", "map", "targets"], Matches(65601, 145));
        Assert.Equal(["all", "targets"], Matches(65305, 144));
        Assert.Equal(["all", "map"], Matches(1, 145));
        Assert.Equal(["all"], Matches(1, 144));
    }

    [Fact]
    public void Production_interests_preserve_owner_scope_and_boss_party_rules()
    {
        var services = new ServiceCollection();
        new ApplicationModule().ConfigureServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<DomainEventRegistry>();
        string[] Inventory(ContainerId id) => registry.SubscribersFor(new InventoryContentsChanged(id))
            .Select(r => r.SubscriberId).Order().ToArray();
        string[] materials = ["achievement.inventory", "quest.daily-challenge-collection", "quest.inventory"];
        Assert.Equal(materials, Inventory(ContainerId.ForCharacter(new(1), InventoryContainerType.Main)));
        Assert.Equal(materials, Inventory(ContainerId.ForAccount(new(1), InventoryContainerType.SharedMaterial)));
        Assert.Equal(["achievement.inventory"], Inventory(ContainerId.ForCharacter(new(1), InventoryContainerType.Equipment)));
        Assert.Empty(Inventory(ContainerId.ForAccountCargo(new(1))));
        Assert.Empty(Inventory(new ContainerId("detached")));
        var map = new DungeonMapCleared(DungeonRunId.New(), 145, default, default, 1, 1, default,
            [new(new(1), new(1), 0, true), new(new(2), new(2), 1, false)]);
        string[] Targets(DungeonMapCleared clear) => registry.SubscribersFor(clear).Select(r => r.SubscriberId).Order().ToArray();
        Assert.Equal(["quest.map-clear", "quest.mirror-map-clear"], Targets(map));
        Assert.Equal(["quest.map-clear", "quest.mirror-map-clear"], Targets(map with { IsMirror = true }));
        Assert.Equal(["quest.map-clear"], Targets(map with { IsMirror = false }));
        Assert.Equal(["marriage.capsule-clear", "quest.map-clear", "quest.mirror-map-clear", "quest.wedding-trial"],
            Targets(map with { IsBossRoom = true }));
        Assert.DoesNotContain("quest.wedding-trial", Targets(map with { IsBossRoom = true, Participants = [map.Participants[0]] }));
        Assert.Equal(2, registry.SubscribersFor(new MonsterDefeated(new(1), 65601, 0, 145, 0)).Count());
    }
}
