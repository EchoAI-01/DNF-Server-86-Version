using Dfo.Server.Testing;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.World;
using Dfo.Server.Application.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class DeliveryRelevanceTests
{
    private static OrdinaryQuestEffectTests.Rules Content()
    {
        var content = new OrdinaryQuestEffectTests.Rules();
        content.Quest = content.Quest with { QuestId = 975, ObjectiveTypeCode = "clear map", ObjectiveArguments = [30030], InitialTrigger = 1 };
        return content;
    }
    private static DungeonMapCleared Clear(DateTimeOffset at, int map = 30030) =>
        new(DungeonRunId.New(), 11000, 0, new(0, 29), map, 30, at, [new(new(1), new(71), 0, true)]);
    private static async Task Send(LearningFixture f, DungeonMapCleared clear, bool commit = true)
    {
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IEventService>().EnqueueAsync(clear);
            if (commit) await tx.CommitAsync(default);
        });
    }
    private static async Task Drain(LearningFixture f) =>
        await f.Services.GetRequiredService<DomainEventDispatcher>().DrainOnceAsync("quest.map-clear");
    private static int Trigger(LearningFixture f) => f.Scalar("SELECT trigger_value FROM character_active_quests WHERE quest_id=975");


    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, false, 0)]
    [InlineData(null, false, 1)]
    [InlineData(null, true, 1)]
    public async Task Only_verified_empty_logs_can_skip_the_new_delivery(bool? origin, bool carries, int count)
    {
        await using var f = new LearningFixture(configure: s => s.AddSingleton<IQuestContentRuleService>(Content()));
        await f.SeedAsync();
        if (carries) f.Sql("INSERT INTO character_active_quests VALUES(71,0,975,1)");
        var clear = Clear(DateTimeOffset.UtcNow) with { IsMirror = origin };
        await Send(f, clear, commit: false);
        Assert.Equal(0, Deliveries(f));
        await Send(f, clear);
        Assert.Equal(count, Deliveries(f));
        if (!carries) return;
        Assert.Equal(1, Trigger(f));
        await Drain(f);
        Assert.Equal(0, Trigger(f));
        await Send(f, clear);
        Assert.Equal(count + 1, Deliveries(f));
        await Drain(f);
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM domain_events WHERE event_type='quest.progress-changed'"));
    }

    private static int Deliveries(LearningFixture f) =>
        f.Scalar("SELECT COUNT(*) FROM domain_event_deliveries WHERE subscriber_id='quest.map-clear'");

    [Theory]
    [InlineData(DungeonRunKind.AntonRaid)]
    [InlineData(DungeonRunKind.Guardian)]
    [InlineData(DungeonRunKind.Altar)]
    [InlineData(DungeonRunKind.Tournament)]
    [InlineData(DungeonRunKind.Mirror)]
    public void Departure_interest_is_per_instance_and_unknown_origins_use_full_routing(DungeonRunKind target)
    {
        var filter = Dfo.Server.Application.World.LeaveInterests.For(target).Index;
        var old = new DungeonParticipantLeft(new(3), DungeonRunId.New(), 123);
        var match = Dfo.Server.Application.World.LeaveInterests.Tag(old with { }, target);
        var other = Dfo.Server.Application.World.LeaveInterests.Tag(old with { }, DungeonRunKind.Ordinary);
        Assert.Equal(old, match);
        Assert.Equal(old, other);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(old), System.Text.Json.JsonSerializer.Serialize(match));
        Assert.Contains(filter.Read(match), filter.Keys);
        Assert.DoesNotContain(filter.Read(other), filter.Keys);
        Assert.Contains(filter.Read(old), filter.Keys);
        Assert.Contains(filter.Read(other with { }), filter.Keys);
    }
}
