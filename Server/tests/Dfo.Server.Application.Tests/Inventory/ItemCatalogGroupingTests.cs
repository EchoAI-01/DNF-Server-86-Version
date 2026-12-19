using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class ItemCatalogGroupingTests
{
    [Fact]
    public async Task Grouped_search_returns_one_row_per_name_and_all_ids_of_that_name()
    {
        var rules = new Entries(
            new(1, "辅助装备任务完成券", "quest", null, null, null),
            new(2, "辅助装备任务完成券", "quest", null, null, null),
            new(3, "魔法石任务完成券", "quest", null, null, null),
            new(4, "魔法石任务完成券", "quest", null, null, null),
            new(5, "其他物品", "material", null, null, null));
        var catalog = new ItemCatalogDomainService(rules, []);

        var page = await catalog.SearchAsync(new(PageSize: 10, GroupByName: true), null, default);

        Assert.Equal(3, page.Items.Count);
        Assert.Equal([1, 2], page.Items[0].GroupItemIds);
        Assert.Equal([3, 4], page.Items[1].GroupItemIds);
        Assert.Equal([5], page.Items[2].GroupItemIds);
    }

    [Fact]
    public async Task Grouped_pagination_counts_names_not_variants()
    {
        var rules = new Entries(
            new(1, "同名", "quest", null, null, null),
            new(2, "同名", "quest", null, null, null),
            new(3, "另一个", "quest", null, null, null));
        var catalog = new ItemCatalogDomainService(rules, []);

        var first = await catalog.SearchAsync(new(PageSize: 1, GroupByName: true), null, default);
        var second = await catalog.SearchAsync(new(PageSize: 1, Page: 2, GroupByName: true), null, default);

        Assert.Equal(1, Assert.Single(first.Items).ItemId);
        Assert.True(first.HasMore);
        Assert.Equal(3, Assert.Single(second.Items).ItemId);
        Assert.False(second.HasMore);
    }

    private sealed class Entries(params ItemCatalogEntry[] entries) : IItemCatalogRuleService
    {
        public ValueTask<IReadOnlyList<ItemCatalogEntry>> CandidatesAsync(ItemCatalogFilter filter, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ItemCatalogEntry>>(entries);
        public ValueTask<ItemCatalogDefinition> DefinitionAsync(int itemId, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<ItemCatalogDetails> DetailsAsync(ItemCatalogDefinition definition, CancellationToken ct) =>
            throw new NotSupportedException();
        public ValueTask<string?> ItemNameAsync(int itemId, CancellationToken ct) =>
            ValueTask.FromResult(entries.FirstOrDefault(entry => entry.ItemId == itemId)?.Name);
    }
}
