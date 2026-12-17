using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.ExpertJobs;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class OfferScanTests
{
    [Fact]
    public void Ambiguous_or_malformed_expert_rewards_are_present_without_a_grant()
    {
        var example = new OrdinaryQuestEffectTests.Rules().Quest;
        QuestReward item = new(QuestRewardKind.Item, [1]);
        QuestReward grant = new(QuestRewardKind.ExpertJob, [4]);
        var rewards = new IReadOnlyList<QuestReward>[]
        {
            [], [item], [grant], [grant, grant], [item, grant, item],
            [new(QuestRewardKind.ExpertJob, [1])], [new(QuestRewardKind.ExpertJob, [])],
            [new(QuestRewardKind.ExpertJob, [0])], [new(QuestRewardKind.ExpertJob, [5])],
            [new(QuestRewardKind.ExpertJob, [1,2]),item],
        };
        foreach (var entries in rewards)
        {
            var matches = entries.Where(x=>x.Kind == QuestRewardKind.ExpertJob).ToArray();
            ExpertJobType? type = matches is [{ Values: [>=1 and <=4] values }] ? (ExpertJobType)values[0] : null;
            var result = QuestAvailabilityRuleService.ReadExpertJobReward(example with { Rewards = entries });
            Assert.Equal((matches.Length > 0,type),result);
        }
        for (int id = 0; id < 10000; id++)
            Assert.Equal(id == RoundTableQuestIds.Introduction || RoundTableQuestIds.Summons.Any(x=>x.QuestId==id),
                RoundTableQuestIds.Contains(id));
    }

    [Fact]
    public void A_catalog_scan_does_not_allocate_an_iterator_per_negative()
    {
        var example = new OrdinaryQuestEffectTests.Rules().Quest with { Rewards = [new(QuestRewardKind.Item,[1])] };
        static int Count(QuestDefinition quest)
        {
            int count=0;
            for (int i=10000;i<14096;i++)
                if (QuestAvailabilityRuleService.ReadExpertJobReward(quest).Present || RoundTableQuestIds.Contains(i))
                    count++;
            return count;
        }
        Assert.Equal(0, Count(example));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var found = Count(example);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, found);
        Assert.InRange(bytes, 0L, 4096L);
    }
}
