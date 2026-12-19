using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class ItemCatalogDomainService(IItemCatalogRuleService rules,
    IEnumerable<IItemCatalogSelectionRuleService> selections) : IItemCatalogDomainService
{
    private readonly IReadOnlyDictionary<string, IItemCatalogSelectionRuleService> policies = selections.ToDictionary(p => p.SelectionKey);
    private IItemCatalogSelectionRuleService? Selection(string? key) => key is null ? null
        : policies.TryGetValue(key, out var rule) ? rule : throw new ArgumentException("物品选择用途无效。");

    public async ValueTask<ItemCatalogPage> SearchAsync(ItemCatalogFilter filter, string? selectionKey, CancellationToken ct,
        Func<ItemCatalogDefinition, bool>? allow = null)
    {
        var policy = Selection(selectionKey); var candidates = await rules.CandidatesAsync(filter, ct);
        if (filter.GroupByName) return await GroupedAsync(filter, candidates, policy, allow, ct).ConfigureAwait(false);
        var rows = new List<ItemCatalogEntry>(); var skip = (filter.Page - 1) * filter.PageSize;
        foreach (var entry in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!await AllowsAsync(filter, policy, allow, entry, ct).ConfigureAwait(false)) continue;
            if (skip-- > 0) continue;
            if (rows.Count == filter.PageSize) return new(rows, filter.Page, filter.PageSize, true);
            rows.Add(entry);
        }
        return new(rows, filter.Page, filter.PageSize, false);
    }

    /// <summary>
    /// One row per display name, carrying every allowed item ID that shares it. The player portal and the GM
    /// portal rule editor use this because the archive ships many functionally identical variants under one name.
    /// </summary>
    private async ValueTask<ItemCatalogPage> GroupedAsync(ItemCatalogFilter filter,
        IReadOnlyList<ItemCatalogEntry> candidates, IItemCatalogSelectionRuleService? policy,
        Func<ItemCatalogDefinition, bool>? allow, CancellationToken ct)
    {
        var order = new List<string>();
        var representatives = new Dictionary<string, ItemCatalogEntry>(StringComparer.Ordinal);
        var ids = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var entry in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!await AllowsAsync(filter, policy, allow, entry, ct).ConfigureAwait(false)) continue;
            if (!representatives.ContainsKey(entry.Name))
            {
                representatives.Add(entry.Name, entry);
                ids.Add(entry.Name, []);
                order.Add(entry.Name);
            }
            ids[entry.Name].Add(entry.ItemId);
        }

        var skip = (filter.Page - 1) * filter.PageSize;
        var rows = order.Skip(skip).Take(filter.PageSize)
            .Select(name => representatives[name] with { GroupItemIds = ids[name] })
            .ToArray();
        return new(rows, filter.Page, filter.PageSize, skip + rows.Length < order.Count);
    }

    private async ValueTask<bool> AllowsAsync(ItemCatalogFilter filter, IItemCatalogSelectionRuleService? policy,
        Func<ItemCatalogDefinition, bool>? allow, ItemCatalogEntry entry, CancellationToken ct)
    {
        if (policy is null && !filter.StackableOnly && allow is null) return true;
        ItemCatalogDefinition definition;
        try { definition = await rules.DefinitionAsync(entry.ItemId, ct); }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException) { return false; }
        return (policy is null || policy.Allows(definition))
            && (!filter.StackableOnly || definition.Placement.WorldClass == ItemWorldClass.Interchangeable)
            && (allow is null || allow(definition));
    }

    public async ValueTask<ItemCatalogDetails> ItemAsync(int itemId, string? selectionKey, CancellationToken ct,
        Func<ItemCatalogDefinition, bool>? allow = null)
    {
        var policy = Selection(selectionKey); var definition = await rules.DefinitionAsync(itemId, ct);
        if (policy is not null && !policy.Allows(definition) || allow is not null && !allow(definition))
            throw new ArgumentException("此物品不支持当前用途。");
        return await rules.DetailsAsync(definition, ct);
    }

    public ValueTask<string?> ItemNameAsync(int itemId, CancellationToken ct) => rules.ItemNameAsync(itemId, ct);
}
