using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.QuestClearCoupon;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed partial class StackableActionOpeningTests
{
    private static byte[] TowerBody(byte action, uint operand)
    {
        var body = AuraTicketRequest.ToArray();
        body[7] = action;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), operand);
        return body;
    }

    [PvfFact]
    public async Task Tower_coupon_templates_match_actions_destinations_and_individual_daily_limits()
    {
        using var shop = CreateQuestFixture();
        var services = shop.Host.Services;
        var content = services.GetRequiredService<IStackableActionDefinitionSource>();
        var rules = services.GetRequiredService<IItemUseRuleService>();
        int[] skip = [10004956, 10005829, 490000124, 490000148, 490001763, 490001773, 490001921,
            490001986, 490002369, 490002490, 490002784, 490003095, 490003135, 490003563];
        (int Item, int Floor)[] elevators = [(10005830, 50), (10005832, 30), (490000116, 20), (490000117, 40),
            (490000118, 60), (490000414, 80), (490001769, 50), (490001770, 30), (490001980, 88),
            (490002493, 90), (490003096, 50), (490003530, 70)];
        foreach (var (id, floor) in elevators.Concat(skip.Select(id => (id, 0))))
        {
            var action = await content.GetAsync(id, default);
            Assert.True(action is { IsReadable: true }, id.ToString());
            Assert.Equal(floor == 0 ? "[clear layer despair dungeon]" : "[elevator tower of despair]", action.Action);
            Assert.Equal(floor == 0 ? Array.Empty<int>() : new[] { floor - 1 }, action.ActionOperands);
            var rule = await rules.RuleForAsync(id, default);
            Assert.True(rule is { IsReadable: true, StackableType: "[waste]", IsConsumedOnUse: true, MinimumLevel: 70 }, id.ToString());
            Assert.Equal(action.Action, rule.Action);
            Assert.Equal(id is 10005829 or 490001980 ? (int?)null : 1, rule.DailyLimit);
        }
    }

    [PvfTheory]
    [InlineData(10005829, 124, 0, 0, 1)]
    [InlineData(10005829, 124, 0, 9, 10)]
    [InlineData(10005829, 124, 0, 98, 99)]
    [InlineData(10005829, 124, 0, 100, 1)]
    [InlineData(10005830, 137, 49, 0, 49)]
    [InlineData(10005830, 137, 49, 48, 49)]
    [InlineData(490001980, 137, 87, 100, 87)]
    public async Task Tower_coupon_advances_once_preserving_entries_rewards_and_last_run(
        int item, byte action, uint operand, int before, int after)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        if (before != 0) host.Sql($"INSERT INTO character_despair_tower VALUES(1,{before},'real-run')");
        await host.Seed(4, item, 1);
        var body = TowerBody(action, operand);
        await Send(host, 1, body);
        AssertAck(host, 4, action, true);
        Assert.Equal(0, host.Count(item));
        Assert.Equal(after, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower WHERE character_id=1"));
        if (before != 0) Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_despair_tower WHERE last_clear_run='real-run'"));
        Assert.Equal(0, host.Count(1252));
        Assert.DoesNotContain(host.Sender.Messages, x => x is DespairClearRewardNotification);
        if (item == 10005830)
            Assert.Contains(host.Sender.Messages.OfType<ItemUsageCountMessage>().SelectMany(x => x.Items),
                row => row.ItemId == item && row.Remaining == 0);
        var tower = host.Services.GetRequiredService<IDespairTowerDomainService>();
        var status = await TestGameplay.RunAsync(host.Services, async () => await tower.ReadStatusAsync(host.Session.CharacterId, default));
        Assert.Equal(after + 1, status.NextFloor);
        Assert.Equal(1, status.FreeEntriesRemaining);
        host.Sender.Messages.Clear();
        await Send(host, 1, body);
        Assert.Equal(after, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower WHERE character_id=1"));
        Assert.DoesNotContain(host.Sender.Messages, x => x is QuestClearCouponResponse);
    }

    [PvfFact]
    public async Task Tower_coupon_daily_cap_is_per_template_and_does_not_spend_a_tower_attempt()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        var body = TowerBody(124, 0);
        await host.Seed(4, 10004956, 1);
        await Send(host, 1, body);
        AssertAck(host, 4, 124, true);
        Assert.Equal(1, host.Scalar("SELECT value FROM character_daily_counters WHERE counter_key='consumable_used_10004956'"));
        await host.Seed(4, 10004956, 1);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        host.Sender.Messages.Clear();
        await Send(host, 2, body);
        AssertAck(host, 4, 124, false);
        Assert.Equal(1, host.Count(10004956));
        Assert.Equal(1, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower"));
        host.Clock.Advance(TimeSpan.FromDays(1));
        host.Sender.Messages.Clear();
        await Send(host, 3, body);
        AssertAck(host, 4, 124, true);
        Assert.Equal(2, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower"));
        Assert.Equal(1, host.Scalar("SELECT value FROM character_daily_counters WHERE counter_key='consumable_used_10004956'"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE counter_key LIKE 'despair.%'"));
    }

    [PvfFact]
    public async Task Tower_coupon_unlimited_template_replays_once_and_can_skip_again_with_a_new_request()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(4, 10005829, 2);
        var body = TowerBody(124, 0);
        await Send(host, 1, body);
        await Send(host, 1, body);
        Assert.Equal(1, host.Count(10005829));
        Assert.Equal(1, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower"));
        host.Clock.Advance(TimeSpan.FromSeconds(11));
        host.Sender.Messages.Clear();
        await Send(host, 2, body);
        AssertAck(host, 4, 124, true);
        Assert.Equal(0, host.Count(10005829));
        Assert.Equal(2, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE counter_key='consumable_used_10005829'"));
    }

    [PvfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tower_coupon_rolls_back_progress_count_and_inventory_on_late_failure(bool failCost)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(4, 10005830, 1);
        host.Sql("INSERT INTO character_despair_tower VALUES(1,12,'real-run')");
        host.Sql(failCost
            ? "CREATE TRIGGER fail_ticket BEFORE DELETE ON item_slots WHEN OLD.id=10005830 BEGIN SELECT RAISE(ABORT,'cost'); END;"
            : "CREATE TRIGGER fail_limit BEFORE INSERT ON character_daily_counters WHEN NEW.counter_key='consumable_used_10005830' BEGIN SELECT RAISE(ABORT,'limit'); END;");
        await Send(host, 1, TowerBody(137, 49));
        AssertAck(host, 4, 137, false);
        Assert.Equal(1, host.Count(10005830));
        Assert.Equal(12, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE counter_key='consumable_used_10005830'"));
    }

    [PvfTheory]
    [InlineData(10005829, 124, 0, 99, 86)]
    [InlineData(10005829, 124, 0, 1, 69)]
    [InlineData(10005829, 124, 1, 1, 86)]
    [InlineData(10005829, 137, 49, 1, 86)]
    [InlineData(10005830, 124, 0, 1, 86)]
    [InlineData(10005830, 137, 89, 1, 86)]
    [InlineData(10005830, 137, 0, 1, 86)]
    [InlineData(10005830, 137, 49, 49, 86)]
    [InlineData(10005830, 137, 49, 50, 86)]
    [InlineData(490002368, 124, 0, 1, 86)]
    public async Task Tower_coupon_rejects_ineligible_or_mismatched_requests_without_mutation(
        int item, byte action, uint operand, int before, byte level)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(level, 1);
        host.Sql($"INSERT INTO character_despair_tower VALUES(1,{before},'real-run')");
        await host.Seed(4, item, 1);
        await Send(host, 1, TowerBody(action, operand));
        AssertAck(host, 4, action, false);
        Assert.Equal(1, host.Count(item));
        Assert.Equal(before, host.Scalar("SELECT highest_cleared_floor FROM character_despair_tower WHERE character_id=1"));
    }
}
