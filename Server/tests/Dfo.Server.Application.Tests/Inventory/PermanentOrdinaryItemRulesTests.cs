using System.Collections.Immutable;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class PermanentOrdinaryItemRulesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cash_shop_wrappers_are_refused_unless_the_caller_allows_them(bool allowWrapper)
    {
        var placement = new ItemPlacement(2, 1000, new(BusinessInventorySpace.Material, 0, 100))
        {
            WorldClass = ItemWorldClass.Interchangeable,
            ItemId = 1,
        };
        var item = new OpeningRewardItemDefinition(1, placement, 0, false, [], null, true)
        {
            ExpandsWhenGranted = true,
        };
        var definition = new ItemCatalogDefinition(
            new(1, "时装礼包", "other", null, null, null), item, placement);

        Assert.Equal(allowWrapper, PermanentOrdinaryItemRules.Allows(definition, allowWrapper));
    }
}
