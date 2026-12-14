using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class PvfCreatureCapsuleDefinitionSourceTests
{
    [SkippableFact]
    public async Task Dev_pvf_creature_capsule_tables_match_normal_and_package_mappings_and_restore_valid_creatures()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var capsules = await new PvfCreatureCapsuleDefinitionSource(provider).GetAsync(default);

        Assert.Equal(64, capsules.NormalCapsules.Count);
        Assert.Equal(124, capsules.PackageCapsules.Count);

        // Package table is a strict superset of normal table without conflicting mappings.
        foreach (var (creatureId, capsuleId) in capsules.NormalCapsules)
        {
            Assert.True(capsules.PackageCapsules.TryGetValue(creatureId, out var packageCapsuleId));
            Assert.Equal(capsuleId, packageCapsuleId);
        }

        // Both egg (63143) and hatched form (63144) map to capsule 10002395 in both tables.
        Assert.Equal(10002395, capsules.NormalCapsules[63143]);
        Assert.Equal(10002395, capsules.NormalCapsules[63144]);
        // Package-only pets (egg + hatched and hatched-only) exist only in PackageCapsules.
        Assert.False(capsules.NormalCapsules.ContainsKey(63085));
        Assert.Equal(1007143, capsules.PackageCapsules[63085]);
        Assert.False(capsules.NormalCapsules.ContainsKey(100330962));
        Assert.Equal(1007168, capsules.PackageCapsules[100330962]);

        var mailItems = new PvfMailItemDefinitionSource(provider);
        var placements = new PvfItemPlacementDefinitionSource(provider);
        var packages = new PvfPackageOpeningDefinitionSource(provider, new PvfCeraShopDefinitionSource(provider), placements);

        foreach (var capsuleId in capsules.PackageCapsules.Values.Distinct())
        {
            var mailDef = await mailItems.GetAsync(capsuleId, default);
            Assert.NotNull(mailDef);
            Assert.Equal(MailItemAttachType.TradeLimit, mailDef.AttachType);
            Assert.Equal(1, mailDef.TradeLimitMax);

            var placement = await placements.GetAsync(capsuleId, default);
            Assert.NotNull(placement);
            Assert.Equal(ItemWorldClass.Interchangeable, placement.WorldClass);
            Assert.Equal(BusinessInventorySpace.Consumable, placement.Destination.Space);
            Assert.Equal(1, placement.StackLimit);

            var opening = await packages.GetAsync(capsuleId, default);
            Assert.NotNull(opening);
            Assert.Equal(OpeningPackageKind.Package, opening.Kind);
            Assert.Empty(opening.Diagnostics);
            var reward = Assert.Single(opening.FixedRewards);
            Assert.Equal(1, reward.Count);

            var rewardDef = await packages.GetRewardAsync(reward.ItemId, default);
            Assert.NotNull(rewardDef);
            Assert.True(rewardDef.Supported);
            Assert.Equal(ItemWorldClass.Creature, rewardDef.Placement.WorldClass);
            Assert.NotNull(rewardDef.CreatureStartLevel);
        }
    }

    [SkippableFact]
    public async Task Dev_pvf_cerashop_102237_declares_group_70052_gift_disallowed_while_issue_658_and_656_stay_refused()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateProvider();
        var shop = new PvfCeraShopDefinitionSource(provider);

        var sealTool = await shop.GetProductAsync(102237, default);
        Assert.NotNull(sealTool);
        Assert.Empty(sealTool.Diagnostics);
        Assert.Equal(2683241, sealTool.ItemId);
        Assert.Equal(1, sealTool.Count);
        Assert.Equal(9800, sealTool.Price?.Cera);
        Assert.Equal(70052, sealTool.PurchaseGroupId);
        Assert.True(sealTool.GiftDisallowed);

        var toolItem = await shop.GetItemAsync(2683241, default);
        Assert.NotNull(toolItem);
        Assert.Empty(toolItem.Diagnostics);
        Assert.True(toolItem.GiftDisallowed);

        // Products with non-event tags 99 / 100 (#656, #658) must stay rejected.
        foreach (var refusedId in new[] { 103944, 103945, 103946, 117465 })
        {
            var refused = await shop.GetProductAsync(refusedId, default);
            Assert.NotNull(refused);
            Assert.Contains(refused.Diagnostics, d => d.Code == "UnknownCatalogConditions");
        }
    }
}
