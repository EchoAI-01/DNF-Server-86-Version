using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Events;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Data.World;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Events;

public sealed class ManagedEventClearInterestTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2024-03-01T00:00:00Z");
    private static readonly DateTimeOffset End = Start.AddDays(1);

    private static DungeonClearSettled Clear(DateTimeOffset at) =>
        new(new(1), new(71), DungeonRunId.New(), 145, DungeonDifficulty.Normal, DungeonRunKind.Ordinary, 60, at)
        {
            ClearOpen = true, ClearedAt = at.AddSeconds(-5), Participated = true, Awarded = true,
        };

    private static int Sent(LearningFixture f, string subscriber) =>
        f.Scalar($"SELECT COUNT(*) FROM domain_event_deliveries WHERE subscriber_id='{subscriber}'");

    [Fact]
    public async Task Only_active_settlements_are_routed_and_a_switch_change_in_the_same_transaction_is_visible()
    {
        await using var f = new LearningFixture();
        await f.SeedAsync();
        var definition = WeeklyAttendanceEvent.Definition;
        var configuration = definition.InitialConfiguration with { Enabled = true, StartsAt = Start, EndsAt = End };
        var store = f.Services.GetRequiredService<IEventPersistence>();
        var events = f.Services.GetRequiredService<IEventService>();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await events.EnqueueAsync(Clear(Start));
            Assert.True(await store.SaveAsync(definition.EventId, 0, configuration, default));
            await events.EnqueueAsync(Clear(Start.AddTicks(-1)));
            await events.EnqueueAsync(Clear(Start));
            await events.EnqueueAsync(Clear(End.AddTicks(-1)));
            await events.EnqueueAsync(Clear(End));
            Assert.True(await store.SaveAsync(definition.EventId, 1, configuration with { Enabled = false }, default));
            await events.EnqueueAsync(Clear(Start));
            await tx.CommitAsync(default);
        });

        Assert.Equal(6, f.Scalar("SELECT COUNT(*) FROM domain_events WHERE event_type='dungeon.clear-settled'"));
        Assert.Equal(6, Sent(f, "quest.daily-challenge-clear"));
        Assert.Equal(2, Sent(f, "weekly-attendance.dungeon-clear"));
        Assert.Equal(0, Sent(f, "recommended-clear.dungeon-clear"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    public async Task Unreadable_configuration_defers_to_the_reliable_consumer(string input)
    {
        await using var f = new LearningFixture();
        await f.SeedAsync();
        var id = WeeklyAttendanceEvent.Definition.EventId;
        f.Sql($"INSERT INTO event_configuration(event_id,revision,input) VALUES({id},1,'{input}')");
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IEventService>().EnqueueAsync(Clear(Start));
            await tx.CommitAsync(default);
        });

        Assert.Equal(1, Sent(f, "weekly-attendance.dungeon-clear"));
        Assert.Equal(1, Sent(f, "quest.daily-challenge-clear"));
        Assert.Equal(0, Sent(f, "recommended-clear.dungeon-clear"));
    }

    [Fact]
    public async Task Rolled_back_switch_and_deliveries_do_not_leak_into_the_next_settlement()
    {
        await using var f = new LearningFixture();
        await f.SeedAsync();
        var definition = WeeklyAttendanceEvent.Definition;
        var store = f.Services.GetRequiredService<IEventPersistence>();
        var events = f.Services.GetRequiredService<IEventService>();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using (var tx = f.Scope.Begin())
            {
                Assert.True(await store.SaveAsync(definition.EventId, 0,
                    definition.InitialConfiguration with { Enabled = true, StartsAt = Start, EndsAt = End }, default));
                await events.EnqueueAsync(Clear(Start));
            }
            await using var next = f.Scope.Begin();
            await events.EnqueueAsync(Clear(Start));
            await next.CommitAsync(default);
        });

        Assert.Equal(1, Sent(f, "quest.daily-challenge-clear"));
        Assert.Equal(0, Sent(f, "weekly-attendance.dungeon-clear"));
    }
}
