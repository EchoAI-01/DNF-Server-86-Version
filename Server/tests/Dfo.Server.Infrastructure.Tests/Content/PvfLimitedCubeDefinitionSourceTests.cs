using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfLimitedCubeDefinitionSourceTests
{
    [SkippableFact]
    public async Task Bead_and_title_change_tickets_parse_their_target_cost_and_result_tables()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var source = new PvfLimitedCubeDefinitionSource(provider);

        var bead = await source.FindAsync(10008649, default);
        Assert.NotNull(bead);
        Assert.Contains(10008558, bead.TargetItemIds);
        Assert.Contains(new Dfo.Server.Abstractions.Content.LimitedCubeCost(3037, 10), bead.Costs);
        Assert.True(bead.Results.Count > 1);
        Assert.All(bead.Results, result =>
        {
            Assert.True(result.ItemId > 0);
            Assert.Equal(1, result.Count);
            Assert.True(result.Weight > 0);
        });

        var title = await source.FindAsync(2683522, default);
        Assert.NotNull(title);
        Assert.Contains(100330789, title.TargetItemIds);
        Assert.Contains(title.Results, result => result.ItemId == 100330789);
        Assert.Null(await source.FindAsync(1085, default));
    }
}
