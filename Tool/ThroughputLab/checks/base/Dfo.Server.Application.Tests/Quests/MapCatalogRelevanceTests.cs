using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Quests;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class MapCatalogRelevanceTests
{
    [Fact]
    public void A_candidate_is_never_a_negative_for_a_matching_map_or_boss()
    {
        var rules = new QuestMapClearRuleService();
        var first = new OrdinaryQuestEffectTests.Rules().Quest with
        {
            ObjectiveTypeCode = "[clear map]", ObjectiveArguments = [30030, 11],
            DungeonClearRequirement = null, ObjectiveSubType = 0
        };
        var second = first with
        {
            ObjectiveTypeCode = "independent", ObjectiveSubType = 5,
            DungeonClearRequirement = new(500, 0)
        };
        var both = first with { ObjectiveSubType = 5, DungeonClearRequirement = new(501, -1) };
        QuestDefinition[] all = [first,second,both];
        var catalog = new QuestMapClearRuleService.Catalog(all, rules);
        var count = 0;
        foreach (var id in new[]{500,501,502})
        foreach (var boss in new[]{false,true})
        foreach (var map in new[]{30029,30030})
        {
            var clear = new DungeonMapCleared(DungeonRunId.New(),id,0,new(2,3),map,7,
                DateTimeOffset.UnixEpoch,[new(new(1),new(71),0,true)]) { IsBossRoom=boss };
            var match = all.Any(q => rules.Matches(q,clear));
            Assert.Equal(match,catalog.MayMatch(clear));
            if (match)count++;
        }
        Assert.Equal(8,count);
    }

    [Fact]
    public async Task A_source_without_loaded_content_never_suppresses_a_notification()
    {
        var clear = new DungeonMapCleared(DungeonRunId.New(),900,0,new(0,0),9999,1,DateTimeOffset.UnixEpoch,[]);
        Assert.True(await new QuestMapClearRuleService().PossibleAsync(new OrdinaryQuestEffectTests.Rules(),clear,default));
    }
}
