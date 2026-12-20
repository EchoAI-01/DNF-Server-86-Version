using System.Buffers.Binary;
using Dfo.Server.Data.Characters;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Rental;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Settlement;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.CharacterBuffs;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.QuestCompletion;
using Dfo.Server.Protocol.Game.QuestClearCoupon;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed partial class StackableActionOpeningTests
{
    [PvfFact]
    public async Task Quest_tickets_read_all_retained_templates_and_the_selected_epic_policy()
    {
        using var shop = CreateQuestFixture();
        var actions = shop.Host.Services.GetRequiredService<IStackableActionDefinitionSource>();
        int[] epic = [10003197, 10003198, 10003199, 10003200, 10003201, 10003230, 2683657];
        foreach (var id in epic)
        {
            var item = await actions.GetAsync(id, default);
            Assert.True(item is { IsReadable: true, Action: "[quest clear coupon]", ExcludedEpicQuests: [649, 650] }, id.ToString());
        }
        int[] titles = [10006087, 10006106, 10006417, 490000006, 490000153, 490000694, 490001424, 490001724,
            490001880, 490001926, 490001939, 490001977, 490002785, 490002880, 490003565];
        foreach (var id in titles)
            Assert.True(await actions.GetAsync(id, default) is { IsReadable: true, Action: "[achievement quest clear]" }, id.ToString());
    }

    [PvfFact]
    public async Task Direct_chain_resolves_first_advancement_without_turning_in_other_branches()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql("""
            UPDATE characters SET grow_type=0 WHERE character_id=1;
            INSERT INTO character_active_quests VALUES(1,0,13099,1);
            INSERT INTO character_quest_notify_selections VALUES(1,0,13099);
            """);
        var services = host.Services;
        var direct = services.GetRequiredService<DirectQuestCompletionDomainService>();
        await TestGameplay.RunAsync(services, async () =>
        {
            await using var tx = ((DomainTransactionScope)services.GetRequiredService<IDomainTransactionAccessor>()).Begin();
            using var footprint = new TestEffectFootprints.Lease(host.Session);
            await Assert.ThrowsAsync<OpeningRejectedException>(async () => await direct.CompleteDirectlyAsync(
                host.Session, new DirectQuestTarget.Single(7803), host.Clock.GetUtcNow(), footprint, default));
            var result = await direct.CompleteDirectlyAsync(host.Session, new DirectQuestTarget.Chain(7803),
                host.Clock.GetUtcNow(), footprint, default);
            Assert.Equal(new[] { 7803, 13099 }, result.Clearance.CompletedQuestIds);
            await tx.CommitAsync(default);
        });
        Assert.Equal(1, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_active_quests"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_quest_notify_selections"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE slot_index IN (7807,7810,7814)"));
    }

    [PvfFact]
    public async Task Direct_completion_rolls_back_the_coupon_and_quest_when_the_flag_write_fails()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql("""
            UPDATE characters SET level=1,exp=0 WHERE character_id=1;
            INSERT INTO character_active_quests VALUES(1,0,101,1);
            INSERT INTO character_quest_notify_selections VALUES(1,0,101);
            CREATE TRIGGER reject_direct BEFORE INSERT ON character_invisible_flags
                WHEN NEW.slot_index=101 BEGIN SELECT RAISE(ABORT,'forced failure'); END;
            """);
        await host.Seed(6, 10003230, 1);
        var failure = await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(async () =>
            await EffectRequestTransport.SendRaw(host, new(1, 0x0022, 0, 1), Convert.FromHexString("22006500FFFF01000600")));
        Assert.Contains("forced failure", failure.Message);
        Assert.DoesNotContain(host.Sender.Messages.OfType<FinishQuestAcknowledgement>(), x => x.Finished);
        Assert.Equal(1, host.Count(10003230));
        Assert.Equal(101, host.Scalar("SELECT SUM(quest_id) FROM character_active_quests"));
        Assert.Equal(101, host.Scalar("SELECT SUM(quest_id) FROM character_quest_notify_selections"));
        Assert.Equal(0, host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
    }

    [PvfTheory]
    [InlineData(10006087, 10, 0)]
    [InlineData(10006087, 16, 1)]
    [InlineData(10006106, 16, 0)]
    [InlineData(10006417, 16, 0)]
    public async Task Achievement_ticket_uses_current_level_and_template_exclusions(int item, int level, int special)
    {
        using var shop = CreateTitleFixture();
        var host = shop.Host;
        host.SetLevel(checked((byte)level), 1);
        await host.Seed(4, item, 1);
        var body = AuraTicketRequest.ToArray();
        body[7] = 98;
        await Send(host, 1, body);
        AssertAck(host, 4, 98, true);
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE slot_index=4303"));
        Assert.Equal(special, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE slot_index=10002"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE slot_index=5"));
    }

    [PvfFact]
    public async Task Achievement_ticket_only_unlocks_titles_once_and_keeps_unrelated_quests()
    {
        using var shop = CreateTitleFixture();
        var host = shop.Host;
        host.Sql("""
            INSERT INTO character_active_quests VALUES(1,0,4303,1),(1,1,12855,1);
            INSERT INTO character_quest_notify_selections VALUES(1,0,4303),(1,1,12855);
            """);
        await host.Seed(4, 10006087, 2);
        var body = AuraTicketRequest.ToArray();
        body[7] = 98;
        var xp = host.Scalar("SELECT exp FROM characters WHERE character_id=1");
        await Send(host, 1, body);
        AssertAck(host, 4, 98, true);
        Assert.Equal(1, host.Count(10006087));
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE slot_index=4303 AND flag_value=1"));
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_achievement_complete WHERE achievement_id=6501"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE slot_index IN (1332,3606,5853,12855,975)"));
        Assert.Equal(12855, host.Scalar("SELECT SUM(quest_id) FROM character_active_quests"));
        Assert.Equal(12855, host.Scalar("SELECT SUM(quest_id) FROM character_quest_notify_selections"));
        Assert.Equal(xp, host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
        host.Sender.Messages.Clear();
        await Send(host, 2, body);
        AssertAck(host, 4, 98, false);
        Assert.Equal(1, host.Count(10006087));
    }

    [PvfFact]
    public async Task Selected_epic_coupon_consumes_slot_six_only_for_an_accepted_epic()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql("""
            UPDATE characters SET level=1,exp=0 WHERE character_id=1;
            INSERT INTO character_active_quests VALUES(1,0,101,1),(1,1,4303,1);
            INSERT INTO character_quest_notify_selections VALUES(1,0,101);
            """);
        await host.Seed(6, 10003230, 2);
        async Task Use(ushort quest, ushort slot, bool success)
        {
            host.Sender.Messages.Clear();
            var body = Convert.FromHexString("22006500FFFF01000600");
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), quest);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), slot);
            await EffectRequestTransport.SendRaw(host, new(1, 0x0022, 0, EffectRequestTransport.FreshSequence(host)), body);
            Assert.Equal(success, Assert.Single(host.Sender.Messages.OfType<FinishQuestAcknowledgement>()).Finished);
        }
        await Use(4303, 6, false);
        await Use(1016, 6, false);
        await Use(101, 7, false);
        await Use(101, 0, false);
        await host.Seed(7, 10006087, 1);
        await Use(101, 7, false);
        Assert.Equal(1, host.Count(10006087));
        Assert.Equal(2, host.Count(10003230));
        await Use(101, 6, true);
        Assert.Equal(1, host.Count(10003230));
        Assert.Equal(4303, host.Scalar("SELECT SUM(quest_id) FROM character_active_quests"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_quest_notify_selections"));
        Assert.True(host.Scalar("SELECT exp FROM characters WHERE character_id=1") > 0);
        Assert.Equal(100000, host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        await Use(101, 6, false);
        Assert.Equal(1, host.Count(10003230));
    }

    [PvfFact]
    public async Task First_awakening_reads_the_retained_templates_and_each_current_career_chain()
    {
        using var shop = CreateQuestFixture();
        var services = shop.Host.Services;
        var actions = services.GetRequiredService<IStackableActionDefinitionSource>();
        var uses = services.GetRequiredService<IItemUseRuleService>();
        int[] tickets =
        [
            10004717, 10004941, 10005342, 10005938, 10006085, 10006340,
            10006418, 10006504, 10006632, 10006706, 10007534, 10008465,
            10157835, 490000007, 490000051, 490000111, 490000477, 490000733,
            490000739, 490001310, 490001869, 490001935, 490002878, 490003029,
            490003184, 490003558, 490700077,
        ];
        foreach (var id in tickets)
        {
            Assert.True(await actions.GetAsync(id, default) is { IsReadable: true, Action: "[first awaken clear]" }, $"Action {id}");
            Assert.True(await uses.RuleForAsync(id, default) is { IsReadable: true, Action: "[first awaken clear]", StackableType: "[etc]" }, $"Rule {id}");
        }
        var quests = await services.GetRequiredService<Dfo.Server.Abstractions.Quests.IQuestContentRuleService>().AllAsync(default);
        var seen = new HashSet<int>();
        foreach (byte job in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 11, 12, 13 })
        {
            var family = AwakeningCouponRules.Family(job);
            foreach (var grow in quests.Where(q => q.JobChangeQuestCode == 2 && q.JobRestriction?.JobFamilies.Contains(family) == true)
                .Select(q => q.GrowTypeRequirement!.Value).Distinct())
            {
                var chain = AwakeningCouponRules.FirstChain(
                    quests, new(job, grow), 50);
                Assert.Equal(4, chain.Count);
                Assert.All(chain, id => Assert.True(seen.Add(id)));
            }
        }
        Assert.Equal(168, seen.Count);
        foreach (var job in new[] { 9, 10 })
        {
            Assert.Equal(new[] { 2680 }, AwakeningCouponRules.FirstChain(quests, new(job), 50, allowsSelf: true));
            Assert.Throws<OpeningRejectedException>(() => AwakeningCouponRules.FirstChain(quests, new(job), 50));
        }
    }

    [PvfFact]
    public async Task First_awakening_completes_only_the_current_chain_and_replays_current_state()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql("""
            UPDATE characters SET grow_type=1 WHERE character_id=1;
            INSERT INTO character_invisible_flags VALUES(1,974,2);
            INSERT INTO character_active_quests VALUES(1,0,975,11),(1,1,1016,7);
            INSERT INTO character_quest_notify_selections VALUES(1,0,975),(1,1,1016);
            INSERT INTO character_quest_acceptance_times VALUES(1,0,100),(1,1,200);
            """);
        await host.Seed(4, 10005342, 2);
        var body = AuraTicketRequest.ToArray();
        body[7] = 118;
        var experience = host.Scalar("SELECT exp FROM characters WHERE character_id=1");
        await Send(host, 1, body);
        AssertAck(host, 4, 118, true);
        Assert.Equal(17, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
        Assert.Equal(2, host.Scalar("SELECT flag_value FROM character_invisible_flags WHERE character_id=1 AND slot_index=974"));
        Assert.Equal(3, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (975,976,977) AND flag_value=1"));
        Assert.Equal(1016, host.Scalar("SELECT SUM(quest_id) FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(1016, host.Scalar("SELECT SUM(quest_id) FROM character_quest_notify_selections WHERE character_id=1"));
        Assert.Equal(200, host.Scalar("SELECT SUM(accepted_at_ticks) FROM character_quest_acceptance_times WHERE character_id=1"));
        Assert.Equal(experience, host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
        Assert.Equal(100000, host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        Assert.Contains(host.Sender.Messages, x => x is SkillStateMessage);
        Assert.Contains(host.Sender.Messages, x => x is AcceptedQuestProgressMessage);
        Assert.Contains(host.Sender.Messages, x => x is ExtendedUserStateMessage);
        Assert.Equal(1, host.Count(10005342));
        host.Sender.Messages.Clear();
        await Send(host, 1, body);
        Assert.DoesNotContain(host.Sender.Messages, x => x is QuestClearCouponResponse);
        host.Sender.Messages.Clear();
        await Send(host, 2, body);
        AssertAck(host, 4, 118, false);
        Assert.Equal(1, host.Count(10005342));
    }

    [PvfTheory]
    [InlineData("UPDATE character_condition SET is_hardcore_mode=1 WHERE character_id=1;")]
    [InlineData("INSERT INTO character_invisible_flags VALUES(1,977,1);")]
    public async Task First_awakening_respects_hardcore_and_existing_completion(string setup)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql("UPDATE characters SET grow_type=1 WHERE character_id=1;" + setup);
        await host.Seed(4, 10005342, 1);
        var body = AuraTicketRequest.ToArray();
        body[7] = 118;
        await Send(host, 1, body);
        AssertAck(host, 4, 118, false);
        Assert.Equal(1, host.Count(10005342));
        Assert.Equal(1, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
    }

    [PvfTheory]
    [InlineData(3, 3, 10005342, 970)]
    [InlineData(9, 0, 490003029, 2680)]
    [InlineData(10, 0, 490003558, 2680)]
    public async Task First_awakening_without_accepted_quests_preserves_the_job(int job, int grow, int item, int final)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.Sql($"UPDATE characters SET job={job},grow_type={grow} WHERE character_id=1;");
        await host.Seed(4, item, 1);
        var body = AuraTicketRequest.ToArray();
        body[7] = 118;
        await Send(host, 1, body);
        AssertAck(host, 4, 118, true);
        Assert.Equal(grow + 16, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
        Assert.Equal(1, host.Scalar($"SELECT flag_value FROM character_invisible_flags WHERE character_id=1 AND slot_index={final}"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (4484,2681)"));
        Assert.Equal(0, host.Count(item));
    }

    [PvfTheory]
    [InlineData(10004717, 1, 86, false)] // priest only
    [InlineData(10005342, 0, 86, false)]
    [InlineData(10005342, 17, 86, false)]
    [InlineData(10005342, 33, 86, false)]
    [InlineData(10005342, 1, 49, false)]
    [InlineData(10005342, 1, 86, true)]
    [InlineData(10003676, 1, 86, false)]
    public async Task First_awakening_rejects_ineligible_or_rolled_back_uses(int item, int grow, byte level, bool rollback)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(level);
        host.Sql($"UPDATE characters SET grow_type={grow} WHERE character_id=1; INSERT INTO character_active_quests VALUES(1,0,975,11);");
        if (rollback) host.Sql("CREATE TRIGGER reject_awaken BEFORE UPDATE OF grow_type ON characters BEGIN SELECT RAISE(ABORT,'forced'); END;");
        await host.Seed(4, item, 1);
        var body = AuraTicketRequest.ToArray();
        body[7] = 118;
        await Send(host, 1, body);
        AssertAck(host, 4, 118, false);
        Assert.Equal(1, host.Count(item));
        Assert.Equal(grow, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
        Assert.Equal(975, host.Scalar("SELECT quest_id FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1"));
    }

    [PvfFact]
    public async Task Second_awakening_resolves_all_retained_tickets_and_career_chains()
    {
        using var shop = CreateQuestFixture();
        var services = shop.Host.Services;
        var actions = services.GetRequiredService<IStackableActionDefinitionSource>();
        var uses = services.GetRequiredService<IItemUseRuleService>();
        int[] tickets =
        [
            10005343, 10005939, 10006086, 10006419, 10006633, 10157836,
            490000008, 490000052, 490000112, 490000317, 490000734, 490000742,
            490001857, 490001936, 490002879, 490003032, 490003185, 490003567,
        ];
        foreach (var id in tickets)
        {
            Assert.True(await actions.GetAsync(id, default) is { IsReadable: true, Action: "[second awaken clear]",
                ActionOperands: [0] or [0, 1], BlockedInHardcore: true }, $"Action {id}");
            Assert.True(await uses.RuleForAsync(id, default) is { IsReadable: true, Action: "[second awaken clear]",
                MinimumLevel: 75, StackableType: "[etc]" }, $"Rule {id}");
        }
        var quests = await services.GetRequiredService<Dfo.Server.Abstractions.Quests.IQuestContentRuleService>().AllAsync(default);
        var seen = new HashSet<int>();
        foreach (byte job in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 11, 12, 13 })
        {
            var family = AwakeningCouponRules.Family(job);
            foreach (var grow in quests.Where(q => q.JobChangeQuestCode == 2 && q.JobRestriction?.JobFamilies.Contains(family) == true)
                .Select(q => q.GrowTypeRequirement!.Value).Distinct())
            {
                var first = AwakeningCouponRules.FirstChain(quests, new(job, grow), 75);
                var second = AwakeningCouponRules.SecondChain(quests, new(job, grow, 1), 75, first[^1]);
                Assert.Equal(2, second.Count);
                Assert.All(second, id => Assert.True(seen.Add(id)));
            }
        }
        Assert.Equal(84, seen.Count);
    }

    [PvfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Second_awakening_repairs_missing_first_marks_and_clears_both_logs_atomically(bool rollback)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(75);
        host.Sql("""
            UPDATE characters SET job=3,grow_type=19 WHERE character_id=1;
            INSERT INTO character_invisible_flags VALUES(1,967,2),(1,12837,1);
            INSERT INTO character_active_quests VALUES(1,0,968,5),(1,1,12838,3),(1,2,1016,7);
            INSERT INTO character_quest_notify_selections VALUES(1,0,968),(1,1,12838),(1,2,1016);
            INSERT INTO character_quest_acceptance_times VALUES(1,0,100),(1,1,200),(1,2,300);
            """);
        if (rollback) host.Sql("CREATE TRIGGER reject_awaken BEFORE UPDATE OF grow_type ON characters BEGIN SELECT RAISE(ABORT,'forced'); END;");
        await host.Seed(4, 10005343, 2);
        var exp = host.Scalar("SELECT exp FROM characters WHERE character_id=1");
        var body = AuraTicketRequest.ToArray();
        body[7] = 120;
        await Send(host, 1, body);
        AssertAck(host, 4, 120, !rollback);
        Assert.Equal(rollback ? 19 : 35, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
        Assert.Equal(rollback ? 2 : 1, host.Count(10005343));
        Assert.Equal(2, host.Scalar("SELECT flag_value FROM character_invisible_flags WHERE character_id=1 AND slot_index=967"));
        Assert.Equal(rollback ? 1 : 5, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (968,969,970,12837,12838) AND flag_value=1"));
        Assert.Equal(rollback ? 600 : 300, host.Scalar("SELECT SUM(accepted_at_ticks) FROM character_quest_acceptance_times WHERE character_id=1"));
        foreach (var table in new[] { "character_active_quests", "character_quest_notify_selections" })
            Assert.Equal(rollback ? 968 + 12838 + 1016 : 1016, host.Scalar($"SELECT SUM(quest_id) FROM {table} WHERE character_id=1"));
        Assert.Equal(exp, host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
        Assert.Equal(100000, host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        if (rollback) return;
        Assert.Contains(host.Sender.Messages, x => x is SkillStateMessage);
        Assert.Contains(host.Sender.Messages, x => x is ExtendedUserStateMessage);
        Assert.Contains(host.Sender.Messages, x => x is AcceptedQuestProgressMessage);
        host.Sender.Messages.Clear();
        await Send(host, 1, body);
        Assert.DoesNotContain(host.Sender.Messages, x => x is QuestClearCouponResponse);
        host.Sender.Messages.Clear();
        await Send(host, 2, body);
        AssertAck(host, 4, 120, false);
        Assert.Equal(1, host.Count(10005343));
    }

    [PvfTheory]
    [InlineData(0, 0, 86, 10005343, 0, false)]
    [InlineData(0, 1, 86, 10005343, 0, false)]
    [InlineData(0, 1, 86, 10005343, 977, false)]
    [InlineData(0, 17, 74, 10005343, 977, false)]
    [InlineData(0, 17, 86, 10005343, 4730, false)]
    [InlineData(0, 17, 86, 10005342, 977, false)]
    [InlineData(0, 33, 86, 10005343, 977, false)]
    [InlineData(12, 17, 86, 10005343, 0, false)]
    [InlineData(9, 16, 86, 10005343, 2680, false)]
    [InlineData(9, 0, 86, 490003567, 2680, false)]
    [InlineData(9, 16, 86, 490003567, 2680, true)]
    [InlineData(10, 16, 86, 490003567, 0, true)]
    [InlineData(3, 19, 86, 10005343, 970, true)]
    public async Task Second_awakening_requires_the_matching_ticket_and_first_stage(
        int job, int grow, byte level, int item, int mark, bool allowed)
    {
        var log = new ActionLog<DirectQuestCompletionRuleService>();
        using var shop = CreateQuestFixture(services => services.AddSingleton<ILogger<DirectQuestCompletionRuleService>>(log));
        var host = shop.Host;
        host.SetLevel(level);
        host.Sql($"UPDATE characters SET job={job},grow_type={grow} WHERE character_id=1;");
        if (mark > 0) host.Sql($"INSERT INTO character_invisible_flags VALUES(1,{mark},1);");
        if (job == 3) host.Sql("INSERT INTO character_invisible_flags VALUES(1,967,1),(1,968,1),(1,969,1);");
        if (grow == 1 && mark == 0) host.Sql("INSERT INTO character_active_quests VALUES(1,0,975,9);");
        await host.Seed(4, item, 1);
        var body = AuraTicketRequest.ToArray();
        body[7] = 120;
        await Send(host, 1, body);
        AssertAck(host, 4, 120, allowed);
        Assert.Equal(grow is 0 or 1 && mark != 0, log.Levels.Contains(LogLevel.Warning));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
        Assert.Equal(allowed ? 0 : 1, host.Count(item));
        Assert.Equal(allowed ? grow + 16 : grow, host.Scalar("SELECT grow_type FROM characters WHERE character_id=1"));
        if (!allowed)
        {
            Assert.Equal(mark > 0 ? 1 : 0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1"));
            if (grow == 1 && mark == 0)
                Assert.Equal(975, host.Scalar("SELECT quest_id FROM character_active_quests WHERE character_id=1"));
            Assert.Empty(host.Sender.Messages.OfType<SkillStateMessage>());
        }
        else if (job is 9 or 10)
        {
            Assert.Equal(2, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (2680,2681) AND flag_value=1"));
            Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (4484,4488)"));
        }
        else Assert.Equal(6, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (967,968,969,970,12837,12838) AND flag_value=1"));
    }

    private const int TransitionCapsule = 10003676;

    [PvfTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Town_monster_selects_once_and_publishes_the_same_model_until_expiry(int count)
    {
        using var shop = new CeraShopFixture(useArchive: true,
            configure: services => services.AddSingleton<ICharacterSkillPointDomainService, CharacterSkillPointDomainService>());
        var host = shop.Host;
        // Use the real current view so the public state includes the committed runtime disguise.
        host.Sql("""
            INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0),(2,0);
            INSERT INTO character_pvp_record(character_id) VALUES(1),(2);
            INSERT INTO character_pvp_skill_state(character_id) VALUES(1),(2);
            INSERT INTO character_settings(character_id) VALUES(1),(2);
            INSERT INTO character_expert_job(character_id) VALUES(1),(2);
            """);
        var rules = host.Services.GetRequiredService<IItemUseEffectRuleService>();
        var rule = await rules.TownMonsterActionRuleAsync(TransitionCapsule, default);
        Assert.NotNull(rule);
        Assert.Null(await rules.OrdinaryUseRuleAsync(TransitionCapsule, default));
        Assert.Equal(26, rule.DisguiseChoices.Select(x => x.Appearance.ModelId).Distinct().Count());
        Assert.All(rule.DisguiseChoices, choice =>
        {
            Assert.Equal(TownDisguiseModelKind.Monster, choice.Appearance.Kind);
            Assert.Equal(300, choice.DurationSeconds);
        });
        await host.Seed(4, TransitionCapsule, count);
        var at = host.Clock.GetUtcNow();
        var body = AuraTicketRequest.ToArray();
        body[7] = 111;
        await Send(host, 1, body);
        AssertAck(host, 4, 111, true);
        Assert.IsType<QuestClearCouponResponse>(host.Sender.Messages.First());
        Assert.Contains(host.Sender.Messages, x => x is InventoryDeltaMessage);
        var state = Assert.Single(host.Sender.Messages.OfType<CurrentUserStateMessage>());
        Assert.Equal(1023, Assert.Single(host.Sender.Messages.OfType<CharacterBuffAdded>()).BuffId);
        var selected = Assert.IsType<TownDisguiseAppearance>(state.Public.TownDisguise);
        Assert.Contains(rule.DisguiseChoices, x => x.Appearance == selected);
        Assert.Equal(count - 1, host.Count(TransitionCapsule));
        host.Sender.Messages.Clear();
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        await Send(host, 1, body);
        Assert.DoesNotContain(host.Sender.Messages, x => x is QuestClearCouponResponse or CharacterBuffAdded);
        Assert.Equal(count - 1, host.Count(TransitionCapsule));
        var disguises = host.Services.GetRequiredService<ITownDisguiseDomainService>();
        Assert.Equal(selected, disguises.ActiveDisguiseOf(host.Session, at.AddSeconds(299)));
        Assert.Null(disguises.ActiveDisguiseOf(host.Session, at.AddSeconds(300)));
    }

    [PvfFact]
    public async Task Town_monster_does_not_publish_or_apply_if_debit_fails()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(4, TransitionCapsule, 1);
        host.Sql("CREATE TRIGGER reject_capsule BEFORE DELETE ON item_slots WHEN OLD.id=10003676 BEGIN SELECT RAISE(ABORT,'forced'); END;");
        var body = AuraTicketRequest.ToArray();
        body[7] = 111;
        await Send(host, 1, body);
        AssertAck(host, 4, 111, false);
        Assert.Equal(1, host.Count(TransitionCapsule));
        Assert.DoesNotContain(host.Sender.Messages, x => x is CurrentUserStateMessage or CharacterBuffAdded);
        Assert.Null(host.Services.GetRequiredService<Dfo.Server.Application.Inventory.PotionBuffDomainService>()
            .MatchOf(host.Session.CharacterId));
        Assert.Null(host.Services.GetRequiredService<ITownDisguiseDomainService>()
            .ActiveDisguiseOf(host.Session, host.Clock.GetUtcNow()));
    }

    [PvfTheory]
    [InlineData(TransitionCapsule, 111, true)]
    [InlineData(TransitionCapsule, 85, true)]
    [InlineData(10002203, 111, false)]
    public async Task Town_monster_rejects_wrong_action_or_place(int item, byte action, bool dungeon)
    {
        using var shop = new CeraShopFixture(useArchive: true, questProtocol: true);
        var host = shop.Host;
        await host.Seed(4, item, 1);
        if (dungeon) EnterCapsuleDungeon(host, 144);
        var body = AuraTicketRequest.ToArray();
        body[7] = action;
        await Send(host, 1, body);
        AssertAck(host, 4, action, false);
        Assert.Equal(1, host.Count(item));
        Assert.DoesNotContain(host.Sender.Messages, x => x is CurrentUserStateMessage);
    }

    [PvfFact]
    public async Task Ridable_templates_are_action_only_and_do_not_start_durable_cooldown()
    {
        using var shop = new CeraShopFixture(useArchive: true, questProtocol: true);
        var rules = shop.Host.Services.GetRequiredService<IItemUseEffectRuleService>();
        foreach (var id in Enumerable.Range(10002260, 26).Prepend(10002203))
        {
            var rule = await rules.RidableActionRuleAsync(id, default);
            Assert.NotNull(rule);
            Assert.Null(rules.CooldownFor(id, rule));
            Assert.Null(await rules.OrdinaryUseRuleAsync(id, default));
        }
    }

    [PvfTheory]
    [InlineData(10002203, 1)]
    [InlineData(10002260, 2)]
    public async Task Ridable_ack_precedes_inventory_and_does_not_replay_transformation(int item, int count)
    {
        using var shop = new CeraShopFixture(useArchive: true, questProtocol: true);
        var host = shop.Host;
        await host.Seed(4, item, count);
        EnterCapsuleDungeon(host, 144);
        var body = AuraTicketRequest.ToArray();
        body[7] = 85;
        await Send(host, 1, body);
        AssertAck(host, 4, 85, true);
        var messages = host.Sender.Messages.ToArray();
        var ack = Assert.IsType<QuestClearCouponResponse>(messages[0]);
        Assert.Equal(new byte[] { 1, 4, 0, 0, 85, 0, 0, 0 }, QuestClearCouponPayloadCodec.Encode(ack));
        Assert.Contains(messages.Skip(1), message => message is InventoryDeltaMessage);
        Assert.Equal(count - 1, host.Count(item));
        host.Sender.Messages.Clear();
        await Send(host, 1, body);
        Assert.DoesNotContain(host.Sender.Messages, message => message is QuestClearCouponResponse);
        Assert.Equal(count - 1, host.Count(item));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_consumable_cooldowns"));
    }

    [PvfTheory]
    [InlineData(10002203, 0, 0)]
    [InlineData(10002203, 200, 0)]
    [InlineData(10002203, 144, 1)]
    [InlineData(LuckyStar, 144, 0)]
    public async Task Ridable_refuses_town_prohibited_map_extra_operands_and_other_items(int item, int dungeon, int operand)
    {
        using var shop = new CeraShopFixture(useArchive: true, questProtocol: true);
        var host = shop.Host;
        await host.Seed(4, item, 1);
        if (dungeon != 0) EnterCapsuleDungeon(host, dungeon);
        var body = AuraTicketRequest.ToArray();
        body[7] = 85;
        body[11] = (byte)operand;
        await Send(host, 1, body);
        AssertAck(host, 4, 85, false);
        Assert.Equal(1, host.Count(item));
    }

    private static void EnterCapsuleDungeon(ShopFixture host, int dungeon) =>
        host.InTransaction(() => host.Services.DungeonRuns().Begin(host.Session.CharacterId,
            new DungeonLayout(dungeon, 0, 1, 1, new(0, 0), new(0, 0), 55611, 0,
                new Dictionary<MazeCell, DungeonCellDefinition> { [new(0, 0)] = DungeonCellDefinition.Fixed(55611) }),
            difficulty: 0));

    private const int LuckyStar = 10002998;
    private const int AuraTicket = 10157209;
    private const int AuraMaterial = 10157157;
    private const int AbyssTicket = 10005122;
    private const int AbyssCoin = 10005117;
    private const int SideTicket = 10157196;
    private const int KronosTicket = 10005434;
    private const int DimensionTicket = 10158126;
    private const int DimensionShopMaterial = 10155143;
    private static readonly byte[] KronosTicketRequest = Convert.FromHexString("030000000000007E0000000000000000000000");
    private static readonly byte[] DimensionTicketRequest = Convert.FromHexString("03000000000000970000000000000000000000");
    private static readonly byte[] LuckyStarRequest = Convert.FromHexString("03000000000000690000000000000000000000");
    private static readonly byte[] AuraTicketRequest = Convert.FromHexString("040000000000007B0000000000000000000000");
    private static readonly byte[] AbyssTicketRequest = Convert.FromHexString("080000000000007E0000000000000000000000");
    private static readonly byte[] SideTicketRequest = Convert.FromHexString("030000000000004D0000000000000000000000");
    private static readonly int[] SideQuestStatRewards = [3043,12683,12689,12690,12694,13502,13504,13507,13510,13513];

    [PvfTheory]
    [InlineData(10005434, (byte)126)]
    [InlineData(10158126, byte.MaxValue)]
    public async Task Refusal_records_the_held_item_and_requested_action_without_spending(int itemId, byte action)
    {
        var log = new ActionLog<GameQuestClearCouponCommandHandler>();
        using var shop = new CeraShopFixture(useArchive: true, questProtocol: true,
            configure: services => services.AddSingleton<ILogger<GameQuestClearCouponCommandHandler>>(log));
        shop.Host.SetLevel(84);
        await shop.Host.Seed(8, itemId, 2);
        var body = AbyssTicketRequest.ToArray();
        body[7] = action;

        await Send(shop.Host, 1, body);

        var refusal = Assert.Single(shop.Host.Sender.Messages.OfType<QuestClearCouponResponse>());
        Assert.Equal(new byte[] { 0, 2, 8, 0, 0, 0 }, QuestClearCouponPayloadCodec.Encode(refusal));
        Assert.Equal(2, shop.Host.Count(itemId));
        Assert.Contains(log.Entries, fields => fields.Any(field => field.Key == "ItemId" && Equals(field.Value, itemId))
            && fields.Any(field => field.Key == "Action" && Equals(field.Value, (uint)action)));
    }

    [PvfTheory]
    [InlineData(SideTicket)]
    [InlineData(490003166)]
    [InlineData(490003186)]
    public async Task Captured_side_ticket_catches_up_side_quests_and_projects_permanent_attributes(int ticket)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(86);
        host.Sql("INSERT INTO character_active_quests VALUES(1,0,2655,0),(1,1,13511,0),(1,2,1016,0);");
        host.Sql("INSERT INTO character_invisible_flags VALUES(1,13502,1);");
        await host.Seed(3, ticket, 1);

        await Send(host, 1, SideTicketRequest);
        AssertAck(host, 3, 77, succeeded: true);
        Assert.Equal(0, host.Count(ticket));
        Assert.Equal(2, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (2655,2656) AND flag_value=1"));
        Assert.Equal(33, host.Scalar("""
            SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1
                AND flag_value=1 AND (slot_index BETWEEN 13501 AND 13513 OR slot_index BETWEEN 12680 AND 12694
                    OR slot_index IN (2510,2513,3041,3042,3043))
            """));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index=1016"));
        Assert.Equal(1016, host.Scalar("SELECT quest_id FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(100000, host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        Assert.Equal(checked((int)host.ExperienceForLevel(86)), host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
        Assert.Equal(0, host.Count(10088439));
        Assert.Contains(host.Sender.Messages, message => message is InventoryDeltaMessage);
        Assert.Contains(host.Sender.Messages, message => message is QuestVisibilityMessage visibility
            && visibility.Flags[2655] == 1 && visibility.Flags[2656] == 1 && visibility.Flags[13513] == 1);
        AssertSideQuestAttributes(Assert.Single(host.Sender.Messages.OfType<ExtendedUserStateMessage>()));

        host.Sender.Messages.Clear();
        await Send(host, 1, SideTicketRequest);
        Assert.DoesNotContain(host.Sender.Messages, message => message is QuestClearCouponResponse);
        Assert.Contains(host.Sender.Messages, message => message is QuestVisibilityMessage visibility && visibility.Flags[2656] == 1);
        AssertSideQuestAttributes(Assert.Single(host.Sender.Messages.OfType<ExtendedUserStateMessage>()));

        await host.Seed(3, ticket, 1);
        host.Sender.Messages.Clear();
        await Send(host, 2, SideTicketRequest);
        AssertAck(host, 3, 77, succeeded: false);
        Assert.Equal(1, host.Count(ticket));
    }

    [PvfFact]
    public async Task Side_ticket_rejects_ordinary_use_and_disallowed_character_conditions()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(86);
        await host.Seed(3, SideTicket, 1);

        await EffectRequestTransport.SendRaw(host, new(1, 0x002C, 0, 1), Convert.FromHexString("03000000000000"));
        Assert.Equal(1, host.Count(SideTicket));

        host.Sql("UPDATE character_condition SET is_hardcore_mode=1 WHERE character_id=1;");
        host.Sender.Messages.Clear();
        await Send(host, 2, SideTicketRequest);
        AssertAck(host, 3, 77, succeeded: false);
        Assert.Equal(1, host.Count(SideTicket));

        host.Sql("UPDATE character_condition SET is_hardcore_mode=0 WHERE character_id=1;");
        host.SetLevel(4);
        host.Sender.Messages.Clear();
        await Send(host, 3, SideTicketRequest);
        AssertAck(host, 3, 77, succeeded: false);
        Assert.Equal(1, host.Count(SideTicket));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1"));
    }

    [PvfFact]
    public async Task Captured_abyss_ticket_clears_listed_quests_without_exchange_coins()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(86);
        host.Sql("INSERT INTO character_active_quests VALUES(1,0,4391,0),(1,1,2002,0);");
        await host.Seed(8, AbyssTicket, 2);

        await Send(host, 1, AbyssTicketRequest);
        AssertAck(host, 8, 126, succeeded: true);
        Assert.Equal(new byte[] { 1, 8, 0, 0, 126, 0, 0, 0 },
            QuestClearCouponPayloadCodec.Encode(Assert.Single(host.Sender.Messages.OfType<QuestClearCouponResponse>())));
        Assert.Equal(1, host.Count(AbyssTicket));
        Assert.Equal(0, host.Count(AbyssCoin));
        Assert.Equal(2, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (4391,4539) AND flag_value=1"));
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(2002, host.Scalar("SELECT quest_id FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index=2002"));
        Assert.Equal(100000, host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        Assert.Equal(checked((int)host.ExperienceForLevel(86)), host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
        Assert.Contains(host.Sender.Messages, message => message is InventoryDeltaMessage);
        Assert.Contains(host.Sender.Messages, message => message is QuestVisibilityMessage visibility
            && visibility.Flags[4391] == 1 && visibility.Flags[4539] == 1 && visibility.Flags[2002] == 0);

        host.Sender.Messages.Clear();
        await Send(host, 1, AbyssTicketRequest);
        Assert.DoesNotContain(host.Sender.Messages, message => message is QuestClearCouponResponse);
        Assert.Contains(host.Sender.Messages, message => message is QuestVisibilityMessage visibility
            && visibility.Flags[4391] == 1 && visibility.Flags[4539] == 1);

        host.Sender.Messages.Clear();
        await Send(host, 2, AbyssTicketRequest);
        AssertAck(host, 8, 126, succeeded: false);
        Assert.Equal(1, host.Count(AbyssTicket));
        Assert.Equal(0, host.Count(AbyssCoin));
    }

    [PvfFact]
    public async Task Abyss_ticket_requires_its_own_action_and_leaves_unavailable_quests_alone()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(80);
        await host.Seed(8, AbyssTicket, 2);
        await host.Seed(124, AbyssCoin, 20);

        var storyRequest = AbyssTicketRequest.ToArray();
        storyRequest[7] = 77;
        await Send(host, 1, storyRequest);
        AssertAck(host, 8, 77, succeeded: false);
        Assert.Equal(2, host.Count(AbyssTicket));
        Assert.Equal(20, host.Count(AbyssCoin));

        host.Sender.Messages.Clear();
        await Send(host, 2, AbyssTicketRequest);
        AssertAck(host, 8, 126, succeeded: true);
        Assert.Equal(1, host.Count(AbyssTicket));
        Assert.Equal(20, host.Count(AbyssCoin));
        Assert.Equal(1, host.Scalar("SELECT flag_value FROM character_invisible_flags WHERE character_id=1 AND slot_index=4391"));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index=4539"));
    }

    [PvfFact]
    public async Task Other_listed_ticket_clears_only_its_available_quests_and_refuses_once_none_remain()
    {
        // 490001725 lists 674 and 649; 649 only becomes available once 674 is cleared.
        const int supportTicket = 490001725;
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(86);
        await host.Seed(8, supportTicket, 3);

        await Send(host, 1, AbyssTicketRequest);
        AssertAck(host, 8, 126, succeeded: true);
        Assert.Equal(2, host.Count(supportTicket));
        Assert.Equal(674, host.Scalar("SELECT slot_index FROM character_invisible_flags WHERE character_id=1 AND flag_value=1"));
        Assert.Equal(0, host.Scalar("SELECT ex_equip_slot_stat FROM characters WHERE character_id=1"));

        host.Sender.Messages.Clear();
        await Send(host, 2, AbyssTicketRequest);
        AssertAck(host, 8, 126, succeeded: true);
        Assert.Equal(1, host.Count(supportTicket));
        Assert.Equal(2, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND slot_index IN (649,674) AND flag_value=1"));
        Assert.Equal(1, host.Scalar("SELECT ex_equip_slot_stat FROM characters WHERE character_id=1"));
        Assert.Contains(host.Sender.Messages, message => message is QuestVisibilityMessage visibility
            && visibility.Flags[649] == 1 && visibility.Flags[674] == 1);

        host.Sender.Messages.Clear();
        await Send(host, 3, AbyssTicketRequest);
        AssertAck(host, 8, 126, succeeded: false);
        Assert.Equal(1, host.Count(supportTicket));
    }

    [PvfFact]
    public async Task Other_growth_duration_ticket_turns_only_its_listed_weapon_permanent_in_place()
    {
        const int ticket = 490001838, starter = 404000025, permanent = 404000022, unlisted = 100330503;
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(86);
        var expires = checked((int)DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeSeconds());
        await host.SeedCore(9, StackableItemCore.Create(1, unlisted, 123456) with { Durability = 30, ExpireTime = expires });
        await host.SeedCore(10, StackableItemCore.Create(1, starter, 654321) with { Durability = 30, ExpireTime = expires });
        await host.Seed(3, ticket, 2);

        var before = await EquipmentSocketTests.Read(host, InventoryContainerType.Main, 10);
        await Send(host, 1, GrowthTicketRequest(3, 9));
        AssertAck(host, 3, 0x58, succeeded: false);
        Assert.Equal(2, host.Count(ticket));
        Assert.True(Holds(host, 9, unlisted));

        host.Sender.Messages.Clear();
        await Send(host, 2, GrowthTicketRequest(3, 10));
        AssertAck(host, 3, 0x58, succeeded: true);
        Assert.Equal(1, host.Count(ticket));
        var turned = await EquipmentSocketTests.Read(host, InventoryContainerType.Main, 10);
        Assert.Equal(permanent, turned.ItemId);
        Assert.Equal(before.ItemUid, turned.ItemUid);
        Assert.Equal(654321, turned.InstanceValue);
        Assert.True(turned.Lifetime.IsPermanent);

        host.Sender.Messages.Clear();
        await Send(host, 3, GrowthTicketRequest(3, 10));
        AssertAck(host, 3, 0x58, succeeded: false);
        Assert.Equal(1, host.Count(ticket));
    }

    private static byte[] GrowthTicketRequest(short source, int target)
    {
        var body = new byte[19];
        BinaryPrimitives.WriteInt16LittleEndian(body, source);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), 0x58);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(15), target);
        return body;
    }

    private static bool Holds(ShopFixture host, int slot, int item) => host.Scalar($"""
        SELECT COUNT(*) FROM item_slots s JOIN items i ON s.core_uid=i.item_uid
        WHERE s.owner_scope='character' AND s.owner_id=1 AND s.list_type={(int)InventoryContainerType.Main} AND s.slot_index={slot}
            AND substr(hex(i.item_core),3,8)='{Convert.ToHexString(BitConverter.GetBytes(item))}'
        """) == 1;

    [PvfFact]
    public async Task Captured_kronos_ticket_only_clears_listed_quests_and_pays_no_rewards()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        int[] questIds = [2293, 2294, 2295, 2296, 2297, 2300, 2301, 2489, 2490, 2491, 2492, 2493,
            2494, 2495, 2496, 2498, 2499, 2500, 2501, 2516, 2517, 2525, 2526, 2527, 2530, 2531, 3000, 3001, 3002];
        host.Sql("INSERT INTO character_invisible_flags VALUES(1,2294,1);");
        host.Sql("INSERT INTO character_active_quests VALUES(1,0,3001,0),(1,1,2292,0);");
        await host.Seed(3, KronosTicket, 2);

        await Send(host, 1, KronosTicketRequest);

        AssertAck(host, 3, 126, succeeded: true);
        Assert.Equal(1, host.Count(KronosTicket));
        Assert.Equal(questIds.Length, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags WHERE character_id=1 AND flag_value=1"));
        var visibility = Assert.Single(host.Sender.Messages.OfType<QuestVisibilityMessage>());
        Assert.All(questIds, id => Assert.Equal(1, visibility.Flags[id]));
        Assert.Equal(0, visibility.Flags[2292]);
        Assert.Equal(1, host.Scalar("SELECT COUNT(*) FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(2292, host.Scalar("SELECT quest_id FROM character_active_quests WHERE character_id=1"));
        Assert.Equal(100000, host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        Assert.Equal(checked((int)host.ExperienceForLevel(85)), host.Scalar("SELECT exp FROM characters WHERE character_id=1"));
        Assert.Equal(1, host.Scalar("SELECT COALESCE(SUM(count),0) FROM item_slots WHERE owner_scope='character' AND owner_id=1"));
        Assert.Empty(host.Sender.Messages.OfType<ExtendedUserStateMessage>());

        host.Sender.Messages.Clear();
        await Send(host, 1, KronosTicketRequest);
        Assert.Empty(host.Sender.Messages.OfType<QuestClearCouponResponse>());
        Assert.Contains(host.Sender.Messages.OfType<QuestVisibilityMessage>(), message => message.Flags[3002] == 1);

        host.Sender.Messages.Clear();
        await Send(host, 2, KronosTicketRequest);
        AssertAck(host, 3, 126, succeeded: false);
        Assert.Equal(1, host.Count(KronosTicket));
    }

    /// <summary>The client maps the action type name to the action, so sibling templates share 151 and 105.</summary>
    [PvfTheory]
    [InlineData(10158692, 5)]
    [InlineData(10158125, 1)]
    public async Task Sibling_dimension_tickets_add_their_own_count(int ticket, int count)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(70);
        await host.Seed(3, ticket, 1);

        await Send(host, 1, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: true);
        Assert.Equal(0, host.Count(ticket));
        Assert.Equal(count, (await host.Services.GetRequiredService<IDimensionDungeonDomainService>()
            .ReadQuotaAsync(host.Session.CharacterId, default)).ExtraRemaining);
    }

    [PvfTheory]
    [InlineData(10004663, 50)]
    [InlineData(10004918, 30)]
    public async Task Sibling_lucky_star_boxes_credit_their_own_amount(int box, int amount)
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(3, box, 1);

        await Send(host, 1, LuckyStarRequest);
        AssertAck(host, 3, 105, succeeded: true);
        Assert.Equal(0, host.Count(box));
        Assert.Equal(amount, host.Scalar("SELECT lucky_star FROM accounts WHERE account_id=1"));
    }

    [PvfTheory]
    [InlineData(0)]
    [InlineData(20)]
    public async Task Captured_dimension_ticket_grants_extra_entries_and_honors_cooldown_and_reset(int materials)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(69);
        await host.Seed(3, DimensionTicket, 3);
        if (materials > 0)
            await host.Seed(124, DimensionShopMaterial, materials);
        var dimension = host.Services.GetRequiredService<IDimensionDungeonDomainService>();
        var beforeReset = new DateTimeOffset(2026, 9, 9, 5, 59, 0, TimeSpan.FromHours(8));
        host.Clock.Advance(beforeReset - host.Clock.GetUtcNow());

        await Send(host, 1, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: false);
        Assert.Equal(3, host.Count(DimensionTicket));
        Assert.Equal(0, (await dimension.ReadQuotaAsync(host.Session.CharacterId, default)).ExtraRemaining);

        host.SetLevel(70);
        host.Sender.Messages.Clear();
        await Send(host, 2, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: true);
        Assert.Equal(2, host.Count(DimensionTicket));
        Assert.Contains(host.Sender.Messages.OfType<DimensionDungeonQuotaMessage>(), message =>
            message.State.Remaining == 5 && message.State.ExtraRemaining == 1);
        Assert.Contains(host.Sender.Messages.OfType<ItemCooldownStateMessage>(), message =>
            message.Entries.Any(entry => entry.ItemId == DimensionTicket && entry.Value == 10));
        var quota = await dimension.ReadQuotaAsync(host.Session.CharacterId, default);
        Assert.Equal(new DimensionQuotaSnapshot(new(2026, 9, 8), 0, 5, 1), quota);

        host.Sender.Messages.Clear();
        await Send(host, 2, DimensionTicketRequest);
        Assert.Empty(host.Sender.Messages.OfType<QuestClearCouponResponse>());
        Assert.Contains(host.Sender.Messages.OfType<DimensionDungeonQuotaMessage>(), message => message.State == quota);

        host.Clock.Advance(TimeSpan.FromSeconds(9));
        host.Sender.Messages.Clear();
        await Send(host, 3, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: false);
        Assert.Equal(2, host.Count(DimensionTicket));
        Assert.Equal(quota, await dimension.ReadQuotaAsync(host.Session.CharacterId, default));

        host.Clock.Advance(TimeSpan.FromSeconds(1));
        host.Sender.Messages.Clear();
        await Send(host, 4, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: true);
        Assert.Equal(1, host.Count(DimensionTicket));
        Assert.Equal(materials, host.Count(DimensionShopMaterial));
        Assert.Equal(2, (await dimension.ReadQuotaAsync(host.Session.CharacterId, default)).ExtraRemaining);

        host.Clock.Advance(beforeReset.AddMinutes(1) - host.Clock.GetUtcNow());
        Assert.Equal(new DimensionQuotaSnapshot(new(2026, 9, 9), 0, 5, 0),
            await dimension.ReadQuotaAsync(host.Session.CharacterId, default));
    }

    [PvfTheory]
    [InlineData(KronosTicket)]
    [InlineData(DimensionTicket)]
    public async Task Dedicated_stackable_action_tickets_cannot_be_spent_through_ordinary_use(int ticket)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(3, ticket, 1);
        var source = A21InventoryLayout.ToBusinessSlot(new GameSlot(InventoryContainerType.Main, 3));
        var result = await host.Services.GetRequiredService<Dfo.Server.Application.Commands.ICommandBus>()
            .SendAsync(WholeUse.Command(host.Services, host.Session, source, ticket));

        Assert.NotEqual(Dfo.Server.Protocol.Game.UseStackable.ItemUseStatus.Used, result.Status);
        Assert.Equal(1, host.Count(ticket));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_invisible_flags"));
        Assert.Equal(0, (await host.Services.GetRequiredService<IDimensionDungeonDomainService>()
            .ReadQuotaAsync(host.Session.CharacterId, default)).ExtraRemaining);
    }

    [PvfFact]
    public async Task Dimension_ticket_consumption_failure_rolls_back_granted_entry_and_can_retry()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(3, DimensionTicket, 1);
        host.Sql("CREATE TRIGGER reject_dimension_ticket BEFORE DELETE ON item_slots BEGIN SELECT RAISE(ABORT,'forced'); END;");
        var dimension = host.Services.GetRequiredService<IDimensionDungeonDomainService>();

        await Send(host, 1, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: false);
        Assert.Equal(1, host.Count(DimensionTicket));
        Assert.Equal(0, (await dimension.ReadQuotaAsync(host.Session.CharacterId, default)).ExtraRemaining);

        host.Sql("DROP TRIGGER reject_dimension_ticket;");
        host.Sender.Messages.Clear();
        await Send(host, 2, DimensionTicketRequest);
        AssertAck(host, 3, 151, succeeded: true);
        Assert.Equal(0, host.Count(DimensionTicket));
        Assert.Equal(1, (await dimension.ReadQuotaAsync(host.Session.CharacterId, default)).ExtraRemaining);
    }

    [PvfFact]
    public async Task Captured_lucky_star_action_credits_the_account_and_debits_only_once()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        var host = shop.Host;
        await host.Seed(3, LuckyStar, 2);

        await Send(host, 1, LuckyStarRequest);

        AssertAck(host, 3, 105, succeeded: true);
        Assert.Equal(1, host.Count(LuckyStar));
        Assert.Equal(1, host.Scalar("SELECT lucky_star FROM accounts WHERE account_id=1"));
        Assert.Contains(host.Sender.Messages, message => message is InventoryDeltaMessage);

        host.Sender.Messages.Clear();
        await Send(host, 1, LuckyStarRequest);
        Assert.DoesNotContain(host.Sender.Messages, message => message is QuestClearCouponResponse);
        Assert.Contains(host.Sender.Messages, message => message is RentalStateMessage { LuckyStar: 1 });
        Assert.Equal(1, host.Count(LuckyStar));
        Assert.Equal(1, host.Scalar("SELECT lucky_star FROM accounts WHERE account_id=1"));

        var cap = host.Services.GetRequiredService<ILuckyStarRuleService>().Catalog.Limit;
        host.Sql($"UPDATE accounts SET lucky_star={cap} WHERE account_id=1");
        host.Sender.Messages.Clear();
        await Send(host, 2, LuckyStarRequest);
        AssertAck(host, 3, 105, succeeded: false);
        Assert.Equal(1, host.Count(LuckyStar));
        Assert.Equal(cap, host.Scalar("SELECT lucky_star FROM accounts WHERE account_id=1"));
    }

    [PvfTheory]
    [InlineData(0)]
    [InlineData(160)]
    public async Task Captured_aura_action_leaves_exchange_material_untouched_and_opens_only_once(int materials)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        await host.Seed(4, AuraTicket, 2);
        if (materials > 0) await host.Seed(121, AuraMaterial, materials);

        await Send(host, 1, AuraTicketRequest);
        AssertAck(host, 4, 123, succeeded: true);
        Assert.Equal(1, host.Count(AuraTicket));
        Assert.Equal(materials, host.Count(AuraMaterial));
        Assert.Equal(1, host.Scalar("SELECT aura_skin_slot FROM characters WHERE character_id=1"));
        Assert.Contains(host.Sender.Messages, message => message is InventoryDeltaMessage);
        Assert.Contains(host.Sender.Messages, message => message is ExtendedUserStateMessage
            { Public.Extras.AuraSkinSlotOpen: true });

        host.Sender.Messages.Clear();
        await Send(host, 1, AuraTicketRequest);
        Assert.DoesNotContain(host.Sender.Messages, message => message is QuestClearCouponResponse);
        Assert.Contains(host.Sender.Messages, message => message is ExtendedUserStateMessage
            { Public.Extras.AuraSkinSlotOpen: true });

        await Send(host, 2, AuraTicketRequest);
        AssertAck(host, 4, 123, succeeded: false);
        Assert.Equal(1, host.Count(AuraTicket));
        Assert.Equal(materials, host.Count(AuraMaterial));
    }

    [PvfFact]
    public async Task Lost_land_potion_restores_one_entry_and_replay_cannot_spend_it_again()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(70);
        await host.Seed(3, 10092903, 2);
        var domain = host.Services.GetRequiredService<ILostLandDungeonDomainService>();
        var before = await domain.ReadQuotaAsync(host.Session.CharacterId, default);
        var request = new QuestClearCouponRequest(new(1, 0x0204, 0, 1), 3, 0, 0, 59, 0, 0, true);
        await EffectRequestTransport.Send(host, request);
        AssertAck(host, 3, 59, false);
        Assert.Equal(2, host.Count(10092903));
        host.Sql("INSERT INTO character_daily_counters(character_id,counter_key,period,value) VALUES " +
            $"(1,'lost-land.4000.entries:{before.Period:yyyy-MM-dd}','{before.Period:yyyy-MM-dd}',2)," +
            $"(1,'lost-land.4000.bonus:{before.Period:yyyy-MM-dd}','{before.Period:yyyy-MM-dd}',1)");
        host.Sender.Messages.Clear();
        var valid = request with { Metadata = request.Metadata with { Sequence = 2 } };
        await EffectRequestTransport.Send(host, valid);
        AssertAck(host, 3, 59, true);
        Assert.Contains(host.Sender.Messages.OfType<DungeonRemainingEntriesMessage>(), x => x.DungeonId == 4000 && x.Remaining == 1);
        host.Clock.Advance(TimeSpan.FromSeconds(11));
        await EffectRequestTransport.Send(host, valid);
        Assert.Equal(1, host.Count(10092903));
        Assert.Equal(before with { Used = 1, Maximum = 2 }, await domain.ReadQuotaAsync(host.Session.CharacterId, default));
        host.Sender.Messages.Clear();
        await EffectRequestTransport.Send(host, valid with { Metadata = valid.Metadata with { Sequence = 3 } });
        AssertAck(host, 3, 59, true);
        Assert.Equal(0, host.Count(10092903));
        Assert.Equal(before with { Maximum = 2 }, await domain.ReadQuotaAsync(host.Session.CharacterId, default));
    }

    [PvfTheory]
    [InlineData(10147358)]
    [InlineData(10093452)]
    public async Task Lost_land_ticket_adds_one_at_full_quota_and_expires_on_game_day_change(int ticket)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(70);
        var domain = host.Services.GetRequiredService<ILostLandDungeonDomainService>();
        var before = await domain.ReadQuotaAsync(host.Session.CharacterId, default);
        await host.Seed(3, ticket, 1);
        var request = new QuestClearCouponRequest(new(1, 0x0204, 0, 1), 3, 0, 0, 103, 0, 0, true);
        await EffectRequestTransport.Send(host, request);
        AssertAck(host, 3, 103, true);
        Assert.Equal(0, host.Count(ticket));
        Assert.Contains(host.Sender.Messages.OfType<DungeonRemainingEntriesMessage>(), x => x.DungeonId == 4000 && x.Remaining == 2);
        Assert.Equal(before with { Maximum = 2 }, await domain.ReadQuotaAsync(host.Session.CharacterId, default));
        await host.Seed(3, ticket, 1);
        await EffectRequestTransport.Send(host, request);
        Assert.Equal(1, host.Count(ticket));
        Assert.Equal(2, (await domain.ReadQuotaAsync(host.Session.CharacterId, default)).Maximum);
        host.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(before with { Period = before.Period.AddDays(1) }, await domain.ReadQuotaAsync(host.Session.CharacterId, default));
    }

    [PvfTheory]
    [InlineData(490003134, 59)]
    [InlineData(10092903, 103)]
    [InlineData(10147358, 59)]
    public async Task Lost_land_entry_actions_require_matching_template_and_target(int item, uint action)
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(70);
        await host.Seed(3, item, 1);
        var request = new QuestClearCouponRequest(new(1, 0x0204, 0, 1), 3, 0, 0, action, 0, 0, true);
        await EffectRequestTransport.Send(host, request);
        AssertAck(host, 3, action, false);
        Assert.Equal(1, host.Count(item));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE counter_key LIKE 'lost-land.%'"));
    }

    [PvfFact]
    public async Task Lost_land_bonus_rolls_back_when_ticket_removal_fails()
    {
        using var shop = CreateQuestFixture();
        var host = shop.Host;
        host.SetLevel(70);
        await host.Seed(3, 10147358, 1);
        host.Sql("CREATE TRIGGER reject_ticket BEFORE DELETE ON item_slots WHEN OLD.id=10147358 BEGIN SELECT RAISE(ABORT,'forced'); END;");
        await EffectRequestTransport.Send(host, new QuestClearCouponRequest(new(1, 0x0204, 0, 1), 3, 0, 0, 103, 0, 0, true));
        AssertAck(host, 3, 103, false);
        Assert.Equal(1, host.Count(10147358));
        Assert.Equal(0, host.Scalar("SELECT COUNT(*) FROM character_daily_counters WHERE counter_key LIKE 'lost-land.%'"));
    }

    private static CeraShopFixture CreateTitleFixture() => CreateQuestFixture(services =>
    {
        services.AddSingleton<IAchievementDefinitionSource, PvfAchievementDefinitionSource>();
        services.AddSingleton<ITitleBookDefinitionSource, PvfTitleBookDefinitionSource>();
    });

    private static CeraShopFixture CreateQuestFixture(Action<IServiceCollection>? configure = null)
    {
        var shop = new CeraShopFixture(useArchive: true, questProtocol: true,
            configure: services =>
            {
                services.AddSingleton<ICharacterSkillPointDomainService, CharacterSkillPointDomainService>();
                configure?.Invoke(services);
            });
        shop.Host.Sql("""
            UPDATE characters SET job=0;
            INSERT INTO character_condition(character_id,pc_room_state) VALUES(1,0);
            INSERT INTO character_pvp_record(character_id) VALUES(1);
            INSERT INTO character_pvp_skill_state(character_id) VALUES(1);
            INSERT INTO character_settings(character_id) VALUES(1);
            INSERT INTO character_expert_job(character_id) VALUES(1);
            """);
        return shop;
    }

    private static void AssertSideQuestAttributes(ExtendedUserStateMessage message)
    {
        var body = message.EncodeBody();
        var idsOffset = body.Length - 21 - SideQuestStatRewards.Length * sizeof(uint);
        Assert.Equal((uint)SideQuestStatRewards.Length, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(idsOffset - sizeof(uint))));
        var ids = Enumerable.Range(0, SideQuestStatRewards.Length)
            .Select(index => BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(idsOffset + index * sizeof(uint))))
            .Order();
        Assert.Equal(SideQuestStatRewards, ids);
    }

    private static ValueTask Send(ShopFixture host, ushort sequence, byte[] body) =>
        EffectRequestTransport.SendRaw(host, new(1, 0x0204, 0, sequence), body);

    private static void AssertAck(ShopFixture host, short slot, uint action, bool succeeded)
    {
        var response = Assert.Single(host.Sender.Messages.OfType<QuestClearCouponResponse>());
        Assert.Equal(succeeded, response.Succeeded);
        Assert.Equal(slot, response.SourceSlot);
        Assert.Equal(action, response.Action);
    }

    private sealed class ActionLog<T> : ILogger<T>
    {
        public List<LogLevel> Levels { get; } = [];
        public List<IReadOnlyList<KeyValuePair<string, object?>>> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Levels.Add(logLevel);
            if (state is IReadOnlyList<KeyValuePair<string, object?>> fields) Entries.Add(fields);
        }
    }
}
